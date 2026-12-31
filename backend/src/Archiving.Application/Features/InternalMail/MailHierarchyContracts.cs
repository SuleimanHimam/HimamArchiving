using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.InternalMail;

/// <summary>Whom the caller may address without an exception. <paramref name="Enforced"/> false: everybody, as before.</summary>
public sealed record MailReachDto(bool Enforced, IReadOnlyList<long> UserIds, IReadOnlyList<long> OrgUnitIds);

public sealed record MailExceptionDto(long Id, string? RequestNumber, long RequesterUserId, string? RequesterName, long TargetUserId,
    string? TargetName, string Reason, DateOnly ValidUntil, string Status, bool IsActive, string? DecisionNote, DateTime CreatedAt);

/// <summary>Asking to write to one person past the hierarchy until <paramref name="ValidUntil"/>.</summary>
public sealed record RequestMailExceptionRequest(long TargetUserId, string? Reason, DateOnly ValidUntil);

public sealed record RevokeMailExceptionRequest(string? Reason);

public sealed record MailHierarchySettingsDto(bool Enforced, long? ExceptionWorkflowId);
public sealed record SaveMailHierarchySettingsRequest(bool Enforced, long? ExceptionWorkflowId);

/// <summary>
/// Internal correspondence follows the structure (authority meeting 28/12): an employee writes to their own unit and their
/// direct manager; a manager to their own staff, their own manager and managers of the same level; anyone else only with an
/// exception their direct manager approved. Messages the system writes, the registry's referrals and replies to a thread
/// one is already on are not held to it.
/// </summary>
public interface IMailHierarchyService
{
    Task<MailReachDto> ReachAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MailExceptionDto>> MineAsync(CancellationToken ct = default);
    Task<Result<MailExceptionDto>> RequestAsync(RequestMailExceptionRequest request, CancellationToken ct = default);

    Task<MailHierarchySettingsDto> SettingsAsync(CancellationToken ct = default);
    Task<Result<MailHierarchySettingsDto>> SaveSettingsAsync(SaveMailHierarchySettingsRequest request, CancellationToken ct = default);
    /// <summary>Approved exceptions not yet ended, for the administrator.</summary>
    Task<IReadOnlyList<MailExceptionDto>> ActiveAsync(CancellationToken ct = default);
    Task<Result<MailExceptionDto>> RevokeAsync(long id, RevokeMailExceptionRequest request, CancellationToken ct = default);
}
