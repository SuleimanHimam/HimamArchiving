using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>Whether a task has anybody who can actually decide it.</summary>
internal static class Approvers
{
    /// <summary>
    /// True when the task's person, its seat's occupant (or whoever acts on it) or that seat's delegate can act: an account that is
    /// not switched off or deleted, and not the requester (<paramref name="requester"/>), who never decides
    /// his own request.
    /// </summary>
    public static async Task<bool> CanActAsync(AppDbContext db, long? positionId, long? userId, long? requester, CancellationToken ct)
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
        people = people.Where(p => p != requester).Distinct().ToList();
        if (people.Count == 0) return false;
        var off = await OffAsync(db, people, ct);
        return people.Any(p => !off.Contains(p));
    }

    /// <summary>The account is switched off or deleted: whoever holds it cannot sign in to decide anything.</summary>
    public static async Task<bool> IsOffAsync(AppDbContext db, long userId, CancellationToken ct) =>
        (await OffAsync(db, [userId], ct)).Count > 0;

    private static Task<List<long>> OffAsync(AppDbContext db, List<long> users, CancellationToken ct) =>
        db.Users.IgnoreQueryFilters().Where(u => users.Contains(u.Id) && (!u.IsActive || u.IsDeleted)).Select(u => u.Id).ToListAsync(ct);
}
