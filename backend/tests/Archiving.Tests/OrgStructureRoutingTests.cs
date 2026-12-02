using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Organization;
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
/// "The requester's unit manager" follows the structure: IT unit ← networks department ← technical
/// support section. A request goes to the first head above the requester who can act — skipping a
/// vacant seat and the requester's own seat. Then the structure import that builds such a tree.
/// </summary>
public sealed class OrgStructureRoutingTests
{
    private const long Unit = 1, Networks = 2, Support = 3;
    private const long UnitHead = 10, NetworksHead = 11, SupportHead = 12, Technician = 13;

    private sealed class NoMail : IWorkflowMailRouter
    {
        public Task<long?> SendStepAsync(long instanceId, long taskId, CancellationToken ct = default) => Task.FromResult<long?>(null);
        public Task<long?> SendResultAsync(long instanceId, WorkflowOutcome outcome, string? reason, CancellationToken ct = default) => Task.FromResult<long?>(null);
    }

    private sealed class NoEffect : IApprovalEffect
    {
        public string RequestType => "test.request";
        public Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
        public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
    }

    private static AppDbContext NewDb(bool networksVacant = false)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Unit, InstitutionId = 1, Name = "وحدة تجريبية", Type = OrgUnitType.Unit, ManagerPositionId = 100 },
            new OrgUnit { Id = Networks, InstitutionId = 1, ParentId = Unit, Name = "دائرة تجريبية", Type = OrgUnitType.Division, ManagerPositionId = 101 },
            new OrgUnit { Id = Support, InstitutionId = 1, ParentId = Networks, Name = "قسم تجريبي", Type = OrgUnitType.Department, ManagerPositionId = 102 });
        db.Positions.AddRange(
            new Position { Id = 100, Title = "مدير الوحدة", OrgUnitId = Unit, CurrentOccupantUserId = UnitHead },
            new Position { Id = 101, Title = "مدير الدائرة", OrgUnitId = Networks, CurrentOccupantUserId = networksVacant ? null : NetworksHead },
            new Position { Id = 102, Title = "رئيس القسم", OrgUnitId = Support, CurrentOccupantUserId = SupportHead });
        foreach (var (id, unit) in new[] { (UnitHead, Unit), (NetworksHead, Networks), (SupportHead, Support), (Technician, Support) })
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", Email = $"u{id}@test.invalid", OrgUnitId = unit });
        db.SaveChanges();
        return db;
    }

    /// <summary>Starts a one-stage "requester's unit manager" path for <paramref name="requester"/>; returns who got the task.</summary>
    private static async Task<long?> FirstApproverAsync(AppDbContext db, long requester)
    {
        var def = new WorkflowDefinition
        {
            Name = "إجازة تجريبية", TriggerModule = "ApprovalRequest",
            Stages = { new WorkflowStage { Name = "المدير المباشر", Order = 1, IsFinal = true, AssignmentType = DynamicAssignmentType.DepartmentHead, AllowedActions = WorkflowActionType.Approve } },
        };
        db.WorkflowDefinitions.Add(def);
        var request = new ApprovalRequest { Number = "REQ-T", RequestType = "test.request", SourceModule = "HR", SourceId = 1, Title = "إجازة", RequesterUserId = requester };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = requester };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), ApprovalCommitteeTests.NoDelegations.Create(), new NoMail(),
            new ApprovalOutcomeHandler(db, [new NoEffect()], me));
        var started = await engine.StartAsync(new StartWorkflowRequest(def.Id, IApprovalOutcomeHandler.EntityType, request.Id));
        Assert.True(started.Succeeded, started.Error);
        return (await db.WorkflowTasks.SingleAsync(t => t.CompletedAt == null)).AssignedToUserId;
    }

    [Fact]
    public async Task An_employee_goes_to_his_section_head()
    {
        await using var db = NewDb();
        Assert.Equal(SupportHead, await FirstApproverAsync(db, Technician));
    }

    [Fact]
    public async Task A_section_head_goes_to_his_department_manager_not_to_himself()
    {
        await using var db = NewDb();
        Assert.Equal(NetworksHead, await FirstApproverAsync(db, SupportHead));
    }

    [Fact]
    public async Task A_vacant_department_manager_passes_the_request_to_the_unit()
    {
        await using var db = NewDb(networksVacant: true);
        Assert.Equal(UnitHead, await FirstApproverAsync(db, SupportHead));
    }

    // ---- the import that builds such a tree ----

    private static OrgImportRequest Sample() => new(new OrgImportNode("رئاسة تجريبية", "presidency", Children:
    [
        new("وحدة تجريبية", "unit", Children: [new("دائرة تجريبية", "department", Children: [new("قسم تجريبي", "section")])]),
        new("إدارة عامة تجريبية", "directorate", HasDeputyDirector: true),
    ]));

    private static AppDbContext EmptyDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task A_dry_run_reports_without_writing()
    {
        await using var db = EmptyDb();
        var r = await new OrgStructureImportService(db, new NoopAuditWriter()).ImportAsync(Sample(), dryRun: true);

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal((true, 5, 0, 6), (r.Value!.DryRun, r.Value.UnitsCreated, r.Value.UnitsExisting, r.Value.SeatsCreated));
        Assert.False(await db.OrgUnits.AnyAsync());
    }

    [Fact]
    public async Task An_import_builds_the_tree_with_a_head_seat_per_unit_and_runs_again_without_duplicates()
    {
        await using var db = EmptyDb();
        var svc = new OrgStructureImportService(db, new NoopAuditWriter());

        var first = await svc.ImportAsync(Sample(), dryRun: false);
        var again = await svc.ImportAsync(Sample(), dryRun: false);

        Assert.Equal((5, 6), (first.Value!.UnitsCreated, first.Value.SeatsCreated));
        Assert.Equal((0, 5, 0), (again.Value!.UnitsCreated, again.Value.UnitsExisting, again.Value.SeatsCreated));
        var section = await db.OrgUnits.SingleAsync(u => u.Name == "قسم تجريبي");
        var department = await db.OrgUnits.SingleAsync(u => u.Id == section.ParentId);
        Assert.Equal((OrgUnitType.Department, OrgUnitType.Division), (section.Type, department.Type));
        Assert.Equal("رئيس قسم تجريبي", (await db.Positions.SingleAsync(p => p.Id == section.ManagerPositionId)).Title);
        Assert.True(await db.Positions.AnyAsync(p => p.Title == "نائب مدير إدارة عامة تجريبية"));
        Assert.Equal(5, await db.OrgUnits.CountAsync(u => u.ManagerPositionId != null));
    }

    [Fact]
    public async Task An_unknown_level_is_refused_before_anything_is_written()
    {
        await using var db = EmptyDb();
        var bad = new OrgImportRequest(new OrgImportNode("رئاسة تجريبية", "presidency", Children: [new("شيء", "galaxy")]));

        var r = await new OrgStructureImportService(db, new NoopAuditWriter()).ImportAsync(bad, dryRun: false);

        Assert.False(r.Succeeded);
        Assert.Contains("مستوى غير معروف", r.Error);
        Assert.False(await db.OrgUnits.AnyAsync());
    }
}
