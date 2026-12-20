using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Taxi;
using Archiving.Domain.Core;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Finance;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Taxi;

/// <summary>
/// The gate: finds a permit of the site the officer works at today and lets its vehicle out, once. It is another employee
/// than whoever issued it (the old system's scenario), and it is shown no amount.
/// </summary>
public sealed class GateService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit) : IGateService
{
    private const int MaxWaiting = 100, MaxFound = 20;

    public async Task<Result<IReadOnlyList<GatePermitDto>>> FindAsync(string? search, CancellationToken ct = default)
    {
        var (me, site, error) = await GateAsync(ct);
        if (error is not null) return Result<IReadOnlyList<GatePermitDto>>.Fail(error);
        var here = db.DeparturePermits.AsNoTracking().Where(p => p.SiteId == site);
        // The same folding serves the plate and the number on the paper: "rct 2026 000001" is RCT-2026-000001.
        var key = Permits.PlateKey(search);
        List<DeparturePermit> rows;
        if (key.Length == 0)
            rows = await here.Where(p => p.Status == PermitStatus.Issued).OrderByDescending(p => p.Id).Take(MaxWaiting).ToListAsync(ct);
        else
        {
            // The last digits of the receipt are enough to type on a tablet.
            var tail = key.Length <= 6 && key.All(char.IsAsciiDigit) ? "-" + key.PadLeft(6, '0') : null;
            rows = await here.Where(p => p.PlateKey == key || p.Number!.Replace("-", "") == key || (tail != null && p.Number!.EndsWith(tail)))
                .OrderBy(p => p.Status == PermitStatus.Issued ? 0 : 1).ThenByDescending(p => p.Id).Take(MaxFound).ToListAsync(ct);
        }
        var admin = await scope.IsSystemAdminAsync(ct);
        return Result<IReadOnlyList<GatePermitDto>>.Ok(rows.Select(p => ToDto(p, me!, admin)).ToList());
    }

    public Task<Result<GatePermitDto>> ConfirmAsync(long id, ConfirmDepartureRequest r, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            var (me, site, error) = await GateAsync(ct);
            if (error is not null) return Fail(error);
            if (!Permits.IsGateCountValid(r.PassengerCount)) return Fail("عدد الركاب غير صالح");
            await TaxiCommon.LockAsync(db, id, ct);
            var p = await db.DeparturePermits.FirstOrDefaultAsync(x => x.Id == id && x.SiteId == site, ct);
            if (p is null) return Fail(TaxiCommon.NotFound);
            var admin = await scope.IsSystemAdminAsync(ct);
            if (Refusal(p, me!, admin) is { } refusal) return Fail(refusal);

            (p.Status, p.GateEmployeeId, p.DepartedAt, p.GatePassengerCount) = (PermitStatus.Departed, me!.Id, DateTime.UtcNow, r.PassengerCount);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Departed", TaxiCommon.Entity, p.Id, p.Number,
                newValues: CoreGuards.Json(new { p.PassengerCount, p.GatePassengerCount }), ct: ct);
            return Result<GatePermitDto>.Ok(ToDto(p, me, admin));
        }, x => x.Succeeded, ct);

    private async Task<(Employee? Me, long? Site, string? Error)> GateAsync(CancellationToken ct)
    {
        if (await FinanceCommon.CashierAsync(db, user, ct) is not { } me) return (null, null, FinanceCommon.NoEmployee);
        return await FinanceCommon.SiteTodayAsync(db, me, ct) is { } site ? (me, site, null) : (me, null, "لا يوجد معبر محدد لك في سجل الموظفين");
    }

    private static string? Refusal(DeparturePermit p, Employee me, bool admin) =>
        p.Status == PermitStatus.Departed ? "غادرت المركبة بهذا الإذن، ولا يُستعمل مرة أخرى"
        : p.Status == PermitStatus.Cancelled ? "الإذن ملغى، فلا تخرج المركبة به"
        : admin ? TaxiCommon.AdminRefusal
        : p.IssuedByEmployeeId == me.Id ? "أنت من أصدر هذا الإذن، فيؤكده موظف آخر" : null;

    private static GatePermitDto ToDto(DeparturePermit p, Employee me, bool admin) => new(p.Id, p.Number ?? "", p.DriverName, p.DriverPermitNumber,
        p.PlateNumber, p.Kind.ToString(), p.PassengerCount, p.Movement.ToString(), p.Status.ToString(), p.IssuedAt, p.DepartedAt, p.GatePassengerCount,
        Permits.IsLate(p.Status, p.IssuedAt, TaxiCommon.StartOfTodayUtc()), Refusal(p, me, admin));

    private static Result<GatePermitDto> Fail(string error) => Result<GatePermitDto>.Fail(error);
}
