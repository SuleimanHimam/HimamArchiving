using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>Whether a task has anybody who can actually decide it.</summary>
internal static class Approvers
{
    /// <summary>
    /// True when the task's person, its seat's occupant (or whoever acts on it) or that seat's delegate can act: an account that is
    /// not switched off or deleted, and none of <paramref name="barred"/>: the requester, who never decides
    /// his own request, and whoever else had a hand in it.
    /// </summary>
    public static async Task<bool> CanActAsync(AppDbContext db, long? positionId, long? userId, IReadOnlyCollection<long> barred, CancellationToken ct)
    {
        var people = new List<long>();
        if (userId is { } u) people.Add(u);
        if (positionId is { } seat)
        {
            var now = DateTime.UtcNow;
            people.AddRange(await db.Positions
                .Where(p => (p.CurrentOccupantUserId ?? p.ActingUserId) != null && (p.Id == seat || db.PositionDelegations.Any(d =>
                    d.FromPositionId == seat && d.ToPositionId == p.Id && d.IsActive && d.StartDate <= now && d.EndDate >= now)))
                .Select(p => (p.CurrentOccupantUserId ?? p.ActingUserId)!.Value).ToListAsync(ct));
        }
        people = people.Where(p => !barred.Contains(p)).Distinct().ToList();
        if (people.Count == 0) return false;
        var off = await OffAsync(db, people, ct);
        return people.Any(p => !off.Contains(p));
    }

    /// <summary>Who may not decide an approval request: whoever made it, and those its module named.</summary>
    public static IReadOnlyCollection<long> Barred(long? requester, string? named) =>
        (named ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse)
            .Concat(requester is { } r ? [r] : []).ToHashSet();

    /// <summary>The same for a run of the engine: nobody is barred from one that is not an approval request.</summary>
    public static async Task<IReadOnlyCollection<long>> BarredAsync(AppDbContext db, WorkflowInstance instance, CancellationToken ct) =>
        instance.EntityType != Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType ? []
            : Barred(instance.InitiatedByUserId, await db.ApprovalRequests.Where(a => a.Id == instance.EntityId).Select(a => a.BarredUserIds).FirstOrDefaultAsync(ct));

    /// <summary>The account is switched off or deleted: whoever holds it cannot sign in to decide anything.</summary>
    public static async Task<bool> IsOffAsync(AppDbContext db, long userId, CancellationToken ct) =>
        (await OffAsync(db, [userId], ct)).Count > 0;

    private static Task<List<long>> OffAsync(AppDbContext db, List<long> users, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters().Where(u => users.Contains(u.Id) && (!u.IsActive || u.IsDeleted)).Select(u => u.Id).ToListAsync(ct);
}
