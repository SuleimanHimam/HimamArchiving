using Archiving.Domain.Core;

namespace Archiving.Domain.Entities;

public enum MailExceptionStatus
{
    Submitted = 0,
    Approved = 1,
    Rejected = 2,
    Returned = 3,
    /// <summary>Taken back by an administrator before its end date.</summary>
    Revoked = 4,
}

/// <summary>
/// Leave for one person to write to one other past the hierarchy (another unit, their manager's manager), asked for with a
/// reason and decided through the approval engine (authority meeting 28/12). Good until <see cref="ValidUntil"/>, inclusive.
/// </summary>
public class MailException : CoreEntity
{
    public long RequesterUserId { get; set; }
    public long TargetUserId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateOnly ValidUntil { get; set; }
    public MailExceptionStatus Status { get; set; } = MailExceptionStatus.Submitted;
    public long? ApprovalRequestId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
}

/// <summary>The internal-correspondence settings, one row per key.</summary>
public class MailSetting : CoreEntity
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public static class MailSettingKeys
{
    /// <summary>"false" lets everybody write to everybody, as before. Anything else, or no row, enforces the hierarchy.</summary>
    public const string EnforceHierarchy = "hierarchy.enforce";
    /// <summary>The approval path an exception request goes through.</summary>
    public const string ExceptionWorkflow = "hierarchy.exception_workflow";
}
