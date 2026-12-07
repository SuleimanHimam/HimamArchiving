using Archiving.Application.Features.Reports;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// The home page's «نشاطي الأخير», read from the audit log. The log keeps every row, and the request filter adds its own
/// beside the service's ("SupplyDocument Created", then "SupplyDocuments Create" for the same save, and again when it is
/// submitted): here one action shows once, under the number of the record.
/// </summary>
internal static class ActivityFeed
{
    internal sealed record Row(long Id, string Action, string EntityType, long EntityId, string? Title, DateTime At, long? UserId, string? UserName);

    /// <summary>The filter names the permission's resource; these are the records behind it.</summary>
    private static readonly Dictionary<string, string> Records = new()
    {
        ["SupplyDocuments"] = "SupplyDocument", ["SupplyRequests"] = "IssueRequest", ["SupplyMaintenance"] = "WorkOrder",
        ["SupplyCount"] = "CountCycle", ["HrLeave"] = "LeaveRequest", ["Documents"] = "Document",
    };

    private static readonly TimeSpan SameRequest = TimeSpan.FromSeconds(2);

    /// <param name="log">Newest first; more rows than wanted, since some fall together.</param>
    public static async Task<IReadOnlyList<AuditItem>> BuildAsync(AppDbContext db, IReadOnlyList<Row> log, int count, CancellationToken ct)
    {
        var rows = log
            .Where(r => !log.Any(s => IsCopy(r, s)))
            .Select(r => r with { EntityType = Records.GetValueOrDefault(r.EntityType, r.EntityType), Action = Verb(r.Action) })
            .GroupBy(r => r.EntityId > 0 ? (r.UserId, r.EntityType, r.EntityId, r.Action, Row: 0L) : (r.UserId, r.EntityType, 0L, r.Action, Row: r.Id))
            // Created when it first was: every later step on a record is also logged as "Create".
            .Select(g => g.Key.Action == "Create" ? g.Last() : g.First())
            .OrderByDescending(r => r.At).ThenByDescending(r => r.Id).ToList();
        var names = await NamesAsync(db, rows, ct);
        return rows.Select(r =>
            {
                var known = names.TryGetValue((r.EntityType, r.EntityId), out var n);
                // "Create" by somebody other than its maker is a later step: the keeper issuing an employee's request.
                var action = known && r.Action == "Create" && n.By is not null && n.By != r.UserId ? "Act" : r.Action;
                return new AuditItem(r.Id, action, r.EntityType, (known ? n.Title : r.Title) ?? string.Empty, r.At, r.UserName, r.EntityId, n.Kind);
            })
            .Where(i => i.EntityTitle.Length > 0)   // "created", with nothing after it, tells nobody anything
            .Take(count).ToList();
    }

    private static bool IsFilters(string action) => action is "Create" or "Edit" or "Delete";

    /// <summary>The filter's copy <paramref name="r"/> of what the service wrote (<paramref name="s"/>) in the same request.
    /// The two may call the record by different names.</summary>
    private static bool IsCopy(Row r, Row s) => IsFilters(r.Action) && !IsFilters(s.Action) && Verb(s.Action) == r.Action
        && s.UserId == r.UserId && (s.EntityId == r.EntityId || r.EntityId == 0) && (s.At - r.At).Duration() <= SameRequest
        && (!Records.TryGetValue(r.EntityType, out var record) || record == s.EntityType);

    private static string Verb(string action) => action switch
    {
        "Created" => "Create", "Edited" => "Edit", "Deleted" => "Delete", "Printed" => "Print", _ => action,
    };

    /// <summary>What each record is called now, with its number.</summary>
    private static async Task<Dictionary<(string, long), (string? Title, string? Kind, long? By)>> NamesAsync(AppDbContext db, IReadOnlyList<Row> rows, CancellationToken ct)
    {
        var names = new Dictionary<(string, long), (string?, string?, long?)>();
        List<long> Ids(string type) => rows.Where(r => r.EntityType == type && r.EntityId > 0).Select(r => r.EntityId).Distinct().ToList();

        if (Ids("SupplyDocument") is { Count: > 0 } documents)
            foreach (var d in await db.SupplyDocuments.AsNoTracking().Where(x => documents.Contains(x.Id)).Select(x => new { x.Id, x.Number, x.Title, x.Type, x.CreatedBy }).ToListAsync(ct))
                names[("SupplyDocument", d.Id)] = (d.Number ?? d.Title, d.Type.ToString(), d.CreatedBy);
        if (Ids("IssueRequest") is { Count: > 0 } requests)
            foreach (var r in await db.IssueRequests.AsNoTracking().Where(x => requests.Contains(x.Id)).Select(x => new { x.Id, x.Number, x.Justification, x.CreatedBy }).ToListAsync(ct))
                names[("IssueRequest", r.Id)] = (r.Number ?? r.Justification, null, r.CreatedBy);
        if (Ids("WorkOrder") is { Count: > 0 } orders)
            foreach (var w in await db.WorkOrders.AsNoTracking().Where(x => orders.Contains(x.Id)).Select(x => new { x.Id, x.Number, x.CreatedBy }).ToListAsync(ct))
                names[("WorkOrder", w.Id)] = (w.Number, null, w.CreatedBy);
        if (Ids("CountCycle") is { Count: > 0 } counts)
            foreach (var c in await db.CountCycles.AsNoTracking().Where(x => counts.Contains(x.Id)).Select(x => new { x.Id, x.Number, x.CreatedBy }).ToListAsync(ct))
                names[("CountCycle", c.Id)] = (c.Number, null, c.CreatedBy);
        if (Ids("LeaveRequest") is { Count: > 0 } leaves)
            foreach (var l in await db.LeaveRequests.AsNoTracking().Where(x => leaves.Contains(x.Id)).Select(x => new { x.Id, x.Number, x.LeaveType.Name, x.CreatedBy }).ToListAsync(ct))
                names[("LeaveRequest", l.Id)] = (l.Number is null ? l.Name : $"{l.Name} {l.Number}", null, l.CreatedBy);
        return names;
    }
}
