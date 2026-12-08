using System.Text.Json;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>What a personnel action changes, in words: the names behind the ids it was saved with.</summary>
internal static class ActionDetails
{
    /// <summary>Saved with an action, and what each is called on screen. Anything else in it is not for readers.</summary>
    private static readonly (string Json, string Field)[] Fields =
    [
        ("employeeNumber", "employeeNumber"), ("fullName", "fullName"), ("category", "category"), ("orgUnitId", "orgUnit"),
        ("positionId", "position"), ("jobTitle", "jobTitle"), ("siteId", "site"), ("toDate", "toDate"), ("gradeId", "grade"),
        ("appointmentTypeId", "appointmentType"), ("status", "status"), ("clearanceNumber", "clearanceNumber"), ("notes", "notes"),
    ];

    public static async Task<Dictionary<long, IReadOnlyList<ActionDetailDto>>> LoadAsync(AppDbContext db, IReadOnlyList<PersonnelAction> rows, CancellationToken ct)
    {
        // What it asked for, then what it did: an executed action may have settled more than was filled in.
        var read = rows.Select(a => (a.Id, Before: Read(a.BeforeJson), After: Merge(Read(a.PayloadJson), Read(a.AfterJson)))).ToList();

        List<long> Ids(string key) => read.SelectMany(r => new[] { r.Before.GetValueOrDefault(key), r.After.GetValueOrDefault(key) })
            .Select(v => long.TryParse(v, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
        var (units, seats, sites, lookups) = (Ids("orgUnitId"), Ids("positionId"), Ids("siteId"), Ids("gradeId").Concat(Ids("appointmentTypeId")).ToList());
        var unitNames = await db.OrgUnits.AsNoTracking().Where(x => units.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var seatNames = await db.Positions.AsNoTracking().Where(x => seats.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Title, ct);
        var siteNames = await db.Sites.AsNoTracking().Where(x => sites.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var lookupNames = await db.Lookups.AsNoTracking().Where(x => lookups.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);

        string? Name(string key, string? value)
        {
            var names = key switch
            {
                "orgUnitId" => unitNames, "positionId" => seatNames, "siteId" => siteNames, "gradeId" or "appointmentTypeId" => lookupNames, _ => null,
            };
            return names is null || value is null ? value : long.TryParse(value, out var id) ? names.GetValueOrDefault(id) : null;
        }

        return read.ToDictionary(r => r.Id, r => (IReadOnlyList<ActionDetailDto>)Fields
            .Select(f => new ActionDetailDto(f.Field, Name(f.Json, r.Before.GetValueOrDefault(f.Json)), Name(f.Json, r.After.GetValueOrDefault(f.Json))))
            .Where(d => d.Before != d.After).ToList());
    }

    private static Dictionary<string, string?> Read(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateObject().Where(p => p.Value.ValueKind is not JsonValueKind.Null)
            .ToDictionary(p => p.Name, p => (string?)p.Value.ToString());
    }

    private static Dictionary<string, string?> Merge(Dictionary<string, string?> asked, Dictionary<string, string?> done)
    {
        foreach (var (key, value) in done) asked[key] = value;
        return asked;
    }
}
