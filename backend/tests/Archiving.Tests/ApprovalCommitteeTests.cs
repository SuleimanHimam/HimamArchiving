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
/// QA round of 1/12 (bugs 20, 23, 24, 25) through the real workflow engine. Path: Admin Affairs, then a
/// committee of HR, Finance and IT (parallel, quorum 2 of 3), then the General Manager. The HR manager
/// is both the requester and a committee member.
/// </summary>
public sealed class ApprovalCommitteeTests
{
    private const long Hr = 1, Admin = 2, Finance = 3, It = 4, Gm = 5;
    private const int Committee = 1;

    private sealed class Rig
    {
        public required AppDbContext Db { get; init; }
        public required MutableCurrentUser Me { get; init; }
        public required WorkflowService Engine { get; init; }
        public required ApprovalService Approvals { get; init; }
        public required ApprovalRequest Request { get; init; }
        public required long InstanceId { get; init; }
    }

    private sealed class NoMail : IWorkflowMailRouter
    {
        public Task<long?> SendStepAsync(long instanceId, long taskId, CancellationToken ct = default) => Task.FromResult<long?>(null);
        public Task<long?> SendResultAsync(long instanceId, WorkflowOutcome outcome, string? reason, CancellationToken ct = default) => Task.FromResult<long?>(null);
    }

    private sealed class NoEffect : IApprovalEffect
    {
        public string Effect { get; init; } = "Hire";
        public string RequestType => "test.request";
        public Task<IReadOnlyDictionary<string, string?>> ConditionFieldsAsync(ApprovalRequest request, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?> { ["hr.effect"] = Effect });
        public Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
        public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
    }

    private static async Task<Rig> SetUpAsync(int? quorum = 2, bool requiresAll = false,
        ReturnResumeMode gmResume = ReturnResumeMode.ResumeAtSameStage,
        RejectBehavior gmReject = RejectBehavior.StopAndReturnToRequester,
        string? condition = null, string effect = "Hire")
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        foreach (var (id, name) in new[] { (Hr, "مدير موارد تجريبي"), (Admin, "مدير شؤون تجريبي"), (Finance, "مدير مالية تجريبي"), (It, "مدير تقنية تجريبي"), (Gm, "مدير عام تجريبي") })
            db.Users.Add(new User { Id = id, FullName = name, Email = $"u{id}@test.invalid" });

        var all = WorkflowActionType.Approve | WorkflowActionType.Reject | WorkflowActionType.RequestChanges | WorkflowActionType.Return;
        WorkflowStage Member(string name, int order, long user) => new()
        {
            Name = name, Order = order, AssigneeType = StageAssigneeType.User, AssigneeUserId = user, AllowedActions = all,
            Type = StageType.Parallel, ParallelGroupId = Committee, MinimumApprovals = quorum,
            RequiresAllParallelComplete = requiresAll,
        };
        var def = new WorkflowDefinition
        {
            Name = "تعيين بلجنة", TriggerModule = "ApprovalRequest",
            Stages =
            {
                new WorkflowStage { Name = "الشؤون الإدارية", Order = 1, AssigneeType = StageAssigneeType.User, AssigneeUserId = Admin, AllowedActions = all },
                Member("لجنة: الموارد", 2, Hr), Member("لجنة: المالية", 3, Finance), Member("لجنة: التقنية", 4, It),
            },
        };
        if (condition is not null)
            // A conditional review by the Admin Affairs manager between the committee and the GM.
            def.Stages.Add(new WorkflowStage
            {
                Name = "مراجعة شرطية", Order = 5, AssigneeType = StageAssigneeType.User, AssigneeUserId = Admin,
                AllowedActions = all, Type = StageType.Conditional, ConditionExpression = condition,
            });
        def.Stages.Add(new WorkflowStage { Name = "المدير العام", Order = 6, AssigneeType = StageAssigneeType.User, AssigneeUserId = Gm, AllowedActions = all, IsFinal = true, ReturnResume = gmResume, RejectBehavior = gmReject });
        db.WorkflowDefinitions.Add(def);
        var request = new ApprovalRequest
        {
            Number = "REQ-2026-00005", RequestType = "test.request", SourceModule = "HR", SourceId = 42,
            Title = "تعيين تجريبي", RequesterUserId = Hr,
        };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = Hr };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), NoDelegations.Create(), new NoMail(),
            new ApprovalOutcomeHandler(db, [new NoEffect { Effect = effect }], me));
        var started = await engine.StartAsync(new StartWorkflowRequest(def.Id, IApprovalOutcomeHandler.EntityType, request.Id));
        Assert.True(started.Succeeded, started.Error);
        request.WorkflowInstanceId = started.Value!.Id;
        await db.SaveChangesAsync();

        var approvals = new ApprovalService(db, engine, new NumberingService(db, new NoopAuditWriter()), me, new NoopAuditWriter(), []);
        return new Rig { Db = db, Me = me, Engine = engine, Approvals = approvals, Request = request, InstanceId = started.Value.Id };
    }

    /// <summary>No seats and no delegations: every stage here is assigned to a named user.</summary>
    public class NoDelegations : System.Reflection.DispatchProxy
    {
        public static IDelegationService Create() => Create<IDelegationService, NoDelegations>();
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(IDelegationService.GetEffectivePositionIdsForUserAsync)
                ? Task.FromResult(new List<long>())
                : throw new NotSupportedException(method?.Name);
    }

    private static Task<WorkflowTask?> OpenTaskAsync(Rig r, long user) =>
        r.Db.WorkflowTasks.FirstOrDefaultAsync(t => t.WorkflowInstanceId == r.InstanceId && t.CompletedAt == null && t.AssignedToUserId == user);

    private static async Task<Archiving.Application.Common.Models.Result<WorkflowInstanceDto>> TryActAsync(
        Rig r, long asUser, WorkflowActionType action, string? note = null)
    {
        r.Me.UserId = asUser;
        var task = await OpenTaskAsync(r, asUser);
        Assert.NotNull(task);
        return await r.Engine.ActOnTaskAsync(task.Id, new WorkflowActionRequest(action, note, null));
    }

    private static async Task ActAsync(Rig r, long asUser, WorkflowActionType action, string? note = null)
    {
        var result = await TryActAsync(r, asUser, action, note);
        Assert.True(result.Succeeded, result.Error);
    }

    private static async Task<WorkflowStatus> RunStatusAsync(Rig r) =>
        (await r.Db.WorkflowInstances.AsNoTracking().SingleAsync(i => i.Id == r.InstanceId)).Status;

    // ---- bug 23: quorum ----

    [Fact]
    public async Task Two_of_three_moves_the_request_on_and_clears_the_third_member()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        Assert.NotNull(await OpenTaskAsync(r, Finance));
        Assert.NotNull(await OpenTaskAsync(r, It));
        Assert.NotNull(await OpenTaskAsync(r, Hr));

        await ActAsync(r, Finance, WorkflowActionType.Approve);
        Assert.Null(await OpenTaskAsync(r, Gm));   // 1 of 2: still at the committee

        await ActAsync(r, It, WorkflowActionType.Approve);

        Assert.NotNull(await OpenTaskAsync(r, Gm));
        Assert.Null(await OpenTaskAsync(r, Hr));
    }

    [Fact]
    public async Task A_no_vote_rejects_only_once_the_quorum_cannot_be_reached()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);

        await ActAsync(r, Finance, WorkflowActionType.Reject, "لا أوافق");
        Assert.Equal(WorkflowStatus.Running, await RunStatusAsync(r));
        Assert.Equal(ApprovalRequestStatus.Pending, (await r.Db.ApprovalRequests.AsNoTracking().SingleAsync()).Status);

        await ActAsync(r, It, WorkflowActionType.Reject, "لا أوافق أيضاً");   // 0 approvals + 1 open < 2

        Assert.Equal(WorkflowStatus.Rejected, await RunStatusAsync(r));
        Assert.Equal(ApprovalRequestStatus.Rejected, (await r.Db.ApprovalRequests.AsNoTracking().SingleAsync()).Status);
        Assert.Null(await OpenTaskAsync(r, Hr));
    }

    [Fact]
    public async Task A_no_vote_then_two_approvals_still_carries_the_request()
    {
        var r = await SetUpAsync(quorum: 1);   // 1 of 3
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Reject, "لا أوافق");
        await ActAsync(r, It, WorkflowActionType.Approve);

        Assert.NotNull(await OpenTaskAsync(r, Gm));
    }

    [Fact]
    public async Task All_members_required_moves_on_when_the_last_one_approves()
    {
        var r = await SetUpAsync(quorum: null, requiresAll: true);
        r.Request.RequesterUserId = Gm;   // HR may act here: the requester is not on the committee
        var instance = await r.Db.WorkflowInstances.SingleAsync();
        instance.InitiatedByUserId = Gm;
        await r.Db.SaveChangesAsync();

        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Hr, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        Assert.Null(await OpenTaskAsync(r, Gm));
        await ActAsync(r, It, WorkflowActionType.Approve);

        Assert.NotNull(await OpenTaskAsync(r, Gm));
    }

    // ---- bug 24: the requester on his own path ----

    [Fact]
    public async Task Requester_cannot_decide_his_own_request_and_sees_it_read_only()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);

        var refused = await TryActAsync(r, Hr, WorkflowActionType.Reject, "رفض");
        Assert.False(refused.Succeeded);
        Assert.Contains("طلب قدّمته", refused.Error);

        r.Me.UserId = Hr;
        var item = Assert.Single(await r.Approvals.InboxAsync());
        Assert.True(item.IsOwnRequest);
        Assert.Equal("None", item.AllowedActions);
        Assert.False(await r.Db.Notifications.AnyAsync(n => n.RecipientUserId == Hr && n.Type == NotificationType.Task));
    }

    // ---- bug 20: resubmission keeps the number and the approvals ----

    [Fact]
    public async Task Resubmit_resumes_at_the_stage_that_returned_it_on_the_same_request()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        await ActAsync(r, It, WorkflowActionType.Approve);
        await ActAsync(r, Gm, WorkflowActionType.RequestChanges, "عدّل المسمى");
        Assert.Equal(ApprovalRequestStatus.Returned, (await r.Db.ApprovalRequests.AsNoTracking().SingleAsync()).Status);

        r.Me.UserId = Hr;
        var resumed = await r.Approvals.ResubmitAsync(r.Request.Id);

        Assert.True(resumed.Succeeded, resumed.Error);
        Assert.Equal("REQ-2026-00005", resumed.Value!.Number);
        Assert.Equal(1, await r.Db.ApprovalRequests.CountAsync());
        Assert.NotNull(await OpenTaskAsync(r, Gm));
        Assert.Null(await OpenTaskAsync(r, Admin));
        Assert.Null(await OpenTaskAsync(r, Finance));
    }

    [Fact]
    public async Task Resubmit_inside_the_committee_keeps_the_votes_already_given()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        await ActAsync(r, It, WorkflowActionType.RequestChanges, "ينقص مرفق");
        Assert.Null(await OpenTaskAsync(r, Hr));   // the run is parked: no member keeps a task

        r.Me.UserId = Hr;
        Assert.True((await r.Approvals.ResubmitAsync(r.Request.Id)).Succeeded);
        Assert.Null(await OpenTaskAsync(r, Finance));   // his approval stands
        await ActAsync(r, It, WorkflowActionType.Approve);

        Assert.NotNull(await OpenTaskAsync(r, Gm));
    }

    [Fact]
    public async Task Resubmit_from_the_start_asks_everyone_again()
    {
        var r = await SetUpAsync(gmResume: ReturnResumeMode.RestartFromStart);
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        await ActAsync(r, It, WorkflowActionType.Approve);
        await ActAsync(r, Gm, WorkflowActionType.RequestChanges, "أعد من البداية");

        r.Me.UserId = Hr;
        Assert.True((await r.Approvals.ResubmitAsync(r.Request.Id)).Succeeded);
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        Assert.Null(await OpenTaskAsync(r, Gm));   // the old round's votes do not count again
    }

    // ---- bug 25: withdraw ----

    [Fact]
    public async Task Withdraw_needs_a_reason_and_empties_every_inbox()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        r.Me.UserId = Hr;

        Assert.False((await r.Approvals.WithdrawAsync(r.Request.Id, " ")).Succeeded);
        var done = await r.Approvals.WithdrawAsync(r.Request.Id, "قُدّم بالخطأ");

        Assert.True(done.Succeeded, done.Error);
        Assert.False(await r.Db.WorkflowTasks.AnyAsync(t => t.CompletedAt == null));
        Assert.Equal(WorkflowStatus.Cancelled, await RunStatusAsync(r));
        Assert.False(await r.Db.Notifications.AnyAsync(n => n.Type == NotificationType.Task && !n.IsRead));
        var progress = (await r.Approvals.ProgressAsync(r.Request.Id))!;
        Assert.Equal("Cancelled", progress.Status);
        var last = progress.Steps[^1];
        Assert.Equal(("Withdrawn", "قُدّم بالخطأ"), (last.Action, last.Note));
    }

    // ---- return to the previous step, with a committee on either side ----

    [Fact]
    public async Task A_member_returning_sends_it_to_the_step_before_the_committee_and_closes_the_rest()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);

        await ActAsync(r, It, WorkflowActionType.Return, "ينقص مرفق");

        Assert.NotNull(await OpenTaskAsync(r, Admin));
        Assert.Null(await OpenTaskAsync(r, Finance));
        Assert.Null(await OpenTaskAsync(r, Hr));
        Assert.Equal(1, await r.Db.WorkflowTasks.CountAsync(t => t.CompletedAt == null));
    }

    [Fact]
    public async Task Returning_to_the_committee_reopens_all_of_it_for_a_new_vote()
    {
        var r = await SetUpAsync();
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        await ActAsync(r, It, WorkflowActionType.Approve);

        await ActAsync(r, Gm, WorkflowActionType.Return, "راجعوا الدرجة");

        Assert.NotNull(await OpenTaskAsync(r, Finance));
        Assert.NotNull(await OpenTaskAsync(r, It));
        Assert.NotNull(await OpenTaskAsync(r, Hr));
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        Assert.Null(await OpenTaskAsync(r, Gm));   // the old votes do not count: 1 of 2 so far
        await ActAsync(r, It, WorkflowActionType.Approve);
        Assert.NotNull(await OpenTaskAsync(r, Gm));
    }

    [Fact]
    public async Task Reject_set_to_bounce_back_reopens_the_committee_not_its_last_member()
    {
        var r = await SetUpAsync(gmReject: RejectBehavior.ReturnToPreviousStage);
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        await ActAsync(r, It, WorkflowActionType.Approve);

        await ActAsync(r, Gm, WorkflowActionType.Reject, "لا أوافق");

        Assert.Equal(WorkflowStatus.Running, await RunStatusAsync(r));
        Assert.NotNull(await OpenTaskAsync(r, Finance));
        Assert.NotNull(await OpenTaskAsync(r, It));
    }

    [Fact]
    public async Task Return_is_refused_on_the_first_step()
    {
        var r = await SetUpAsync();
        var refused = await TryActAsync(r, Admin, WorkflowActionType.Return, "سبب");
        Assert.False(refused.Succeeded);
        Assert.Contains("المرحلة الأولى", refused.Error);
    }

    // ---- conditional steps on a request's own fields ----

    [Theory]
    [InlineData("Hire", true)]
    [InlineData("Transfer", false)]
    public async Task A_conditional_step_tests_the_requests_fields(string effect, bool reviewed)
    {
        var r = await SetUpAsync(condition: """{"field":"hr.effect","operator":"equals","value":"Hire"}""", effect: effect);
        await ActAsync(r, Admin, WorkflowActionType.Approve);
        await ActAsync(r, Finance, WorkflowActionType.Approve);
        await ActAsync(r, It, WorkflowActionType.Approve);

        Assert.Equal(reviewed, await OpenTaskAsync(r, Admin) is not null);
        Assert.Equal(!reviewed, await OpenTaskAsync(r, Gm) is not null);
    }
}
