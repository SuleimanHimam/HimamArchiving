using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// What a month's roster still lacks, and the notice HR gets about it (management's decision of 2026-12-15). Until a roster
/// is out, leave of the staff on it counts every day, so a late one costs them balance.
/// </summary>
internal static class RosterGaps
{
    /// <summary>From today on: what is past cannot be planned. Null when nothing is missing or the site has no roster.</summary>
    public static async Task<RosterGapsDto?> FindAsync(AppDbContext db, long siteId, DateOnly first, DateOnly last, IReadOnlyList<Employee> staff,
        IReadOnlyList<ShiftAssignment> cells, IReadOnlyList<CoverageCellDto> coverage, Secondments away, DateOnly today, CancellationToken ct)
    {
        var from = today > first ? today : first;
        if (from > last || staff.Count == 0 || !await UsesRosterAsync(db, siteId, first, last, ct)) return null;

        // Office staff of a crossing share its site and have no shifts: only those who work by a roster can be missing from it.
        var rostered = await HrCommon.RosteredAsync(db, staff.Select(e => e.Id).ToList(), first.AddMonths(-HrCommon.RosterMemoryMonths), last, ct);
        var set = cells.Select(c => (c.EmployeeId, c.Date)).ToHashSet();
        var empty = staff.Where(e => e.Category == EmployeeCategory.Military || rostered.Contains(e.Id))
            .Select(e => new RosterEmptyDaysDto(e.Id, e.FullName, ShiftService.Days(from, last)
                .Count(d => (e.HireDate is not { } hired || d >= hired) && away.SiteOn(e, d) == siteId && !set.Contains((e.Id, d)))))
            .Where(x => x.Days > 0).ToList();
        var shortShifts = coverage.Count(c => c.Date >= from && c.Count < c.MinCount);
        return empty.Count == 0 && shortShifts == 0 ? null : new RosterGapsDto(empty, shortShifts);
    }

    /// <summary>It has a coverage minimum, or somebody was put on a shift there in the month or shortly before it.</summary>
    private static async Task<bool> UsesRosterAsync(AppDbContext db, long siteId, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var since = first.AddMonths(-HrCommon.RosterMemoryMonths);
        return await db.CoverageRules.AnyAsync(c => c.SiteId == siteId && c.MinCount > 0, ct)
            || await db.ShiftAssignments.AnyAsync(a => a.SiteId == siteId && a.Date >= since && a.Date <= last && a.Kind != RosterCellKind.Leave, ct);
    }

    /// <summary>
    /// Tells HR of the sites whose month is not published or is incomplete: once as the month approaches, and once more when
    /// it has begun and is still so. Returns how many months were reported.
    /// </summary>
    public static async Task<int> NotifyAsync(AppDbContext db, DateOnly today, CancellationToken ct)
    {
        var settings = await HrCommon.SettingsAsync(db, ct);
        if (settings.RosterWarningDays == 0) return 0;
        var current = new DateOnly(today.Year, today.Month, 1);
        List<DateOnly> months = today >= current.AddMonths(1).AddDays(-settings.RosterWarningDays) ? [current, current.AddMonths(1)] : [current];
        var sites = await db.Sites.AsNoTracking().Where(s => s.IsActive).ToListAsync(ct);

        var reported = 0;
        foreach (var first in months)
        {
            var last = first.AddMonths(1).AddDays(-1);
            var away = await Secondments.LoadAsync(db, first, last, ct);
            foreach (var site in sites)
            {
                var roster = await db.ShiftRosters.FirstOrDefaultAsync(r => r.SiteId == site.Id && r.Year == first.Year && r.Month == first.Month, ct);
                if (roster?.GapNotifiedOn is { } told && (today < first || told >= first)) continue;
                if (!await UsesRosterAsync(db, site.Id, first, last, ct)) continue;

                var visitors = away.To(site.Id);
                var staff = ShiftService.AtSite(await db.Employees.AsNoTracking()
                    .Where(e => e.Status == EmployeeStatus.Active && (e.SiteId == site.Id || visitors.Contains(e.Id))).ToListAsync(ct), site.Id, first, last, away);
                if (staff.Count == 0) continue;
                var gaps = (await ShiftService.BuildAsync(db, site.Id, first.Year, first.Month, staff, away, ct)).Gaps;
                var published = roster?.Status == RosterStatus.Published;
                if (published && gaps is null) continue;

                if (roster is null) db.ShiftRosters.Add(roster = new ShiftRoster { SiteId = site.Id, Year = first.Year, Month = first.Month });
                roster.GapNotifiedOn = today;
                var parts = new List<string>();
                if (!published) parts.Add("الجدول غير منشور");
                if (gaps is { Employees.Count: > 0 }) parts.Add($"موظفون بأيام فارغة: {gaps.Employees.Count}");
                if (gaps is { ShortShifts: > 0 }) parts.Add($"مناوبات تحت الحد الأدنى: {gaps.ShortShifts}");
                var body = string.Join("، ", parts) + "."
                    + (!published && settings.LeaveAllDaysBeforeRoster ? " إلى أن يُنشر تُحسب كل أيام الإجازة لمن يعمل بالمناوبات." : string.Empty);
                foreach (var user in await ReadersAsync(db, staff, ct))
                    HrCommon.Notify(db, user, $"جدول المناوبات ناقص: {site.Name} {first:yyyy-MM}", body, "ShiftRoster", site.Id);
                await db.SaveChangesAsync(ct);
                reported++;
            }
        }
        return reported;
    }

    /// <summary>Whoever edits rosters for these employees. Nobody does: the administrators, so that it does not pass unseen.</summary>
    private static async Task<List<long>> ReadersAsync(AppDbContext db, IReadOnlyList<Employee> staff, CancellationToken ct)
    {
        var hr = await HrCommon.WatchersAsync(db, staff.Select(e => e.OrgUnitId).Distinct().ToList(), "HrShifts.Edit", ct);
        return hr.Count > 0 ? hr : await db.Users.AsNoTracking()
            .Where(u => u.IsActive && db.UserRoles.Any(r => r.UserId == u.Id && r.Role.Name == HrCommon.AdministratorRole)).Select(u => u.Id).ToListAsync(ct);
    }
}
