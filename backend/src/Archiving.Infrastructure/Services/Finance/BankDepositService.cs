using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Domain.Finance;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Archiving.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Finance;

/// <summary>
/// الإيداع البنكي: cash of approved shifts, the bank's slip, then the accountant matches the two (operations sequence §11.3).
/// The amount is what those shifts counted, added up here; nobody types it. Whoever collected the cash or recorded the
/// deposit does not match it.
/// </summary>
public sealed class BankDepositService(
    AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, INumberingService numbering, IFileStorage storage) : IBankDepositService
{
    private const string NotFound = "الإيداع غير موجود";
    private const int MaxPageSize = 200, MaxSlipBytes = 20_000_000;

    public async Task<Result<IReadOnlyList<DepositShiftDto>>> PendingShiftsAsync(string stream, long siteId, CancellationToken ct = default)
    {
        if (!FinanceCommon.TryStream(stream, out var st)) return Result<IReadOnlyList<DepositShiftDto>>.Fail("النظام غير صالح");
        var rows = await (await PendingAsync(ct)).AsNoTracking().Where(s => s.Stream == st && s.SiteId == siteId).OrderBy(s => s.Id).ToListAsync(ct);
        return Result<IReadOnlyList<DepositShiftDto>>.Ok(await ShiftDtosAsync(rows, ct));
    }

    public async Task<PagedResult<BankDepositDto>> ListAsync(DepositQuery q, CancellationToken ct = default)
    {
        var query = (await VisibleAsync(ct)).AsNoTracking();
        if (FinanceCommon.TryStream(q.Stream, out var stream)) query = query.Where(d => d.Stream == stream);
        if (q.SiteId is { } site) query = query.Where(d => d.SiteId == site);
        if (Enum.TryParse<BankDepositStatus>(q.Status, true, out var status)) query = query.Where(d => d.Status == status);
        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await query.CountAsync(ct);
        var rows = await query.Include(d => d.Shifts).OrderByDescending(d => d.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<BankDepositDto> { Items = await ToDtosAsync(rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<Result<BankDepositDto>> CreateAsync(CreateDepositRequest r, CancellationToken ct = default)
    {
        if (!FinanceCommon.TryStream(r.Stream, out var stream)) return Fail("النظام غير صالح");
        var ids = r.ShiftIds.Distinct().ToList();
        if (ids.Count == 0) return Fail("اختر وردية واحدة على الأقل");
        if (r.DepositDate > HrCommon.TodayLocal()) return Fail("تاريخ الإيداع لا يكون في المستقبل");
        var note = CoreGuards.CleanOrNull(r.Note);
        if (note?.Length > 500) return Fail("الملاحظة أطول من 500 حرف");

        var result = await db.InTransactionAsync(async () =>
        {
            await db.LockAsync("fin.deposits", ct);   // the same shift cannot go into two deposits
            var shifts = await (await PendingAsync(ct)).Where(s => ids.Contains(s.Id) && s.Stream == stream && s.SiteId == r.SiteId).ToListAsync(ct);
            if (shifts.Count != ids.Count) return Result<long>.Fail("إحدى الورديات غير معتمدة أو أُودعت مسبقاً. حدّث القائمة");
            if (shifts.Any(s => r.DepositDate < DateOnly.FromDateTime(HrCommon.ToLocal(s.OpenedAt)))) return Result<long>.Fail("تاريخ الإيداع أقدم من إحدى الورديات");
            var d = new BankDeposit
            {
                Number = await FinanceCommon.NumberAsync(numbering, FinanceCommon.DepositNumbering, "الإيداعات", ct),
                Stream = stream, SiteId = r.SiteId, DepositDate = r.DepositDate, Note = note, Amount = shifts.Sum(s => s.CountedCash ?? 0),
            };
            foreach (var s in shifts) d.Shifts.Add(s);
            db.BankDeposits.Add(d);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Created", FinanceCommon.DepositEntity, d.Id, d.Number,
                newValues: CoreGuards.Json(new { d.Amount, Shifts = shifts.Select(s => s.Number) }), ct: ct);
            return Result<long>.Ok(d.Id);
        }, x => x.Succeeded, ct);
        return result.Succeeded ? await GetAsync(result.Value, ct) : Fail(result.Error!);
    }

    public async Task<Result<BankDepositDto>> AttachSlipAsync(long id, string slipNumber, decimal slipAmount, byte[] content, CancellationToken ct = default)
    {
        var d = await (await VisibleAsync(ct)).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Fail(NotFound);
        if (d.Status is not (BankDepositStatus.AwaitingSlip or BankDepositStatus.AwaitingMatch)) return Fail("لا يُرفق إشعار لإيداع مطابق أو ملغى");
        var number = CoreGuards.Clean(slipNumber);
        if (number.Length is 0 or > 64) return Fail("رقم إشعار البنك مطلوب، وحتى 64 حرفاً");
        if (!Cash.IsValid(slipAmount) || slipAmount == 0) return Fail("مبلغ الإشعار غير صالح");
        if (content.Length is 0 or > MaxSlipBytes) return Fail("ملف الإشعار مطلوب، وحتى 20 ميغابايت");
        if (FileSignature.PdfOrImage(content) is not { } type) return Fail("الإشعار ملف PDF أو صورة JPG أو PNG فقط");

        using var ms = new MemoryStream(content);
        var stored = await storage.SaveAsync($"bank-deposits/{id}", "slip" + FileSignature.Extension(type), ms, ct);
        var before = d.SlipNumber is null ? null : CoreGuards.Json(new { d.SlipNumber, d.SlipAmount, d.SlipChecksum });
        (d.SlipNumber, d.SlipAmount, d.SlipStorageKey, d.SlipContentType, d.SlipChecksum) = (number, slipAmount, stored.StorageKey, type, stored.Checksum);
        if (d.Status == BankDepositStatus.AwaitingSlip)
        {
            d.Status = BankDepositStatus.AwaitingMatch;
            await FinanceCommon.NotifyAccountantsAsync(db, user.UserId, "إيداع بانتظار المطابقة", $"أُرفق إشعار البنك للإيداع {d.Number}.", FinanceCommon.DepositEntity, d.Id, ct);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Fail(CoreGuards.Stale); }
        await audit.WriteAsync("SlipAttached", FinanceCommon.DepositEntity, d.Id, d.Number, before, CoreGuards.Json(new { d.SlipNumber, d.SlipAmount, d.SlipChecksum }), ct);
        return await GetAsync(id, ct);
    }

    public async Task<Result<AttachmentDownload>> OpenSlipAsync(long id, CancellationToken ct = default)
    {
        var d = await (await VisibleAsync(ct)).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d?.SlipStorageKey is not { } key) return Result<AttachmentDownload>.Fail("لا يوجد إشعار مرفق");
        if (await storage.OpenAsync(key, ct) is not { } stream) return Result<AttachmentDownload>.Fail("ملف الإشعار غير موجود في وحدة التخزين");
        return Result<AttachmentDownload>.Ok(new AttachmentDownload(stream, d.Number + FileSignature.Extension(d.SlipContentType), d.SlipContentType!));
    }

    public Task<Result<BankDepositDto>> MatchAsync(long id, string? differenceReason, CancellationToken ct = default) =>
        ChangeAsync(id, async d =>
        {
            if (await scope.IsSystemAdminAsync(ct)) return FinanceCommon.AdminRefusal;
            if (d.Status == BankDepositStatus.AwaitingSlip) return "أرفق إشعار البنك أولاً";
            if (d.Status != BankDepositStatus.AwaitingMatch) return "الإيداع ليس بانتظار المطابقة";
            if (!IsSomebodyElses(d, await MyEmployeeIdAsync(ct))) return "لا يطابق الإيداع من سجّله أو من قبض ورديته";
            var reason = FinanceCommon.Reason(differenceReason);
            var difference = d.SlipAmount!.Value - d.Amount;
            if (difference != 0 && reason is null) return "مبلغ الإشعار يختلف عن مبلغ الإيداع: اكتب تفسير الفرق قبل المطابقة";
            (d.Status, d.DifferenceReason, d.MatchedBy, d.MatchedAt) = (BankDepositStatus.Matched, difference == 0 ? null : reason, user.UserId, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Matched", FinanceCommon.DepositEntity, d.Id, d.Number,
                newValues: CoreGuards.Json(new { d.Amount, d.SlipAmount, Difference = difference, d.DifferenceReason }), ct: ct);
            return null;
        }, ct);

    public Task<Result<BankDepositDto>> CancelAsync(long id, string reason, CancellationToken ct = default) =>
        ChangeAsync(id, async d =>
        {
            if (FinanceCommon.Reason(reason) is not { } why) return "سبب الإلغاء مطلوب";
            if (d.Status is BankDepositStatus.Matched or BankDepositStatus.Cancelled) return "لا يُلغى إيداع مطابق أو ملغى";
            var numbers = d.Shifts.Select(s => s.Number).ToList();
            foreach (var s in d.Shifts) s.BankDepositId = null;   // their cash waits for another deposit
            (d.Status, d.CancelReason) = (BankDepositStatus.Cancelled, why);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Cancelled", FinanceCommon.DepositEntity, d.Id, d.Number, CoreGuards.Json(new { d.Amount, Shifts = numbers }), why, ct);
            return null;
        }, ct);

    // ---- internals ----

    private static Result<BankDepositDto> Fail(string error) => Result<BankDepositDto>.Fail(error);

    private async Task<Result<BankDepositDto>> ChangeAsync(long id, Func<BankDeposit, Task<string?>> change, CancellationToken ct)
    {
        string? error;
        try
        {
            error = await db.InTransactionAsync(async () =>
            {
                await db.LockAsync("fin.deposits", ct);
                var d = await (await VisibleAsync(ct)).Include(x => x.Shifts).FirstOrDefaultAsync(x => x.Id == id, ct);
                return d is null ? NotFound : await change(d);
            }, e => e is null, ct);
        }
        catch (DbUpdateConcurrencyException) { error = CoreGuards.Stale; }
        return error is null ? await GetAsync(id, ct) : Fail(error);
    }

    private async Task<Result<BankDepositDto>> GetAsync(long id, CancellationToken ct)
    {
        var d = await (await VisibleAsync(ct)).AsNoTracking().Include(x => x.Shifts).FirstOrDefaultAsync(x => x.Id == id, ct);
        return d is null ? Fail(NotFound) : Result<BankDepositDto>.Ok((await ToDtosAsync([d], ct))[0]);
    }

    private async Task<long> MyEmployeeIdAsync(CancellationToken ct) => (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;

    /// <summary>All deposits for the accountant; for a cashier those they recorded or whose cash was in their till.</summary>
    private async Task<IQueryable<BankDeposit>> VisibleAsync(CancellationToken ct)
    {
        if (await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct)) return db.BankDeposits;
        var (me, uid) = (await MyEmployeeIdAsync(ct), user.UserId);
        return db.BankDeposits.Where(d => d.CreatedBy == uid || d.Shifts.Any(s => s.CashierEmployeeId == me));
    }

    private async Task<IQueryable<CashShift>> PendingAsync(CancellationToken ct)
    {
        var pending = db.CashShifts.Where(s => s.Status == CashShiftStatus.Reconciled && s.BankDepositId == null && s.CountedCash > 0);
        if (await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct)) return pending;
        var me = await MyEmployeeIdAsync(ct);
        return pending.Where(s => s.CashierEmployeeId == me);
    }

    /// <summary>The caller neither recorded the deposit nor collected any of its cash.</summary>
    private bool IsSomebodyElses(BankDeposit d, long myEmployeeId) =>
        d.CreatedBy != user.UserId && d.Shifts.All(s => s.CashierEmployeeId != myEmployeeId);

    private async Task<IReadOnlyList<DepositShiftDto>> ShiftDtosAsync(IEnumerable<CashShift> shifts, CancellationToken ct)
    {
        var rows = shifts.ToList();
        var names = await HrCommon.NamesAsync(db, rows.Select(s => s.CashierEmployeeId), ct);
        return rows.Select(s => new DepositShiftDto(s.Id, s.Number, names.GetValueOrDefault(s.CashierEmployeeId, "—"), s.OpenedAt, s.CountedCash ?? 0)).ToList();
    }

    private async Task<IReadOnlyList<BankDepositDto>> ToDtosAsync(IReadOnlyList<BankDeposit> rows, CancellationToken ct)
    {
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        var users = await FinanceCommon.UserNamesAsync(db, rows.SelectMany(d => new[] { d.CreatedBy, d.MatchedBy }), ct);
        var shifts = (await ShiftDtosAsync(rows.SelectMany(d => d.Shifts), ct)).ToDictionary(s => s.Id);
        var mayApprove = !await scope.IsSystemAdminAsync(ct) && await scope.HasPermissionAsync("FinDeposits.Approve", ct);
        var mayEdit = await scope.HasPermissionAsync("FinDeposits.Create", ct);
        var me = await MyEmployeeIdAsync(ct);
        return rows.Select(d => new BankDepositDto(d.Id, d.Number, d.Stream.ToString(), d.SiteId, sites.GetValueOrDefault(d.SiteId, "—"), d.DepositDate,
            d.Amount, d.Status.ToString(), d.Note, d.SlipNumber, d.SlipAmount, d.SlipStorageKey is not null,
            d.SlipAmount is { } slip ? slip - d.Amount : null, d.DifferenceReason,
            d.CreatedBy is { } by ? users.GetValueOrDefault(by) : null, d.MatchedBy is { } m ? users.GetValueOrDefault(m) : null, d.MatchedAt, d.CancelReason,
            d.Shifts.OrderBy(s => s.Id).Select(s => shifts[s.Id]).ToList(),
            mayApprove && d.Status == BankDepositStatus.AwaitingMatch && IsSomebodyElses(d, me),
            mayEdit && (d.Status is BankDepositStatus.AwaitingSlip or BankDepositStatus.AwaitingMatch))).ToList();
    }
}
