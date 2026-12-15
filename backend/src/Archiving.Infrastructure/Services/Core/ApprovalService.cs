using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Workflow;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Core;

/// <summary>
/// The approval layer (standards §5.1) on top of the existing workflow engine. A module submits a
/// request; the engine routes it through the definition the administrator built; the request type's
/// <see cref="IApprovalEffect"/> runs when the path ends.
/// </summary>
public sealed class ApprovalService(
    AppDbContext db,
    IWorkflowService workflow,
    INumberingService numbering,
    ICurrentUser currentUser,
    IAuditWriter audit,
    IEnumerable<IApprovalEffect> effects,
    IWorkflowMailRouter? mail = null) : IApprovalService
{
    public const string NumberingEntity = "ApprovalRequest";

    public async Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest r, CancellationToken ct = default)
    {
        if (!effects.Any(e => e.RequestType == r.RequestType))
            return Result<ApprovalRequestDto>.Fail("نوع الطلب غير معرّف في محرك الموافقات");
        if (!await db.WorkflowDefinitions.AnyAsync(d => d.Id == r.WorkflowDefinitionId && d.IsActive, ct))
            return Result<ApprovalRequestDto>.Fail("مسار الموافقة غير موجود أو غير مفعّل");

        return await db.InTransactionAsync(async () =>
        {
            // Inside the transaction: a failed start rolls the sequence back, so numbers stay gap-free.
            var number = await numbering.GenerateNumberAsync(NumberingEntity, ct: ct);
            if (number is null) return Result<ApprovalRequestDto>.Fail("قالب ترقيم الطلبات غير معرّف");

            var request = new ApprovalRequest
            {
                Number = number,
                RequestType = r.RequestType,
                SourceModule = r.SourceModule,
                SourceId = r.SourceId,
                Title = r.Title.Length > 300 ? r.Title[..300] : r.Title,
                RequesterUserId = r.RequesterUserId ?? currentUser.UserId,
                BarredUserIds = r.BarredUserIds is { Count: > 0 } barred ? string.Join(',', barred.Distinct()) : null,
            };
            db.ApprovalRequests.Add(request);
            await db.SaveChangesAsync(ct);

            var run = new StartWorkflowRequest(r.WorkflowDefinitionId, IApprovalOutcomeHandler.EntityType, request.Id);
            var mailId = r.InCorrespondence && mail is not null ? await mail.OpenRequestAsync(request.Id, ct) : null;
            var started = request.RequesterUserId is { } requester && (r.RequesterUserId is not null || mailId is not null)
                ? await workflow.StartForAsync(run, requester, mailId, ct)
                : await workflow.StartAsync(run, ct);
            if (!started.Succeeded) return Result<ApprovalRequestDto>.Fail(started.Error ?? "تعذّر بدء مسار الموافقة");

            request.WorkflowInstanceId = started.Value!.Id;
            await AcknowledgeAsync(request, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Submitted", "ApprovalRequest", request.Id, request.Number, ct: ct);
            return Result<ApprovalRequestDto>.Ok(ToDto(request));
        }, result => result.Succeeded, ct);
    }

    /// <summary>Tells the requester the request was received and where it went, with a link back to it.</summary>
    private async Task AcknowledgeAsync(ApprovalRequest request, CancellationToken ct)
    {
        // Nothing to announce when the path ended at once: the result has its own notification.
        if (request.RequesterUserId is not { } requester || request.Status != ApprovalRequestStatus.Pending) return;
        var stages = await db.WorkflowTasks.Where(t => t.WorkflowInstanceId == request.WorkflowInstanceId && t.CompletedAt == null)
            .Select(t => t.Stage.Name).Distinct().ToListAsync(ct);
        db.Notifications.Add(new Archiving.Domain.Entities.Notification
        {
            RecipientUserId = requester,
            Title = $"قُدّم طلبك {request.Number}",
            Body = stages.Count == 0 ? $"{request.Title}." : $"{request.Title}. بانتظار: {string.Join("، ", stages)}.",
            Type = NotificationType.Info,
            Channels = NotificationChannel.InApp,
            EntityType = ApprovalOutcomeHandler.NotificationEntityPrefix + request.RequestType,
            EntityId = request.SourceId,
        });
    }

    public async Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default)
    {
        if (currentUser.UserId is not { } me) return [];
        var rows = await db.ApprovalRequests.AsNoTracking().Where(a => a.RequesterUserId == me)
            .OrderByDescending(a => a.Id).Take(200).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default)
    {
        // Task ownership (seat or named user) is decided by the engine's worklist; this only adds the request.
        var tasks = (await workflow.MyWorklistAsync(ct))
            .Where(t => t.EntityType == IApprovalOutcomeHandler.EntityType).ToList();
        if (tasks.Count == 0) return [];

        var ids = tasks.Select(t => t.EntityId).Distinct().ToList();
        var requests = await db.ApprovalRequests.AsNoTracking()
            .Where(a => ids.Contains(a.Id) && a.Status == ApprovalRequestStatus.Pending)
            .ToDictionaryAsync(a => a.Id, ct);
        var requesterIds = requests.Values.Where(a => a.RequesterUserId != null)
            .Select(a => a.RequesterUserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => requesterIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var me = currentUser.UserId;
        return tasks.Where(t => requests.ContainsKey(t.EntityId)).Select(t =>
        {
            var a = requests[t.EntityId];
            // The requester's own request is shown, read-only: the engine refuses his decision on it.
            var own = me is not null && a.RequesterUserId == me;
            return new ApprovalInboxItem(t.TaskId, a.Id, a.Number, a.RequestType, a.SourceModule, a.SourceId, a.Title,
                a.RequesterUserId is { } u ? names.GetValueOrDefault(u) : null, a.CreatedAt,
                t.StageName, t.DueAt, t.IsOverdue, own ? "None" : t.AllowedActions, own);
        }).ToList();
    }

    public async Task<Result<ApprovalDetailsDto>> DetailsAsync(long approvalRequestId, CancellationToken ct = default)
    {
        var request = await db.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalRequestId, ct);
        if (request is null || currentUser.UserId is not { } me || !await IsOnPathAsync(request, me, ct))
            return Result<ApprovalDetailsDto>.Fail("طلب الموافقة غير موجود");
        var effect = effects.FirstOrDefault(e => e.RequestType == request.RequestType);
        var d = effect is null ? ApprovalDescription.Empty : await effect.DescribeAsync(request, ct);
        return Result<ApprovalDetailsDto>.Ok(new ApprovalDetailsDto(d.Fields, d.Columns, d.Lines, await ProgressAsync(request.Id, ct)));
    }

    /// <summary>The requester, whoever decided or holds a task of the run, and whoever acts for a seat that holds one.</summary>
    private async Task<bool> IsOnPathAsync(ApprovalRequest request, long me, CancellationToken ct) =>
        request.RequesterUserId == me
        || await db.WorkflowTasks.AnyAsync(t => t.WorkflowInstanceId == request.WorkflowInstanceId && (t.CompletedByUserId == me || t.AssignedToUserId == me), ct)
        || (await workflow.MyWorklistAsync(ct)).Any(t => t.EntityType == IApprovalOutcomeHandler.EntityType && t.EntityId == request.Id);

    /// <summary>Why the caller may not take back a request: only whoever submitted it, or the system administrator, may.</summary>
    internal static async Task<string?> WithdrawErrorAsync(AppDbContext db, IAccessScope scope, ICurrentUser user, long approvalRequestId, CancellationToken ct) =>
        (user.UserId is { } me && await db.ApprovalRequests.AnyAsync(r => r.Id == approvalRequestId && r.RequesterUserId == me, ct))
        || await scope.IsSystemAdminAsync(ct) ? null : "سحب الطلب من حق مقدّمه أو مدير النظام";

    public Task<ApprovalProgressDto?> ProgressAsync(long approvalRequestId, CancellationToken ct = default) =>
        ProgressAsync(db, approvalRequestId, ct);

    internal static async Task<ApprovalProgressDto?> ProgressAsync(AppDbContext db, long approvalRequestId, CancellationToken ct)
    {
        var request = await db.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalRequestId, ct);
        if (request is null) return null;
        if (request.WorkflowInstanceId is not { } instanceId)
            return new ApprovalProgressDto(request.Status.ToString(), null, null, null, []);

        var tasks = await db.WorkflowTasks.AsNoTracking().Include(t => t.Stage)
            .Where(t => t.WorkflowInstanceId == instanceId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .ToListAsync(ct);

        var userIds = tasks.Select(t => t.CompletedByUserId).Concat(tasks.Select(t => t.AssignedToUserId))
            .Concat(tasks.Select(t => t.StandInForUserId)).Append(request.UpdatedBy)
            .Where(u => u is not null).Select(u => u!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var positionIds = tasks.Where(t => t.AssignedToPositionId != null).Select(t => t.AssignedToPositionId!.Value).Distinct().ToList();
        var positions = await db.Positions.AsNoTracking().Where(p => positionIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        string? UserName(long? id) => id is { } v && users.TryGetValue(v, out var n) ? n : null;
        // A stage set for one seat that another holds went up to it: whoever the stage names may not decide this one, and the
        // stage's own name beside somebody else's read as a mistake (QA 89).
        static string StageName(Archiving.Domain.Entities.WorkflowTask t) =>
            t.Stage.AssigneeType == StageAssigneeType.Position && t.Stage.AssigneePositionId is { } set && t.AssignedToPositionId is { } held && set != held ? "تصعيد" : t.Stage.Name;

        var steps = tasks.Where(t => t.CompletedAt != null && t.ActionTaken is not (WorkflowActionType.None
                or WorkflowActionType.Comment or WorkflowActionType.Hold))
            .Select(t => new ApprovalStepDto(StageName(t), UserName(t.CompletedByUserId), t.ActionTaken switch
            {
                WorkflowActionType.Approve or WorkflowActionType.Close or WorkflowActionType.Forward => "Approved",
                WorkflowActionType.Reject => "Rejected",
                WorkflowActionType.RequestChanges => "ChangesRequested",
                WorkflowActionType.Return => "Returned",
                _ => t.ActionTaken.ToString(),
            }, t.CompletedAt!.Value, t.Note, t.CompletedByUserId == t.AssignedToUserId ? UserName(t.StandInForUserId) : null, t.Stage.IsHrAudit))
            .ToList();

        // Withdrawn: who pulled it back, when, and why.
        if (request.Status == ApprovalRequestStatus.Cancelled && request.DecidedAt is { } withdrawnAt)
            steps.Add(new ApprovalStepDto(string.Empty, UserName(request.UpdatedBy), "Withdrawn", withdrawnAt, request.DecisionNote));

        // Pending: the open tasks name the desk(s) it is waiting on — the person when one is resolved,
        // else the seat, so a vacant seat still says where the request is stuck.
        string? stage = null, with = null;
        var (noApprover, onlyBarred) = (false, false);
        DateTime? since = null;
        var open = tasks.Where(t => t.CompletedAt == null).ToList();
        if (request.Status == ApprovalRequestStatus.Pending && open.Count > 0)
        {
            stage = string.Join("، ", open.Select(StageName).Distinct());
            with = string.Join("، ", open.Select(t => UserName(t.AssignedToUserId)
                ?? (t.AssignedToPositionId is { } p && positions.TryGetValue(p, out var title) ? title : null))
                .Where(n => n is not null).Distinct());
            since = open.Min(t => t.CreatedAt);
            noApprover = true;
            var barred = Approvers.Barred(request.RequesterUserId, request.BarredUserIds);
            onlyBarred = open.Any(t => t.AssignedToUserId is { } u && barred.Contains(u));
            foreach (var t in open)
                if (await Approvers.CanActAsync(db, t.AssignedToPositionId, t.AssignedToUserId, barred, ct)) { noApprover = false; break; }
        }
        return new ApprovalProgressDto(request.Status.ToString(), stage, string.IsNullOrEmpty(with) ? null : with, since, steps, noApprover,
            request.Status == ApprovalRequestStatus.Pending ? open.Select(t => UserName(t.StandInForUserId)).FirstOrDefault(n => n is not null) : null,
            noApprover && onlyBarred);
    }

    public Task<Result<ApprovalRequestDto>> ResubmitAsync(long approvalRequestId, CancellationToken ct = default) =>
        // Loaded inside the body: a retried transaction starts from a cleared change tracker.
        db.InTransactionAsync(async () =>
        {
            var request = await db.ApprovalRequests.FirstOrDefaultAsync(a => a.Id == approvalRequestId, ct);
            if (request is null) return Result<ApprovalRequestDto>.Fail("طلب الموافقة غير موجود");
            if (request.Status != ApprovalRequestStatus.Returned || request.WorkflowInstanceId is not { } instanceId)
                return Result<ApprovalRequestDto>.Fail("الطلب ليس معاداً للتعديل");

            request.Status = ApprovalRequestStatus.Pending;
            request.DecidedAt = null;
            request.DecisionNote = null;
            var resumed = await workflow.ResumeForModuleAsync(instanceId, null, ct);
            if (!resumed.Succeeded) return Result<ApprovalRequestDto>.Fail(resumed.Error ?? "تعذّر إعادة إرسال الطلب");
            await audit.WriteAsync("Resubmitted", "ApprovalRequest", request.Id, request.Number, ct: ct);
            return Result<ApprovalRequestDto>.Ok(ToDto(request));
        }, result => result.Succeeded, ct);

    public async Task<Result<bool>> WithdrawAsync(long approvalRequestId, string reason, CancellationToken ct = default)
    {
        reason = reason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > 2000) return Result<bool>.Fail("سبب السحب مطلوب ولا يتجاوز 2000 حرف");

        return await db.InTransactionAsync(async () =>
        {
            var request = await db.ApprovalRequests.FirstOrDefaultAsync(a => a.Id == approvalRequestId, ct);
            if (request is null) return Result<bool>.Fail("طلب الموافقة غير موجود");
            if (request.Status is not (ApprovalRequestStatus.Pending or ApprovalRequestStatus.Returned))
                return Result<bool>.Fail("الطلب منتهٍ ولا يمكن سحبه");

            request.Status = ApprovalRequestStatus.Cancelled;
            request.DecidedAt = DateTime.UtcNow;
            request.DecisionNote = reason;
            if (request.WorkflowInstanceId is { } instanceId)
            {
                // Whoever had it on their desk is told why it left.
                var waiting = await db.WorkflowTasks.Where(t => t.WorkflowInstanceId == instanceId && t.CompletedAt == null && t.AssignedToUserId != null
                    && t.AssignedToUserId != currentUser.UserId).Select(t => t.AssignedToUserId!.Value).Distinct().ToListAsync(ct);
                foreach (var approver in waiting)
                    db.Notifications.Add(new Archiving.Domain.Entities.Notification
                    {
                        RecipientUserId = approver, Title = $"سُحب الطلب {request.Number}", Body = $"{request.Title}. السبب: {reason}",
                        Type = NotificationType.Info, Channels = NotificationChannel.InApp,
                        EntityType = IApprovalOutcomeHandler.EntityType, EntityId = request.Id,
                    });
                // Saves the request with the run.
                var cancelled = await workflow.CancelRunAsync(instanceId, reason, ct);
                if (!cancelled.Succeeded) return cancelled;
            }
            else await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Withdrawn", "ApprovalRequest", request.Id, request.Number, newValues: reason, ct: ct);
            return Result<bool>.Ok(true);
        }, result => result.Succeeded, ct);
    }

    internal static ApprovalRequestDto ToDto(ApprovalRequest a) => new(a.Id, a.Number, a.RequestType, a.SourceModule,
        a.SourceId, a.Title, a.Status.ToString(), a.WorkflowInstanceId, a.CreatedAt, a.DecidedAt, a.DecisionNote);
}

/// <summary>
/// Turns the end of a run into the request's outcome. Called by <c>WorkflowService.ActOnTaskAsync</c>
/// before it saves the decision, inside the same transaction, so an effect that fails undoes the decision.
/// </summary>
public sealed class ApprovalOutcomeHandler(
    AppDbContext db, IEnumerable<IApprovalEffect> effects, ICurrentUser? currentUser = null) : IApprovalOutcomeHandler
{
    /// <summary>Notification entity type for a request's result; the client maps the request type to
    /// the screen that lists it (e.g. "approval:hr.action" → الحركات الإدارية).</summary>
    public const string NotificationEntityPrefix = "approval:";

    /// <summary>The same for a request that moved on but has not ended: in-app only, so it is no e-mail topic.</summary>
    public const string ProgressEntityPrefix = "progress:";

    public async Task HandleAsync(long approvalRequestId, WorkflowStatus runStatus, string? note, CancellationToken ct)
    {
        var outcome = runStatus switch
        {
            WorkflowStatus.Completed => ApprovalRequestStatus.Approved,
            WorkflowStatus.Rejected => ApprovalRequestStatus.Rejected,
            WorkflowStatus.ChangesRequested => ApprovalRequestStatus.Returned,
            _ => (ApprovalRequestStatus?)null,   // still in the path: an intermediate level acted
        };
        if (outcome is not { } status) return;

        var request = await db.ApprovalRequests.FirstOrDefaultAsync(a => a.Id == approvalRequestId, ct)
            ?? throw new DomainException("طلب الموافقة غير موجود");
        var effect = effects.FirstOrDefault(e => e.RequestType == request.RequestType)
            ?? throw new DomainException("نوع الطلب غير معرّف في محرك الموافقات");

        request.Status = status;
        request.DecidedAt = status == ApprovalRequestStatus.Returned ? null : DateTime.UtcNow;
        request.DecisionNote = note;

        // The engine already refuses a rejection or a return without a reason; this is the second gate.
        var reason = note?.Trim() ?? string.Empty;
        string? resultNumber = null, resultNote = null;
        switch (status)
        {
            case ApprovalRequestStatus.Approved:
                await effect.OnApprovedAsync(request, ct);
                resultNumber = await effect.ResultNumberAsync(request, ct);
                resultNote = await effect.ResultNoteAsync(request, ct);
                break;
            case ApprovalRequestStatus.Rejected:
                if (reason.Length == 0) throw new DomainException("سبب الرفض مطلوب");
                await effect.OnRejectedAsync(request, reason, ct);
                break;
            case ApprovalRequestStatus.Returned:
                if (reason.Length == 0) throw new DomainException("سبب الإعادة مطلوب");
                await effect.OnReturnedAsync(request, reason, ct);
                break;
        }

        await NotifyRequesterAsync(request, status, reason, resultNumber, resultNote, ct);
    }

    public async Task<IReadOnlyDictionary<string, string?>> ConditionFieldsAsync(long approvalRequestId, CancellationToken ct)
    {
        var fields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var request = await db.ApprovalRequests.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalRequestId, ct);
        if (request is null) return fields;
        fields["requestType"] = request.RequestType;
        if (effects.FirstOrDefault(e => e.RequestType == request.RequestType) is { } effect)
            foreach (var (key, value) in await effect.ConditionFieldsAsync(request, ct))
                fields[key] = value;
        return fields;
    }

    /// <summary>
    /// Tells the person who submitted the request how it ended (QA H02/H03: they had to go looking).
    /// Saved with the decision, in the same transaction. In-app only: the system has no e-mail channel yet.
    /// An approval that produced its own number (a leave's HR-LV) is announced by that number, so the one
    /// notification matches what the requester sees in their list; the request number stays in the body.
    /// </summary>
    private async Task NotifyRequesterAsync(ApprovalRequest request, ApprovalRequestStatus status, string reason,
        string? resultNumber, string? resultNote, CancellationToken ct)
    {
        if (request.RequesterUserId is not { } requester) return;
        var decider = currentUser?.UserId is { } me
            ? await db.Users.Where(u => u.Id == me).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            : null;
        var by = decider is null ? string.Empty : $" بواسطة {decider}";

        var (title, body) = status switch
        {
            ApprovalRequestStatus.Approved when resultNumber is not null =>
                ($"اعتُمد طلبك {resultNumber}", $"{request.Title}. اكتملت كل مستويات الاعتماد{by}. (الطلب {request.Number})"),
            ApprovalRequestStatus.Approved => ($"اعتُمد طلبك {request.Number}", $"{request.Title}. اكتملت كل مستويات الاعتماد{by}."),
            ApprovalRequestStatus.Rejected => ($"رُفض طلبك {request.Number}", $"{request.Title}. رُفض{by}. السبب: {reason}"),
            _ => ($"أُعيد طلبك {request.Number} للتعديل", $"{request.Title}. أُعيد{by}. السبب: {reason}"),
        };
        db.Notifications.Add(new Archiving.Domain.Entities.Notification
        {
            RecipientUserId = requester,
            Title = title,
            Body = resultNote is null ? body : $"{body} {resultNote}",
            Type = status == ApprovalRequestStatus.Approved ? NotificationType.Info : NotificationType.Task,
            Channels = NotificationChannel.InApp,
            EntityType = NotificationEntityPrefix + request.RequestType,
            EntityId = request.SourceId,
        });
    }
}
