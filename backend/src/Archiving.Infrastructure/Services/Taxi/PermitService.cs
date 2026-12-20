using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Application.Features.Taxi;
using Archiving.Domain.Finance;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Finance;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Taxi;

/// <summary>أذونات المغادرة as the supervisor and the accountant see them, and the supervisor's cancelling.</summary>
public sealed class PermitService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, IReceiptService receipts,
    ISensitiveDataProtector protector) : IPermitService
{
    private const int MaxPageSize = 200;

    public async Task<PermitListDto> ListAsync(PermitQuery q, CancellationToken ct = default)
    {
        var query = await TaxiCommon.VisibleAsync(db, scope, user, ct);
        foreach (var term in SearchText.Terms(q.Search))
        {
            var (plate, number) = (Permits.PlateKey(term), term.ToUpperInvariant());   // a search term comes folded to lower case
            query = plate.Length == 0 ? query.Where(p => p.SearchKey.Contains(term))
                : query.Where(p => p.SearchKey.Contains(term) || p.Number!.Contains(number) || p.PlateKey.Contains(plate));
        }
        if (Enum.TryParse<FeeKind>(q.Kind, true, out var kind)) query = query.Where(p => p.Kind == kind);
        if (q.SiteId is { } site) query = query.Where(p => p.SiteId == site);
        var (from, until) = FinanceCommon.Bounds(q.From, q.To);
        if (from is { } f) query = query.Where(p => p.IssuedAt >= f);
        if (until is { } u) query = query.Where(p => p.IssuedAt < u);

        var today = TaxiCommon.StartOfTodayUtc();
        var by = await query.GroupBy(p => p.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var late = await query.CountAsync(p => p.Status == PermitStatus.Issued && p.IssuedAt < today, ct);
        var counts = new PermitCountsDto(by.GetValueOrDefault(PermitStatus.Issued), late, by.GetValueOrDefault(PermitStatus.Departed), by.GetValueOrDefault(PermitStatus.Cancelled));

        query = q.Folder?.ToLowerInvariant() switch
        {
            "issued" => query.Where(p => p.Status == PermitStatus.Issued),
            "late" => query.Where(p => p.Status == PermitStatus.Issued && p.IssuedAt < today),
            "departed" => query.Where(p => p.Status == PermitStatus.Departed),
            "cancelled" => query.Where(p => p.Status == PermitStatus.Cancelled),
            _ => query,
        };
        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PermitListDto(new PagedResult<PermitDto> { Items = await ToDtosAsync(rows, ct), Page = page, PageSize = size, TotalCount = total }, counts);
    }

    public async Task<Result<PermitDto>> CancelAsync(long id, string reason, CancellationToken ct = default)
    {
        if (await scope.IsSystemAdminAsync(ct)) return Result<PermitDto>.Fail(TaxiCommon.AdminRefusal);
        if (await FindAsync(id, ct) is not { ReceiptId: { } receipt } p) return Result<PermitDto>.Fail(TaxiCommon.NotFound);
        if (p.Status == PermitStatus.Departed) return Result<PermitDto>.Fail(TaxiCommon.DepartedRefusal);
        if (p.Status == PermitStatus.Cancelled) return Result<PermitDto>.Fail("الإذن ملغى مسبقاً");
        // The void decides (open shift, reason, whose receipt) and cancels the permit with it: PermitReceiptSource.
        var voided = await receipts.VoidAsync(receipt, reason, ct);
        return voided.Succeeded ? Result<PermitDto>.Ok((await ToDtosAsync([(await FindAsync(id, ct))!], ct))[0]) : Result<PermitDto>.Fail(voided.Error!);
    }

    public async Task<Result<RevealedMobileDto>> RevealMobileAsync(long id, CancellationToken ct = default)
    {
        if (await FindAsync(id, ct) is not { } p) return Result<RevealedMobileDto>.Fail(TaxiCommon.NotFound);
        if (p.MobileEnc is not { } blob) return Result<RevealedMobileDto>.Fail("لا توجد قيمة لعرضها");
        var value = await protector.UnprotectAsync(blob, ct);
        await audit.WriteAsync("SensitiveRevealed", TaxiCommon.Entity, p.Id, p.Number, newValues: "mobile", ct: ct);   // never the value
        return Result<RevealedMobileDto>.Ok(new RevealedMobileDto(value));
    }

    private async Task<DeparturePermit?> FindAsync(long id, CancellationToken ct) =>
        await (await TaxiCommon.VisibleAsync(db, scope, user, ct)).FirstOrDefaultAsync(p => p.Id == id, ct);

    private async Task<IReadOnlyList<PermitDto>> ToDtosAsync(IReadOnlyList<DeparturePermit> rows, CancellationToken ct)
    {
        var mayCancel = !await scope.IsSystemAdminAsync(ct) && await scope.HasPermissionAsync("TaxiPermits.Delete", ct);
        var voidable = mayCancel ? await receipts.VoidableAsync(rows.Where(p => p.Status == PermitStatus.Issued).Select(p => p.ReceiptId).OfType<long>().ToList(), ct) : null;
        return await TaxiCommon.ToDtosAsync(db, rows, protector, voidable, ct);
    }
}
