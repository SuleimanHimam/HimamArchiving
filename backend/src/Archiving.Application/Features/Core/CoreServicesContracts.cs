using Archiving.Application.Common.Models;
using Archiving.Domain.Core;

namespace Archiving.Application.Features.Core;

// ---- Approvals (standards §5.1) ----

/// <summary>
/// A request type's reaction to the end of its approval path. Runs inside the transaction that records
/// the final decision: throwing <see cref="Archiving.Domain.Common.DomainException"/> rolls the decision back
/// and returns the message to the approver.
/// </summary>
public interface IApprovalEffect
{
    string RequestType { get; }
    Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct);
    Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct);
    Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct);

    /// <summary>The request's own values a conditional stage may test (e.g. "hr.effect" = "Hire").
    /// Keys are prefixed with the module; values are invariant strings (enum names, ids, numbers).</summary>
    Task<IReadOnlyDictionary<string, string?>> ConditionFieldsAsync(ApprovalRequest request, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>());

    /// <summary>The number the approved result is known by (e.g. HR-LV-2026-00001), named in the
    /// requester's notification in place of the request number. Called after <see cref="OnApprovedAsync"/>;
    /// null keeps the request number.</summary>
    Task<string?> ResultNumberAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>A sentence for the requester about what the approval leads to, when there is more to say than its number.</summary>
    Task<string?> ResultNoteAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>What the request asks for, shown to its approvers before they decide.</summary>
    Task<ApprovalDescription> DescribeAsync(ApprovalRequest request, CancellationToken ct) => Task.FromResult(ApprovalDescription.Empty);
}

/// <summary>One fact of a request. The key names it and the client words it; the value is ready to show.</summary>
public sealed record ApprovalFieldDto(string Key, string Value);

/// <summary>A request's content: facts, then the rows of what it asks for under <paramref name="Columns"/> (keys too).</summary>
public sealed record ApprovalDescription(IReadOnlyList<ApprovalFieldDto> Fields, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Lines)
{
    public static readonly ApprovalDescription Empty = new([], [], []);

    /// <summary>Facts with a value; the others are left out.</summary>
    public static IReadOnlyList<ApprovalFieldDto> Facts(params (string Key, string? Value)[] facts) =>
        facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new ApprovalFieldDto(f.Key, f.Value!)).ToList();
}

public sealed record ApprovalDetailsDto(IReadOnlyList<ApprovalFieldDto> Fields, IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Lines, ApprovalProgressDto? Progress);

/// <param name="RequesterUserId">Whose request it is when the system raises it for somebody (a department's
/// monthly quota): the path starts from them and they, not the caller, may not decide it. Null = the caller.</param>
/// <param name="InCorrespondence">Also carry the request through المراسلات: one message when it is submitted, one
/// to each approver and one with the result, all in one thread.</param>
public sealed record SubmitApprovalRequest(
    string RequestType, string SourceModule, long SourceId, string Title, long WorkflowDefinitionId, long? RequesterUserId = null,
    bool InCorrespondence = false, IReadOnlyCollection<long>? BarredUserIds = null);

/// <summary>The paper form of a request. <paramref name="OwnerUserId"/> is whom the request is about, when somebody
/// else may have submitted it for them.</summary>
public sealed record RequestFormFile(byte[] Content, string FileName, long? OwnerUserId);

/// <summary>Makes a request type's paper form, attached to the messages its approval sends.</summary>
public interface IRequestForm
{
    string RequestType { get; }
    /// <summary>The form as the request stands now; null while the source record is not linked to the request yet.</summary>
    Task<RequestFormFile?> RenderAsync(long approvalRequestId, CancellationToken ct);
}

public sealed record ApprovalRequestDto(
    long Id, string Number, string RequestType, string SourceModule, long SourceId, string Title,
    string Status, long? WorkflowInstanceId, DateTime CreatedAt, DateTime? DecidedAt, string? DecisionNote);

public interface IApprovalService
{
    /// <summary>Creates the request and starts its workflow run. Fails when no effect is registered
    /// for the type or the workflow definition is missing/inactive.</summary>
    Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default);
    /// <summary>صندوق الموافقات: the caller's open approval tasks with the request they decide.</summary>
    Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default);
    /// <summary>Where a request stands: who holds it now and what each level decided. The caller's
    /// module checks the caller may see the source record before asking.</summary>
    Task<ApprovalProgressDto?> ProgressAsync(long approvalRequestId, CancellationToken ct = default);
    /// <summary>What a request asks for and how far it got, for its requester and the people on its path only.</summary>
    Task<Result<ApprovalDetailsDto>> DetailsAsync(long approvalRequestId, CancellationToken ct = default) => throw new NotSupportedException();
    /// <summary>Puts a returned request back on its path, on the same number, resuming where the returning
    /// stage was configured to (earlier approvals kept). The caller's module checks who may.</summary>
    Task<Result<ApprovalRequestDto>> ResubmitAsync(long approvalRequestId, CancellationToken ct = default);
    /// <summary>Withdraws a request still on its path (pending or returned): it leaves every approver's inbox.
    /// The reason is required. The caller's module checks who may, and updates its own record.</summary>
    Task<Result<bool>> WithdrawAsync(long approvalRequestId, string reason, CancellationToken ct = default);
}

/// <summary>One decision on a request's path, in order. Action: Approved | Rejected | ChangesRequested | Returned.</summary>
/// <param name="InPlaceOf">Who the actor stood in for, being on leave.</param>
/// <param name="IsHrAudit">The personnel unit's check rather than a manager's decision.</param>
public sealed record ApprovalStepDto(string StageName, string? ActorName, string Action, DateTime At, string? Note,
    string? InPlaceOf = null, bool IsHrAudit = false);

/// <summary>A request's position on its path. Waiting* are set while it is pending; NoApprover when nobody can
/// decide it as the structure stands (the administrators have been told); OnlyBarredLeft when that is because the approver
/// sent it or took part in it.</summary>
public sealed record ApprovalProgressDto(
    string Status, string? WaitingStage, string? WaitingWith, DateTime? WaitingSince, IReadOnlyList<ApprovalStepDto> Steps,
    bool NoApprover = false, string? WaitingInPlaceOf = null, bool OnlyBarredLeft = false);

/// <summary>One open approval task. Decisions go through the workflow task endpoint by <see cref="TaskId"/>.</summary>
public sealed record ApprovalInboxItem(
    long TaskId, long RequestId, string Number, string RequestType, string SourceModule, long SourceId,
    string Title, string? RequesterName, DateTime SubmittedAt, string StageName, DateTime DueAt, bool IsOverdue,
    string AllowedActions, bool IsOwnRequest = false);

/// <summary>Called by the workflow engine for runs whose entity is an approval request.</summary>
public interface IApprovalOutcomeHandler
{
    public const string EntityType = "ApprovalRequest";

    /// <summary>Maps the run's new state to the request status and calls the effect.</summary>
    Task HandleAsync(long approvalRequestId, Archiving.Domain.Enums.WorkflowStatus runStatus, string? note, CancellationToken ct);

    /// <summary>What a conditional stage on this request's path can test: the request type, plus the
    /// fields its module's effect exposes.</summary>
    Task<IReadOnlyDictionary<string, string?>> ConditionFieldsAsync(long approvalRequestId, CancellationToken ct);
}

// ---- Reference lists ----

public sealed record LookupDto(long Id, string Category, string Code, string Name, string? NameEn,
    int SortOrder, bool IsActive, string RowVersion);

public sealed record SaveLookupRequest(string Category, string Code, string Name, string? NameEn,
    int SortOrder = 0, bool IsActive = true, string? RowVersion = null);

public interface ILookupService
{
    Task<IReadOnlyList<LookupDto>> ListAsync(string? category, bool activeOnly, CancellationToken ct = default);
    Task<Result<LookupDto>> CreateAsync(SaveLookupRequest request, CancellationToken ct = default);
    Task<Result<LookupDto>> UpdateAsync(long id, SaveLookupRequest request, CancellationToken ct = default);
    Task<Result<bool>> DeleteAsync(long id, CancellationToken ct = default);
}
