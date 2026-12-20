using System.Globalization;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// Attendance (presentation slide 12): raw punches in, each day matched against the roster (or the default
/// shift), leave and missions; every exception waits in its own folder until resolved with a documented
/// decision; a closed month is frozen. Deductions flow on: leave to the balance, minutes to payroll.
/// </summary>
public sealed class AttendanceService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit) : IAttendanceService
{
    private const int MaxImportLines = 5000;
    private const int MaxProcessDays = 62;

    // ---- import ----

    public async Task<Result<ImportPunchesResult>> ImportAsync(ImportPunchesRequest r, CancellationToken ct = default)
    {
        if (!Enum.TryParse<PunchSource>(r.Source, true, out var source) || source is not (PunchSource.Device or PunchSource.Import))
            return Result<ImportPunchesResult>.Fail("مصدر الحركات غير صالح");
        if (r.Lines is null || r.Lines.Count is 0 or > MaxImportLines)
            return Result<ImportPunchesResult>.Fail($"عدد الحركات بين 1 و{MaxImportLines}");

        var numbers = r.Lines.Select(l => CoreGuards.Clean(l.EmployeeNumber)).Distinct().ToList();
        var employees = await (await EmployeeService.ScopedQueryAsync(db, scope, ct))
            .Where(e => numbers.Contains(e.EmployeeNumber)).ToDictionaryAsync(e => e.EmployeeNumber, e => e.Id, ct);
        var closed = await ClosedMonthsAsync(db, ct);

        var errors = new List<string>();
        var parsed = new List<AttendancePunch>();
        for (var i = 0; i < r.Lines.Count; i++)
        {
            var line = r.Lines[i];
            var row = i + 1;
            if (!employees.TryGetValue(CoreGuards.Clean(line.EmployeeNumber), out var empId)) { errors.Add($"سطر {row}: رقم وظيفي غير معروف"); continue; }
            if (!TryUtc(line.PunchedAt, out var utc)) { errors.Add($"سطر {row}: وقت غير صالح"); continue; }
            var local = HrCommon.ToLocal(utc);
            if (closed.Contains((local.Year, local.Month))) { errors.Add($"سطر {row}: الشهر مقفل"); continue; }
            if (utc > DateTime.UtcNow.AddMinutes(5)) { errors.Add($"سطر {row}: وقت في المستقبل"); continue; }
            var device = CoreGuards.CleanOrNull(line.DeviceCode);
            if (device?.Length > 64) { errors.Add($"سطر {row}: رمز الجهاز أطول من 64"); continue; }
            var kind = PunchKindOf(line.Kind);
            // Somebody stood at the device: the punch is taken, and the order of the day says what it was.
            if (kind is null && CoreGuards.CleanOrNull(line.Kind) is { } unknown) errors.Add($"سطر {row}: نوع البصمة «{unknown}» غير معروف، فاستُوردت بلا نوع");
            parsed.Add(new AttendancePunch { EmployeeId = empId, PunchedAt = utc, Source = source, DeviceCode = device, Kind = kind });
        }

        var ids = parsed.Select(p => p.EmployeeId).Distinct().ToList();
        var min = parsed.Count > 0 ? parsed.Min(p => p.PunchedAt) : DateTime.MinValue;
        var max = parsed.Count > 0 ? parsed.Max(p => p.PunchedAt) : DateTime.MinValue;
        var known = (await db.AttendancePunches.AsNoTracking()
                .Where(p => ids.Contains(p.EmployeeId) && p.PunchedAt >= min && p.PunchedAt <= max)
                .Select(p => new { p.EmployeeId, p.PunchedAt }).ToListAsync(ct))
            .Select(p => (p.EmployeeId, p.PunchedAt)).ToHashSet();
        var duplicates = 0;
        foreach (var p in parsed)
        {
            if (!known.Add((p.EmployeeId, p.PunchedAt))) { duplicates++; continue; }
            db.AttendancePunches.Add(p);
        }
        await db.SaveChangesAsync(ct);
        var imported = parsed.Count - duplicates;
        await audit.WriteAsync("Imported", "AttendancePunch", 0, source.ToString(),
            newValues: $"imported={imported}, duplicates={duplicates}, errors={errors.Count}", ct: ct);
        return Result<ImportPunchesResult>.Ok(new ImportPunchesResult(imported, duplicates, errors.Take(200).ToList()));
    }

    internal static bool TryUtc(string? value, out DateTime utc)
    {
        utc = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var v = value.Trim();
        var hasOffset = v.EndsWith('Z') || v.EndsWith('z') || System.Text.RegularExpressions.Regex.IsMatch(v, @"[+-]\d\d:?\d\d$");
        if (hasOffset)
        {
            if (!DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)) return false;
            utc = dto.UtcDateTime;
            return true;
        }
        if (!DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return false;
        utc = HrCommon.ToUtc(local);
        return true;
    }

    /// <summary>By name, by the Arabic word, or by the state a ZKTeco device gives.</summary>
    internal static PunchKind? PunchKindOf(string? text) => ArabicText.Key(text) switch
    {
        "in" or "دخول" or "0" or "4" => PunchKind.In,
        "out" or "خروج" or "انصراف" or "1" or "5" => PunchKind.Out,
        "departure" or "مغادره" or "2" => PunchKind.Departure,
        "return" or "عوده" or "3" => PunchKind.Return,
        _ => null,
    };

    // ---- processing ----

    /// <summary>What one employee was expected to work on one day, and why not when nothing is expected.</summary>
    private sealed record Expectation(ShiftType? Shift, string State);

    private sealed class DayContext
    {
        public required HrCommon.Settings Settings { get; init; }
        public required Dictionary<long, EmployeeCategory> Categories { get; init; }
        public required IReadOnlySet<DateOnly> Holidays { get; init; }
        public required Dictionary<long, ShiftType> Types { get; init; }
        public required Dictionary<(long, DateOnly), ShiftAssignment> Cells { get; init; }
        public required List<LeaveRequest> Leaves { get; init; }
        public required HashSet<long> Rostered { get; init; }
        public required ILookup<long, AttendancePunch> Punches { get; init; }

        public Expectation Expect(long employeeId, DateOnly d)
        {
            var leave = Leaves.FirstOrDefault(l => l.EmployeeId == employeeId && l.LeaveType.Kind != LeaveKind.Departure && l.FromDate <= d && d <= l.ToDate);
            Cells.TryGetValue((employeeId, d), out var cell);
            // A day off inside a leave counted by working days was not taken from the balance, so it is not shown as leave.
            // For whoever works by a roster only the roster knows, and the leave has replaced their shifts on it.
            var dayOff = leave is { LeaveType.CountWorkingDaysOnly: true } && (cell?.Kind == RosterCellKind.Rest
                || (cell?.Kind != RosterCellKind.Shift && !Rostered.Contains(employeeId) && OffDay(employeeId, d) is not null));
            if (leave is not null && !dayOff) return new(null, leave.LeaveType.Kind == LeaveKind.Mission ? "Mission" : "Leave");
            if (cell is not null && !(dayOff && cell.Kind == RosterCellKind.Leave))
                return cell.Kind switch
                {
                    RosterCellKind.Rest => new(null, "Rest"),
                    RosterCellKind.Leave => new(null, "Leave"),
                    _ => cell.ShiftTypeId is { } st && Types.TryGetValue(st, out var t) ? new(t, "Shift") : new(null, "NoShift"),
                };
            if (OffDay(employeeId, d) is { } off) return new(null, off);
            return Settings.DefaultShiftTypeId is { } def && Types.TryGetValue(def, out var dt) ? new(dt, "Shift") : new(null, "NoShift");
        }

        /// <summary>By the official holidays and the weekend of the employee's category.</summary>
        private string? OffDay(long employeeId, DateOnly d) => Holidays.Contains(d) ? "Holiday"
            : Settings.WeekendOf(Categories.GetValueOrDefault(employeeId, EmployeeCategory.Civil)).Contains(d.DayOfWeek) ? "Rest" : null;

        /// <summary>The departures that belong to a day: those of its date, and in a night shift those after midnight as well,
        /// whichever of the two dates they were asked for on.</summary>
        public IEnumerable<(LeaveRequest Request, DateTime From, DateTime To)> Departures(long employeeId, DateOnly d, ShiftWindow? window) =>
            Leaves.Where(l => l.EmployeeId == employeeId && l.LeaveType.Kind == LeaveKind.Departure)
                .Select(l => (l, Placed: Place(l, d, window))).Where(x => x.Placed is not null).Select(x => (x.l, x.Placed!.Value.From, x.Placed.Value.To));

        public static ShiftWindow? Window(Expectation e, DateOnly d) =>
            e.Shift is { } s ? AttendanceClassifier.Window(d, s.StartTime, s.EndTime, s.GraceMinutes) : null;

        /// <summary>The day as the punches tell it. One HR did not accept is not among them.</summary>
        public PunchDay Read(long employeeId, DateOnly d, Expectation expectation, DateTime now)
        {
            var window = Window(expectation, d);
            var (start, end) = (d.ToDateTime(TimeOnly.MinValue), d.AddDays(1).ToDateTime(TimeOnly.MinValue));
            var marks = Punches[employeeId].Where(p => p.Decision != PunchDecision.Rejected)
                .Select(p => new PunchMark(p.Id, HrCommon.ToLocal(p.PunchedAt), p.Kind, p.Source is PunchSource.Device or PunchSource.Import))
                .Where(m => window is not null || m.At >= start && m.At < end);
            return PunchDay.Read(marks, window, Departures(employeeId, d, window).Select(x => new DepartureLeave(x.Request.Id, x.From, x.To)).ToList(),
                now, measure: expectation.State == "NoShift");
        }
    }

    /// <summary>When a departure is, as one of the day <paramref name="d"/>; null when it is not.</summary>
    private static (DateTime From, DateTime To)? Place(LeaveRequest l, DateOnly d, ShiftWindow? window)
    {
        if (l.FromTime is not { } from || l.ToTime is not { } to) return null;
        var overnight = window is not null && window.EndLocal.Date > window.StartLocal.Date;
        if (!overnight) return l.FromDate == d ? (d.ToDateTime(from), d.ToDateTime(to)) : null;
        // Asked for on the date the shift began, for an hour after midnight; or on the date that hour really is.
        foreach (var date in l.FromDate == d ? new[] { d, d.AddDays(1) } : l.FromDate == d.AddDays(1) ? [l.FromDate] : [])
            if (date.ToDateTime(from) < window!.EndLocal && date.ToDateTime(to) > window.StartLocal) return (date.ToDateTime(from), date.ToDateTime(to));
        return null;
    }

    private static async Task<DayContext> ContextAsync(AppDbContext db, IReadOnlyList<long> employeeIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var fromUtc = HrCommon.ToUtc(from.AddDays(-1).ToDateTime(TimeOnly.MinValue));
        var toUtc = HrCommon.ToUtc(to.AddDays(2).ToDateTime(TimeOnly.MinValue));
        return new DayContext
        {
            Settings = await HrCommon.SettingsAsync(db, ct),
            Categories = await db.Employees.AsNoTracking().Where(e => employeeIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Category, ct),
            Holidays = await HrCommon.HolidaysAsync(db, from, to, ct),
            Types = await db.ShiftTypes.AsNoTracking().ToDictionaryAsync(t => t.Id, ct),
            Cells = await db.ShiftAssignments.AsNoTracking()
                .Where(a => employeeIds.Contains(a.EmployeeId) && a.Date >= from && a.Date <= to)
                .ToDictionaryAsync(a => (a.EmployeeId, a.Date), ct),
            Leaves = await db.LeaveRequests.AsNoTracking().Include(l => l.LeaveType)
                .Where(l => employeeIds.Contains(l.EmployeeId) && l.Status == LeaveRequestStatus.Approved && l.FromDate <= to.AddDays(1) && from <= l.ToDate)
                .ToListAsync(ct),
            Rostered = await HrCommon.RosteredAsync(db, employeeIds, from, to, ct),
            Punches = (await db.AttendancePunches.AsNoTracking()
                .Where(p => employeeIds.Contains(p.EmployeeId) && p.PunchedAt >= fromUtc && p.PunchedAt < toUtc).ToListAsync(ct))
                .ToLookup(p => p.EmployeeId),
        };
    }

    public async Task<Result<ProcessAttendanceResult>> ProcessAsync(ProcessAttendanceRequest r, CancellationToken ct = default)
    {
        if (r.To < r.From || r.To.DayNumber - r.From.DayNumber + 1 > MaxProcessDays)
            return Result<ProcessAttendanceResult>.Fail($"الفترة غير صالحة (حتى {MaxProcessDays} يوماً)");
        var to = r.To > HrCommon.TodayLocal() ? HrCommon.TodayLocal() : r.To;
        if (to < r.From) return Result<ProcessAttendanceResult>.Fail("لا تُعالج أيام في المستقبل");

        var employees = await (await EmployeeService.ScopedQueryAsync(db, scope, ct))
            .Where(e => e.Status == EmployeeStatus.Active).Select(e => e.Id).ToListAsync(ct);
        var (days, found, noShift) = await MatchAsync(db, employees, r.From, to, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Processed", "Attendance", 0, $"{r.From:yyyy-MM-dd}..{to:yyyy-MM-dd}",
            newValues: $"days={days}, exceptions={found}, noShift={noShift}", ct: ct);
        return Result<ProcessAttendanceResult>.Ok(new ProcessAttendanceResult(days, found, noShift));
    }

    /// <summary>The day a punch belongs to again, after it was added or set aside: its own, or the day before when that day's
    /// shift was still on. Days it does not touch are left alone, and today is left for the daily processing: it is not over yet.</summary>
    internal static async Task RematchAsync(AppDbContext db, long employeeId, DateTime punchedAtUtc, CancellationToken ct)
    {
        var at = HrCommon.ToLocal(punchedAtUtc);
        var day = DateOnly.FromDateTime(at);
        var yesterday = HrCommon.TodayLocal().AddDays(-1);
        await MatchAsync(db, [employeeId], day.AddDays(-1), day < yesterday ? day : yesterday, ct, at);
    }

    /// <summary>Compares the days with what was expected of each employee. Does not save.</summary>
    /// <param name="touched">Only the days whose shift a punch at this local time would be matched to.</param>
    private static async Task<(int Days, int Found, int NoShift)> MatchAsync(AppDbContext db, IReadOnlyList<long> employees, DateOnly from, DateOnly to, CancellationToken ct,
        DateTime? touched = null)
    {
        var closed = await ClosedMonthsAsync(db, ct);
        var ctx = await ContextAsync(db, employees, from, to, ct);
        var existing = await db.AttendanceExceptions
            .Where(x => employees.Contains(x.EmployeeId) && x.Date >= from && x.Date <= to).ToListAsync(ct);

        var now = HrCommon.ToLocal(DateTime.UtcNow);
        int days = 0, found = 0, noShift = 0;
        foreach (var emp in employees)
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            if (closed.Contains((d.Year, d.Month))) continue;
            var expectation = ctx.Expect(emp, d);
            var window = DayContext.Window(expectation, d);
            if (touched is { } at && (window is null ? d != DateOnly.FromDateTime(at)
                    : at < window.StartLocal - AttendanceClassifier.EarlyWindow || at >= window.EndLocal + AttendanceClassifier.LateWindow)) continue;
            days++;
            if (expectation.State == "NoShift") noShift++;
            // An approved departure covers the time it was asked for, and not the rest of the day.
            var findings = window is null ? [] : ctx.Read(emp, d, expectation, now).Findings;

            var mine = existing.Where(x => x.EmployeeId == emp && x.Date == d).ToList();
            foreach (var stale in mine.Where(x => x.Status == AttendanceExceptionStatus.Pending && findings.All(f => f.Kind != x.Kind)))
                db.AttendanceExceptions.Remove(stale);
            foreach (var f in findings)
            {
                found++;
                var match = mine.FirstOrDefault(x => x.Kind == f.Kind);
                if (match is null)
                    db.AttendanceExceptions.Add(new AttendanceException
                    {
                        EmployeeId = emp, Date = d, Kind = f.Kind, Minutes = f.Minutes, ShiftTypeId = expectation.Shift!.Id,
                    });
                else if (match.Status == AttendanceExceptionStatus.Pending)
                {
                    match.Minutes = f.Minutes;
                    match.ShiftTypeId = expectation.Shift!.Id;
                }
            }
        }
        return (days, found, noShift);
    }

    // ---- reads ----

    public async Task<IReadOnlyList<AttendanceDayDto>> DayAsync(DateOnly date, long? siteId, CancellationToken ct = default)
    {
        var q = (await EmployeeService.ScopedQueryAsync(db, scope, ct)).Where(e => e.Status == EmployeeStatus.Active);
        if (siteId is { } s)
        {
            var away = await Secondments.LoadAsync(db, date, date, ct);
            var visitors = away.To(s);
            var here = await q.Where(e => e.SiteId == s || visitors.Contains(e.Id)).OrderBy(e => e.FullName).Take(1000).ToListAsync(ct);
            return await DaysAsync(here.Where(e => away.SiteOn(e, date) == s).ToList(), date, date, ct);
        }
        var employees = await q.OrderBy(e => e.FullName).Take(1000).ToListAsync(ct);
        return await DaysAsync(employees, date, date, ct);
    }

    public async Task<Result<IReadOnlyList<AttendanceDayDto>>> MineAsync(int year, int month, CancellationToken ct = default)
    {
        if (!ShiftService.ValidMonth(year, month)) return Result<IReadOnlyList<AttendanceDayDto>>.Fail("الشهر غير صالح");
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return Result<IReadOnlyList<AttendanceDayDto>>.Fail("حسابك غير مرتبط بسجل موظف");
        var (first, last) = ShiftService.MonthRange(year, month);
        // The days to come as planned; a roster still being drawn up is not yet the employee's plan.
        var published = await db.ShiftRosters.Where(r => r.Year == year && r.Month == month && r.Status == RosterStatus.Published).Select(r => r.SiteId).ToListAsync(ct);
        var away = await Secondments.LoadAsync(db, first, last, ct);
        return Result<IReadOnlyList<AttendanceDayDto>>.Ok(await DaysAsync([me], first, last, ct,
            planned: d => away.SiteOn(me, d) is { } site && published.Contains(site), withPunches: true));
    }

    // ---- punching from the employee's own device ----

    public async Task<Result<MyPunchStatusDto>> MyPunchStatusAsync(CancellationToken ct = default)
    {
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return Result<MyPunchStatusDto>.Fail("حسابك غير مرتبط بسجل موظف");
        var settings = await HrCommon.SettingsAsync(db, ct);
        var sites = await PunchSitesAsync(me, settings, ct);
        var (day, window, _, read) = await NowAsync(me.Id, ct);
        var asked = await AskedAsync(me.Id, day, window, ct);
        return Result<MyPunchStatusDto>.Ok(new MyPunchStatusDto(settings.LocationPunch, settings.PunchMaxAccuracyMeters,
            sites.Select(s => new PunchSiteDto(s.Id, s.Name, s.Latitude is not null, s.PunchRadiusMeters ?? settings.PunchRadiusMeters)).ToList(),
            await TodaysPunchesAsync(me.Id, read, day < HrCommon.TodayLocal() ? window!.StartLocal - AttendanceClassifier.EarlyWindow : day.ToDateTime(TimeOnly.MinValue), ct), StateOf(read, window, HrCommon.ToLocal(DateTime.UtcNow)), read.AwaySince is { } since ? HrCommon.ToUtc(since) : null,
            window?.StartLocal.ToString("HH:mm"), window?.EndLocal.ToString("HH:mm"),
            asked.Where(x => x.To > HrCommon.ToLocal(DateTime.UtcNow)).Select(x => new TodayDepartureDto(x.Request.Id, x.Request.LeaveType.Name, $"{x.From:HH:mm}", $"{x.To:HH:mm}", x.Request.Status.ToString())).ToList(),
            await DepartureUsageAsync(db, me, day.Year, day.Month, ct)));
    }

    /// <summary>The departures of this day that were asked for, approved or not yet.</summary>
    private async Task<List<(LeaveRequest Request, DateTime From, DateTime To)>> AskedAsync(long employeeId, DateOnly day, ShiftWindow? window, CancellationToken ct) =>
        (await db.LeaveRequests.AsNoTracking().Include(l => l.LeaveType).Where(l => l.EmployeeId == employeeId && l.FromDate >= day && l.FromDate <= day.AddDays(1)
            && l.LeaveType.Kind == LeaveKind.Departure && (l.Status == LeaveRequestStatus.Approved || l.Status == LeaveRequestStatus.Submitted)).ToListAsync(ct))
            .Select(l => (l, At: Place(l, day, window))).Where(x => x.At is not null).Select(x => (x.l, x.At!.Value.From, x.At.Value.To)).OrderBy(x => x.From).ToList();

    /// <summary>The employee's day as it stands: today, or yesterday while its night shift is still on.</summary>
    private async Task<(DateOnly Day, ShiftWindow? Window, string Expected, PunchDay Read)> NowAsync(long employeeId, CancellationToken ct)
    {
        var now = HrCommon.ToLocal(DateTime.UtcNow);
        var today = DateOnly.FromDateTime(now);
        var ctx = await ContextAsync(db, [employeeId], today.AddDays(-1), today, ct);
        var (before, current) = (ctx.Expect(employeeId, today.AddDays(-1)), ctx.Expect(employeeId, today));
        var (last, window) = (DayContext.Window(before, today.AddDays(-1)), DayContext.Window(current, today));
        if (last is not null && DateOnly.FromDateTime(last.EndLocal) == today && now <= last.EndLocal + AttendanceClassifier.LateWindow
            && (window is null || now < window.StartLocal - AttendanceClassifier.EarlyWindow))
            return (today.AddDays(-1), last, before.State, ctx.Read(employeeId, today.AddDays(-1), before, now));
        return (today, window, current.State, ctx.Read(employeeId, today, current, now));
    }

    private static string StateOf(PunchDay d, ShiftWindow? window, DateTime now)
    {
        if (d.Present) return "In";
        if (d.Punches.LastOrDefault(p => p.Counted) is not { } last) return "None";
        if (last.Kind == PunchKind.Departure) return "Away";
        // A second punch at the device, with nothing said of it: until the shift is over it is not yet a farewell.
        return last.Inferred && (window is null || now < window.EndLocal.AddMinutes(-window.GraceMinutes)) ? "In" : "Left";
    }

    /// <summary>Why a punch of this kind cannot be taken now; null when it can. A punch at a device may not have reached us yet, so
    /// leaving without having come is taken, and looked at later.</summary>
    private static string? Unfit(PunchKind kind, string state, ShiftWindow? window, string expected, PunchDay read, DateTime now) => (kind, state) switch
    {
        (PunchKind.In, "In") => $"أنت مسجّل حاضراً منذ {read.Punches.Last(p => p.Counted).Mark.At:HH:mm}",
        (PunchKind.In, "Away") => "أنت في مغادرة. سجّل عودتك منها",
        (PunchKind.Return, "In") => "لا توجد مغادرة مفتوحة لتعود منها",
        (PunchKind.Return, "None" or "Left") => "لا توجد مغادرة مفتوحة لتعود منها. سجّل دخولك",
        (PunchKind.Departure, "Away") => $"خرجت لمغادرة الساعة {read.Punches.Last(p => p.Counted).Mark.At:HH:mm}. سجّل عودتك أولاً",
        (PunchKind.Departure, "Left") => "سجّلت انصرافك اليوم",
        (PunchKind.Departure, _) when window is null && expected != "NoShift" => "لا دوام لك اليوم، فلا تُسجَّل مغادرة",
        (PunchKind.Departure, _) when window is not null && now >= window.EndLocal => "انتهى دوامك. سجّل انصرافك",
        (PunchKind.Out, "Left") => "سجّلت انصرافك اليوم",
        _ => null,
    };

    public async Task<Result<MyPunchDto>> PunchAsync(LocationPunchRequest r, CancellationToken ct = default)
    {
        static Result<MyPunchDto> Fail(string error) => Result<MyPunchDto>.Fail(error);
        if (!Geo.IsValid(r.Latitude, r.Longitude)) return Fail("الموقع غير صالح");
        if (r.Accuracy is <= 0 or > 100_000) return Fail("دقة الموقع غير صالحة");
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return Fail("حسابك غير مرتبط بسجل موظف");
        if (me.Status != EmployeeStatus.Active) return Fail("لا تُسجَّل بصمة لموظف ليس على رأس عمله");
        var settings = await HrCommon.SettingsAsync(db, ct);
        if (!settings.LocationPunch) return Fail("البصمة من الموقع غير مفعّلة");
        if (!string.IsNullOrWhiteSpace(r.Kind) && PunchKindOf(r.Kind) is null) return Fail("نوع البصمة غير صالح");
        var kind = PunchKindOf(r.Kind);
        var note = kind == PunchKind.Departure ? CoreGuards.CleanOrNull(r.Note) : null;
        if (note?.Length > 500) return Fail("السبب أطول من 500 حرف");

        var now = DateTime.UtcNow;
        var local = HrCommon.ToLocal(now);
        if (kind is { } wanted)
        {
            var (day, window, expected, read) = await NowAsync(me.Id, ct);
            if (Unfit(wanted, StateOf(read, window, local), window, expected, read, local) is { } problem) return Fail(problem);
            if (wanted == PunchKind.Departure && note is null && !(await AskedAsync(me.Id, day, window, ct)).Exists(x => x.To > local)) return Fail("لا يوجد طلب مغادرة لهذا الوقت. اكتب سبب المغادرة");
        }
        var accuracy = (int)Math.Ceiling(r.Accuracy);
        var deviceId = CoreGuards.CleanOrNull(r.DeviceId) is { Length: <= 64 } device ? device : null;
        var address = user.IpAddress is { Length: <= 64 } ip ? ip : null;

        // What was not taken is kept too: several tries from afar say something one punch does not.
        async Task<Result<MyPunchDto>> Refuse(PunchRefusal why, string message, long? siteId = null, int? meters = null)
        {
            // The same answer again within a minute is the same try.
            if (!await db.RefusedPunches.AnyAsync(x => x.EmployeeId == me.Id && x.Reason == why && x.AttemptedAt > now.AddMinutes(-1), ct))
            {
                var refused = new RefusedPunch
                {
                    EmployeeId = me.Id, AttemptedAt = now, Reason = why, SiteId = siteId, DistanceMeters = meters, AccuracyMeters = accuracy,
                    DeviceId = deviceId, DeviceInfo = DeviceName.Of(user.UserAgent), IpAddress = address,
                };
                db.RefusedPunches.Add(refused);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("Refused", "AttendancePunch", refused.Id, me.FullName,
                    newValues: CoreGuards.Json(new { Reason = why.ToString(), DistanceMeters = meters, AccuracyMeters = accuracy }), ct: ct);
            }
            return Fail(message);
        }

        // A rough fix can put somebody far away inside the range, or somebody inside it far away.
        if (accuracy > settings.PunchMaxAccuracyMeters)
            return await Refuse(PunchRefusal.PoorAccuracy, $"دقة تحديد موقعك ضعيفة (±{accuracy} م، والمقبول {settings.PunchMaxAccuracyMeters} م). شغّل تحديد الموقع الدقيق (GPS) وحاول مجدداً");

        var sites = (await PunchSitesAsync(me, settings, ct)).Where(s => s.Latitude is not null && s.Longitude is not null).ToList();
        if (sites.Count == 0) return await Refuse(PunchRefusal.NoSiteLocation, "لم يُحدَّد موقع مكان عملك بعد، فلا تُقبل البصمة من الموقع. راجع شؤون الموظفين");
        var (site, distance) = sites
            .Select(s => (Site: s, Meters: Geo.DistanceMeters((double)r.Latitude, (double)r.Longitude, (double)s.Latitude!.Value, (double)s.Longitude!.Value)))
            .MinBy(x => x.Meters);
        var radius = site.PunchRadiusMeters ?? settings.PunchRadiusMeters;
        var meters = (int)Math.Round(distance);
        if (meters > radius) return await Refuse(PunchRefusal.TooFar, $"أنت على بعد {meters} م من «{site.Name}»، والبصمة مقبولة ضمن {radius} م", site.Id, meters);

        var since = now.AddMinutes(-settings.PunchMinMinutes);
        if (await db.AttendancePunches.Where(p => p.EmployeeId == me.Id && p.Source != PunchSource.Correction && p.PunchedAt > since && p.PunchedAt <= now)
                .OrderByDescending(p => p.PunchedAt).Select(p => (DateTime?)p.PunchedAt).FirstOrDefaultAsync(ct) is { } last)
            return await Refuse(PunchRefusal.TooSoon, $"سُجّلت بصمتك الساعة {HrCommon.ToLocal(last):HH:mm}. الفرق المسموح بين بصمتين {settings.PunchMinMinutes} د", site.Id, meters);

        var punch = new AttendancePunch
        {
            EmployeeId = me.Id, PunchedAt = now, Source = PunchSource.Mobile, Kind = kind, Note = note, SiteId = site.Id,
            Latitude = Math.Round(r.Latitude, 6), Longitude = Math.Round(r.Longitude, 6), AccuracyMeters = accuracy, DistanceMeters = meters,
            DeviceId = deviceId, DeviceInfo = DeviceName.Of(user.UserAgent), IpAddress = address,
        };
        db.AttendancePunches.Add(punch);
        await db.SaveChangesAsync(ct);
        // Where exactly stays on the punch: the journal says only at which site and how near.
        await audit.WriteAsync("Created", "AttendancePunch", punch.Id, me.FullName,
            newValues: CoreGuards.Json(new { Kind = kind?.ToString(), Site = site.Name, DistanceMeters = meters, AccuracyMeters = accuracy }), ct: ct);
        return Result<MyPunchDto>.Ok(new MyPunchDto(now, nameof(PunchSource.Mobile), site.Name, meters, Kind: kind?.ToString()));
    }

    private const int MaxReviewDays = 93;
    /// <summary>Shorter than from one morning to the next: three punches within it belong to the same day of work.</summary>
    private static readonly TimeSpan OneDay = TimeSpan.FromHours(20);

    public async Task<Result<PunchReviewDto>> DoubtfulAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from || to.DayNumber - from.DayNumber >= MaxReviewDays) return Result<PunchReviewDto>.Fail($"الفترة غير صالحة (حتى {MaxReviewDays} يوماً)");
        var staff = await (await EmployeeService.ScopedQueryAsync(db, scope, ct)).Select(e => new { e.Id, e.EmployeeNumber, e.FullName }).ToDictionaryAsync(e => e.Id, ct);
        static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(HrCommon.ToLocal(utc));
        var (start, end) = (HrCommon.ToUtc(from.ToDateTime(TimeOnly.MinValue)), HrCommon.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        // Everybody's, not only the caller's: a phone may be shared with someone of another unit.
        var all = await db.AttendancePunches.AsNoTracking()
            .Where(p => p.Source == PunchSource.Mobile && p.Latitude != null && p.Longitude != null && p.PunchedAt >= start && p.PunchedAt < end).ToListAsync(ct);
        var staffIds = staff.Keys.ToList();
        var leaves = await db.LeaveRequests.AsNoTracking()
            .Where(l => staffIds.Contains(l.EmployeeId) && l.Status == LeaveRequestStatus.Approved && l.LeaveType.Kind == LeaveKind.Leave && l.FromDate <= to && from <= l.ToDate)
            .Select(l => new { l.EmployeeId, l.FromDate, l.ToDate }).ToListAsync(ct);
        var resting = leaves.Select(l => l.EmployeeId).Distinct().ToList();
        // On leave, a punch on any device is worth asking about, not only one from a phone.
        var onLeave = (await db.AttendancePunches.AsNoTracking()
                .Where(p => resting.Contains(p.EmployeeId) && p.Source != PunchSource.Correction && p.PunchedAt >= start && p.PunchedAt < end).ToListAsync(ct))
            .Where(p => leaves.Any(l => l.EmployeeId == p.EmployeeId && l.FromDate <= Day(p.PunchedAt) && Day(p.PunchedAt) <= l.ToDate)).ToList();
        var disorder = await OutOfOrderAsync(staffIds, from, to, start, end, ct);
        var mine = all.Where(p => staff.ContainsKey(p.EmployeeId)).UnionBy(onLeave, p => p.Id).UnionBy(disorder, p => p.Id).ToList();
        if (mine.Count == 0) return Result<PunchReviewDto>.Ok(new PunchReviewDto(0, []));

        var ids = mine.Select(p => p.EmployeeId).Distinct().ToList();
        var uses = await db.AttendancePunches.AsNoTracking().Where(p => ids.Contains(p.EmployeeId) && p.DeviceId != null && p.PunchedAt < end)
            .GroupBy(p => new { p.EmployeeId, p.DeviceId }).Select(g => new { g.Key.EmployeeId, g.Key.DeviceId, First = g.Min(p => p.Id) }).ToListAsync(ct);
        var doubts = PunchReview.Check(
            all.Select(p => new PunchFact(p.Id, p.EmployeeId, p.PunchedAt, Day(p.PunchedAt), p.Latitude!.Value, p.Longitude!.Value, p.AccuracyMeters, p.DeviceId)).ToList(),
            uses.ToDictionary(u => (u.EmployeeId, u.DeviceId!), u => u.First),
            uses.GroupBy(u => u.EmployeeId).ToDictionary(g => g.Key, g => g.MinBy(u => u.First)!.DeviceId!));

        foreach (var p in onLeave)
            if (doubts.TryGetValue(p.Id, out var list)) list.Add(PunchDoubt.OnLeave); else doubts[p.Id] = [PunchDoubt.OnLeave];

        foreach (var p in disorder)
            if (doubts.TryGetValue(p.Id, out var list)) list.Add(PunchDoubt.OutOfOrder); else doubts[p.Id] = [PunchDoubt.OutOfOrder];

        var flagged = mine.Where(p => doubts.ContainsKey(p.Id)).OrderByDescending(p => p.PunchedAt).Take(1000).ToList();
        var sites = await SiteNamesAsync(flagged, ct);
        var others = all.Where(p => p.DeviceId != null).ToLookup(p => (p.DeviceId, Day(p.PunchedAt)), p => p.EmployeeId);
        var names = await HrCommon.NamesAsync(db, all.Select(p => p.EmployeeId), ct);
        var deciders = flagged.Select(p => p.DecidedBy).OfType<long>().Distinct().ToList();
        var accounts = await db.Users.AsNoTracking().Where(u => deciders.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var closed = await ClosedMonthsAsync(db, ct);
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id;
        var decides = await scope.HasPermissionAsync("HrAttendance.Edit", ct);
        return Result<PunchReviewDto>.Ok(new PunchReviewDto(mine.Count, flagged.Select(p => new DoubtfulPunchDto(
            p.Id, p.EmployeeId, staff[p.EmployeeId].EmployeeNumber, staff[p.EmployeeId].FullName, p.PunchedAt,
            p.SiteId is { } s ? sites.GetValueOrDefault(s) : null, p.DistanceMeters, p.AccuracyMeters, p.Latitude, p.Longitude, p.DeviceInfo,
            doubts[p.Id].Order().Select(d => d.ToString()).ToList(),
            p.DeviceId is null ? [] : others[(p.DeviceId, Day(p.PunchedAt))].Distinct().Where(e => e != p.EmployeeId)
                .Select(e => names.GetValueOrDefault(e)).OfType<string>().Order().ToList(),
            p.Source.ToString(), p.Decision?.ToString(), p.DecisionNote, p.DecidedBy is { } by ? accounts.GetValueOrDefault(by) : null, p.DecidedAt,
            decides && p.EmployeeId != me && !closed.Contains((Day(p.PunchedAt).Year, Day(p.PunchedAt).Month)))).ToList()));
    }

    /// <summary>Punches of these employees that do not follow from the ones before them, on any device.</summary>
    private async Task<List<AttendancePunch>> OutOfOrderAsync(IReadOnlyList<long> staff, DateOnly from, DateOnly to, DateTime start, DateTime end, CancellationToken ct)
    {
        // Coming and leaving are always in order. It takes a «departure», a «back», or a third punch in one day to be out of it.
        var taken = await db.AttendancePunches.AsNoTracking().Where(p => staff.Contains(p.EmployeeId) && p.PunchedAt >= start && p.PunchedAt < end)
            .OrderBy(p => p.PunchedAt).Select(p => new { p.EmployeeId, p.PunchedAt, p.Kind }).ToListAsync(ct);
        var ids = taken.GroupBy(p => p.EmployeeId)
            .Where(g => g.Any(p => p.Kind is PunchKind.Departure or PunchKind.Return) || g.Zip(g.Skip(2)).Any(x => x.Second.PunchedAt - x.First.PunchedAt < OneDay))
            .Select(g => g.Key).ToList();
        if (ids.Count == 0) return [];
        var ctx = await ContextAsync(db, ids, from, to, ct);
        var now = HrCommon.ToLocal(DateTime.UtcNow);
        var odd = new HashSet<long>();
        foreach (var e in ids)
            for (var d = from; d <= to; d = d.AddDays(1))
                odd.UnionWith(ctx.Read(e, d, ctx.Expect(e, d), now).Punches.Where(p => p.OutOfOrder).Select(p => p.Mark.Id));
        return ids.SelectMany(e => ctx.Punches[e]).Where(p => odd.Contains(p.Id)).ToList();
    }

    public Task<Result<bool>> DecideAsync(long punchId, DecidePunchRequest r, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            var p = await db.AttendancePunches.FirstOrDefaultAsync(x => x.Id == punchId, ct);
            var e = p is null ? null : await (await EmployeeService.ScopedQueryAsync(db, scope, ct)).FirstOrDefaultAsync(x => x.Id == p.EmployeeId, ct);
            if (p is null || e is null) return Result<bool>.Fail("البصمة غير موجودة");
            if (e.UserId is { } own && own == user.UserId) return Result<bool>.Fail("لا تراجع بصمتك بنفسك");
            if (!Enum.TryParse<PunchDecision>(r.Decision, true, out var decision) || !Enum.IsDefined(decision)) return Result<bool>.Fail("القرار غير صالح");
            var note = CoreGuards.CleanOrNull(r.Note);
            if (note is null && (decision == PunchDecision.Rejected || p.Decision is not null)) return Result<bool>.Fail("السبب مطلوب");
            if (note?.Length > 1000) return Result<bool>.Fail("السبب أطول من 1000 حرف");
            var local = HrCommon.ToLocal(p.PunchedAt);
            if ((await ClosedMonthsAsync(db, ct)).Contains((local.Year, local.Month))) return Result<bool>.Fail("الشهر مقفل");
            if (p.Decision == decision) return Result<bool>.Fail("هذا هو القرار المسجّل");

            var before = p.Decision;
            p.Decision = decision;
            p.DecisionNote = note;
            p.DecidedBy = user.UserId;
            p.DecidedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            if (decision == PunchDecision.Rejected || before == PunchDecision.Rejected) await RematchAsync(db, p.EmployeeId, p.PunchedAt, ct);
            // Accepted, nothing changes for the employee, unless it had been refused.
            if (e.UserId is { } uid && (decision == PunchDecision.Rejected || before == PunchDecision.Rejected))
                HrCommon.Notify(db, uid, decision == PunchDecision.Rejected ? "لم تُقبل بصمتك" : "قُبلت بصمتك", $"{local:yyyy-MM-dd HH:mm}. السبب: {note}", "AttendancePunch", p.Id);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(decision.ToString(), "AttendancePunch", p.Id, $"{e.FullName} {local:yyyy-MM-dd HH:mm}", before?.ToString(), $"{decision}: {note}", ct);
            return Result<bool>.Ok(true);
        }, x => x.Succeeded, ct);

    public async Task<Result<IReadOnlyList<RefusedPunchDto>>> RefusedAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from || to.DayNumber - from.DayNumber >= MaxReviewDays) return Result<IReadOnlyList<RefusedPunchDto>>.Fail($"الفترة غير صالحة (حتى {MaxReviewDays} يوماً)");
        var (start, end) = (HrCommon.ToUtc(from.ToDateTime(TimeOnly.MinValue)), HrCommon.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        var staff = await EmployeeService.ScopedQueryAsync(db, scope, ct);
        var rows = await (from x in db.RefusedPunches.AsNoTracking()
                          join e in staff on x.EmployeeId equals e.Id
                          where x.AttemptedAt >= start && x.AttemptedAt < end
                          orderby x.AttemptedAt descending
                          select new { x, e.EmployeeNumber, e.FullName }).Take(1000).ToListAsync(ct);
        var ids = rows.Select(r => r.x.SiteId).OfType<long>().Distinct().ToList();
        var sites = await db.Sites.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        return Result<IReadOnlyList<RefusedPunchDto>>.Ok(rows.Select(r => new RefusedPunchDto(r.x.Id, r.x.EmployeeId, r.EmployeeNumber, r.FullName,
            r.x.AttemptedAt, r.x.Reason.ToString(), r.x.SiteId is { } s ? sites.GetValueOrDefault(s) : null, r.x.DistanceMeters, r.x.AccuracyMeters, r.x.DeviceInfo)).ToList());
    }

    /// <summary>
    /// Where the employee may punch today: the site of their roster today or yesterday (a night shift ends the next
    /// morning), where they are seconded, and their own site. Interim until the Authority says otherwise.
    /// </summary>
    private async Task<List<Site>> PunchSitesAsync(Employee me, HrCommon.Settings settings, CancellationToken ct)
    {
        var today = HrCommon.TodayLocal();
        var ids = await db.ShiftAssignments.AsNoTracking()
            .Where(a => a.EmployeeId == me.Id && (a.Date == today || a.Date == today.AddDays(-1)) && a.Kind == RosterCellKind.Shift && a.SiteId != null)
            .Select(a => a.SiteId!.Value).ToListAsync(ct);
        if ((await Secondments.LoadAsync(db, today, today, ct)).On(me.Id, today) is { } away) ids.Add(away.SiteId);
        if (me.SiteId is { } home) ids.Add(home);
        ids = ids.Distinct().ToList();
        return await db.Sites.AsNoTracking().Where(s => ids.Contains(s.Id) && s.IsActive).OrderBy(s => s.Name).ToListAsync(ct);
    }

    private async Task<IReadOnlyList<MyPunchDto>> TodaysPunchesAsync(long employeeId, PunchDay read, DateTime since, CancellationToken ct)
    {
        var from = HrCommon.ToUtc(since);   // a night shift began yesterday
        var rows = await db.AttendancePunches.AsNoTracking().Where(p => p.EmployeeId == employeeId && p.PunchedAt >= from)
            .OrderBy(p => p.PunchedAt).ToListAsync(ct);
        var sites = await SiteNamesAsync(rows, ct);
        var kinds = read.Punches.ToDictionary(p => p.Mark.Id);
        return rows.Select(p => PunchDto(p, sites, kinds.GetValueOrDefault(p.Id))).ToList();
    }

    /// <summary>The month's departures against each type that has a limit: the time really out where the punches show it, what was
    /// asked for otherwise. Time out that nobody asked for goes with the first of the types.</summary>
    /// <param name="asking">A request being written or decided, which the caller counts itself: the time out it is for is not counted again.</param>
    internal static async Task<IReadOnlyList<DepartureUsageDto>> DepartureUsageAsync(AppDbContext db, Employee employee, int year, int month, CancellationToken ct,
        long? exclude = null, LeaveRequest? asking = null)
    {
        var types = (await db.LeaveTypes.AsNoTracking().Where(t => t.IsActive && t.Kind == LeaveKind.Departure && t.MonthlyLimitHours != null).OrderBy(t => t.Name).ToListAsync(ct))
            .Where(t => t.AppliesTo(employee.Category)).ToList();
        if (types.Count == 0) return [];
        var (first, last) = ShiftService.MonthRange(year, month);
        var requests = await db.LeaveRequests.AsNoTracking().Where(l => l.EmployeeId == employee.Id && l.LeaveType.Kind == LeaveKind.Departure && l.Id != (exclude ?? 0)
            && l.FromDate >= first && l.FromDate <= last && (l.Status == LeaveRequestStatus.Approved || l.Status == LeaveRequestStatus.Submitted))
            .Select(l => new { l.Id, l.LeaveTypeId, l.Status, l.Quantity }).ToListAsync(ct);
        var ctx = await ContextAsync(db, [employee.Id], first, last, ct);
        var now = HrCommon.ToLocal(DateTime.UtcNow);
        var today = DateOnly.FromDateTime(now);
        // Out already, and asked for since: until it is decided the hour stands with the pending ones, once (QA 19/12).
        var waiting = await db.LeaveRequests.AsNoTracking().Where(l => l.EmployeeId == employee.Id && l.LeaveType.Kind == LeaveKind.Departure && l.Id != (exclude ?? 0)
            && l.FromDate >= first && l.FromDate <= last.AddDays(1) && l.Status == LeaveRequestStatus.Submitted).ToListAsync(ct);
        if (asking is not null) waiting.Add(asking);
        var taken = new Dictionary<long, int>();
        var unasked = 0;
        for (var d = first; d <= last && d <= today; d = d.AddDays(1))
        {
            var expected = ctx.Expect(employee.Id, d);
            var window = DayContext.Window(expected, d);
            foreach (var s in ctx.Read(employee.Id, d, expected, now).Departures)
            {
                if (s.RequestId is { } id) { taken[id] = taken.GetValueOrDefault(id) + s.Minutes; continue; }
                var until = s.From.AddMinutes(s.Minutes);
                var asked = waiting.Select(l => Place(l, d, window)).OfType<(DateTime From, DateTime To)>()
                    .Sum(x => Math.Max(0, ((x.To < until ? x.To : until) - (x.From > s.From ? x.From : s.From)).TotalMinutes));
                unasked += Math.Max(0, s.Minutes - (int)asked);
            }
        }
        static decimal Hours(int minutes) => Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);
        return types.Select((t, i) => new DepartureUsageDto(t.Id, t.Name, year, month, t.MonthlyLimitHours!.Value,
            requests.Where(r => r.LeaveTypeId == t.Id && r.Status == LeaveRequestStatus.Approved).Sum(r => taken.TryGetValue(r.Id, out var m) ? Hours(m) : r.Quantity),
            requests.Where(r => r.LeaveTypeId == t.Id && r.Status == LeaveRequestStatus.Submitted).Sum(r => r.Quantity), i == 0 ? Hours(unasked) : 0)).ToList();
    }

    /// <summary>The sites punched at, by id. A site removed since keeps its name on the punches taken there.</summary>
    private async Task<Dictionary<long, string>> SiteNamesAsync(IEnumerable<AttendancePunch> punches, CancellationToken ct)
    {
        var ids = punches.Select(p => p.SiteId).OfType<long>().Distinct().ToList();
        return ids.Count == 0 ? [] : await db.Sites.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
    }

    private static MyPunchDto PunchDto(AttendancePunch p, IReadOnlyDictionary<long, string> sites, PunchRead? read) =>
        new(p.PunchedAt, p.Source.ToString(), p.SiteId is { } s ? sites.GetValueOrDefault(s) : null, p.DistanceMeters,
            p.Decision == PunchDecision.Rejected, p.Decision == PunchDecision.Rejected ? p.DecisionNote : null,
            (read?.Kind ?? p.Kind)?.ToString(), read?.Inferred ?? false, read?.Counted ?? true);

    private async Task<IReadOnlyList<AttendanceDayDto>> DaysAsync(IReadOnlyList<Employee> employees, DateOnly from, DateOnly to, CancellationToken ct,
        Func<DateOnly, bool>? planned = null, bool withPunches = false)
    {
        var today = HrCommon.TodayLocal();
        var ids = employees.Select(e => e.Id).ToList();
        var ctx = await ContextAsync(db, ids, from, to, ct);
        if (planned is not null) foreach (var cell in ctx.Cells.Keys.Where(k => k.Item2 > today && !planned(k.Item2)).ToList()) ctx.Cells.Remove(cell);
        var exceptions = (await db.AttendanceExceptions.AsNoTracking()
            .Where(x => ids.Contains(x.EmployeeId) && x.Date >= from && x.Date <= to).ToListAsync(ct));
        var names = employees.ToDictionary(e => e.Id, e => e.FullName);
        var sites = withPunches ? await SiteNamesAsync(ctx.Punches.SelectMany(g => g), ct) : [];
        var now = HrCommon.ToLocal(DateTime.UtcNow);
        var result = new List<AttendanceDayDto>();
        foreach (var e in employees)
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var exp = ctx.Expect(e.Id, d);
            var window = DayContext.Window(exp, d);
            var read = ctx.Read(e.Id, d, exp, now);
            var kinds = read.Punches.ToDictionary(p => p.Mark.Id);
            var asked = ctx.Departures(e.Id, d, window).ToDictionary(x => x.Request.Id, x => x.Request);
            var dayStart = window?.StartLocal - AttendanceClassifier.EarlyWindow ?? d.ToDateTime(TimeOnly.MinValue);
            var dayEnd = window?.EndLocal + AttendanceClassifier.LateWindow ?? d.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var taken = ctx.Punches[e.Id].Select(p => (Local: HrCommon.ToLocal(p.PunchedAt), p.Source, Row: p))
                .Where(p => p.Local >= dayStart && p.Local < dayEnd).OrderBy(p => p.Local).ToList();
            var punches = taken.Where(p => p.Row.Decision != PunchDecision.Rejected).ToList();
            var mine = exceptions.Where(x => x.EmployeeId == e.Id && x.Date == d).Select(x => ExceptionDto(x, names)).ToList();
            var state = exp.State == "Shift"
                ? d > today ? "Planned" : mine.Any(x => x.Status == nameof(AttendanceExceptionStatus.Pending)) ? "Exception" : punches.Count > 0 ? "Present" : "Unprocessed"
                : exp.State;
            result.Add(new AttendanceDayDto(e.Id, e.EmployeeNumber, e.FullName, d, exp.Shift?.Name,
                punches.Count > 0 ? punches[0].Local.ToString("HH:mm") : null,
                punches.Count > 1 ? punches[^1].Local.ToString("HH:mm") : null,
                punches.Select(p => p.Source.ToString()).Distinct().ToList(), state, mine,
                withPunches ? taken.Select(p => PunchDto(p.Row, sites, kinds.GetValueOrDefault(p.Row.Id))).ToList() : null,
                read.Departures.Count == 0 ? null : read.Departures.Select(s => new DepartureSpanDto(s.From.ToString("HH:mm"), s.To?.ToString("HH:mm"), s.Minutes, s.Approved, s.Over,
                    s.RequestId is { } q ? asked.GetValueOrDefault(q)?.Number : null, s.RequestId is { } r ? asked.GetValueOrDefault(r)?.LeaveType.Name : null, s.Inferred, s.Open)).ToList(),
                read.AwaySince?.ToString("HH:mm")));
        }
        return result;
    }

    public async Task<IReadOnlyList<AttendanceExceptionDto>> ExceptionsAsync(string? status, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var ids = (await EmployeeService.ScopedQueryAsync(db, scope, ct)).Select(e => e.Id);
        var q = db.AttendanceExceptions.AsNoTracking().Where(x => ids.Contains(x.EmployeeId));
        if (Enum.TryParse<AttendanceExceptionStatus>(status, true, out var st)) q = q.Where(x => x.Status == st);
        if (from is { } f) q = q.Where(x => x.Date >= f);
        if (to is { } t) q = q.Where(x => x.Date <= t);
        var rows = await q.OrderByDescending(x => x.Date).ThenBy(x => x.EmployeeId).Take(1000).ToListAsync(ct);
        var names = await HrCommon.NamesAsync(db, rows.Select(x => x.EmployeeId), ct);
        return rows.Select(x => ExceptionDto(x, names)).ToList();
    }

    private static AttendanceExceptionDto ExceptionDto(AttendanceException x, IReadOnlyDictionary<long, string> names) =>
        new(x.Id, x.EmployeeId, names.GetValueOrDefault(x.EmployeeId) ?? string.Empty, x.Date, x.Kind.ToString(), x.Minutes,
            x.Status.ToString(), x.Resolution?.ToString(), x.ResolutionNote, x.ResolvedAt);

    // ---- resolution & close ----

    public async Task<Result<AttendanceExceptionDto>> ResolveAsync(long id, ResolveExceptionRequest r, CancellationToken ct = default)
    {
        // Scope check first: composing the no-tracking scope query into this one would make x untracked.
        var x = await db.AttendanceExceptions.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (x is null || !await (await EmployeeService.ScopedQueryAsync(db, scope, ct)).AnyAsync(e => e.Id == x.EmployeeId, ct))
            return Result<AttendanceExceptionDto>.Fail("الاستثناء غير موجود");
        if (x.Status != AttendanceExceptionStatus.Pending) return Result<AttendanceExceptionDto>.Fail("عولج الاستثناء مسبقاً");
        if ((await ClosedMonthsAsync(db, ct)).Contains((x.Date.Year, x.Date.Month))) return Result<AttendanceExceptionDto>.Fail("الشهر مقفل");
        if (!Enum.TryParse<AttendanceResolution>(r.Resolution, true, out var resolution) || !Enum.IsDefined(resolution))
            return Result<AttendanceExceptionDto>.Fail("قرار المعالجة غير صالح");
        var note = CoreGuards.Clean(r.Note);
        if (note.Length is 0 or > 1000) return Result<AttendanceExceptionDto>.Fail("مبرر القرار مطلوب ولا يتجاوز 1000 حرف");

        switch (resolution)
        {
            case AttendanceResolution.DeductLeave:
            {
                // Only a whole absent day converts to leave: the minute-to-day ratio is not a documented rule.
                if (x.Kind != AttendanceExceptionKind.Absent) return Result<AttendanceExceptionDto>.Fail("الخصم من الإجازات للغياب الكامل فقط");
                var settings = await HrCommon.SettingsAsync(db, ct);
                if (settings.AbsenceLeaveTypeId is not { } typeId)
                    return Result<AttendanceExceptionDto>.Fail("حدّد نوع الإجازة المخصوم منه في إعدادات الدوام");
                db.LeaveBalanceMovements.Add(LeaveService.Movement(x.EmployeeId, typeId, x.Date.Year, -1, LeaveMovementKind.Attendance,
                    "AttendanceException", x.Id, note));
                break;
            }
            case AttendanceResolution.PunchCorrected:
            {
                if (!HrCommon.TryTime(r.CorrectionTime, out var time)) return Result<AttendanceExceptionDto>.Fail("وقت البصمة المصحّحة مطلوب");
                db.AttendancePunches.Add(new AttendancePunch
                {
                    EmployeeId = x.EmployeeId, PunchedAt = HrCommon.ToUtc(x.Date.ToDateTime(time)),
                    Source = PunchSource.Correction, Note = note,
                });
                break;
            }
        }
        x.Status = AttendanceExceptionStatus.Resolved;
        x.Resolution = resolution;
        x.ResolutionNote = note;
        x.ResolvedBy = user.UserId;
        x.ResolvedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Resolved", "AttendanceException", x.Id, $"{x.Kind} {x.Date:yyyy-MM-dd}",
            newValues: $"{resolution}: {note}", ct: ct);
        var names = await HrCommon.NamesAsync(db, [x.EmployeeId], ct);
        return Result<AttendanceExceptionDto>.Ok(ExceptionDto(x, names));
    }

    public async Task<AttendancePeriodDto> PeriodAsync(int year, int month, CancellationToken ct = default)
    {
        var p = await db.AttendancePeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Year == year && x.Month == month, ct);
        var (first, last) = ShiftService.MonthRange(Math.Clamp(year, 2000, 2100), Math.Clamp(month, 1, 12));
        var pending = await db.AttendanceExceptions.CountAsync(x => x.Status == AttendanceExceptionStatus.Pending && x.Date >= first && x.Date <= last, ct);
        return new AttendancePeriodDto(year, month, p is not null, p?.ClosedAt, pending);
    }

    public async Task<Result<AttendancePeriodDto>> CloseAsync(int year, int month, CancellationToken ct = default)
    {
        if (!ShiftService.ValidMonth(year, month)) return Result<AttendancePeriodDto>.Fail("الشهر غير صالح");
        var (_, last) = ShiftService.MonthRange(year, month);
        if (last >= HrCommon.TodayLocal()) return Result<AttendancePeriodDto>.Fail("لا يُقفل شهر قبل انتهائه");
        var current = await PeriodAsync(year, month, ct);
        if (current.IsClosed) return Result<AttendancePeriodDto>.Fail("الشهر مقفل مسبقاً");
        if (current.PendingExceptions > 0)
            return Result<AttendancePeriodDto>.Fail($"عالج الاستثناءات المعلّقة أولاً ({current.PendingExceptions})");
        db.AttendancePeriods.Add(new AttendancePeriod { Year = year, Month = month, ClosedAt = DateTime.UtcNow, ClosedBy = user.UserId });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Closed", "AttendancePeriod", year * 100 + month, $"{year}-{month:00}", ct: ct);
        return Result<AttendancePeriodDto>.Ok(await PeriodAsync(year, month, ct));
    }

    internal static async Task<HashSet<(int, int)>> ClosedMonthsAsync(AppDbContext db, CancellationToken ct) =>
        (await db.AttendancePeriods.AsNoTracking().Select(p => new { p.Year, p.Month }).ToListAsync(ct))
        .Select(p => (p.Year, p.Month)).ToHashSet();
}
