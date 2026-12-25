using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Core;
using Archiving.Domain.Parking;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>استلام سيارة, at the crossing the reader works at today.</summary>
public sealed class ParkingIntakeService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, INumberingService numbering,
    ISensitiveDataProtector protector, DocumentHasher hasher, CarForm form) : IParkingIntakeService
{
    public async Task<IntakeDeskDto> DeskAsync(CancellationToken ct = default)
    {
        var (_, site, refusal) = await WhoAsync(ct);
        return site is { } here ? await ParkingCommon.DeskAsync(db, here, refusal, ct) : new IntakeDeskDto(null, refusal, [], [], []);
    }

    public async Task<Result<KnownDriverDto?>> DriverAsync(DriverLookupRequest r, CancellationToken ct = default)
    {
        var (_, site, refusal) = await WhoAsync(ct);
        if (refusal is not null) return Result<KnownDriverDto?>.Fail(refusal);
        if (!Enum.TryParse<DriverDocument>(r.DocumentKind, true, out var kind) || !Enum.IsDefined(kind) || ParkingRules.DocumentNumber(kind, r.DocumentNumber) is not { } number)
            return Result<KnownDriverDto?>.Ok(null);
        var last = await form.LastOfAsync(site!.Value, await hasher.HashAsync(kind, number, ct), ct);
        return Result<KnownDriverDto?>.Ok(last is null ? null : new KnownDriverDto(last.DriverName,
            ISensitiveDataProtector.Mask(await protector.UnprotectAsync(last.MobileEnc, ct)), last.PlateNumber, last.VehicleTypeId, last.Color));
    }

    public async Task<string?> PresentAsync(string plate, CancellationToken ct = default)
    {
        var key = Permits.PlateKey(plate);
        var (_, site, refusal) = await WhoAsync(ct);
        return key.Length == 0 || refusal is not null ? null : await ParkingCommon.PresentNumberAsync(db, site!.Value, key, ct);
    }

    public async Task<IReadOnlyList<ParkingRequestDto>> MineAsync(CancellationToken ct = default)
    {
        if (await HrCommon.CurrentEmployeeAsync(db, user, ct) is not { } me) return [];
        var since = DateTime.UtcNow - ParkingRules.EditGrace;
        var rows = await db.ParkingRequests.AsNoTracking().Where(p => p.ReceivedByEmployeeId == me.Id && p.Status == ParkingStatus.Parked && p.ReceivedAt > since)
            .OrderByDescending(p => p.Id).ToListAsync(ct);
        return await ParkingCommon.ToDtosAsync(db, rows, protector, _ => (true, false), ct);
    }

    public async Task<Result<ParkingRequestDto>> ReceiveAsync(ReceiveCarRequest r, CancellationToken ct = default)
    {
        if (r.RequestKey == Guid.Empty || r.Car is null) return Fail("الطلب غير صالح. حدّث الصفحة");
        return await db.InTransactionAsync(async () =>
        {
            var (me, site, refusal) = await WhoAsync(ct);
            if (refusal is not null) return Fail(refusal);

            // The same form sent again because the answer was lost: one car.
            await db.LockAsync($"parking.form:{r.RequestKey}", ct);
            if (await db.ParkingRequests.AsNoTracking().FirstOrDefaultAsync(x => x.RequestKey == r.RequestKey, ct) is { } done)
                return done.ReceivedByEmployeeId == me!.Id && done.PlateKey == Permits.PlateKey(r.Car.PlateNumber)
                    ? await DtoAsync(done)
                    : Fail($"سُجّل الطلب {done.Number} من هذا النموذج ببيانات أخرى. حدّث الصفحة");

            var p = new ParkingRequest { RequestKey = r.RequestKey, SiteId = site!.Value, ReceivedByEmployeeId = me!.Id };
            var (car, booking) = (r.Car, (ParkingBooking?)null);
            if (r.BookingId is { } bookingId)
            {
                await ParkingCommon.LockBookingAsync(db, bookingId, ct);
                booking = await db.ParkingBookings.FirstOrDefaultAsync(b => b.Id == bookingId && b.SiteId == site.Value, ct);
                if (booking is null) return Fail("الحجز غير موجود");
                if (booking.Status != BookingStatus.Waiting) return Fail(ParkingCommon.Closed(booking));
                car = await FromBookingAsync(car, booking, ct);
            }
            var (error, _) = await form.ApplyAsync(p, car, ct);
            if (error is not null) return Fail(error);
            p.ReceivedAt = DateTime.UtcNow;
            p.Number = await FinanceCommon.NumberAsync(numbering, ParkingCommon.RequestNumbering, "طلبات الاصطفاف", ct);
            db.ParkingRequests.Add(p);
            await db.SaveChangesAsync(ct);
            db.ParkingEvents.Add(ParkingCommon.Event(p, RequestEventKind.Received));
            if (booking is not null) (booking.Status, booking.RequestId, booking.ClosedAt, booking.ClosedBy) = (BookingStatus.Received, p.Id, p.ReceivedAt, user.UserId);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Created", ParkingCommon.Entity, p.Id, p.Number, newValues: CoreGuards.Json(new { p.PlateNumber, p.LotId, p.VehicleTypeId, Booking = booking?.Number }), ct: ct);
            return await DtoAsync(p);
        }, x => x.Succeeded, ct);

        async Task<Result<ParkingRequestDto>> DtoAsync(ParkingRequest p) =>
            Result<ParkingRequestDto>.Ok((await ParkingCommon.ToDtosAsync(db, [p], protector,
                x => (ParkingRules.IsEditable(x.Status, x.ReceivedAt, DateTime.UtcNow), false), ct))[0]);
    }

    /// <summary>The personal numbers left empty are the ones the traveller booked with: the attendant only ever saw them masked.</summary>
    private async Task<CarDetails> FromBookingAsync(CarDetails car, ParkingBooking b, CancellationToken ct) => car with
    {
        DocumentNumber = CoreGuards.CleanOrNull(car.DocumentNumber) is null && string.Equals(car.DocumentKind, b.DocumentKind.ToString(), StringComparison.OrdinalIgnoreCase)
            ? await protector.UnprotectAsync(b.DocumentNumberEnc, ct) : car.DocumentNumber,
        Mobile = CoreGuards.CleanOrNull(car.Mobile) is null ? await protector.UnprotectAsync(b.MobileEnc, ct) : car.Mobile,
    };

    /// <summary>Who takes cars in and where, or why this reader cannot.</summary>
    private async Task<(Employee? Me, long? Site, string? Refusal)> WhoAsync(CancellationToken ct)
    {
        if (await scope.IsSystemAdminAsync(ct)) return (null, null, ParkingCommon.AdminRefusal);
        if (await FinanceCommon.CashierAsync(db, user, ct) is not { } me) return (null, null, FinanceCommon.NoEmployee);
        return await FinanceCommon.SiteTodayAsync(db, me, ct) is { } site ? (me, site, null) : (me, null, ParkingCommon.NoSite);
    }

    private static Result<ParkingRequestDto> Fail(string error) => Result<ParkingRequestDto>.Fail(error);
}
