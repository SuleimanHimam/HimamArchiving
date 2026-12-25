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

/// <summary>What the authority's website reads and sends. No person is signed in: the caller proved itself with the service key, and
/// nothing about any other traveller or car leaves here.</summary>
public sealed class BookingGateway(AppDbContext db, IAuditWriter audit, INumberingService numbering, ISensitiveDataProtector protector, DocumentHasher hasher) : IBookingGateway
{
    public async Task<BookingOptionsDto> OptionsAsync(CancellationToken ct = default)
    {
        var lots = await db.ParkingLots.AsNoTracking().Where(l => l.Location.IsActive).OrderBy(l => l.Location.Name)
            .Select(l => new { l.Id, l.Location.Name, l.Location.SiteId, l.Capacity, l.IsVip }).ToListAsync(ct);
        var present = await ParkingCommon.PresentByLotAsync(db, ct);
        var booked = await db.ParkingBookings.AsNoTracking().Where(b => b.Status == BookingStatus.Waiting)
            .GroupBy(b => b.LotId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var sites = await FinanceCommon.SiteNamesAsync(db, ct);
        return new BookingOptionsDto(
            lots.GroupBy(l => l.SiteId).Select(g => new BookingSiteDto(g.Key, sites.GetValueOrDefault(g.Key, "—"),
                g.Select(l => new BookingLotDto(l.Id, l.Name, l.Capacity, present.GetValueOrDefault(l.Id), booked.GetValueOrDefault(l.Id),
                    Math.Max(0, l.Capacity - present.GetValueOrDefault(l.Id)), l.IsVip)).ToList())).OrderBy(s => s.Name).ToList(),
            await db.VehicleTypes.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).Select(t => new NamedDto(t.Id, t.Name)).ToListAsync(ct));
    }

    public async Task<Result<BookingReceivedDto>> BookAsync(NewBookingRequest r, CancellationToken ct = default)
    {
        var reference = CoreGuards.Clean(r.Reference);
        var (driver, plate, receiver) = (CoreGuards.Clean(r.DriverName), CoreGuards.Clean(r.PlateNumber), CoreGuards.CleanOrNull(r.OtherReceiverName));
        var plateKey = Permits.PlateKey(plate);
        if (reference.Length is 0 or > 64) return Fail("رقم الحجز في الموقع مطلوب، بطول 64 حرفاً على الأكثر");
        if (driver.Length is 0 or > 200) return Fail("اسم السائق مطلوب، بطول 200 حرف على الأكثر");
        if (plateKey.Length == 0 || plate.Length > 20) return Fail("رقم السيارة مطلوب، بطول 20 حرفاً على الأكثر");
        if (receiver?.Length > 200) return Fail("اسم المستلم البديل أطول من 200 حرف");
        if (Permits.Mobile(CoreGuards.Clean(r.Mobile)) is not { } mobile) return Fail("رقم الجوال غير صالح");
        // The website has one field for both papers.
        var kind = ParkingRules.DocumentNumber(DriverDocument.NationalId, r.DocumentNumber) is null ? DriverDocument.Passport : DriverDocument.NationalId;
        if (ParkingRules.DocumentNumber(kind, r.DocumentNumber) is not { } document) return Fail("رقم الهوية أو جواز السفر غير صالح");

        return await db.InTransactionAsync(async () =>
        {
            await db.LockAsync($"parking.booking-reference:{reference}", ct);
            if (await db.ParkingBookings.AsNoTracking().FirstOrDefaultAsync(b => b.ExternalReference == reference, ct) is { } done)
                return done.PlateKey == plateKey ? Ok(done) : Fail("رقم الحجز مستخدم لحجز آخر");

            // Checked for a new booking only: one sent again later still gets its answer.
            if (r.DepartureDate < HrCommon.TodayLocal()) return Fail("تاريخ المغادرة في الماضي");
            if (r.ReturnDate < r.DepartureDate) return Fail("تاريخ العودة قبل تاريخ المغادرة");
            var site = await db.ParkingLots.Where(l => l.Id == r.LotId && l.Location.IsActive).Select(l => (long?)l.Location.SiteId).FirstOrDefaultAsync(ct);
            if (site is null) return Fail("الموقف غير موجود");
            if (!await db.VehicleTypes.AnyAsync(t => t.Id == r.VehicleTypeId && t.IsActive, ct)) return Fail("نوع السيارة غير موجود");

            var b = new ParkingBooking
            {
                ExternalReference = reference, SiteId = site.Value, LotId = r.LotId, DocumentKind = kind,
                DocumentNumberEnc = await protector.ProtectAsync(document, ct), DocumentHash = await hasher.HashAsync(kind, document, ct),
                DriverName = driver, MobileEnc = await protector.ProtectAsync(mobile, ct), SearchKey = SearchText.Of($"{driver} {plate} {reference}"),
                PlateNumber = plate, PlateKey = plateKey, VehicleTypeId = r.VehicleTypeId, OtherReceiverName = receiver,
                DepartureDate = r.DepartureDate, ReturnDate = r.ReturnDate,
                Number = await FinanceCommon.NumberAsync(numbering, ParkingCommon.BookingNumbering, "طلبات الحجز المسبق", ct),
            };
            db.ParkingBookings.Add(b);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Created", ParkingCommon.BookingEntity, b.Id, b.Number, newValues: CoreGuards.Json(new { b.ExternalReference, b.PlateNumber, b.LotId }), ct: ct);
            return Ok(b);
        }, x => x.Succeeded, ct);

        static Result<BookingReceivedDto> Ok(ParkingBooking b) => Result<BookingReceivedDto>.Ok(new BookingReceivedDto(b.Number, b.ExternalReference, b.Status.ToString()));
        static Result<BookingReceivedDto> Fail(string error) => Result<BookingReceivedDto>.Fail(error);
    }
}
