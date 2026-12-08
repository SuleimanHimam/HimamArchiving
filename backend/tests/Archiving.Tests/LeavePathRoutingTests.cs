using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Workflow;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// The Authority's leave path: the direct manager approves, then the general director (head of the
/// requester's إدارة عامة) signs, strictly in that order. With no general directorate above the
/// requester the second signature is the head of the authority; when both stages land on the same
/// person they approve once.
///
/// Tree: presidency ← general directorate ← department ← section, and an office straight under the presidency.
/// </summary>
public sealed class LeavePathRoutingTests
{
    private const long Presidency = 1, Directorate = 2, Department = 3, Section = 4, Office = 5;
    private const long President = 10, GeneralDirector = 11, DepartmentHead = 12, SectionHead = 13, Clerk = 14, OfficeHead = 15, Aide = 16;

    private sealed class NoMail : IWorkflowMailRouter
    {
        public Task<long?> SendStepAsync(long instanceId, long taskId, CancellationToken ct = default) => Task.FromResult<long?>(null);
        public Task<long?> SendResultAsync(long instanceId, WorkflowOutcome outcome, string? reason, CancellationToken ct = default) => Task.FromResult<long?>(null);
    }

    private sealed class NoEffect : IApprovalEffect
    {
        public string RequestType => "test.leave";
        public Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
        public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed record Rig(AppDbContext Db, MutableCurrentUser Me, WorkflowService Engine, long InstanceId);

    private static async Task<Rig> StartAsync(long requester, bool directorVacant = false, WorkflowStage? second = null, long? actingDirector = null)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Presidency, InstitutionId = 1, Name = "رئاسة تجريبية", Type = OrgUnitType.Presidency, ManagerPositionId = 100 },
            new OrgUnit { Id = Directorate, InstitutionId = 1, ParentId = Presidency, Name = "إدارة عامة تجريبية", Type = OrgUnitType.GeneralDirectorate, ManagerPositionId = 101 },
            new OrgUnit { Id = Department, InstitutionId = 1, ParentId = Directorate, Name = "دائرة تجريبية", Type = OrgUnitType.Division, ManagerPositionId = 102 },
            new OrgUnit { Id = Section, InstitutionId = 1, ParentId = Department, Name = "قسم تجريبي", Type = OrgUnitType.Department, ManagerPositionId = 103 },
            new OrgUnit { Id = Office, InstitutionId = 1, ParentId = Presidency, Name = "مكتب تجريبي", Type = OrgUnitType.Office, ManagerPositionId = 104 });
        db.Positions.AddRange(
            new Position { Id = 100, Title = "الرئيس", OrgUnitId = Presidency, CurrentOccupantUserId = President },
            new Position { Id = 101, Title = "المدير العام", OrgUnitId = Directorate, CurrentOccupantUserId = directorVacant ? null : GeneralDirector, ActingUserId = actingDirector },
            new Position { Id = 102, Title = "مدير الدائرة", OrgUnitId = Department, CurrentOccupantUserId = DepartmentHead },
            new Position { Id = 103, Title = "رئيس القسم", OrgUnitId = Section, CurrentOccupantUserId = SectionHead },
            new Position { Id = 104, Title = "مدير المكتب", OrgUnitId = Office, CurrentOccupantUserId = OfficeHead });
        foreach (var (id, unit) in new[] { (President, Presidency), (GeneralDirector, Directorate), (DepartmentHead, Department),
                     (SectionHead, Section), (Clerk, Section), (OfficeHead, Office), (Aide, Office) })
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", Email = $"u{id}@test.invalid", OrgUnitId = unit });

        const WorkflowActionType decide = WorkflowActionType.Approve | WorkflowActionType.Reject | WorkflowActionType.Return;
        var def = new WorkflowDefinition
        {
            Name = "مسار إجازة تجريبي", TriggerModule = "HR",
            Stages =
            {
                new WorkflowStage { Name = "المدير المباشر", Order = 1, AssignmentType = DynamicAssignmentType.DepartmentHead, AllowedActions = decide },
                new WorkflowStage { Name = "المدير العام", Order = 2, IsFinal = true, AssignmentType = DynamicAssignmentType.GeneralDirector, AllowedActions = decide },
            },
        };
        if (second is not null)
        {
            def.Stages.Remove(def.Stages.Last());
            (second.Name, second.Order, second.IsFinal, second.AllowedActions) = ("المسؤول الأعلى", 2, true, decide);
            def.Stages.Add(second);
        }
        db.WorkflowDefinitions.Add(def);
        var request = new ApprovalRequest { Number = "REQ-T", RequestType = "test.leave", SourceModule = "HR", SourceId = 1, Title = "إجازة", RequesterUserId = requester };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = requester };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), ApprovalCommitteeTests.NoDelegations.Create(), new NoMail(),
            new ApprovalOutcomeHandler(db, [new NoEffect()], me));
        var started = await engine.StartAsync(new StartWorkflowRequest(def.Id, IApprovalOutcomeHandler.EntityType, request.Id));
        Assert.True(started.Succeeded, started.Error);
        return new Rig(db, me, engine, started.Value!.Id);
    }

    private static async Task<List<WorkflowTask>> OpenTasksAsync(Rig r) =>
        await r.Db.WorkflowTasks.Where(t => t.WorkflowInstanceId == r.InstanceId && t.CompletedAt == null).ToListAsync();

    /// <summary>The single open task is <paramref name="expected"/>'s; they approve it.</summary>
    private static async Task ApproveAsAsync(Rig r, long expected)
    {
        var open = Assert.Single(await OpenTasksAsync(r));
        Assert.Equal(expected, open.AssignedToUserId);
        r.Me.UserId = expected;
        var acted = await r.Engine.ActOnTaskAsync(open.Id, new WorkflowActionRequest(WorkflowActionType.Approve, null, null));
        Assert.True(acted.Succeeded, acted.Error);
    }

    private static Task<WorkflowStatus> StatusAsync(Rig r) =>
        r.Db.WorkflowInstances.Where(i => i.Id == r.InstanceId).Select(i => i.Status).SingleAsync();

    [Fact]
    public async Task A_clerk_goes_to_the_section_head_and_only_then_to_the_general_director()
    {
        var r = await StartAsync(Clerk);

        await ApproveAsAsync(r, SectionHead);        // the general director has nothing until this is done
        Assert.Equal(WorkflowStatus.Running, await StatusAsync(r));
        await ApproveAsAsync(r, GeneralDirector);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
    }

    [Fact]
    public async Task A_department_reporting_to_the_general_director_is_approved_by_him_once()
    {
        var r = await StartAsync(DepartmentHead);

        await ApproveAsAsync(r, GeneralDirector);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
        var tasks = await r.Db.WorkflowTasks.Where(t => t.WorkflowInstanceId == r.InstanceId).OrderBy(t => t.Id).ToListAsync();
        Assert.Equal(2, tasks.Count);
        Assert.All(tasks, t => Assert.Equal((GeneralDirector, WorkflowActionType.Approve), (t.CompletedByUserId!.Value, t.ActionTaken)));
        Assert.Contains("تلقائياً", tasks[1].Note);
    }

    // QA 72: the authority's path names the second stage "المسؤول الأعلى", not the general director.
    [Theory]
    [InlineData(DynamicAssignmentType.OrgHierarchy)]
    [InlineData(DynamicAssignmentType.Static)]
    public async Task Two_stages_in_a_row_on_one_person_take_one_approval_however_they_were_chosen(DynamicAssignmentType how)
    {
        WorkflowStage Second() => how == DynamicAssignmentType.Static
            ? new WorkflowStage { AssignmentType = how, AssigneeType = StageAssigneeType.Position, AssigneePositionId = 101 }
            : new WorkflowStage { AssignmentType = how, AssignmentExpression = "{\"levels\":1}" };

        var same = await StartAsync(DepartmentHead, second: Second());
        await ApproveAsAsync(same, GeneralDirector);
        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(same));
        var tasks = await same.Db.WorkflowTasks.Where(t => t.WorkflowInstanceId == same.InstanceId).OrderBy(t => t.Id).ToListAsync();
        Assert.Contains("تلقائياً", tasks[1].Note);

        // Two different people still both decide.
        var two = await StartAsync(Clerk, second: Second());
        await ApproveAsAsync(two, SectionHead);
        await ApproveAsAsync(two, how == DynamicAssignmentType.Static ? GeneralDirector : DepartmentHead);
        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(two));
    }

    [Fact]
    public async Task Outside_any_general_directorate_the_second_signature_is_the_head_of_the_authority()
    {
        var r = await StartAsync(Aide);

        await ApproveAsAsync(r, OfficeHead);
        await ApproveAsAsync(r, President);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
    }

    [Fact]
    public async Task The_general_directors_own_request_goes_above_him_and_is_signed_once()
    {
        var r = await StartAsync(GeneralDirector);

        await ApproveAsAsync(r, President);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
    }

    [Fact]
    public async Task A_vacant_general_director_seat_passes_the_signature_up()
    {
        var r = await StartAsync(Clerk, directorVacant: true);

        await ApproveAsAsync(r, SectionHead);
        await ApproveAsAsync(r, President);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
    }

    [Fact]
    public async Task A_rejection_by_the_direct_manager_never_reaches_the_general_director()
    {
        var r = await StartAsync(Clerk);
        var open = Assert.Single(await OpenTasksAsync(r));
        r.Me.UserId = SectionHead;

        var acted = await r.Engine.ActOnTaskAsync(open.Id, new WorkflowActionRequest(WorkflowActionType.Reject, "سبب تجريبي", null));

        Assert.True(acted.Succeeded, acted.Error);
        Assert.Equal(WorkflowStatus.Rejected, await StatusAsync(r));
        Assert.False(await r.Db.WorkflowTasks.AnyAsync(t => t.WorkflowInstanceId == r.InstanceId && t.AssignedToUserId == GeneralDirector));
    }

    [Fact]
    public async Task Whoever_acts_on_a_vacant_seat_receives_its_requests()
    {
        var r = await StartAsync(Clerk, directorVacant: true, actingDirector: DepartmentHead);

        await ApproveAsAsync(r, SectionHead);
        await ApproveAsAsync(r, DepartmentHead);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
    }

    [Fact]
    public async Task Whoever_acts_on_the_seat_above_them_never_decides_their_own_request()
    {
        var r = await StartAsync(DepartmentHead, directorVacant: true, actingDirector: DepartmentHead);

        await ApproveAsAsync(r, President);

        Assert.Equal(WorkflowStatus.Completed, await StatusAsync(r));
    }

    [Fact]
    public async Task An_occupied_seat_is_its_occupants_whoever_was_acting_on_it()
    {
        var r = await StartAsync(Clerk, actingDirector: DepartmentHead);

        await ApproveAsAsync(r, SectionHead);
        await ApproveAsAsync(r, GeneralDirector);
    }
}
