using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Finance;
using Archiving.Application.Features.Taxi;
using Archiving.Domain.Finance;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Taxi;

/// <summary>Shared reads and rules for the taxi services.</summary>
internal static class TaxiCommon
{
    public const string Entity = "DeparturePermit", ReportEntity = "TaxiReport";
    /// <summary>How its receipts name a permit at the cash desk.</summary>
    public const string SourceType = "taxi.permit";

    public const string NotFound = "الإذن غير موجود";
    public const string AdminRefusal = "مدير النظام يدير الصلاحيات ولا ينفّذ حركات تشغيلية";
    public const string DepartedRefusal = "غادرت المركبة بهذا الإذن، فلا يُلغى";
    public static string WaitingRefusal(string number) =>
        $"لا يمكن إصدار إذن جديد: لهذه السيارة إذن مدفوع لم تغادر به ({number}). تغادر به، أو اطلب من مشرف المناوبة إلغاءه إن كان خاطئاً";

    /// <summary>Holds one permit until the transaction ends, so it cannot be let out and cancelled at the same moment.
    /// Whoever takes it reads the permit afterwards.</summary>
    public static Task LockAsync(AppDbContext db, long permitId, CancellationToken ct) => db.LockAsync($"taxi.permit:{permitId}", ct);

    public static DateTime StartOfTodayUtc() => HrCommon.ToUtc(HrCommon.TodayLocal().ToDateTime(TimeOnly.MinValue));

    /// <summary>
    /// The permits a supervisor or an accountant reads, with their amounts: every site for who sees every shift, otherwise
    /// the site they work at today. Never the reader's own, whatever roles they hold: added up they would say what
    /// their till should hold (standards §8.3).
    /// </summary>
    public static async Task<IQueryable<DeparturePermit>> VisibleAsync(AppDbContext db, IAccessScope scope, ICurrentUser user, CancellationToken ct)
    {
        var query = db.DeparturePermits.AsNoTracking();
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is not null) query = query.Where(p => p.IssuedByEmployeeId != me.Id);
        if (await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct)) return query;
        var site = me is null ? null : await FinanceCommon.SiteTodayAsync(db, me, ct);
        return query.Where(p => p.SiteId == site);
    }

    /// <param name="voidable">The receipts this reader may still void; null = this reader cancels nothing here.</param>
    public static async Task<IReadOnlyList<PermitDto>> ToDtosAsync(AppDbContext db, IReadOnlyList<DeparturePermit> rows,
        ISensitiveDataProtector protector, IReadOnlySet<long>? voidable, CancellationToken ct)
    {
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        var names = await HrCommon.NamesAsync(db, rows.Select(p => p.IssuedByEmployeeId).Concat(rows.Select(p => p.GateEmployeeId).OfType<long>()), ct);
        var users = await FinanceCommon.UserNamesAsync(db, rows.Select(p => p.CancelledBy), ct);
        var today = StartOfTodayUtc();
        var list = new List<PermitDto>(rows.Count);
        foreach (var p in rows)
            list.Add(new PermitDto(p.Id, p.Number ?? "", sites.GetValueOrDefault(p.SiteId, "—"), p.DriverName, p.DriverPermitNumber, p.PlateNumber,
                p.MobileEnc is { } m ? ISensitiveDataProtector.Mask(await protector.UnprotectAsync(m, ct)) : null,
                p.Kind.ToString(), p.PassengerCount, p.Movement.ToString(), p.Amount, p.Method.ToString(), p.Status.ToString(),
                names.GetValueOrDefault(p.IssuedByEmployeeId, "—"), p.IssuedAt, p.GateEmployeeId is { } g ? names.GetValueOrDefault(g, "—") : null,
                p.DepartedAt, p.GatePassengerCount, p.CancelledBy is { } c ? users.GetValueOrDefault(c) : null, p.CancelledAt, p.CancelReason,
                Permits.IsLate(p.Status, p.IssuedAt, today),
                p.Status == PermitStatus.Issued && p.ReceiptId is { } r && voidable?.Contains(r) == true));
        return list;
    }

    // What the printed papers call things. A fee's name is the same in the screens (fin.fee), so the gate matches the paper by it.

    public static string Name(FeeKind kind) => kind switch
    {
        FeeKind.TaxiSevenSeat => "عمومي 7 ركاب (المحافظات)",
        FeeKind.TaxiFourSeatOutside => "عمومي 4 ركاب خارجي (المحافظات)",
        FeeKind.TaxiFourSeatInside => "عمومي 4 ركاب داخلي (أريحا)",
        FeeKind.Bus => "حافلة (المحافظات)",
        _ => kind.ToString(),
    };

    public static string Name(TaxiMovement movement) => movement switch
    {
        TaxiMovement.Internal => "نقل داخلي",
        TaxiMovement.Remaining => "باقي حمل",
        TaxiMovement.Private => "تكسي خاص",
        TaxiMovement.FullLoad => "تسكير حمل",
        _ => movement.ToString(),
    };

    public static string Name(PermitStatus status) => status switch
    {
        PermitStatus.Issued => "بانتظار البوابة",
        PermitStatus.Departed => "غادرت",
        PermitStatus.Cancelled => "ملغى",
        _ => status.ToString(),
    };

    public static string Name(PaymentMethod method) => method == PaymentMethod.Cash ? "نقداً" : "بطاقة";
}

/// <summary>What happens to a permit when its receipt is voided, from the receipts screen or from the permit's own: it is
/// cancelled with it, or the void is refused because the vehicle has already left.</summary>
public sealed class PermitReceiptSource(AppDbContext db, ICurrentUser user, IAuditWriter audit) : IReceiptSource
{
    public string SourceType => TaxiCommon.SourceType;

    public async Task<IReadOnlySet<long>> SettledAsync(IReadOnlyCollection<long> sourceIds, CancellationToken ct = default) =>
        (await db.DeparturePermits.AsNoTracking().Where(p => sourceIds.Contains(p.Id) && p.Status == PermitStatus.Departed)
            .Select(p => p.Id).ToListAsync(ct)).ToHashSet();

    public async Task<string?> OnVoidingAsync(long sourceId, string reason, CancellationToken ct = default)
    {
        await TaxiCommon.LockAsync(db, sourceId, ct);
        var p = await db.DeparturePermits.FirstOrDefaultAsync(x => x.Id == sourceId, ct);
        if (p is null || p.Status == PermitStatus.Cancelled) return null;
        if (p.Status == PermitStatus.Departed) return TaxiCommon.DepartedRefusal;
        (p.Status, p.CancelledAt, p.CancelledBy, p.CancelReason) = (PermitStatus.Cancelled, DateTime.UtcNow, user.UserId, reason);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Cancelled", TaxiCommon.Entity, p.Id, p.Number, newValues: reason, ct: ct);
        return null;
    }
}
