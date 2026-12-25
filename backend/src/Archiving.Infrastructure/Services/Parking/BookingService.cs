using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Parking;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>طلبات الحجز المسبق at the crossing. Taking a car in from one is the intake's: <see cref="ParkingIntakeService"/>.</summary>
public sealed class BookingService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, ISensitiveDataProtector protector, DocumentHasher hasher) : IBookingService
{
    private const int MaxPageSize = 200;
    private const string NotFound = "الحجز غير موجود";

    public async Task<BookingListDto> ListAsync(BookingQuery q, CancellationToken ct = default)
    {
        var query = await VisibleAsync(ct);
        foreach (var term in SearchText.Terms(q.Search))
        {
            var (plate, number) = (Permits.PlateKey(term), term.ToUpperInvariant());
            var (id, passport) = await hasher.TermAsync(term, ct);
            query = plate.Length == 0 ? query.Where(b => b.SearchKey.Contains(term))
                : query.Where(b => b.SearchKey.Contains(term) || b.Number.Contains(number) || b.PlateKey.Contains(plate) || b.DocumentHash == id || b.DocumentHash == passport);
        }
        if (q.SiteId is { } site) query = query.Where(b => b.SiteId == site);
        var by = await query.GroupBy(b => b.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var counts = new BookingCountsDto(by.GetValueOrDefault(BookingStatus.Waiting), by.GetValueOrDefault(BookingStatus.Received), by.GetValueOrDefault(BookingStatus.Cancelled));
        if (Enum.TryParse<BookingStatus>(q.Folder, true, out var folder) && Enum.IsDefined(folder)) query = query.Where(b => b.Status == folder);

        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(b => b.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new BookingListDto(new PagedResult<BookingDto> { Items = await ToDtosAsync(rows, ct), Page = page, PageSize = size, TotalCount = total }, counts);
    }

    public async Task<Result<BookingDto>> GetAsync(long id, CancellationToken ct = default) =>
        await (await VisibleAsync(ct)).FirstOrDefaultAsync(b => b.Id == id, ct) is { } b
            ? Result<BookingDto>.Ok((await ToDtosAsync([b], ct))[0])
            : Result<BookingDto>.Fail(NotFound);

    public async Task<Result<BookingDto>> CancelAsync(long id, string reason, CancellationToken ct = default)
    {
        if (await scope.IsSystemAdminAsync(ct)) return Result<BookingDto>.Fail(ParkingCommon.AdminRefusal);
        if (FinanceCommon.Reason(reason) is not { } why) return Result<BookingDto>.Fail("سبب الإلغاء مطلوب، بطول 1000 حرف على الأكثر");
        return await db.InTransactionAsync(async () =>
        {
            await ParkingCommon.LockBookingAsync(db, id, ct);
            if (await (await VisibleAsync(ct)).AsTracking().FirstOrDefaultAsync(b => b.Id == id, ct) is not { } b) return Result<BookingDto>.Fail(NotFound);
            if (b.Status != BookingStatus.Waiting) return Result<BookingDto>.Fail(ParkingCommon.Closed(b));
            (b.Status, b.ClosedAt, b.ClosedBy, b.CancelReason) = (BookingStatus.Cancelled, DateTime.UtcNow, user.UserId, why);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Cancelled", ParkingCommon.BookingEntity, b.Id, b.Number, newValues: why, ct: ct);
            return Result<BookingDto>.Ok((await ToDtosAsync([b], ct))[0]);
        }, x => x.Succeeded, ct);
    }

    private async Task<IQueryable<ParkingBooking>> VisibleAsync(CancellationToken ct)
    {
        var (all, site) = await ParkingCommon.ReachAsync(db, scope, user, ct);
        return db.ParkingBookings.AsNoTracking().Where(b => all || b.SiteId == site);
    }

    private async Task<IReadOnlyList<BookingDto>> ToDtosAsync(IReadOnlyList<ParkingBooking> rows, CancellationToken ct)
    {
        var (sites, lots) = (await FinanceCommon.SiteNamesAsync(db, ct), await ParkingCommon.LotNamesAsync(db, ct));
        var types = await db.VehicleTypes.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var users = await FinanceCommon.UserNamesAsync(db, rows.Select(b => b.ClosedBy), ct);
        var ids = rows.Where(b => b.RequestId != null).Select(b => b.RequestId!.Value).ToList();
        var requests = await db.ParkingRequests.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Number, ct);
        var cancels = !await scope.IsSystemAdminAsync(ct) && await scope.HasPermissionAsync("ParkingBookings.Delete", ct);
        async Task<string> Masked(byte[] value) => ISensitiveDataProtector.Mask(await protector.UnprotectAsync(value, ct));

        var list = new List<BookingDto>(rows.Count);
        foreach (var b in rows)
            list.Add(new BookingDto(b.Id, b.Number, b.ExternalReference, sites.GetValueOrDefault(b.SiteId, "—"), b.Status.ToString(), b.DocumentKind.ToString(),
                await Masked(b.DocumentNumberEnc), b.DriverName, await Masked(b.MobileEnc), b.PlateNumber, b.VehicleTypeId, types.GetValueOrDefault(b.VehicleTypeId, "—"),
                b.LotId, lots.GetValueOrDefault(b.LotId, "—"), b.OtherReceiverName, b.DepartureDate, b.ReturnDate, b.CreatedAt,
                b.RequestId is { } p ? requests.GetValueOrDefault(p) : null, b.ClosedBy is { } c ? users.GetValueOrDefault(c) : null, b.ClosedAt, b.CancelReason,
                cancels && b.Status == BookingStatus.Waiting));
        return list;
    }
}
