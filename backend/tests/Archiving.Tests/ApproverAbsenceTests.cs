using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Workflow;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// An approver on approved leave does not get the task: the substitute named on their leave, else the
/// manager above, per the interim HR setting. Tree: directorate ← department ← section; a clerk asks.
/// </summary>
public sealed class ApproverAbsenceTests
{
    private const long Directorate = 1, Department = 2, Section = 3;
    private const long DirectorSeat = 100, DepartmentSeat = 101, SectionSeat = 102;
    private const long Director = 10, DepartmentHead = 11, SectionHead = 12, Clerk = 13, Colleague = 14;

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

    private sealed class Away(Dictionary<long, ApproverStandIn> who) : IApproverAbsence
    {
        public Task<ApproverStandIn?> StandInAsync(long userId, CancellationToken ct = default) =>
            Task.FromResult(who.TryGetValue(userId, out var s) ? s : null);
    }

    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Directorate, InstitutionId = 1, Name = "إدارة تجريبية", ManagerPositionId = DirectorSeat },
            new OrgUnit { Id = Department, InstitutionId = 1, ParentId = Directorate, Name = "دائرة تجريبية", ManagerPositionId = DepartmentSeat },
            new OrgUnit { Id = Section, InstitutionId = 1, ParentId = Department, Name = "قسم تجريبي", ManagerPositionId = SectionSeat });
        db.Positions.AddRange(
            new Position { Id = DirectorSeat, Title = "المدير", OrgUnitId = Directorate, CurrentOccupantUserId = Director },
            new Position { Id = DepartmentSeat, Title = "مدير الدائرة", OrgUnitId = Department, CurrentOccupantUserId = DepartmentHead },
            new Position { Id = SectionSeat, Title = "رئيس القسم", OrgUnitId = Section, CurrentOccupantUserId = SectionHead });
        foreach (var (id, unit) in new[] { (Director, Directorate), (DepartmentHead, Department), (SectionHead, Section), (Clerk, Section), (Colleague, Section) })
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", Email = $"u{id}@test.invalid", OrgUnitId = unit });
        db.SaveChanges();
        return db;
    }

    /// <summary>Starts a one-stage "direct manager" path for the clerk; returns who got the task.</summary>
    private static async Task<long?> ApproverAsync(AppDbContext db, IApproverAbsence? absence)
    {
        var def = new WorkflowDefinition
        {
            Name = "إجازة تجريبية", TriggerModule = "HR",
            Stages = { new WorkflowStage { Name = "المدير المباشر", Order = 1, IsFinal = true, AssignmentType = DynamicAssignmentType.DepartmentHead, AllowedActions = WorkflowActionType.Approve } },
        };
        db.WorkflowDefinitions.Add(def);
        var request = new ApprovalRequest { Number = "REQ-T", RequestType = "test.leave", SourceModule = "HR", SourceId = 1, Title = "إجازة", RequesterUserId = Clerk };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = Clerk };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), ApprovalCommitteeTests.NoDelegations.Create(), new NoMail(),
            new ApprovalOutcomeHandler(db, [new NoEffect()], me), absence);
        var started = await engine.StartAsync(new StartWorkflowRequest(def.Id, IApprovalOutcomeHandler.EntityType, request.Id));
        Assert.True(started.Succeeded, started.Error);
        return (await db.WorkflowTasks.SingleAsync(t => t.CompletedAt == null)).AssignedToUserId;
    }

    [Fact]
    public async Task An_approver_at_work_gets_the_task()
    {
        await using var db = NewDb();
        Assert.Equal(SectionHead, await ApproverAsync(db, new Away([])));
    }

    [Fact]
    public async Task An_absent_approver_with_a_substitute_hands_it_to_the_substitute()
    {
        await using var db = NewDb();
        Assert.Equal(Colleague, await ApproverAsync(db, new Away(new() { [SectionHead] = new(Colleague, GoUp: true) })));
    }

    [Fact]
    public async Task Everyone_reading_the_request_sees_who_stands_in_for_whom()
    {
        await using var db = NewDb();
        await ApproverAsync(db, new Away(new() { [SectionHead] = new(Colleague, GoUp: true) }));
        var request = await db.ApprovalRequests.SingleAsync();
        request.WorkflowInstanceId = (await db.WorkflowInstances.SingleAsync()).Id;
        await db.SaveChangesAsync();

        var waiting = (await ApprovalService.ProgressAsync(db, request.Id, default))!;
        Assert.Equal(($"مستخدم {Colleague}", $"مستخدم {SectionHead}"), (waiting.WaitingWith, waiting.WaitingInPlaceOf));

        var me = new MutableCurrentUser { UserId = Colleague };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), ApprovalCommitteeTests.NoDelegations.Create(), new NoMail(),
            new ApprovalOutcomeHandler(db, [new NoEffect()], me));
        var acted = await engine.ActOnTaskAsync((await db.WorkflowTasks.SingleAsync()).Id, new WorkflowActionRequest(WorkflowActionType.Approve, null, null));
        Assert.True(acted.Succeeded, acted.Error);
        var step = Assert.Single((await ApprovalService.ProgressAsync(db, request.Id, default))!.Steps);
        Assert.Equal(($"مستخدم {Colleague}", $"مستخدم {SectionHead}"), (step.ActorName, step.InPlaceOf));
    }

    [Fact]
    public async Task An_approver_at_work_stands_in_for_nobody()
    {
        await using var db = NewDb();
        await ApproverAsync(db, new Away([]));
        Assert.Null((await db.WorkflowTasks.SingleAsync()).StandInForUserId);
    }

    [Fact]
    public async Task An_absent_approver_without_a_substitute_hands_it_up()
    {
        await using var db = NewDb();
        Assert.Equal(DepartmentHead, await ApproverAsync(db, new Away(new() { [SectionHead] = new(null, GoUp: true) })));
    }

    [Fact]
    public async Task It_keeps_climbing_while_the_next_one_is_away_too()
    {
        await using var db = NewDb();
        var away = new Away(new() { [SectionHead] = new(null, true), [DepartmentHead] = new(null, true) });
        Assert.Equal(Director, await ApproverAsync(db, away));
    }

    [Fact]
    public async Task The_requester_named_as_substitute_is_passed_over()
    {
        await using var db = NewDb();
        Assert.Equal(DepartmentHead, await ApproverAsync(db, new Away(new() { [SectionHead] = new(Clerk, GoUp: true) })));
    }

    [Fact]
    public async Task A_seat_with_an_active_delegation_is_left_to_its_delegate()
    {
        await using var db = NewDb();
        db.PositionDelegations.Add(new PositionDelegation
        {
            FromPositionId = SectionSeat, ToPositionId = DepartmentSeat, IsActive = true,
            StartDate = DateTime.UtcNow.AddDays(-1), EndDate = DateTime.UtcNow.AddDays(1),
        });
        await db.SaveChangesAsync();
        Assert.Equal(SectionHead, await ApproverAsync(db, new Away(new() { [SectionHead] = new(null, GoUp: true) })));
    }

    // ---- the HR side: who is away, and who covers, per the setting ----

    private static async Task<(AppDbContext Db, long LeaveTypeId)> HrDbAsync(string? mode, LeaveKind kind = LeaveKind.Leave)
    {
        var db = NewDb();
        db.OrgUnits.Add(new OrgUnit { Id = 50, InstitutionId = 1, Name = "دائرة" });
        if (mode is not null) db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.ApproverAbsence, Value = mode });
        var type = new LeaveType { Code = "T", Name = "نوع تجريبي", Kind = kind, Unit = kind == LeaveKind.Departure ? LeaveUnit.Hours : LeaveUnit.Days };
        db.LeaveTypes.Add(type);
        var head = new Employee { EmployeeNumber = "E-1", FullName = "رئيس تجريبي", OrgUnitId = 50, JobTitle = "رئيس", UserId = SectionHead };
        var sub = new Employee { EmployeeNumber = "E-2", FullName = "بديل تجريبي", OrgUnitId = 50, JobTitle = "موظف", UserId = Colleague };
        db.Employees.AddRange(head, sub);
        await db.SaveChangesAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        db.LeaveRequests.Add(new LeaveRequest
        {
            EmployeeId = head.Id, LeaveTypeId = type.Id, Status = LeaveRequestStatus.Approved,
            FromDate = today.AddDays(-1), ToDate = today.AddDays(1), SubstituteEmployeeId = sub.Id,
        });
        await db.SaveChangesAsync();
        return (db, type.Id);
    }

    [Fact]
    public async Task By_default_the_substitute_on_the_leave_covers()
    {
        var (db, _) = await HrDbAsync(mode: null);
        Assert.Equal(new ApproverStandIn(Colleague, true), await new ApproverAbsenceService(db).StandInAsync(SectionHead));
    }

    [Fact]
    public async Task Set_to_up_the_substitute_is_ignored()
    {
        var (db, _) = await HrDbAsync("Up");
        Assert.Equal(new ApproverStandIn(null, true), await new ApproverAbsenceService(db).StandInAsync(SectionHead));
    }

    [Fact]
    public async Task Set_to_off_nobody_covers()
    {
        var (db, _) = await HrDbAsync("Off");
        Assert.Null(await new ApproverAbsenceService(db).StandInAsync(SectionHead));
    }

    [Fact]
    public async Task An_hourly_departure_is_not_an_absence()
    {
        var (db, _) = await HrDbAsync(mode: null, LeaveKind.Departure);
        Assert.Null(await new ApproverAbsenceService(db).StandInAsync(SectionHead));
    }

    [Fact]
    public async Task Someone_with_no_leave_today_is_at_work()
    {
        var (db, _) = await HrDbAsync(mode: null);
        Assert.Null(await new ApproverAbsenceService(db).StandInAsync(DepartmentHead));
    }
}
