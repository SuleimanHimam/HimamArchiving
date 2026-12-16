using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>Tells an employee who is past the time they asked for, and has not punched their return; and the direct manager of one who
/// left without asking. Once for each departure, by phone or device.</summary>
internal static class DepartureReminder
{
    private const string Title = "لم تُسجَّل عودتك من المغادرة", Unasked = "مغادرة دون طلب";
    /// <summary>The request is sent after the punch, so it is given the time to come.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(10);

    /// <returns>How many were told.</returns>
    public static async Task<int> NotifyAsync(AppDbContext db, DateTime utcNow, CancellationToken ct) =>
        await AwayAsync(db, utcNow, ct) + await UnaskedAsync(db, utcNow, ct);

    private static async Task<int> UnaskedAsync(AppDbContext db, DateTime utcNow, CancellationToken ct)
    {
        var (since, until) = (utcNow.AddDays(-1), utcNow - Wait);
        var left = await db.AttendancePunches.AsNoTracking().Where(p => p.Kind == PunchKind.Departure && p.PunchedAt >= since && p.PunchedAt <= until && p.Decision != PunchDecision.Rejected
            && !db.Notifications.Any(n => n.EntityType == "AttendancePunch" && n.EntityId == p.Id && n.Title == Unasked))
            .Join(db.Employees.AsNoTracking(), p => p.EmployeeId, e => e.Id, (p, e) => new { p.Id, p.EmployeeId, p.PunchedAt, p.Note, e.FullName }).ToListAsync(ct);
        var sent = 0;
        foreach (var p in left)
        {
            var at = HrCommon.ToLocal(p.PunchedAt);
            var (day, time) = (DateOnly.FromDateTime(at), TimeOnly.FromDateTime(at));
            // In a night shift it may have been asked for on the date the shift began.
            if (await db.LeaveRequests.AnyAsync(l => l.EmployeeId == p.EmployeeId && (l.FromDate == day || l.FromDate == day.AddDays(-1)) && l.LeaveType.Kind == LeaveKind.Departure && l.ToTime > time
                && (l.Status == LeaveRequestStatus.Approved || l.Status == LeaveRequestStatus.Submitted), ct)) continue;
            if (await HrCalendarService.ResolveDirectManagerAsync(db, p.EmployeeId, ct) is not { } managerId
                || await db.Employees.Where(e => e.Id == managerId).Select(e => e.UserId).FirstOrDefaultAsync(ct) is not { } login) continue;
            HrCommon.Notify(db, login, Unasked, $"خرج {p.FullName} لمغادرة يوم {day:yyyy-MM-dd} الساعة {time:HH:mm} دون طلب.{(p.Note is null ? "" : $" السبب: {p.Note}")}", "AttendancePunch", p.Id);
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }

    private static async Task<int> AwayAsync(AppDbContext db, DateTime utcNow, CancellationToken ct)
    {
        var now = HrCommon.ToLocal(utcNow);
        var today = DateOnly.FromDateTime(now);
        var time = TimeOnly.FromDateTime(now);
        var start = HrCommon.ToUtc(today.ToDateTime(TimeOnly.MinValue));
        // Those whose last punch today is the way out.
        var away = await db.AttendancePunches.AsNoTracking().Where(p => p.PunchedAt >= start && p.PunchedAt <= utcNow && p.Kind == PunchKind.Departure && p.Decision != PunchDecision.Rejected
                && !db.AttendancePunches.Any(x => x.EmployeeId == p.EmployeeId && x.PunchedAt > p.PunchedAt && x.PunchedAt <= utcNow && x.Decision != PunchDecision.Rejected))
            .Select(p => new { p.Id, p.EmployeeId, p.PunchedAt }).ToListAsync(ct);
        if (away.Count == 0) return 0;
        var ids = away.Select(a => a.EmployeeId).ToList();
        var punches = away.Select(a => a.Id).ToList();
        var due = (await db.LeaveRequests.AsNoTracking().Where(l => ids.Contains(l.EmployeeId) && l.FromDate == today && l.LeaveType.Kind == LeaveKind.Departure
                && l.ToTime != null && (l.Status == LeaveRequestStatus.Approved || l.Status == LeaveRequestStatus.Submitted)).Select(l => new { l.EmployeeId, l.ToTime }).ToListAsync(ct))
            .ToLookup(l => l.EmployeeId, l => l.ToTime!.Value);
        var logins = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.UserId != null).ToDictionaryAsync(e => e.Id, e => e.UserId!.Value, ct);
        var told = (await db.Notifications.AsNoTracking().Where(n => n.EntityType == "AttendancePunch" && n.Title == Title && punches.Contains(n.EntityId!.Value))
            .Select(n => n.EntityId!.Value).ToListAsync(ct)).ToHashSet();
        var sent = 0;
        foreach (var a in away)
        {
            var left = TimeOnly.FromDateTime(HrCommon.ToLocal(a.PunchedAt));
            // The request this departure was for: the first that was not over when they left.
            var until = due[a.EmployeeId].Where(t => t > left).Order().Select(t => (TimeOnly?)t).FirstOrDefault();
            if (until is not { } back || time < back.AddMinutes(10) || back > TimeOnly.MaxValue.AddMinutes(-10) || told.Contains(a.Id) || !logins.TryGetValue(a.EmployeeId, out var login)) continue;
            HrCommon.Notify(db, login, Title, $"خرجت الساعة {left:HH:mm} لمغادرة حتى {back:HH:mm}. سجّل عودتك، أو اطلب تصحيح بصمة إن عدت ونسيت التسجيل.", "AttendancePunch", a.Id);
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}
