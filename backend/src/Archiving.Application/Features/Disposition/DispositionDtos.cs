namespace Archiving.Application.Features.Disposition;

/// <summary>A two-step disposition request projected for the UI, with both approval stages' state.</summary>
public record DispositionRequestDto(
    long Id,
    long DocumentId,
    string? DocumentNumber,
    string? DocumentTitle,
    int RequestedAction,
    string RequestedActionLabel,
    string Reason,
    long RequestedByUserId,
    string? RequestedByName,
    DateTime RequestedAtUtc,
    int Status,
    string StatusLabel,
    long? VerifiedByUserId,
    string? VerifiedByName,
    DateTime? VerifiedAtUtc,
    string? VerificationNotes,
    long? FinalApprovedByUserId,
    string? FinalApprovedByName,
    DateTime? FinalApprovedAtUtc,
    string? FinalApprovalNotes,
    long? RejectedByUserId,
    string? RejectedByName,
    DateTime? RejectedAtUtc,
    string? RejectionReason,
    DateOnly? NewExpiryDate,
    int Method,
    string? CustomMethod,
    long? CertificateId,
    string? CertificateNumber,
    DateOnly? ExpiryDate,
    string? BoxCode,
    DateOnly? DocumentDate = null,
    /// <summary>What the approver should know of it: the day it was registered, by whom, whether it ever reached the archive,
    /// and the reason written for its date. One registered after its retention had ended stands out (QA 90).</summary>
    DateTime? RegisteredAt = null,
    string? RegisteredByName = null,
    bool NeverArchived = false,
    string? DateReason = null);

/// <summary>Manually raise a disposition request (the daily job raises them automatically on expiry).</summary>
public record CreateDispositionRequest(long DocumentId, int RequestedAction, string Reason, int Method = 0, string? CustomMethod = null);

/// <summary>Step 1 — Records Officer. Decision: "Verify" | "Reject". Notes mandatory.</summary>
public record VerifyDispositionRequest(string Decision, string Notes);

/// <summary>Step 2 — Legal / Department Head. Decision: "Approve" | "Reject". Notes mandatory; NewExpiryDate for Renew.
/// PaperOutcome ("None" | "Destroyed" | "Kept") is mandatory when a destruction is approved, and PaperNote with "Kept".</summary>
public record FinalApproveDispositionRequest(string Decision, string Notes, DateOnly? NewExpiryDate = null,
    string? PaperOutcome = null, string? PaperNote = null);

/// <summary>Reject at whichever step the request currently sits. Reason mandatory.</summary>
public record RejectDispositionRequest(string Reason);

/// <summary>Certificate of Destruction, signed by both the verifier and the final approver.</summary>
public record DispositionCertificateDto(
    long RequestId,
    string CertificateNumber,
    IReadOnlyList<long> DocumentIds,
    IReadOnlyList<string> DocumentNumbers,
    string DestructionMethod,
    string? VerifiedByName,
    string? FinalApprovedByName,
    DateTime GeneratedAtUtc,
    /// <summary>When the retention of what was destroyed ended, the latest when there are several; null when not known.</summary>
    DateOnly? RetentionEndDate = null,
    /// <summary>Whether it had ended by then: the certificate says which.</summary>
    bool RetentionWasOver = false,
    string? Reason = null,
    /// <summary>Null when the system raised the request at the end of the retention.</summary>
    string? RequestedByName = null,
    DateTime? RequestedAtUtc = null,
    string? PaperOutcome = null,
    string? PaperNote = null,
    string? PaperBoxCode = null);
