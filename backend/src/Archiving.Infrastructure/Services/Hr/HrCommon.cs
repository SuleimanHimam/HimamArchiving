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
        ApproverAbsenceMode ApproverAbsence, bool LeaveInMail);

    public static async Task<Settings> SettingsAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await db.HrSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        return new Settings(
            WorkCalendar.ParseWeekend(rows.GetValueOrDefault(HrSettingKeys.WeekendDays)),
            long.TryParse(rows.GetValueOrDefault(HrSettingKeys.DefaultShiftTypeId), out var s) ? s : null,
            long.TryParse(rows.GetValueOrDefault(HrSettingKeys.AbsenceLeaveTypeId), out var l) ? l : null,
            // Unset or unreadable: the interim default.
            Enum.TryParse<ApproverAbsenceMode>(rows.GetValueOrDefault(HrSettingKeys.ApproverAbsence), out var m) && Enum.IsDefined(m)
                ? m : ApproverAbsenceMode.SubstituteThenUp,
            rows.GetValueOrDefault(HrSettingKeys.LeaveInMail) != "false");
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
