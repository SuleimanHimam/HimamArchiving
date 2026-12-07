using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;

namespace Archiving.Infrastructure.Email;

/// <summary>
/// Which notifications may leave by e-mail, by what they are about. Only approvals, self-service and HR:
/// correspondence and documents carry a confidentiality level and stay inside the system. Which of these
/// topics are on is an interim setting until the authority approves its list.
/// </summary>
public static class EmailTopics
{
    public const string Approvals = "approvals";   // a request waiting on you
    public const string Requests = "requests";     // your own request: submitted, approved, rejected, returned
    public const string Hr = "hr";                 // HR staff: a leave was approved
    public const string Services = "services";     // shifts, supplies, maintenance

    /// <summary>Entity type of the notice HR staff get about somebody else's leave.</summary>
    public const string LeaveNotice = "LeaveRequestNotice";

    public static readonly string[] All = [Approvals, Requests, Hr, Services];

    /// <summary>The entity types <see cref="Of"/> knows by name, for the database filter.</summary>
    public static readonly string[] EntityTypes = ["ApprovalRequest", WorkflowService.StrandedEntityType, "LeaveRequest", LeaveNotice, "ShiftRoster", "IssueRequest", "WorkOrder"];

    public static string? Of(string? entityType) => entityType switch
    {
        null => null,
        "ApprovalRequest" or WorkflowService.StrandedEntityType => Approvals,
        "LeaveRequest" => Requests,
        LeaveNotice => Hr,
        "ShiftRoster" or "IssueRequest" or "WorkOrder" => Services,
        _ => entityType.StartsWith(ApprovalOutcomeHandler.NotificationEntityPrefix, StringComparison.Ordinal) ? Requests : null,
    };

    public static HashSet<string> Muted(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToHashSet(StringComparer.Ordinal);
}
