using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Domain.Finance;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Finance;

/// <summary>The way in for money. The module names the fee and how many; the price comes from the tariff, and the receipt
/// goes into the caller's open shift of that fee's system.</summary>
public sealed class CashDesk(AppDbContext db, ICurrentUser user, IAuditWriter audit, INumberingService numbering) : ICashDesk
{
    private const int MaxQuantity = 3650;

    public async Task<decimal?> PriceAsync(string kind, DateOnly day, CancellationToken ct = default) =>
        Enum.TryParse<FeeKind>(kind, true, out var k) && Enum.IsDefined(k) ? (await TariffAsync(k, day, ct))?.Amount : null;

    public async Task<OpenTillDto?> OpenTillAsync(string stream, CancellationToken ct = default)
    {
        if (!FinanceCommon.TryStream(stream, out var s) || await FinanceCommon.CashierAsync(db, user, ct) is not { } me) return null;
        var till = await db.CashShifts.AsNoTracking().FirstOrDefaultAsync(x => x.CashierEmployeeId == me.Id && x.Stream == s && x.Status == CashShiftStatus.Open, ct);
        return till is null ? null : new OpenTillDto(till.Number, till.SiteId, (await FinanceCommon.SiteNamesAsync(db, ct)).GetValueOrDefault(till.SiteId, "—"), till.OpenedAt);
    }

    public Task<Result<CollectedDto>> CollectAsync(CollectRequest r, CancellationToken ct = default) =>
        db.InTransactionAsync(() => CollectCoreAsync(r, ct), x => x.Succeeded, ct);

    private async Task<Result<CollectedDto>> CollectCoreAsync(CollectRequest r, CancellationToken ct)
    {
        if (!Enum.TryParse<FeeKind>(r.Kind, true, out var kind) || !Enum.IsDefined(kind)) return Fail("نوع الرسم غير صالح");
        if (!Enum.TryParse<PaymentMethod>(r.Method, true, out var method) || !Enum.IsDefined(method)) return Fail("طريقة الدفع غير صالحة");
        if (r.Quantity is < 1 or > MaxQuantity) return Fail("العدد غير صالح");
        var (source, reference, card) = (CoreGuards.Clean(r.SourceType), CoreGuards.Clean(r.Reference), CoreGuards.CleanOrNull(r.CardReference));
        if (source.Length is 0 or > 32 || r.SourceId <= 0 || reference.Length is 0 or > 32) return Fail("مرجع الوصل غير صالح");
        if (card is not null && (method != PaymentMethod.Card || card.Length > 32 || Cash.LooksLikeCardNumber(card)))
            return Fail("أدخل رقم موافقة جهاز الدفع، وليس رقم البطاقة");

        if (await FinanceCommon.CashierAsync(db, user, ct) is not { } me) return Fail(FinanceCommon.NoEmployee);
        var stream = Fees.StreamOf(kind);
        const string noShift = "لا توجد وردية مفتوحة لك. افتح وردية قبل القبض";
        var shiftId = await db.CashShifts.Where(s => s.CashierEmployeeId == me.Id && s.Stream == stream && s.Status == CashShiftStatus.Open)
            .Select(s => (long?)s.Id).FirstOrDefaultAsync(ct);
        if (shiftId is not { } id) return Fail(noShift);
        await FinanceCommon.LockShiftAsync(db, id, ct);
        if (!await db.CashShifts.AnyAsync(s => s.Id == id && s.Status == CashShiftStatus.Open, ct)) return Fail(noShift);   // closed while waiting

        await db.LockAsync($"fin.source:{source}:{r.SourceId}", ct);
        var alternatives = Fees.AlternativesOf(kind);
        if (await db.Receipts.AnyAsync(x => x.SourceType == source && x.SourceId == r.SourceId && alternatives.Contains(x.Kind) && !x.IsVoided && x.ReversesReceiptId == null, ct))
            return Fail("صدر وصل لهذا الطلب مسبقاً");
        if (await TariffAsync(kind, r.PriceOn, ct) is not { } tariff) return Fail("لا توجد تعرفة سارية لهذا الرسم. يُدخلها المسؤول من شاشة التعرفة");

        var receipt = new Receipt
        {
            Number = await FinanceCommon.NumberAsync(numbering, FinanceCommon.ReceiptNumbering, "الوصولات", ct),
            CashShiftId = id, Kind = kind, TariffId = tariff.Id, SourceType = source, SourceId = r.SourceId, Reference = reference,
            Quantity = r.Quantity, UnitAmount = tariff.Amount, Amount = tariff.Amount * r.Quantity, Method = method, CardReference = card,
            IssuedAt = DateTime.UtcNow,
        };
        if (!Cash.IsValid(receipt.Amount)) return Fail("المبلغ خارج الحد المسموح");
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Collected", FinanceCommon.ReceiptEntity, receipt.Id, receipt.Number,
            newValues: CoreGuards.Json(new { Kind = kind.ToString(), receipt.Reference, receipt.Amount, Method = method.ToString() }), ct: ct);
        return Result<CollectedDto>.Ok(new CollectedDto(receipt.Id, receipt.Number, receipt.Quantity, receipt.UnitAmount, receipt.Amount, receipt.IssuedAt));
    }

    private Task<Tariff?> TariffAsync(FeeKind kind, DateOnly day, CancellationToken ct) =>
        db.Tariffs.AsNoTracking().Where(t => t.Kind == kind && t.FromDate <= day).OrderByDescending(t => t.FromDate).FirstOrDefaultAsync(ct);

    private static Result<CollectedDto> Fail(string error) => Result<CollectedDto>.Fail(error);
}
