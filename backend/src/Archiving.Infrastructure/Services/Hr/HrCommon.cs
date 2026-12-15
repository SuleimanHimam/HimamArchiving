using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>Shared reads for the phase-2/3 HR services: settings, calendar, the caller's employee row, time zone.</summary>
internal static class HrCommon
{
    /// <summary>Times are stored in UTC and shown/entered on the Asia/Hebron clock (standards §4.4).</summary>
    public static readonly TimeZoneInfo Hebron = TimeZoneInfo.FindSystemTimeZoneById("Asia/Hebron");

    public static DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Hebron);

    public static DateTime ToUtc(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Hebron);

    public static DateOnly TodayLocal() => DateOnly.FromDateTime(ToLocal(DateTime.UtcNow));

    public sealed record Settings(IReadOnlySet<DayOfWeek> Weekend, long? DefaultShiftTypeId, long? AbsenceLeaveTypeId,
        ApproverAbsenceMode ApproverAbsence, bool LeaveInMail)
    {
        /// <summary>Interim until the Authority says: off, within 150 m, with a fix no worse than 100 m.</summary>
        public bool LocationPunch { get; init; }
        public int PunchRadiusMeters { get; init; } = DefaultPunchRadius;
        public int PunchMaxAccuracyMeters { get; init; } = DefaultPunchAccuracy;
        /// <summary>Minutes between two punches. Five by management's decision of 2026-12-15.</summary>
        public int PunchMinMinutes { get; init; } = DefaultPunchMinutes;
        public long? PunchCorrectionWorkflowId { get; init; }
        /// <summary>Management's decision of 2026-12-15, until the Authority says otherwise.</summary>
        public bool LeaveAllDaysBeforeRoster { get; init; } = true;
        public int RosterWarningDays { get; init; } = DefaultRosterWarningDays;

        public required IReadOnlyDictionary<EmployeeCategory, IReadOnlySet<DayOfWeek>> Weekends { private get; init; }

        /// <summary>The weekly days off of this category. Whoever is on a published roster goes by the roster instead.</summary>
        public IReadOnlySet<DayOfWeek> WeekendOf(EmployeeCategory category) => Weekends[category];
    }

    public const int DefaultPunchRadius = 150, DefaultPunchAccuracy = 100, DefaultPunchMinutes = 5, DefaultRosterWarningDays = 5;

    /// <summary>Interim, until the authority says: Friday and Saturday where nothing was set.</summary>
    private static readonly IReadOnlySet<DayOfWeek> UsualWeekend = new HashSet<DayOfWeek> { DayOfWeek.Friday, DayOfWeek.Saturday };

    /// <summary>Daily-wage staff have Friday alone, by management's decision of 2026-12-15; also interim.</summary>
    private static readonly IReadOnlySet<DayOfWeek> DailyWageWeekend = new HashSet<DayOfWeek> { DayOfWeek.Friday };

    public static async Task<Settings> SettingsAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.HrSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var general = WorkCalendar.ParseWeekend(rows.GetValueOrDefault(HrSettingKeys.WeekendDays));
        if (general.Count == 0) general = UsualWeekend;
        return new Settings(
            general,
            long.TryParse(rows.GetValueOrDefault(HrSettingKeys.DefaultShiftTypeId), out var s) ? s : null,
            long.TryParse(rows.GetValueOrDefault(HrSettingKeys.AbsenceLeaveTypeId), out var l) ? l : null,
            // Unset or unreadable: the interim default.
            Enum.TryParse<ApproverAbsenceMode>(rows.GetValueOrDefault(HrSettingKeys.ApproverAbsence), out var m) && Enum.IsDefined(m)
                ? m : ApproverAbsenceMode.SubstituteThenUp,
            rows.GetValueOrDefault(HrSettingKeys.LeaveInMail) != "false")
        {
            LocationPunch = rows.GetValueOrDefault(HrSettingKeys.LocationPunch) == "true",
            PunchRadiusMeters = int.TryParse(rows.GetValueOrDefault(HrSettingKeys.PunchRadiusMeters), out var radius) && radius > 0 ? radius : DefaultPunchRadius,
            PunchMaxAccuracyMeters = int.TryParse(rows.GetValueOrDefault(HrSettingKeys.PunchMaxAccuracyMeters), out var accuracy) && accuracy > 0
                ? accuracy : DefaultPunchAccuracy,
            PunchMinMinutes = int.TryParse(rows.GetValueOrDefault(HrSettingKeys.PunchMinMinutes), out var minutes) && minutes > 0 ? minutes : DefaultPunchMinutes,
            PunchCorrectionWorkflowId = long.TryParse(rows.GetValueOrDefault(HrSettingKeys.PunchCorrectionWorkflow), out var path) ? path : null,
            LeaveAllDaysBeforeRoster = rows.GetValueOrDefault(HrSettingKeys.LeaveAllDaysBeforeRoster) != "false",
            RosterWarningDays = int.TryParse(rows.GetValueOrDefault(HrSettingKeys.RosterWarningDays), out var ahead) && ahead >= 0 ? ahead : DefaultRosterWarningDays,
            Weekends = Enum.GetValues<EmployeeCategory>().ToDictionary(c => c,
                c => rows.TryGetValue(HrSettingKeys.WeekendOf(c), out var own) ? WorkCalendar.ParseWeekend(own)
                    : c == EmployeeCategory.DailyWage ? DailyWageWeekend : general),
        };
    }

    /// <summary>
    /// The days of the period the employee works: by the published roster on the days they are on one, by their
    /// category's weekend and the official holidays on the rest. Whoever works by a roster has every day counted while the
    /// month is not published: which of its days are rest is not known yet (<c>AllDays</c>).
    /// </summary>
    public static async Task<(int Days, bool AllDays)> WorkingDaysAsync(AppDbContext db, Employee e, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var settings = await SettingsAsync(db, ct);
        var weekend = settings.WeekendOf(e.Category);
        var holidays = await HolidaysAsync(db, from, to, ct);
        var published = (await db.ShiftRosters.AsNoTracking().Where(r => r.Status == RosterStatus.Published)
            .Select(r => new { r.SiteId, r.Year, r.Month }).ToListAsync(ct)).Select(r => (r.SiteId, r.Year, r.Month)).ToHashSet();
        var cells = (await db.ShiftAssignments.AsNoTracking()
                .Where(a => a.EmployeeId == e.Id && a.Date >= from && a.Date <= to && a.Kind != RosterCellKind.Leave && a.SiteId != null).ToListAsync(ct))
            .Where(a => published.Contains((a.SiteId!.Value, a.Date.Year, a.Date.Month))).ToDictionary(a => a.Date, a => a.Kind);
        var away = settings.LeaveAllDaysBeforeRoster && await WorksByRosterAsync(db, e, from, to, ct) ? await Secondments.LoadAsync(db, from, to, ct) : null;
        var (days, allDays) = (0, false);
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            if (cells.TryGetValue(d, out var cell)) days += cell == RosterCellKind.Shift ? 1 : 0;
            else if (WorkCalendar.IsWorkingDay(d, weekend, holidays)) days++;
            else if (away is not null && !(away.SiteOn(e, d) is { } site && published.Contains((site, d.Year, d.Month)))) (days, allDays) = (days + 1, true);
        }
        return (days, allDays);
    }

    /// <summary>How far back a roster still tells who works by one, in months.</summary>
    public const int RosterMemoryMonths = 2;

    /// <summary>Military staff, and whoever was on a roster in the months of the period or shortly before them.</summary>
    public static async Task<bool> WorksByRosterAsync(AppDbContext db, Employee e, DateOnly from, DateOnly to, CancellationToken ct) =>
        e.Category == EmployeeCategory.Military || (await RosteredAsync(db, [e.Id], from.AddMonths(-RosterMemoryMonths), to, ct)).Count > 0;

    public const string AdministratorRole = "System Administrator";

    /// <summary>
    /// Who is told about the employees of these units: whoever holds the permission (by role or personal grant) and has one of
    /// the units in their row scope, so the same employees they can open. System administrators hold every permission but are
    /// not HR, so they are left out.
    /// </summary>
    public static async Task<List<long>> WatchersAsync(AppDbContext db, IReadOnlyCollection<long> unitIds, string permission, CancellationToken ct)
    {
        var all = new HashSet<long>();
        foreach (var id in unitIds) all.UnionWith(await Core.UnitTree.WithUnitsAboveAsync(db, id, ct));
        var units = all.ToList();
        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive
                && ((u.OrgUnitId != null && units.Contains(u.OrgUnitId.Value)) || db.UserOrgUnitAccess.Any(g => g.UserId == u.Id && units.Contains(g.OrgUnitId)))
                && !db.UserRoles.Any(ur => ur.UserId == u.Id && ur.Role.Name == AdministratorRole)
                && (db.UserRoles.Any(ur => ur.UserId == u.Id && db.RolePermissions.Any(rp => rp.RoleId == ur.RoleId && rp.Permission.Code == permission))
                    || db.UserPermissionGrants.Any(g => g.UserId == u.Id && db.Permissions.Any(x => x.Id == g.PermissionId && x.Code == permission))))
            .Select(u => u.Id).ToListAsync(ct);
    }

    /// <summary>Those of them who work by a roster in the months of the period: it puts them on a shift or at rest some day.</summary>
    public static async Task<HashSet<long>> RosteredAsync(AppDbContext db, IReadOnlyList<long> employeeIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var first = new DateOnly(from.Year, from.Month, 1);
        var last = new DateOnly(to.Year, to.Month, 1).AddMonths(1).AddDays(-1);
        return (await db.ShiftAssignments.AsNoTracking()
            .Where(a => employeeIds.Contains(a.EmployeeId) && a.Date >= first && a.Date <= last && a.Kind != RosterCellKind.Leave)
            .Select(a => a.EmployeeId).Distinct().ToListAsync(ct)).ToHashSet();
    }

    public static async Task<IReadOnlySet<DateOnly>> HolidaysAsync(AppDbContext db, DateOnly from, DateOnly to, CancellationToken ct) =>
        (await db.PublicHolidays.AsNoTracking().Where(h => h.Date >= from && h.Date <= to).Select(h => h.Date).ToListAsync(ct))
        .ToHashSet();

    /// <summary>The employee record linked to the signed-in login, or null.</summary>
    public static async Task<Employee?> CurrentEmployeeAsync(AppDbContext db, ICurrentUser user, CancellationToken ct) =>
        user.UserId is { } uid ? await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.UserId == uid, ct) : null;

    public static Task<IReadOnlyList<EmployeeDto>> EmployeeDtosAsync(AppDbContext db, IReadOnlyList<Employee> rows, CancellationToken ct) =>
        Core.EmployeeService.DtosAsync(db, rows, ct);

    public static async Task<Dictionary<long, string>> NamesAsync(AppDbContext db, IEnumerable<long> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Employees.AsNoTracking().Where(e => list.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
    }

    public static string B64(byte[] v) => Convert.ToBase64String(v);

    public static void Notify(AppDbContext db, long userId, string title, string body, string entityType, long entityId) =>
        db.Notifications.Add(new Notification
        {
            RecipientUserId = userId, Title = title, Body = body, Type = NotificationType.Info,
            EntityType = entityType, EntityId = entityId,
        });

    public static bool TryTime(string? v, out TimeOnly t) =>
        TimeOnly.TryParseExact(v ?? string.Empty, ["HH:mm", "H:mm", "HH:mm:ss"], out t);
}
