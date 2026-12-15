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
/// A request nobody can decide is never silent: the administrators are told why, the requester sees it, and
/// once the structure is corrected it moves by itself. Tree: top ← section; a clerk asks, path = direct
/// manager then general director.
/// </summary>
public sealed class StrandedRequestTests
{
    private const long Top = 1, Section = 2, TopSeat = 100, SectionSeat = 101, AideSeat = 102;
    private const long Head = 10, SectionHead = 11, Clerk = 12, Aide = 13, Admin = 20, RetiredAdmin = 21;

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

    private sealed record Rig(AppDbContext Db, MutableCurrentUser Me, WorkflowService Engine, ApprovalRequest Request)
    {
        public Task<WorkflowTask> OpenAsync() => Db.WorkflowTasks.Include(t => t.Stage).SingleAsync(t => t.CompletedAt == null);
        public Task<List<Notification>> AlertsAsync() => Db.Notifications.Where(n => n.EntityType == WorkflowService.StrandedEntityType).ToListAsync();
        public Task<int> SweepAsync() => Engine.RerouteStrandedAsync(CancellationToken.None);

        public async Task<string?> ActAsync(long asUser)
        {
            Me.UserId = asUser;
            return (await Engine.ActOnTaskAsync((await OpenAsync()).Id, new WorkflowActionRequest(WorkflowActionType.Approve, null, null))).Error;
        }

        public async Task<ApprovalProgressDto> ProgressAsync() =>
            (await new ApprovalService(Db, Engine, new NumberingService(Db, new NoopAuditWriter()), Me, new NoopAuditWriter(), []).ProgressAsync(Request.Id))!;
    }

    private static async Task<Rig> StartAsync(Action<AppDbContext>? arrange = null, long requester = Clerk)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Top, InstitutionId = 1, Name = "رئاسة تجريبية", Type = OrgUnitType.Presidency, ManagerPositionId = TopSeat },
            new OrgUnit { Id = Section, InstitutionId = 1, ParentId = Top, Name = "قسم تجريبي", Type = OrgUnitType.Department, ManagerPositionId = SectionSeat });
        db.Positions.AddRange(
            new Position { Id = TopSeat, Title = "الرئيس", OrgUnitId = Top, CurrentOccupantUserId = Head },
            new Position { Id = SectionSeat, Title = "رئيس القسم", OrgUnitId = Section, CurrentOccupantUserId = SectionHead },
            new Position { Id = AideSeat, Title = "مساعد", OrgUnitId = Section, CurrentOccupantUserId = Aide });
        foreach (var (id, unit) in new[] { (Head, (long?)Top), (SectionHead, Section), (Clerk, Section), (Aide, Section), (Admin, null), (RetiredAdmin, null) })
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", Email = $"u{id}@test.invalid", OrgUnitId = unit, IsActive = id != RetiredAdmin });
        db.Roles.Add(new Role { Id = 1, Name = "System Administrator" });
        db.UserRoles.AddRange(new UserRole { UserId = Admin, RoleId = 1 }, new UserRole { UserId = RetiredAdmin, RoleId = 1 });
        const WorkflowActionType decide = WorkflowActionType.Approve | WorkflowActionType.Reject;
        db.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = 7, Name = "مسار تجريبي", TriggerModule = "ApprovalRequest",
            Stages =
            {
                new WorkflowStage { Name = "المدير المباشر", Order = 1, AssignmentType = DynamicAssignmentType.DepartmentHead, AllowedActions = decide },
                new WorkflowStage { Name = "المدير العام", Order = 2, IsFinal = true, AssignmentType = DynamicAssignmentType.GeneralDirector, AllowedActions = decide },
            },
        });
        var request = new ApprovalRequest { Number = "REQ-T", RequestType = "test.leave", SourceModule = "HR", SourceId = 1, Title = "إجازة", RequesterUserId = requester };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();
        arrange?.Invoke(db);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = requester };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), new DelegationService(db, me, new NoopAuditWriter()), new NoMail(),
            new ApprovalOutcomeHandler(db, [new NoEffect()], me));
        var started = await engine.StartAsync(new StartWorkflowRequest(7, IApprovalOutcomeHandler.EntityType, request.Id));
        Assert.True(started.Succeeded, started.Error);
        request.WorkflowInstanceId = started.Value!.Id;
        await db.SaveChangesAsync();
        return new Rig(db, me, engine, request);
    }

    private static void Unit(AppDbContext db, long id, Action<OrgUnit> change) => change(db.OrgUnits.Find(id)!);
    private static void Seat(AppDbContext db, long id, long? occupant) => db.Positions.Find(id)!.CurrentOccupantUserId = occupant;

    // A stock count is approved by nobody who organised it or took part in it (management's decision, 2026-12-15).
    [Fact]
    public async Task Whoever_took_part_is_passed_over_for_the_manager_above()
    {
        var r = await StartAsync(db => db.ApprovalRequests.Local.Single().BarredUserIds = $"{SectionHead},{Aide}");
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
        Assert.Empty(await r.AlertsAsync());
        Assert.False((await r.ProgressAsync()).NoApprover);
        Assert.Null(await r.ActAsync(Head));
    }

    [Fact]
    public async Task With_nobody_above_who_took_part_it_says_so_and_moves_when_there_is_somebody()
    {
        var r = await StartAsync(db => { db.ApprovalRequests.Local.Single().BarredUserIds = $"{SectionHead}"; Seat(db, TopSeat, null); });
        Assert.Contains("نظّمته أو شاركت فيه", await r.ActAsync(SectionHead));
        Assert.Contains("نظّم الطلب أو شارك فيه", Assert.Single(await r.AlertsAsync()).Body);
        var progress = await r.ProgressAsync();
        Assert.Equal((true, true), (progress.NoApprover, progress.OnlyBarredLeft));

        Seat(r.Db, TopSeat, Head);
        await r.Db.SaveChangesAsync();
        Assert.Equal(1, await r.SweepAsync());
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
        Assert.Equal(0, await r.SweepAsync());   // it is with somebody who can decide it now
    }

    [Fact]
    public async Task A_healthy_path_alerts_nobody()
    {
        var r = await StartAsync();
        Assert.Null(await r.ActAsync(SectionHead));
        Assert.Equal(0, await r.SweepAsync());
        Assert.Empty(await r.AlertsAsync());
        Assert.False((await r.ProgressAsync()).NoApprover);
    }

    [Fact]
    public async Task No_head_at_the_second_stage_tells_the_administrators_once_and_moves_when_one_is_set()
    {
        var r = await StartAsync(db => Unit(db, Top, u => u.ManagerPositionId = null));
        Assert.Null(await r.ActAsync(SectionHead));   // nobody above: the general director's stage has no seat

        var alert = Assert.Single(await r.AlertsAsync());
        Assert.Equal(Admin, alert.RecipientUserId);   // active administrators only
        Assert.Equal("طلب بلا معتمد REQ-T", alert.Title);
        Assert.Contains("المدير العام", alert.Body);
        Assert.Contains("لا مدير معرّفاً", alert.Body);
        Assert.True((await r.ProgressAsync()).NoApprover);

        Assert.Equal(0, await r.SweepAsync());
        Assert.Equal(0, await r.SweepAsync());
        Assert.Single(await r.AlertsAsync());

        Unit(r.Db, Top, u => u.ManagerPositionId = TopSeat);
        await r.Db.SaveChangesAsync();
        Assert.Equal(1, await r.SweepAsync());
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
        Assert.True(await r.Db.Notifications.AnyAsync(n => n.RecipientUserId == Head && n.EntityType == IApprovalOutcomeHandler.EntityType));
        Assert.False((await r.ProgressAsync()).NoApprover);
        Assert.Null(await r.ActAsync(Head));
        Assert.Equal(WorkflowStatus.Completed, (await r.Db.WorkflowInstances.SingleAsync()).Status);
    }

    [Fact]
    public async Task A_vacant_seat_gets_the_request_when_somebody_takes_it_with_a_fresh_deadline()
    {
        var r = await StartAsync(db => { Seat(db, SectionSeat, null); Seat(db, TopSeat, null); });
        Assert.Contains("رئيس القسم", Assert.Single(await r.AlertsAsync()).Body);
        var task = await r.OpenAsync();
        task.DueAt = DateTime.UtcNow.AddDays(-3);
        task.Status = WorkflowTaskStatus.Escalated;
        Seat(r.Db, SectionSeat, SectionHead);
        await r.Db.SaveChangesAsync();

        Assert.Equal(1, await r.SweepAsync());
        task = await r.OpenAsync();
        Assert.Equal((SectionHead, WorkflowTaskStatus.Pending), (task.AssignedToUserId, task.Status));
        Assert.True(task.DueAt > DateTime.UtcNow);
    }

    [Fact]
    public async Task A_switched_off_account_is_passed_over_for_the_manager_above()
    {
        var r = await StartAsync(db => db.Users.Find(SectionHead)!.IsActive = false);
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
        Assert.Empty(await r.AlertsAsync());
    }

    [Fact]
    public async Task An_account_switched_off_while_it_holds_the_request_passes_it_on()
    {
        var r = await StartAsync();
        Assert.Equal(SectionHead, (await r.OpenAsync()).AssignedToUserId);
        r.Db.Users.Find(SectionHead)!.IsActive = false;
        await r.Db.SaveChangesAsync();
        Assert.Equal(1, await r.SweepAsync());
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
    }

    [Fact]
    public async Task The_head_of_the_authority_asking_for_himself_is_reported_not_swallowed()
    {
        var r = await StartAsync(requester: Head);
        Assert.Contains("فوق مقدّم الطلب نفسه", Assert.Single(await r.AlertsAsync()).Body);
        Assert.Equal(0, await r.SweepAsync());
        Assert.Single(await r.AlertsAsync());
    }

    // ---- a stage fixed to one seat or person (QA 43, 65, 70) ----

    /// <summary>The path becomes one stage, fixed to a seat or to a person.</summary>
    private static void Fixed(AppDbContext db, long? seat = null, long? person = null)
    {
        var stages = db.WorkflowStages.Where(s => s.WorkflowDefinitionId == 7).OrderBy(s => s.Order).ToList();
        db.WorkflowStages.Remove(stages[1]);
        stages[0].IsFinal = true;
        stages[0].AssignmentType = DynamicAssignmentType.Static;
        stages[0].AssigneeType = seat is null ? StageAssigneeType.User : StageAssigneeType.Position;
        stages[0].AssigneePositionId = seat;
        stages[0].AssigneeUserId = person;
    }

    [Fact]
    public async Task A_fixed_seat_held_by_somebody_else_keeps_the_request()
    {
        var r = await StartAsync(db => Fixed(db, seat: SectionSeat));
        Assert.Equal(SectionHead, (await r.OpenAsync()).AssignedToUserId);
    }

    [Fact]
    public async Task A_fixed_seat_held_by_the_requester_passes_to_the_manager_above()
    {
        var r = await StartAsync(db => Fixed(db, seat: SectionSeat), requester: SectionHead);
        var task = await r.OpenAsync();
        Assert.Equal((Head, TopSeat), (task.AssignedToUserId, task.AssignedToPositionId));
        Assert.Empty(await r.AlertsAsync());
        Assert.Null(await r.ActAsync(Head));
        Assert.Equal(WorkflowStatus.Completed, (await r.Db.WorkflowInstances.SingleAsync()).Status);
    }

    [Fact]
    public async Task A_vacant_fixed_seat_passes_to_the_manager_above()
    {
        var r = await StartAsync(db => { Fixed(db, seat: SectionSeat); Seat(db, SectionSeat, null); });
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
    }

    [Fact]
    public async Task A_fixed_person_who_is_the_requester_passes_to_their_manager()
    {
        var seated = await StartAsync(db => Fixed(db, person: SectionHead), requester: SectionHead);
        Assert.Equal(Head, (await seated.OpenAsync()).AssignedToUserId);
        var unseated = await StartAsync(db => Fixed(db, person: Clerk), requester: Clerk);   // no seat: by department
        Assert.Equal(SectionHead, (await unseated.OpenAsync()).AssignedToUserId);
    }

    [Fact]
    public async Task A_request_already_stuck_on_its_own_approver_is_freed_by_the_sweep()
    {
        var r = await StartAsync(db => { Fixed(db, seat: SectionSeat); Seat(db, TopSeat, null); }, requester: SectionHead);
        Assert.Single(await r.AlertsAsync());            // the manager above is vacant: nobody can decide
        Assert.Equal(SectionHead, (await r.OpenAsync()).AssignedToUserId);
        Seat(r.Db, TopSeat, Head);
        await r.Db.SaveChangesAsync();
        Assert.Equal(1, await r.SweepAsync());
        Assert.Equal(Head, (await r.OpenAsync()).AssignedToUserId);
    }

    [Fact]
    public async Task A_run_started_for_somebody_is_theirs_and_the_starter_may_decide_it()
    {
        var r = await StartAsync();
        r.Db.ApprovalRequests.Add(new ApprovalRequest { Id = 900, Number = "REQ-Q", RequestType = "test.leave", SourceModule = "Supply", SourceId = 2, Title = "حصة", RequesterUserId = Clerk });
        await r.Db.SaveChangesAsync();
        r.Me.UserId = SectionHead;   // presses the button, for the clerk
        var started = await r.Engine.StartForAsync(new StartWorkflowRequest(7, IApprovalOutcomeHandler.EntityType, 900), Clerk);
        var task = await r.Db.WorkflowTasks.SingleAsync(t => t.WorkflowInstanceId == started.Value!.Id);
        Assert.Equal(SectionHead, task.AssignedToUserId);
        Assert.Null((await r.Engine.ActOnTaskAsync(task.Id, new WorkflowActionRequest(WorkflowActionType.Approve, null, null))).Error);
    }

    [Fact]
    public async Task An_account_without_a_department_is_routed_by_its_employee_record()
    {
        var r = await StartAsync(db =>
        {
            db.Users.Find(Clerk)!.OrgUnitId = null;
            db.Employees.Add(new Employee { EmployeeNumber = "T-1", FullName = "موظف", OrgUnitId = Section, JobTitle = "موظف", UserId = Clerk });
        });
        Assert.Equal(SectionHead, (await r.OpenAsync()).AssignedToUserId);
    }

    [Fact]
    public async Task An_account_with_neither_says_so()
    {
        var r = await StartAsync(db => db.Users.Find(Clerk)!.OrgUnitId = null);
        Assert.Contains("غير مرتبط بوحدة", Assert.Single(await r.AlertsAsync()).Body);
    }

    [Fact]
    public async Task A_delegate_of_the_seat_can_decide_what_their_worklist_shows()
    {
        var r = await StartAsync(db => db.PositionDelegations.Add(new PositionDelegation
        {
            FromPositionId = SectionSeat, ToPositionId = AideSeat, IsActive = true,
            StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1),
        }));
        r.Me.UserId = Aide;
        Assert.Single(await r.Engine.MyWorklistAsync());
        Assert.Null(await r.ActAsync(Aide));
    }

    [Fact]
    public async Task A_vacant_seat_with_a_delegate_is_not_stranded()
    {
        var r = await StartAsync(db =>
        {
            Seat(db, SectionSeat, null);
            Seat(db, TopSeat, null);
            db.PositionDelegations.Add(new PositionDelegation
            {
                FromPositionId = SectionSeat, ToPositionId = AideSeat, IsActive = true,
                StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1),
            });
        });
        Assert.Empty(await r.AlertsAsync());
        Assert.Equal(0, await r.SweepAsync());
        Assert.Null(await r.ActAsync(Aide));
    }

    [Fact]
    public async Task Somebody_who_is_neither_occupant_nor_delegate_still_cannot_decide()
    {
        var r = await StartAsync();
        Assert.Equal("هذه المهمة ليست ضمن قائمة أعمالك", await r.ActAsync(Aide));
    }
}
