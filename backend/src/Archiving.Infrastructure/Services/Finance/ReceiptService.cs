using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Domain.Finance;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Finance;

/// <summary>
/// الوصولات as the supervisor and the accountant see them. Voiding is the supervisor's (operations sequence §11.3), with a
/// reason, and only while the shift is still collecting: afterwards its count already answers for the money.
/// </summary>
public sealed class ReceiptService(
    AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, INumberingService numbering,
    IEnumerable<IReceiptSource> sources) : IReceiptService
{
    private const string NotFound = "الوصل غير موجود";
    private const int MaxPageSize = 200;

    public async Task<PagedResult<ReceiptDto>> ListAsync(ReceiptQuery q, CancellationToken ct = default)
    {
        var query = await VisibleAsync(ct);
        if (CoreGuards.CleanOrNull(q.Search) is { } term) query = query.Where(r => r.Number.Contains(term) || r.Reference.Contains(term) || r.CashShift.Number.Contains(term));
        if (Enum.TryParse<FeeKind>(q.Kind, true, out var kind)) query = query.Where(r => r.Kind == kind);
        var (from, until) = FinanceCommon.Bounds(q.From, q.To);
        if (from is { } f) query = query.Where(r => r.IssuedAt >= f);
        if (until is { } u) query = query.Where(r => r.IssuedAt < u);

        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await query.CountAsync(ct);
        var rows = await query.Include(r => r.CashShift).OrderByDescending(r => r.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<ReceiptDto> { Items = await ToDtosAsync(rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<IReadOnlySet<long>> VoidableAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default) =>
        (await db.Receipts.AsNoTracking().Where(r => ids.Contains(r.Id) && !r.IsVoided && r.ReversesReceiptId == null && r.CashShift.Status == CashShiftStatus.Open)
            .Select(r => r.Id).ToListAsync(ct)).ToHashSet();

    public Task<Result<ReceiptDto>> VoidAsync(long id, string reason, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            if (await scope.IsSystemAdminAsync(ct)) return Fail(FinanceCommon.AdminRefusal);
            if (FinanceCommon.Reason(reason) is not { } why) return Fail("سبب الإلغاء مطلوب");
            var shiftId = await (await VisibleAsync(ct)).Where(r => r.Id == id).Select(r => (long?)r.CashShiftId).FirstOrDefaultAsync(ct);
            if (shiftId is null) return Fail(NotFound);

            await FinanceCommon.LockShiftAsync(db, shiftId.Value, ct);
            var receipt = await db.Receipts.Include(r => r.CashShift).FirstAsync(r => r.Id == id, ct);
            if (receipt.ReversesReceiptId is not null) return Fail("هذه حركة إلغاء، ولا تُلغى");
            if (receipt.IsVoided) return Fail("الوصل ملغى مسبقاً");
            if (receipt.CashShift.Status != CashShiftStatus.Open) return Fail("أُغلقت وردية هذا الوصل، فلا يُلغى بعدها");

            if (sources.FirstOrDefault(s => s.SourceType == receipt.SourceType) is { } source
                && await source.OnVoidingAsync(receipt.SourceId, why, ct) is { } refusal) return Fail(refusal);

            var reversal = new Receipt
            {
                Number = await FinanceCommon.NumberAsync(numbering, FinanceCommon.ReceiptNumbering, "الوصولات", ct),
                CashShiftId = receipt.CashShiftId, Kind = receipt.Kind, TariffId = receipt.TariffId, SourceType = receipt.SourceType,
                SourceId = receipt.SourceId, Reference = receipt.Reference, Quantity = receipt.Quantity, UnitAmount = receipt.UnitAmount,
                Amount = -receipt.Amount, Method = receipt.Method, IssuedAt = DateTime.UtcNow, ReversesReceiptId = receipt.Id, VoidReason = why,
            };
            receipt.IsVoided = true;
            db.Receipts.Add(reversal);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Voided", FinanceCommon.ReceiptEntity, receipt.Id, receipt.Number,
                newValues: CoreGuards.Json(new { receipt.Amount, Reversal = reversal.Number, Reason = why }), ct: ct);
            return Result<ReceiptDto>.Ok((await ToDtosAsync([receipt], ct))[0]);
        }, x => x.Succeeded, ct);

    /// <summary>
    /// The accountant sees every site's receipts, the supervisor those of the site they work at today. Never the
    /// reader's own: their till is blind to them whatever roles they hold, and nobody voids what they collected.
    /// </summary>
    private async Task<IQueryable<Receipt>> VisibleAsync(CancellationToken ct)
    {
        var query = db.Receipts.AsQueryable();
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is not null) query = query.Where(r => r.CashShift.CashierEmployeeId != me.Id);
        if (await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct)) return query;
        var site = me is null ? null : await FinanceCommon.SiteTodayAsync(db, me, ct);
        return query.Where(r => r.CashShift.SiteId == site);
    }

    private async Task<IReadOnlyList<ReceiptDto>> ToDtosAsync(IReadOnlyList<Receipt> rows, CancellationToken ct)
    {
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        var names = await HrCommon.NamesAsync(db, rows.Select(r => r.CashShift.CashierEmployeeId), ct);
        var mayVoid = !await scope.IsSystemAdminAsync(ct) && await scope.HasPermissionAsync("FinReceipts.Delete", ct);
        var settled = new HashSet<long>();
        if (mayVoid)
            foreach (var source in sources)
            {
                var ofSource = rows.Where(r => r.SourceType == source.SourceType).ToList();
                if (ofSource.Count == 0) continue;
                var ids = await source.SettledAsync(ofSource.Select(r => r.SourceId).Distinct().ToList(), ct);
                settled.UnionWith(ofSource.Where(r => ids.Contains(r.SourceId)).Select(r => r.Id));
            }
        return rows.Select(r => ToDto(r, r.CashShift, sites.GetValueOrDefault(r.CashShift.SiteId, "—"),
            names.GetValueOrDefault(r.CashShift.CashierEmployeeId, "—"),
            mayVoid && !r.IsVoided && !settled.Contains(r.Id) && r.ReversesReceiptId is null && r.CashShift.Status == CashShiftStatus.Open)).ToList();
    }

    private static Result<ReceiptDto> Fail(string error) => Result<ReceiptDto>.Fail(error);

    internal static ReceiptDto ToDto(Receipt r, CashShift s, string site, string cashier, bool canVoid) => new(r.Id, r.Number, s.Id, s.Number,
        site, cashier, r.Kind.ToString(), r.Reference, r.Quantity, r.UnitAmount, r.Amount, r.Method.ToString(), r.CardReference, r.IssuedAt,
        r.IsVoided, r.ReversesReceiptId, r.VoidReason, canVoid);
}
