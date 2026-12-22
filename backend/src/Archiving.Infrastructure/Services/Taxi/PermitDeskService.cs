using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Application.Features.Taxi;
using Archiving.Domain.Finance;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Taxi;

/// <summary>
/// The yard: fills in the permit, collects its fee and prints it. The permit and its receipt are one transaction, so there
/// is never one without the other. Whoever issues it holds the taxi shift the money goes into.
/// </summary>
public sealed class PermitDeskService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, ICashDesk cashDesk,
    ISensitiveDataProtector protector) : IPermitDeskService
{
    private const string Stream = nameof(RevenueStream.Taxi);

    public async Task<PermitDeskDto> DeskAsync(CancellationToken ct = default)
    {
        var till = await cashDesk.OpenTillAsync(Stream, ct);
        var prices = new List<PermitPriceDto>();
        foreach (var kind in Fees.Departures)
            prices.Add(new PermitPriceDto(kind.ToString(), await cashDesk.PriceAsync(kind.ToString(), HrCommon.TodayLocal(), ct)));
        return new PermitDeskDto(till?.Number, till?.SiteName, prices);
    }

    public async Task<KnownVehicleDto?> VehicleAsync(string plate, CancellationToken ct = default)
    {
        var key = Permits.PlateKey(plate);
        if (key.Length == 0 || await cashDesk.OpenTillAsync(Stream, ct) is not { } till) return null;
        var here = db.DeparturePermits.AsNoTracking().Where(p => p.SiteId == till.SiteId && p.PlateKey == key && p.Status != PermitStatus.Cancelled);
        if (await here.OrderByDescending(p => p.Id).FirstOrDefaultAsync(ct) is not { } last) return null;
        var waiting = await Waiting(till.SiteId, key).Select(p => p.Number).FirstOrDefaultAsync(ct);
        return new KnownVehicleDto(last.DriverName, last.DriverPermitNumber, last.Kind.ToString(), waiting);
    }

    public async Task<IReadOnlyList<MyPermitDto>> MineAsync(CancellationToken ct = default)
    {
        if (await cashDesk.OpenTillAsync(Stream, ct) is not { } till || await HrCommon.CurrentEmployeeAsync(db, user, ct) is not { } me) return [];
        var rows = await db.DeparturePermits.AsNoTracking().Where(p => p.IssuedByEmployeeId == me.Id && p.IssuedAt >= till.OpenedAt)
            .OrderByDescending(p => p.Id).ToListAsync(ct);
        return rows.Select(ToMine).ToList();
    }

    public async Task<Result<MyPermitDto>> IssueAsync(IssuePermitRequest r, CancellationToken ct = default)
    {
        var (permitNumber, driver, plate) = (CoreGuards.Clean(r.DriverPermitNumber), CoreGuards.Clean(r.DriverName), CoreGuards.Clean(r.PlateNumber));
        if (r.RequestKey == Guid.Empty) return Fail("الطلب غير صالح. حدّث الصفحة");
        if (permitNumber.Length is 0 or > 32) return Fail("رقم البيرمت مطلوب، بطول 32 حرفاً على الأكثر");
        if (driver.Length is 0 or > 200) return Fail("اسم السائق مطلوب، بطول 200 حرف على الأكثر");
        var plateKey = Permits.PlateKey(plate);
        if (plateKey.Length == 0 || plate.Length > 20) return Fail("رقم السيارة مطلوب، بطول 20 حرفاً على الأكثر");
        if (!Enum.TryParse<FeeKind>(r.Kind, true, out var kind) || !Fees.Departures.Contains(kind)) return Fail("اختر نوع المركبة");
        if (!Enum.TryParse<TaxiMovement>(r.Movement, true, out var movement) || !Enum.IsDefined(movement)) return Fail("اختر نوع الحركة");
        if (!Enum.TryParse<PaymentMethod>(r.Method, true, out var method) || !Enum.IsDefined(method)) return Fail("اختر طريقة الدفع");
        if (!Permits.IsPassengerCountValid(kind, r.PassengerCount)) return Fail("عدد الركاب غير صالح");
        string? mobile = null;
        if (CoreGuards.CleanOrNull(r.Mobile) is { } typed && (mobile = Permits.Mobile(typed)) is null) return Fail("رقم الجوال غير صالح");
        var mobileEnc = mobile is null ? null : await protector.ProtectAsync(mobile, ct);

        return await db.InTransactionAsync(async () =>
        {
            if (await scope.IsSystemAdminAsync(ct)) return Fail(TaxiCommon.AdminRefusal);
            if (await cashDesk.OpenTillAsync(Stream, ct) is not { } till || await HrCommon.CurrentEmployeeAsync(db, user, ct) is not { } me)
                return Fail("لا توجد وردية عمومي مفتوحة لك. افتح وردية قبل إصدار الإذن");

            // The same form sent again because the answer was lost: one permit, one fee.
            await db.LockAsync($"taxi.request:{r.RequestKey}", ct);
            if (await db.DeparturePermits.AsNoTracking().FirstOrDefaultAsync(x => x.RequestKey == r.RequestKey, ct) is { } done)
                return done.IssuedByEmployeeId == me.Id && done.PlateKey == plateKey && done.Kind == kind && done.PassengerCount == r.PassengerCount
                    ? Result<MyPermitDto>.Ok(ToMine(done))
                    : Fail($"صدر الإذن {done.Number} من هذا النموذج ببيانات أخرى. راجع أذوناتك قبل إصدار غيره");

            // One paid permit at a time for a vehicle at a crossing. Held on its plate, so two yards cannot both issue one.
            await db.LockAsync($"taxi.plate:{till.SiteId}:{plateKey}", ct);
            if (await Waiting(till.SiteId, plateKey).Select(x => x.Number).FirstOrDefaultAsync(ct) is { } waiting)
                return Fail(TaxiCommon.WaitingRefusal(waiting));

            var p = new DeparturePermit
            {
                RequestKey = r.RequestKey, SiteId = till.SiteId, DriverPermitNumber = permitNumber, DriverName = driver, PlateNumber = plate, PlateKey = plateKey,
                SearchKey = SearchText.Of($"{driver} {permitNumber} {plate}"), MobileEnc = mobileEnc, Kind = kind, Movement = movement, Method = method,
                PassengerCount = r.PassengerCount, IssuedByEmployeeId = me.Id, IssuedAt = DateTime.UtcNow,
            };
            db.DeparturePermits.Add(p);
            await db.SaveChangesAsync(ct);   // the receipt names the permit by its id

            var paid = await cashDesk.CollectAsync(new CollectRequest(kind.ToString(), 1, HrCommon.TodayLocal(), method.ToString(),
                TaxiCommon.SourceType, p.Id, plate, r.CardReference), ct);
            if (!paid.Succeeded) return Fail(paid.Error!);
            (p.ReceiptId, p.Number, p.Amount) = (paid.Value!.ReceiptId, paid.Value.Number, paid.Value.Amount);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Issued", TaxiCommon.Entity, p.Id, p.Number,
                newValues: CoreGuards.Json(new { Kind = kind.ToString(), p.PlateNumber, p.PassengerCount, Movement = movement.ToString() }), ct: ct);
            return Result<MyPermitDto>.Ok(ToMine(p));
        }, x => x.Succeeded, ct);
    }

    public Task<Result<TaxiFile>> TicketAsync(long id, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            await TaxiCommon.LockAsync(db, id, ct);
            var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
            var p = me is null ? null : await db.DeparturePermits.FirstOrDefaultAsync(x => x.Id == id && x.IssuedByEmployeeId == me.Id, ct);
            if (p is null) return Result<TaxiFile>.Fail(TaxiCommon.NotFound);
            if (p.Status == PermitStatus.Cancelled) return Result<TaxiFile>.Fail("الإذن ملغى، فلا يُطبع");
            var site = (await FinanceCommon.SiteNamesAsync(db, ct)).GetValueOrDefault(p.SiteId, "—");
            var pdf = PermitTicketPdf.Render(p, site, await OfficialHead.LoadAsync(db, ct), isCopy: p.PrintCount > 0);
            p.PrintCount++;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Printed", TaxiCommon.Entity, p.Id, p.Number, newValues: CoreGuards.Json(new { p.PrintCount }), ct: ct);
            return Result<TaxiFile>.Ok(new TaxiFile(pdf, "application/pdf", $"{p.Number}.pdf"));
        }, x => x.Succeeded, ct);

    /// <summary>The paid permits this vehicle has not left on yet, the latest first.</summary>
    private IQueryable<DeparturePermit> Waiting(long siteId, string plateKey) => db.DeparturePermits.AsNoTracking()
        .Where(p => p.SiteId == siteId && p.PlateKey == plateKey && p.Status == PermitStatus.Issued).OrderByDescending(p => p.Id);

    private static Result<MyPermitDto> Fail(string error) => Result<MyPermitDto>.Fail(error);

    private static MyPermitDto ToMine(DeparturePermit p) =>
        new(p.Id, p.Number ?? "", p.DriverName, p.PlateNumber, p.Kind.ToString(), p.PassengerCount, p.Status.ToString(), p.IssuedAt);
}
