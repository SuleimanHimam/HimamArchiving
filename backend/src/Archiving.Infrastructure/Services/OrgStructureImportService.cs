using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Organization;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <inheritdoc cref="IOrgStructureImportService"/>
public sealed class OrgStructureImportService(AppDbContext db, IAuditWriter audit) : IOrgStructureImportService
{
    private const int MaxNodes = 3000, MaxDepth = 12, MaxName = 200;

    /// <summary>A level as the structure names it: the unit type it is stored as, how its head's seat
    /// is titled, and that seat's seniority (higher = more senior; escalation reads it).</summary>
    private sealed record LevelSpec(OrgUnitType Type, Func<string, string> SeatTitle, int Rank);

    private static readonly Dictionary<string, LevelSpec> Levels = new(StringComparer.OrdinalIgnoreCase)
    {
        // A post named after its holder ("رئيس الهيئة…", "مستشار…", "الوكيل المساعد…") is its own seat title.
        ["presidency"]  = new(OrgUnitType.Presidency, n => n, 100),
        ["deputy"]      = new(OrgUnitType.AssistantUndersecretary, n => n, 90),
        ["directorate"] = new(OrgUnitType.GeneralDirectorate, n => $"مدير {n}", 80),
        ["unit"]        = new(OrgUnitType.Unit, n => $"مدير {n}", 80),
        ["advisor"]     = new(OrgUnitType.Advisor, n => n, 70),
        ["assistant"]   = new(OrgUnitType.Advisor, n => n, 70),
        ["office"]      = new(OrgUnitType.Office, n => $"مدير {n}", 60),
        ["committee"]   = new(OrgUnitType.Committee, n => $"رئيس {n}", 60),
        ["department"]  = new(OrgUnitType.Division, n => $"مدير {n}", 50),
        ["section"]     = new(OrgUnitType.Department, n => $"رئيس {n}", 30),
        ["division"]    = new(OrgUnitType.Branch, n => $"رئيس {n}", 20),
    };

    public async Task<Result<OrgImportResult>> ImportAsync(OrgImportRequest request, bool dryRun, CancellationToken ct = default)
    {
        if (request?.Root is null) return Result<OrgImportResult>.Fail("الملف لا يحتوي على هيكل (root)");
        if (Validate(request.Root) is { } problem) return Result<OrgImportResult>.Fail(problem);

        var institutionId = await db.Institutions.OrderBy(i => i.Id).Select(i => (long?)i.Id).FirstOrDefaultAsync(ct);
        if (institutionId is not { } inst) return Result<OrgImportResult>.Fail("لا توجد مؤسسة معرّفة في النظام");

        return await db.InTransactionAsync(async () =>
        {
            var tally = new Tally();
            await ImportNodeAsync(request.Root, inst, parentId: null, parentIsNew: false, sort: 0, dryRun, tally, ct);
            if (!dryRun)
            {
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("Imported", "OrgStructure", 0, request.Root.Name,
                    newValues: $"units +{tally.Created}, existing {tally.Existing}, seats +{tally.Seats}", ct: ct);
            }
            return Result<OrgImportResult>.Ok(new OrgImportResult(dryRun, tally.Created, tally.Existing, tally.Seats, tally.Warnings));
        }, r => r.Succeeded && !dryRun, ct);
    }

    private sealed class Tally
    {
        public int Created, Existing, Seats;
        public List<string> Warnings { get; } = [];
    }

    /// <summary>Shape checks before anything is written: known levels, names present and bounded, and a
    /// tree small and shallow enough that a malformed file cannot exhaust the server.</summary>
    private static string? Validate(OrgImportNode root)
    {
        var count = 0;
        string? Walk(OrgImportNode n, int depth)
        {
            if (++count > MaxNodes) return $"الهيكل أكبر من الحد المسموح ({MaxNodes} وحدة)";
            if (depth > MaxDepth) return $"الهيكل أعمق من الحد المسموح ({MaxDepth} مستوى)";
            var name = n.Name?.Trim() ?? string.Empty;
            if (name.Length is 0 or > MaxName) return $"اسم وحدة فارغ أو أطول من {MaxName} حرف";
            if (n.Level is null || !Levels.ContainsKey(n.Level)) return $"مستوى غير معروف للوحدة «{name}»: {n.Level}";
            foreach (var c in n.Children ?? [])
                if (Walk(c, depth + 1) is { } p) return p;
            return null;
        }
        return Walk(root, 1);
    }

    private async Task ImportNodeAsync(OrgImportNode node, long institutionId, long? parentId, bool parentIsNew,
        int sort, bool dryRun, Tally tally, CancellationToken ct)
    {
        var name = node.Name.Trim();
        var spec = Levels[node.Level];

        // Under a parent created in this run nothing can exist yet; otherwise match by parent and name.
        var unit = parentIsNew ? null : await db.OrgUnits
            .FirstOrDefaultAsync(u => u.InstitutionId == institutionId && u.ParentId == parentId && u.Name == name, ct);
        var isNew = unit is null;
        if (isNew)
        {
            tally.Created++;
            if (!dryRun)
            {
                unit = new OrgUnit { InstitutionId = institutionId, ParentId = parentId, Name = name, Type = spec.Type, SortOrder = sort };
                db.OrgUnits.Add(unit);
                await db.SaveChangesAsync(ct);
            }
        }
        else
        {
            tally.Existing++;
            if (unit!.Type != spec.Type)
                tally.Warnings.Add($"«{name}» موجودة بنوع مختلف ({unit.Type})؛ تُركت كما هي");
        }

        // The head's seat is what routing reads ("مدير وحدة مُقدّم الطلب", moving up the tree).
        if (isNew || unit!.ManagerPositionId is null)
        {
            tally.Seats++;
            if (!dryRun)
            {
                var seat = new Position { Title = Bounded(spec.SeatTitle(name)), OrgUnitId = unit!.Id, Rank = spec.Rank };
                db.Positions.Add(seat);
                await db.SaveChangesAsync(ct);
                unit.ManagerPositionId = seat.Id;
            }
        }

        if (node.HasDeputyDirector)
        {
            var title = OrgStructureService.DeputyTitle(name);
            var exists = !isNew && unit is not null && await db.Positions.AnyAsync(p => p.OrgUnitId == unit.Id && p.Title == title, ct);
            if (!exists)
            {
                tally.Seats++;
                if (!dryRun) db.Positions.Add(new Position { Title = title, OrgUnitId = unit!.Id, Rank = spec.Rank - 5 });
            }
        }

        var i = 0;
        foreach (var child in node.Children ?? [])
            await ImportNodeAsync(child, institutionId, unit?.Id, isNew, i++, dryRun, tally, ct);
    }

    private static string Bounded(string s) => s.Length <= 256 ? s : s[..256];
}
