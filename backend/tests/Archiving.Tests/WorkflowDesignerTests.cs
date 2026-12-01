using Archiving.Application.Features.Workflow;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// The workflow designer's save rules and the defined-paths actions (QA findings of 2026-11-30):
/// a route the engine could store but never finish is refused, and a stored route can be opened,
/// edited while unused, switched off, and soft-deleted while nothing points at it.
/// </summary>
public sealed class WorkflowDesignerTests
{
    private const long Seat = 7;

    private static CreateWorkflowStageRequest Stage(string name = "رئيس القسم", int order = 1, bool isFinal = false) =>
        new(name, order, StageAssigneeType.Position, Seat, null, null, 24, null, null,
            WorkflowActionType.Approve | WorkflowActionType.Reject, isFinal);

    private static CreateWorkflowDefinitionRequest Route(string name = "اعتماد النقل", params CreateWorkflowStageRequest[] stages) =>
        new(name, null, "ApprovalRequest", null, stages.Length == 0 ? [Stage(isFinal: true)] : stages);

    // ---- structural rules ----

    [Fact]
    public void A_sound_route_passes() => Assert.Null(WorkflowDefinitionRules.Validate(Route()));

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    public void Response_deadline_must_be_positive(int hours)
    {
        var r = Route(stages: Stage(isFinal: true) with { ResponseHours = hours });
        Assert.Contains("مهلة الرد", WorkflowDefinitionRules.Validate(r));
    }

    [Fact]
    public void Stage_without_assignee_is_refused()
    {
        var r = Route(stages: Stage(isFinal: true) with { AssigneePositionId = null });
        Assert.Contains("المسؤول", WorkflowDefinitionRules.Validate(r));
    }

    [Fact]
    public void Direct_manager_without_a_seat_is_refused_and_dynamic_assignment_needs_none()
    {
        var direct = Route(stages: Stage(isFinal: true) with { AssigneeType = StageAssigneeType.DirectManager, AssigneePositionId = null });
        Assert.Contains("المسؤول", WorkflowDefinitionRules.Validate(direct));

        var dynamic = Route(stages: Stage(isFinal: true) with
        { AssignmentType = DynamicAssignmentType.DepartmentHead, AssigneePositionId = null });
        Assert.Null(WorkflowDefinitionRules.Validate(dynamic));
    }

    [Fact]
    public void Only_one_final_stage()
    {
        var r = Route(stages: [Stage("أ", 1, isFinal: true), Stage("ب", 2, isFinal: true)]);
        Assert.Contains("مرحلة نهائية واحدة", WorkflowDefinitionRules.Validate(r));
    }

    [Fact]
    public void Return_to_previous_is_refused_on_the_first_stage_only()
    {
        var first = Route(stages: Stage(isFinal: true) with { RejectBehavior = RejectBehavior.ReturnToPreviousStage });
        Assert.Contains("المرحلة الأولى", WorkflowDefinitionRules.Validate(first));

        var second = Route(stages: [Stage("أ", 1), Stage("ب", 2, isFinal: true) with { RejectBehavior = RejectBehavior.ReturnToPreviousStage }]);
        Assert.Null(WorkflowDefinitionRules.Validate(second));
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(0, false)]
    [InlineData(2, true)]
    [InlineData(1, true)]
    public void Quorum_must_fit_the_parallel_group(int quorum, bool ok)
    {
        var a = Stage("أ", 1) with { Type = StageType.Parallel, ParallelGroupId = 1, MinimumApprovals = quorum };
        var b = Stage("ب", 2, isFinal: true) with { Type = StageType.Parallel, ParallelGroupId = 1 };
        var error = WorkflowDefinitionRules.Validate(Route(stages: [a, b]));
        if (ok) Assert.Null(error); else Assert.Contains("عدد الاعتمادات", error);
    }

    [Theory]
    [InlineData(null, "فارغ")]
    [InlineData("not json", "صيغة")]
    [InlineData("{\"field\":\"Amount\",\"operator\":\"bigger\",\"value\":5}", "عملية")]
    [InlineData("{\"field\":\"\",\"operator\":\"equals\",\"value\":5}", "الحقل")]
    [InlineData("{\"field\":\"Amount\",\"operator\":\"greaterThan\"}", "القيمة")]
    public void Conditional_stage_needs_a_usable_condition(string? expression, string expected)
    {
        var r = Route(stages: Stage(isFinal: true) with { Type = StageType.Conditional, ConditionExpression = expression });
        Assert.Contains(expected, WorkflowDefinitionRules.Validate(r));
    }

    [Fact]
    public void IsEmpty_condition_needs_no_value()
    {
        var r = Route(stages: Stage(isFinal: true) with
        { Type = StageType.Conditional, ConditionExpression = "{\"field\":\"Title\",\"operator\":\"isEmpty\"}" });
        Assert.Null(WorkflowDefinitionRules.Validate(r));
    }

    // ---- service: duplicates, edit, active, delete ----

    private static AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static WorkflowService Service(AppDbContext db) =>
        new(db, new TestCurrentUser(), new NoopAuditWriter(), null!, null!);

    [Fact]
    public async Task Duplicate_name_is_refused_on_create_and_edit()
    {
        await using var db = NewDb();
        var svc = Service(db);
        Assert.True((await svc.CreateDefinitionAsync(Route("اعتماد النقل"))).Succeeded);
        var other = await svc.CreateDefinitionAsync(Route("اعتماد الإجازة"));

        var dup = await svc.CreateDefinitionAsync(Route(" اعتماد النقل "));
        Assert.False(dup.Succeeded);
        Assert.Contains("يوجد مسار آخر", dup.Error);

        var rename = await svc.UpdateDefinitionAsync(other.Value!.Id, Route("اعتماد النقل"));
        Assert.False(rename.Succeeded);

        // Its own name is not a clash.
        Assert.True((await svc.UpdateDefinitionAsync(other.Value!.Id, Route("اعتماد الإجازة"))).Succeeded);
    }

    [Fact]
    public async Task Unused_route_is_edited_in_place_and_versioned()
    {
        await using var db = NewDb();
        var svc = Service(db);
        var created = (await svc.CreateDefinitionAsync(Route())).Value!;

        var edited = await svc.UpdateDefinitionAsync(created.Id,
            Route("اعتماد النقل", Stage("أ", 1), Stage("ب", 2, isFinal: true) with { ResponseHours = 72 }));

        Assert.True(edited.Succeeded, edited.Error);
        Assert.Equal(2, edited.Value!.Version);
        Assert.Equal(2, edited.Value.Stages.Count);
        Assert.Equal(72, (await svc.GetDefinitionAsync(created.Id)).Value!.Stages[1].ResponseHours);
        Assert.Equal(2, await db.WorkflowStages.CountAsync());
    }

    [Fact]
    public async Task Used_route_cannot_be_edited_or_deleted_but_can_be_switched_off()
    {
        await using var db = NewDb();
        var svc = Service(db);
        var created = (await svc.CreateDefinitionAsync(Route())).Value!;
        db.WorkflowInstances.Add(new WorkflowInstance { WorkflowDefinitionId = created.Id, EntityType = "ApprovalRequest", EntityId = 1 });
        await db.SaveChangesAsync();

        Assert.Equal(1, (await svc.GetDefinitionAsync(created.Id)).Value!.RunCount);
        Assert.False((await svc.UpdateDefinitionAsync(created.Id, Route())).Succeeded);
        Assert.False((await svc.DeleteDefinitionAsync(created.Id)).Succeeded);

        var off = await svc.SetDefinitionActiveAsync(created.Id, false);
        Assert.True(off.Succeeded);
        Assert.False(off.Value!.IsActive);
        Assert.False((await svc.ListDefinitionsAsync()).Single().IsActive);
    }

    [Fact]
    public async Task Delete_is_soft_and_refused_while_an_action_type_uses_the_route()
    {
        await using var db = NewDb();
        var svc = Service(db);
        var created = (await svc.CreateDefinitionAsync(Route())).Value!;
        var link = new Archiving.Domain.Hr.PersonnelActionType { Code = "TRF", Name = "نقل", WorkflowDefinitionId = created.Id };
        db.PersonnelActionTypes.Add(link);
        await db.SaveChangesAsync();

        var refused = await svc.DeleteDefinitionAsync(created.Id);
        Assert.False(refused.Succeeded);
        Assert.Contains("أنواع الحركات الإدارية", refused.Error);

        link.WorkflowDefinitionId = null;
        await db.SaveChangesAsync();
        Assert.True((await svc.DeleteDefinitionAsync(created.Id)).Succeeded);

        Assert.Empty(await svc.ListDefinitionsAsync());
        Assert.False((await svc.GetDefinitionAsync(created.Id)).Succeeded);
        var row = await db.WorkflowDefinitions.SingleAsync();       // still there, for the record
        Assert.True(row.IsDeleted);
        Assert.False(row.IsActive);

        // The name is free again once the old route is deleted.
        Assert.True((await svc.CreateDefinitionAsync(Route())).Succeeded);
    }

    [Fact]
    public async Task Server_refuses_what_the_designer_would_have_flagged()
    {
        await using var db = NewDb();
        var r = await Service(db).CreateDefinitionAsync(Route(stages: Stage(isFinal: true) with { ResponseHours = -5 }));
        Assert.False(r.Succeeded);
        Assert.Empty(db.WorkflowDefinitions);
    }
}
