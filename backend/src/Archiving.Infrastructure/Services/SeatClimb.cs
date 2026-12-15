using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>Moving a piece of work from one seat to the seat above it in the structure.</summary>
internal static class SeatClimb
{
    /// <summary>
    /// The manager seat above <paramref name="seatId"/>. A head's own unit is managed by their own seat,
    /// so the search starts at that unit and skips the seat itself; it climbs past vacant seats and
    /// <paramref name="skip"/> (those who may not decide the request) to the first manager who can act. When nobody
    /// above can act, the first seat found is returned so the work still moves up; null at the top.
    /// </summary>
    public static async Task<(long Seat, long? Occupant)?> AboveAsync(AppDbContext db, long seatId, IReadOnlyCollection<long> skip, CancellationToken ct)
    {
        var unitId = await db.Positions.Where(p => p.Id == seatId).Select(p => (long?)p.OrgUnitId).FirstOrDefaultAsync(ct);
        (long, long?)? first = null;
        var seen = new HashSet<long>();
        for (var cur = unitId; cur is { } id && seen.Add(id);)
        {
            var unit = await db.OrgUnits.Where(u => u.Id == id).Select(u => new { u.ParentId, u.ManagerPositionId }).FirstOrDefaultAsync(ct);
            if (unit is null) break;
            if (unit.ManagerPositionId is { } seat && seat != seatId)
            {
                var occupant = await db.Positions.Where(p => p.Id == seat).Select(p => p.CurrentOccupantUserId ?? p.ActingUserId).FirstOrDefaultAsync(ct);
                first ??= (seat, occupant);
                if (occupant is { } o && !skip.Contains(o) && !await Approvers.IsOffAsync(db, o, ct)) return (seat, occupant);
            }
            cur = unit.ParentId;
        }
        return first;
    }
}
