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
/// QA H02/H03: what the people around an approval are told. The requester learns the outcome; an
/// approver's task notification is answered when they act; a return needs a reason; and the request
/// can say who holds it now and who decided each level. Runs through the real workflow engine.
/// </summary>
public sealed class ApprovalFeedbackTests
{
    private const long Requester = 1, ItManager = 2, FinanceManager = 3;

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

    private sealed class RecordingEffect : IApprovalEffect
    {
        public string RequestType => "test.request";
        public Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
        public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>Two named approvers (IT, then Finance), a request from <see cref="Requester"/>, run started.</summary>
    private static async Task<Rig> SetUpAsync()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Users.AddRange(
            new User { Id = Requester, FullName = "مقدم الطلب", Email = "r@test.invalid" },
            new User { Id = ItManager, FullName = "مدير تقنية تجريبي", Email = "it@test.invalid" },
            new User { Id = FinanceManager, FullName = "مدير مالية تجريبي", Email = "fin@test.invalid" });
        var all = WorkflowActionType.Approve | WorkflowActionType.Reject | WorkflowActionType.Return;
        var def = new WorkflowDefinition
        {
            Name = "مسار تجريبي", TriggerModule = "ApprovalRequest",
            Stages =
            {
                new WorkflowStage { Name = "مدير التقنية", Order = 1, AssigneeType = StageAssigneeType.User, AssigneeUserId = ItManager, AllowedActions = all },
                new WorkflowStage { Name = "مدير المالية", Order = 2, AssigneeType = StageAssigneeType.User, AssigneeUserId = FinanceManager, AllowedActions = all, IsFinal = true },
            },
        };
        db.WorkflowDefinitions.Add(def);
        var request = new ApprovalRequest
        {
            Number = "REQ-2026-00002", RequestType = "test.request", SourceModule = "HR", SourceId = 42,
            Title = "تعيين تجريبي", RequesterUserId = Requester,
        };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = Requester };
        var engine = new WorkflowService(db, me, new NoopAuditWriter(), null!, new NoMail(),
            new ApprovalOutcomeHandler(db, [new RecordingEffect()], me));
        var started = await engine.StartAsync(new StartWorkflowRequest(def.Id, IApprovalOutcomeHandler.EntityType, request.Id));
        Assert.True(started.Succeeded, started.Error);
        request.WorkflowInstanceId = started.Value!.Id;
        await db.SaveChangesAsync();

        var approvals = new ApprovalService(db, engine, new NumberingService(db, new NoopAuditWriter()), me, new NoopAuditWriter(), []);
        return new Rig { Db = db, Me = me, Engine = engine, Approvals = approvals, Request = request, InstanceId = started.Value.Id };
    }

    private static async Task<long> OpenTaskOfAsync(Rig r, long user) =>
        (await r.Db.WorkflowTasks.SingleAsync(t => t.WorkflowInstanceId == r.InstanceId && t.CompletedAt == null && t.AssignedToUserId == user)).Id;

    private static async Task ActAsync(Rig r, long asUser, WorkflowActionType action, string? note = null)
    {
        r.Me.UserId = asUser;
        var result = await r.Engine.ActOnTaskAsync(await OpenTaskOfAsync(r, asUser), new WorkflowActionRequest(action, note, null));
        Assert.True(result.Succeeded, result.Error);
    }

    [Fact]
    public async Task Requester_is_told_of_a_rejection_with_the_reason_and_who_rejected()
    {
        var r = await SetUpAsync();
        await ActAsync(r, ItManager, WorkflowActionType.Approve);
        await ActAsync(r, FinanceManager, WorkflowActionType.Reject, "الميزانية لا تسمح");

        var n = await ResultAsync(r);
        Assert.Contains("رُفض", n.Title);
        Assert.Contains("REQ-2026-00002", n.Title);
        Assert.Contains("الميزانية لا تسمح", n.Body);
        Assert.Contains("مدير مالية تجريبي", n.Body);
        Assert.Equal("approval:test.request", n.EntityType);
        Assert.Equal(42, n.EntityId);
    }

    [Fact]
    public async Task Requester_is_told_the_request_was_received_and_where_it_went()
    {
        var r = await SetUpAsync();
        r.Db.NumberingTemplates.Add(new NumberingTemplate { EntityType = ApprovalService.NumberingEntity, Pattern = "REQ-{YYYY}-{SEQ:5}" });
        await r.Db.SaveChangesAsync();
        var approvals = new ApprovalService(r.Db, r.Engine, new NumberingService(r.Db, new NoopAuditWriter()), r.Me, new NoopAuditWriter(), [new RecordingEffect()]);

        var submitted = await approvals.SubmitAsync(new SubmitApprovalRequest("test.request", "HR", 77, "إجازة تجريبية",
            await r.Db.WorkflowDefinitions.Select(d => d.Id).SingleAsync()));

        Assert.True(submitted.Succeeded, submitted.Error);
        var n = await r.Db.Notifications.SingleAsync(x => x.RecipientUserId == Requester);
        Assert.Equal($"قُدّم طلبك {submitted.Value!.Number}", n.Title);
        Assert.Contains("مدير التقنية", n.Body);
        Assert.Equal("approval:test.request", n.EntityType);
        Assert.Equal(77, n.EntityId);
    }

    [Fact]
    public async Task Requester_is_told_when_the_last_level_approves()
    {
        var r = await SetUpAsync();
        await ActAsync(r, ItManager, WorkflowActionType.Approve);
        // Still in the path: told it moved on, and that it is not over. Not by e-mail.
        var onTheWay = await r.Db.Notifications.SingleAsync(x => x.RecipientUserId == Requester);
        Assert.Equal(("progress:test.request", 42L), (onTheWay.EntityType, onTheWay.EntityId!.Value));
        Assert.Contains("وافق", onTheWay.Title);
        Assert.Contains("بانتظار", onTheWay.Body);
        Assert.Null(Archiving.Infrastructure.Email.EmailTopics.Of(onTheWay.EntityType));
        await ActAsync(r, FinanceManager, WorkflowActionType.Approve);

        Assert.Contains("اعتُمد", (await ResultAsync(r)).Title);
        Assert.Equal(2, await r.Db.Notifications.CountAsync(x => x.RecipientUserId == Requester));   // the last says it all
    }

    private static Task<Notification> ResultAsync(Rig r) =>
        r.Db.Notifications.SingleAsync(x => x.RecipientUserId == Requester && x.EntityType!.StartsWith("approval:"));

    [Fact]
    public async Task Acting_on_a_task_marks_its_notification_read()
    {
        var r = await SetUpAsync();
        var waiting = await r.Db.Notifications.SingleAsync(x => x.RecipientUserId == ItManager);
        Assert.False(waiting.IsRead);
        Assert.Contains("REQ-2026-00002", waiting.Title);   // says which request, not just "a new task"
        Assert.Contains("تعيين تجريبي", waiting.Body);

        await ActAsync(r, ItManager, WorkflowActionType.Approve);

        Assert.True((await r.Db.Notifications.SingleAsync(x => x.Id == waiting.Id)).IsRead);
        Assert.False((await r.Db.Notifications.SingleAsync(x => x.RecipientUserId == FinanceManager)).IsRead);
    }

    [Fact]
    public async Task Return_is_refused_on_the_first_stage_instead_of_stranding_the_run()
    {
        var r = await SetUpAsync();
        r.Me.UserId = ItManager;
        var refused = await r.Engine.ActOnTaskAsync(await OpenTaskOfAsync(r, ItManager),
            new WorkflowActionRequest(WorkflowActionType.Return, "سبب", null));
        Assert.False(refused.Succeeded);
        Assert.Contains("المرحلة الأولى", refused.Error);
        Assert.True(await r.Db.WorkflowTasks.AnyAsync(t => t.AssignedToUserId == ItManager && t.CompletedAt == null));
    }

    [Fact]
    public async Task Return_to_previous_needs_a_reason_and_reopens_the_previous_desk()
    {
        var r = await SetUpAsync();
        await ActAsync(r, ItManager, WorkflowActionType.Approve);

        r.Me.UserId = FinanceManager;
        var refused = await r.Engine.ActOnTaskAsync(await OpenTaskOfAsync(r, FinanceManager),
            new WorkflowActionRequest(WorkflowActionType.Return, "  ", null));
        Assert.False(refused.Succeeded);
        Assert.Contains("سبب الإرجاع", refused.Error);

        await ActAsync(r, FinanceManager, WorkflowActionType.Return, "ينقص المرفق");
        Assert.True(await r.Db.WorkflowTasks.AnyAsync(t => t.AssignedToUserId == ItManager && t.CompletedAt == null));
    }

    [Fact]
    public async Task Progress_names_the_desk_it_waits_on_then_who_decided_each_level()
    {
        var r = await SetUpAsync();
        await ActAsync(r, ItManager, WorkflowActionType.Approve);

        var pending = (await r.Approvals.ProgressAsync(r.Request.Id))!;
        Assert.Equal("Pending", pending.Status);
        Assert.Equal("مدير المالية", pending.WaitingStage);
        Assert.Equal("مدير مالية تجريبي", pending.WaitingWith);
        var first = Assert.Single(pending.Steps);
        Assert.Equal(("مدير التقنية", "مدير تقنية تجريبي", "Approved"), (first.StageName, first.ActorName, first.Action));

        await ActAsync(r, FinanceManager, WorkflowActionType.Reject, "الميزانية لا تسمح");
        var done = (await r.Approvals.ProgressAsync(r.Request.Id))!;
        Assert.Equal("Rejected", done.Status);
        Assert.Null(done.WaitingWith);
        var last = done.Steps[^1];
        Assert.Equal(("مدير المالية", "مدير مالية تجريبي", "Rejected", "الميزانية لا تسمح"),
            (last.StageName, last.ActorName, last.Action, last.Note));
    }
}
