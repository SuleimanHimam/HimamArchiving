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
/// الوردية: open → close → blind count → the accountant approves it or sends it back → its cash may be deposited.
/// <para>Two views of one shift. The cashier's never carries a total, an expected amount or a difference, whatever else
/// they may see (standards §8.3); the accountant's does, once the count is in. Nobody reviews a shift of their own, and
/// the system administrator decides none (operations sequence §13).</para>
/// </summary>
public sealed class CashShiftService(
    AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, INumberingService numbering) : ICashShiftService
{
    private const string NotFound = "الوردية غير موجودة";
    private const int MaxPageSize = 200, RecentShifts = 30;

    // ---- The cashier ----

    public async Task<MyCashDeskDto> MineAsync(CancellationToken ct = default)
    {
        if (await FinanceCommon.CashierAsync(db, user, ct) is not { } me) return new MyCashDeskDto(false, null, []);
        var rows = await db.CashShifts.AsNoTracking().Where(s => s.CashierEmployeeId == me.Id)
            .OrderBy(s => s.Status == CashShiftStatus.Open || s.Status == CashShiftStatus.Closed ? 0 : 1).ThenByDescending(s => s.Id)
            .Take(RecentShifts).ToListAsync(ct);
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        return new MyCashDeskDto(true, await FinanceCommon.SiteTodayAsync(db, me, ct), rows.Select(s => ToMine(s, sites)).ToList());
    }

    public async Task<Result<IReadOnlyList<MyReceiptDto>>> MyReceiptsAsync(long shiftId, CancellationToken ct = default)
    {
        if (await MineAsync(shiftId, ct) is null) return Result<IReadOnlyList<MyReceiptDto>>.Fail(NotFound);
        var rows = await db.Receipts.AsNoTracking().Where(r => r.CashShiftId == shiftId && r.ReversesReceiptId == null)
            .OrderByDescending(r => r.Id).ToListAsync(ct);
        return Result<IReadOnlyList<MyReceiptDto>>.Ok(rows.Select(r =>
            new MyReceiptDto(r.Id, r.Number, r.Kind.ToString(), r.Reference, r.Method.ToString(), r.IssuedAt, r.IsVoided)).ToList());
    }

    public Task<Result<MyShiftDto>> OpenAsync(OpenShiftRequest r, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            if (!FinanceCommon.TryStream(r.Stream, out var stream)) return Fail("النظام غير صالح");
            if (await FinanceCommon.CashierAsync(db, user, ct) is not { } me) return Fail(FinanceCommon.NoEmployee);
            if (!await db.Sites.AnyAsync(s => s.Id == r.SiteId && s.IsActive, ct)) return Fail("الموقع غير موجود أو غير مفعّل");

            await db.LockAsync($"fin.cashier:{me.Id}", ct);
            var mine = await db.CashShifts.AsNoTracking().Where(s => s.CashierEmployeeId == me.Id && s.Stream == stream
                && (s.Status == CashShiftStatus.Open || s.Status == CashShiftStatus.Closed)).ToListAsync(ct);
            if (mine.FirstOrDefault(s => s.Status == CashShiftStatus.Open) is { } open) return Fail($"ورديتك {open.Number} ما زالت مفتوحة");
            // A till nobody counted cannot be left behind. One sent back for another count does not stop today's work.
            if (mine.FirstOrDefault(s => s.CountedAt is null) is { } uncounted) return Fail($"أدخل جرد ورديتك {uncounted.Number} أولاً");

            var s = new CashShift
            {
                Number = await FinanceCommon.NumberAsync(numbering, FinanceCommon.ShiftNumbering, "الورديات", ct),
                Stream = stream, SiteId = r.SiteId, CashierEmployeeId = me.Id, OpenedAt = DateTime.UtcNow,
            };
            db.CashShifts.Add(s);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Opened", FinanceCommon.ShiftEntity, s.Id, s.Number, newValues: stream.ToString(), ct: ct);
            return Result<MyShiftDto>.Ok(ToMine(s, await FinanceCommon.SiteNamesAsync(db, ct)));
        }, x => x.Succeeded, ct);

    public Task<Result<MyShiftDto>> CloseAsync(long id, CancellationToken ct = default) =>
        OnMineAsync(id, CashShiftStatus.Open, "الوردية مغلقة مسبقاً", async s =>
        {
            s.Status = CashShiftStatus.Closed;
            s.ClosedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Closed", FinanceCommon.ShiftEntity, s.Id, s.Number, ct: ct);
            return null;
        }, ct);

    public Task<Result<MyShiftDto>> CountAsync(long id, CountCashRequest r, CancellationToken ct = default) =>
        OnMineAsync(id, CashShiftStatus.Closed, "العدّ بعد إغلاق الوردية، ومرة واحدة لكل طلب", async s =>
        {
            if (!Cash.IsValid(r.Amount)) return "المبلغ غير صالح: رقم غير سالب بمنزلتين عشريتين على الأكثر";
            var note = CoreGuards.CleanOrNull(r.Note);
            if (note?.Length > 500) return "الملاحظة أطول من 500 حرف";

            // Compared here, on the server, and kept for the accountant: the answer to the cashier says nothing of it.
            var movements = await db.Receipts.AsNoTracking().Where(x => x.CashShiftId == s.Id).Select(x => new { x.Method, x.Amount }).ToListAsync(ct);
            var (cash, card) = Cash.Totals(movements.Select(m => (m.Method, m.Amount)));
            db.CashCounts.Add(new CashCount { CashShiftId = s.Id, Amount = r.Amount, Note = note });
            (s.CountedCash, s.CountedAt, s.ExpectedCash, s.ExpectedCard, s.Difference) = (r.Amount, DateTime.UtcNow, cash, card, r.Amount - cash);
            (s.Status, s.ReturnReason) = (CashShiftStatus.Counted, null);
            await FinanceCommon.NotifyAccountantsAsync(db, user.UserId, "وردية بانتظار المطابقة", $"أُدخل جرد الوردية {s.Number}.", FinanceCommon.ShiftEntity, s.Id, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Counted", FinanceCommon.ShiftEntity, s.Id, s.Number, newValues: CoreGuards.Json(new { s.CountedCash }), ct: ct);
            return null;
        }, ct);

    /// <summary>One step of the caller's own shift, with the shift held and read again under the lock.</summary>
    private Task<Result<MyShiftDto>> OnMineAsync(long id, CashShiftStatus from, string refusal, Func<CashShift, Task<string?>> step, CancellationToken ct) =>
        db.InTransactionAsync(async () =>
        {
            await FinanceCommon.LockShiftAsync(db, id, ct);
            if (await MineAsync(id, ct) is not { } s) return Fail(NotFound);
            if (s.Status != from) return Fail(refusal);
            return await step(s) is { } error ? Fail(error) : Result<MyShiftDto>.Ok(ToMine(s, await FinanceCommon.SiteNamesAsync(db, ct)));
        }, x => x.Succeeded, ct);

    private async Task<CashShift?> MineAsync(long id, CancellationToken ct) =>
        await FinanceCommon.CashierAsync(db, user, ct) is { } me
            ? await db.CashShifts.FirstOrDefaultAsync(s => s.Id == id && s.CashierEmployeeId == me.Id, ct) : null;

    // ---- The accountant ----

    public async Task<PagedResult<ShiftListItemDto>> ListAsync(ShiftQuery q, CancellationToken ct = default)
    {
        var query = db.CashShifts.AsNoTracking();
        if (FinanceCommon.TryStream(q.Stream, out var stream)) query = query.Where(s => s.Stream == stream);
        if (q.SiteId is { } site) query = query.Where(s => s.SiteId == site);
        if (Enum.TryParse<CashShiftStatus>(q.Status, true, out var status)) query = query.Where(s => s.Status == status);
        if (q.OnlyDifferences)
        {
            // Not for the reader's own shifts: being in this list would already say there is a difference.
            var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
            var mine = me?.Id ?? 0;
            query = query.Where(s => s.Difference != null && s.Difference != 0 && s.CashierEmployeeId != mine
                && (s.Status == CashShiftStatus.Counted || s.Status == CashShiftStatus.Reconciled));
        }
        var (from, until) = FinanceCommon.Bounds(q.From, q.To);
        if (from is { } f) query = query.Where(s => s.OpenedAt >= f);
        if (until is { } u) query = query.Where(s => s.OpenedAt < u);

        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await query.CountAsync(ct);
        // What waits for the accountant comes first, the oldest of it on top.
        var rows = await query.OrderBy(s => s.Status == CashShiftStatus.Counted ? 0 : 1)
            .ThenBy(s => s.Status == CashShiftStatus.Counted ? s.Id : -s.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<ShiftListItemDto> { Items = await ToItemsAsync(rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<Result<ShiftReviewDto>> ReviewAsync(long id, CancellationToken ct = default)
    {
        var s = await db.CashShifts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (s is null) return Result<ShiftReviewDto>.Fail(NotFound);
        var item = (await ToItemsAsync([s], ct))[0];
        if (item.IsMine) return Result<ShiftReviewDto>.Fail("هذه ورديتك: يراجعها محاسب آخر");
        // Before the count there is nothing to compare, and a figure seen early could be passed on to whoever counts.
        if (item.ExpectedCash is null) return Result<ShiftReviewDto>.Ok(new ShiftReviewDto(item, null, s.ReturnReason, null, null, [], [], []));

        var receipts = await db.Receipts.AsNoTracking().Where(r => r.CashShiftId == id).OrderBy(r => r.Id).ToListAsync(ct);
        var counts = await db.CashCounts.AsNoTracking().Where(c => c.CashShiftId == id).OrderBy(c => c.Id)
            .Select(c => new CashCountDto(c.Amount, c.Note, c.CreatedAt)).ToListAsync(ct);
        var totals = receipts.GroupBy(r => (r.Kind, r.Method)).OrderBy(g => g.Key.Kind).ThenBy(g => g.Key.Method)
            .Select(g => new FeeTotalDto(g.Key.Kind.ToString(), g.Key.Method.ToString(), g.Count(r => !r.IsVoided && r.ReversesReceiptId is null), g.Sum(r => r.Amount))).ToList();
        var by = await FinanceCommon.UserNamesAsync(db, [s.ReconciledBy], ct);
        return Result<ShiftReviewDto>.Ok(new ShiftReviewDto(item, s.DifferenceReason, s.ReturnReason,
            s.ReconciledBy is { } r0 ? by.GetValueOrDefault(r0) : null, s.ReconciledAt, counts, totals,
            receipts.Select(r => ReceiptService.ToDto(r, s, item.SiteName, item.CashierName, canVoid: false)).ToList()));
    }

    public Task<Result<ShiftReviewDto>> ApproveAsync(long id, ApproveShiftRequest r, CancellationToken ct = default) =>
        DecideAsync(id, async s =>
        {
            var reason = FinanceCommon.Reason(r.DifferenceReason);
            if (s.Difference != 0 && reason is null) return "يوجد فرق بين المعدود والمتوقع: اكتب تفسيره قبل الاعتماد";
            (s.Status, s.DifferenceReason, s.ReconciledBy, s.ReconciledAt) =
                (CashShiftStatus.Reconciled, s.Difference == 0 ? null : reason, user.UserId, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Approved", FinanceCommon.ShiftEntity, s.Id, s.Number,
                newValues: CoreGuards.Json(new { s.CountedCash, s.ExpectedCash, s.Difference, s.DifferenceReason }), ct: ct);
            return null;
        }, ct);

    public Task<Result<ShiftReviewDto>> ReturnAsync(long id, string reason, CancellationToken ct = default) =>
        DecideAsync(id, async s =>
        {
            if (FinanceCommon.Reason(reason) is not { } why) return "سبب الإعادة مطلوب";
            (s.Status, s.ReturnReason) = (CashShiftStatus.Closed, why);
            var cashier = await db.Employees.Where(e => e.Id == s.CashierEmployeeId).Select(e => e.UserId).FirstOrDefaultAsync(ct);
            if (cashier is { } uid) HrCommon.Notify(db, uid, $"أعد عدّ صندوق الوردية {s.Number}", why, FinanceCommon.ShiftEntity, s.Id);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Returned", FinanceCommon.ShiftEntity, s.Id, s.Number, newValues: why, ct: ct);
            return null;
        }, ct);

    private async Task<Result<ShiftReviewDto>> DecideAsync(long id, Func<CashShift, Task<string?>> decide, CancellationToken ct)
    {
        var error = await db.InTransactionAsync(async () =>
        {
            if (await scope.IsSystemAdminAsync(ct)) return FinanceCommon.AdminRefusal;
            await FinanceCommon.LockShiftAsync(db, id, ct);
            var s = await db.CashShifts.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (s is null) return NotFound;
            if ((await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id == s.CashierEmployeeId) return "لا يطابق الوردية من قبضها";
            return s.Status != CashShiftStatus.Counted ? "الوردية ليست بانتظار المطابقة" : await decide(s);
        }, e => e is null, ct);
        return error is null ? await ReviewAsync(id, ct) : Result<ShiftReviewDto>.Fail(error);
    }

    // ---- internals ----

    private static Result<MyShiftDto> Fail(string error) => Result<MyShiftDto>.Fail(error);

    private static MyShiftDto ToMine(CashShift s, IReadOnlyDictionary<long, string> sites) => new(s.Id, s.Number, s.Stream.ToString(),
        sites.GetValueOrDefault(s.SiteId, "—"), s.Status.ToString(), s.OpenedAt, s.ClosedAt, s.CountedAt, s.CountedCash, s.ReturnReason);

    private async Task<IReadOnlyList<ShiftListItemDto>> ToItemsAsync(IReadOnlyList<CashShift> rows, CancellationToken ct)
    {
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        var names = await HrCommon.NamesAsync(db, rows.Select(s => s.CashierEmployeeId), ct);
        var depositIds = rows.Select(s => s.BankDepositId).OfType<long>().Distinct().ToList();
        var deposits = await db.BankDeposits.AsNoTracking().Where(d => depositIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Number, ct);
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id;
        return rows.Select(s =>
        {
            var mine = s.CashierEmployeeId == me;
            var shown = !mine && (s.Status is CashShiftStatus.Counted or CashShiftStatus.Reconciled);
            return new ShiftListItemDto(s.Id, s.Number, s.Stream.ToString(), sites.GetValueOrDefault(s.SiteId, "—"),
                names.GetValueOrDefault(s.CashierEmployeeId, "—"), s.Status.ToString(), s.OpenedAt, s.ClosedAt, s.CountedCash,
                shown ? s.ExpectedCash : null, shown ? s.ExpectedCard : null, shown ? s.Difference : null,
                s.BankDepositId is { } d ? deposits.GetValueOrDefault(d) : null, mine);
        }).ToList();
    }
}
