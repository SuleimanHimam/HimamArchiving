using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Organization;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <inheritdoc cref="IOrgStructureService"/>
public sealed class OrgStructureService(AppDbContext db, IAuditWriter audit) : IOrgStructureService
{
    public async Task<IReadOnlyList<OrgTreeNodeDto>> TreeAsync(long? institutionId, CancellationToken ct = default)
    {
        var instId = await InstitutionAsync(institutionId, ct);
        if (instId is null) return [];

        // Four flat reads joined in memory: a structure is hundreds of units, not millions.
        var units = await db.OrgUnits.AsNoTracking().Where(u => u.InstitutionId == instId)
            .OrderBy(u => u.SortOrder).ThenBy(u => u.Name).ToListAsync(ct);
        var unitIds = units.Select(u => u.Id).ToList();
        var seats = await db.Positions.AsNoTracking().Where(p => unitIds.Contains(p.OrgUnitId) && p.IsActive)
            .Select(p => new { p.Id, p.OrgUnitId, p.Title, p.CurrentOccupantUserId, Occupant = p.CurrentOccupant != null ? p.CurrentOccupant.FullName : null,
                p.ActingUserId, Acting = p.ActingUser != null ? p.ActingUser.FullName : null, p.ActingUntil })
            .ToListAsync(ct);
        var people = await SeatOccupancy.EmployeeNamesAsync(db, seats.SelectMany(s => new[] { s.CurrentOccupantUserId, s.ActingUserId }), ct);
        var employees = await db.Employees.AsNoTracking()
            .Where(e => unitIds.Contains(e.OrgUnitId) && e.Status == EmployeeStatus.Active)
            .GroupBy(e => e.OrgUnitId).Select(g => new { UnitId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UnitId, x => x.Count, ct);
        var siteIds = units.Where(u => u.SiteId != null).Select(u => u.SiteId!.Value).Distinct().ToList();
        var sites = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var seatsByUnit = seats.ToLookup(s => s.OrgUnitId);
        return units.Select(u =>
        {
            var mine = seatsByUnit[u.Id].ToList();
            var head = mine.FirstOrDefault(s => s.Id == u.ManagerPositionId);
            return new OrgTreeNodeDto(u.Id, u.ParentId, u.Name, u.NameEn, u.Code, u.Type.ToString(), u.SortOrder, u.IsActive,
                u.ManagerPositionId, head?.Title, head?.CurrentOccupantUserId is { } o ? people.GetValueOrDefault(o, head.Occupant ?? string.Empty) : head?.Occupant,
                mine.Count, mine.Count(s => s.CurrentOccupantUserId is null), employees.GetValueOrDefault(u.Id),
                u.SiteId, u.SiteId is { } sid ? sites.GetValueOrDefault(sid) : null,
                head?.ActingUserId is { } acting ? people.GetValueOrDefault(acting, head.Acting ?? string.Empty) : null, head?.ActingUntil);
        }).ToList();
    }

    public async Task<Result<OrgImportRequest>> ExportAsync(long? institutionId, CancellationToken ct = default)
    {
        var instId = await InstitutionAsync(institutionId, ct);
        if (instId is null) return Result<OrgImportRequest>.Fail("لا توجد مؤسسة معرّفة في النظام");

        var units = await db.OrgUnits.AsNoTracking().Where(u => u.InstitutionId == instId && u.IsActive)
            .OrderBy(u => u.SortOrder).ThenBy(u => u.Id).ToListAsync(ct);
        if (units.Count == 0) return Result<OrgImportRequest>.Fail("لا يوجد هيكل لتصديره");

        var ids = units.Select(u => u.Id).ToHashSet();
        var titles = (await db.Positions.AsNoTracking().Where(p => ids.Contains(p.OrgUnitId) && p.IsActive)
            .Select(p => new { p.OrgUnitId, p.Title }).ToListAsync(ct)).ToLookup(p => p.OrgUnitId, p => p.Title);
        // A unit whose parent is inactive or missing is a top of its own.
        var children = units.ToLookup(u => u.ParentId is { } p && ids.Contains(p) ? p : (long?)null);

        // The import file has one root. Installs carry a few seeded demo units beside the real tree,
        // so the root exported is the one heading the largest tree.
        int Size(long id) => 1 + children[id].Sum(c => Size(c.Id));
        var root = children[null].MaxBy(u => Size(u.Id))!;

        OrgImportNode Node(OrgUnit u) => new(
            u.Name, LevelOf(u.Type), titles[u.Id].Contains(DeputyTitle(u.Name)),
            children[u.Id].Select(Node).ToList() is { Count: > 0 } kids ? kids : null);

        var file = new OrgImportRequest(Node(root));
        await audit.WriteAsync("Exported", "OrgStructure", root.Id, root.Name, ct: ct);
        return Result<OrgImportRequest>.Ok(file);
    }

    /// <summary>The import file's word for a unit type; the inverse of the import's level table.</summary>
    internal static string LevelOf(OrgUnitType type) => type switch
    {
        OrgUnitType.Presidency or OrgUnitType.Institution => "presidency",
        OrgUnitType.AssistantUndersecretary => "deputy",
        OrgUnitType.GeneralDirectorate or OrgUnitType.Directorate => "directorate",
        OrgUnitType.Unit => "unit",
        OrgUnitType.Advisor => "advisor",
        OrgUnitType.Office => "office",
        OrgUnitType.Committee or OrgUnitType.Team => "committee",
        OrgUnitType.Division => "department",
        OrgUnitType.Department => "section",
        OrgUnitType.Branch => "division",
        _ => "section",
    };

    /// <summary>The deputy seat the import creates for a general directorate (keep in step with it).</summary>
    internal static string DeputyTitle(string unitName) => $"نائب مدير {unitName}" is var t && t.Length > 256 ? t[..256] : t;

    private async Task<long?> InstitutionAsync(long? institutionId, CancellationToken ct) =>
        institutionId ?? await db.Institutions.OrderBy(i => i.Id).Select(i => (long?)i.Id).FirstOrDefaultAsync(ct);
}
