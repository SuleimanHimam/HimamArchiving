using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Core;

/// <summary>Walks of the unit tree. The whole tree is read once per call: it is a few hundred rows.</summary>
internal static class UnitTree
{
    /// <summary>These units and everything under them.</summary>
    public static async Task<List<long>> WithUnitsBelowAsync(AppDbContext db, IEnumerable<long> unitIds, CancellationToken ct)
    {
        var below = (await db.OrgUnits.AsNoTracking().Select(u => new { u.Id, u.ParentId }).ToListAsync(ct)).ToLookup(u => u.ParentId, u => u.Id);
        var found = new HashSet<long>();
        var next = new Queue<long>(unitIds);
        while (next.TryDequeue(out var id))
            if (found.Add(id))
                foreach (var child in below[id]) next.Enqueue(child);
        return found.ToList();
    }

    /// <summary>The unit and every unit above it.</summary>
    public static async Task<List<long>> WithUnitsAboveAsync(AppDbContext db, long unitId, CancellationToken ct)
    {
        var parents = await db.OrgUnits.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.ParentId, ct);
        var found = new HashSet<long>();
        for (long? cur = unitId; cur is { } id && found.Add(id); cur = parents.GetValueOrDefault(id)) { }
        return found.ToList();
    }
}
