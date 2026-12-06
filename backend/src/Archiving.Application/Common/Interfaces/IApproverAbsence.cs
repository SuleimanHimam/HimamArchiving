namespace Archiving.Application.Common.Interfaces;

/// <summary>Who covers for an absent approver: the named substitute, and/or whether to go to the seat above.</summary>
public sealed record ApproverStandIn(long? SubstituteUserId, bool GoUp);

/// <summary>
/// Tells the workflow engine whether an approver is away today. Implemented by HR (approved leave and
/// its substitute); the engine stays free of HR tables.
/// </summary>
public interface IApproverAbsence
{
    /// <summary>Null when <paramref name="userId"/> is at work today or the setting is off.</summary>
    Task<ApproverStandIn?> StandInAsync(long userId, CancellationToken ct = default);
}
