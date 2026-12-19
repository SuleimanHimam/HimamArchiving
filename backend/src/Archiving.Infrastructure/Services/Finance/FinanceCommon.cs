using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Finance;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Finance;

/// <summary>Shared reads and rules for the cash desk services.</summary>
internal static class FinanceCommon
{
    /// <summary>Numbering template keys (seeded in DbSeeder; editable from Settings → Numbering).</summary>
    public const string ShiftNumbering = "CashShift", ReceiptNumbering = "CashReceipt", DepositNumbering = "BankDeposit";

    public const string ShiftEntity = "CashShift", ReceiptEntity = "Receipt", DepositEntity = "BankDeposit", TariffEntity = "Tariff";

    /// <summary>Sees every shift with its figures: the accountant.</summary>
    public const string SeesShifts = "FinShifts.View";
    public const string ApprovesShifts = "FinShifts.Approve";

    public const string AdminRefusal = "مدير النظام يدير الصلاحيات ولا يعتمد حركات مالية";
    public const string NoEmployee = "حسابك غير مرتبط بسجل موظف على رأس عمله";

    /// <summary>
    /// Holds one shift until the transaction ends. Everything that adds money to a shift or changes its status takes it
    /// first and reads the shift afterwards, so no receipt lands in a shift while it is being closed or counted.
    /// </summary>
    public static Task LockShiftAsync(AppDbContext db, long shiftId, CancellationToken ct) => db.LockAsync($"fin.shift:{shiftId}", ct);

    /// <summary>The caller's employee record, while in service.</summary>
    public static async Task<Employee?> CashierAsync(AppDbContext db, ICurrentUser user, CancellationToken ct) =>
        await HrCommon.CurrentEmployeeAsync(db, user, ct) is { Status: EmployeeStatus.Active } e ? e : null;

    /// <summary>Where the employee works today: a secondment first, then the home site.</summary>
    public static async Task<long?> SiteTodayAsync(AppDbContext db, Employee e, CancellationToken ct)
    {
        var today = HrCommon.TodayLocal();
        return (await Secondments.LoadAsync(db, today, today, ct)).SiteOn(e, today);
    }

    public static async Task<Dictionary<long, string>> SiteNamesAsync(AppDbContext db, CancellationToken ct) =>
        await db.Sites.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);

    public static async Task<Dictionary<long, string>> UserNamesAsync(AppDbContext db, IEnumerable<long?> ids, CancellationToken ct)
    {
        var list = ids.OfType<long>().Distinct().ToList();
        return list.Count == 0 ? [] : await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    public static async Task<string> NumberAsync(INumberingService numbering, string key, string what, CancellationToken ct) =>
        await numbering.GenerateNumberAsync(key, ct: ct) ?? throw new DomainException($"قالب ترقيم {what} غير معرّف ({key})");

    /// <summary>A reason somebody has to give: trimmed, or null when it is missing or too long.</summary>
    public static string? Reason(string? text) => CoreGuards.Clean(text) is { Length: > 0 and <= 1000 } reason ? reason : null;

    /// <summary>The UTC bounds of a span of Palestine days.</summary>
    public static (DateTime? From, DateTime? Until) Bounds(DateOnly? from, DateOnly? to) =>
        (from is { } f ? HrCommon.ToUtc(f.ToDateTime(TimeOnly.MinValue)) : null,
         to is { } t ? HrCommon.ToUtc(t.AddDays(1).ToDateTime(TimeOnly.MinValue)) : null);

    public static bool TryStream(string? value, out RevenueStream stream) =>
        Enum.TryParse(value, ignoreCase: true, out stream) && Enum.IsDefined(stream);

    /// <summary>Tells whoever approves shifts, by role or personal grant, but not the system administrator and not <paramref name="exceptUserId"/>.</summary>
    public static async Task NotifyAccountantsAsync(AppDbContext db, long? exceptUserId, string title, string body, string entityType, long entityId, CancellationToken ct)
    {
        var accountants = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.Id != exceptUserId
                && !db.UserRoles.Any(ur => ur.UserId == u.Id && ur.Role.Name == "System Administrator")
                && (db.UserRoles.Any(ur => ur.UserId == u.Id && db.RolePermissions.Any(rp => rp.RoleId == ur.RoleId && rp.Permission.Code == ApprovesShifts))
                    || db.UserPermissionGrants.Any(g => g.UserId == u.Id && db.Permissions.Any(x => x.Id == g.PermissionId && x.Code == ApprovesShifts))))
            .Select(u => u.Id).ToListAsync(ct);
        foreach (var id in accountants) HrCommon.Notify(db, id, title, body, entityType, entityId);
    }
}
