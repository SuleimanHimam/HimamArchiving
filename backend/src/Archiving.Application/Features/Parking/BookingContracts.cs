using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Parking;

// الحجز المسبق. Two sides: the authority's website sends bookings, server to server; the crossing takes the cars in from them.

// ---- The website's side ----

/// <param name="Present">Cars in it now. <paramref name="Booked"/>: bookings whose cars have not come; they hold no place.</param>
public sealed record BookingLotDto(long Id, string Name, int Capacity, int Present, int Booked, int Available, bool IsVip);

public sealed record BookingSiteDto(long Id, string Name, IReadOnlyList<BookingLotDto> Lots);

/// <summary>What the website's form picks from.</summary>
public sealed record BookingOptionsDto(IReadOnlyList<BookingSiteDto> Sites, IReadOnlyList<NamedDto> VehicleTypes);

/// <param name="Reference">The website's own number for the booking: sending it again answers with the booking already recorded.</param>
/// <param name="DocumentNumber">An ID (eight or nine digits) or a passport; which one is read from the number itself.</param>
public sealed record NewBookingRequest(string? Reference, string? DriverName, string? Mobile, string? DocumentNumber, string? PlateNumber, long VehicleTypeId,
    long LotId, string? OtherReceiverName, DateOnly DepartureDate, DateOnly ReturnDate);

public sealed record BookingReceivedDto(string Number, string Reference, string Status);

public interface IBookingGateway
{
    Task<BookingOptionsDto> OptionsAsync(CancellationToken ct = default);
    Task<Result<BookingReceivedDto>> BookAsync(NewBookingRequest r, CancellationToken ct = default);
}

// ---- The crossing's side ----

/// <param name="Status">"Waiting", "Received" or "Cancelled".</param>
/// <param name="RequestNumber">The request its car was taken in under.</param>
public sealed record BookingDto(long Id, string Number, string Reference, string SiteName, string Status, string DocumentKind, string DocumentMasked, string DriverName,
    string MobileMasked, string PlateNumber, long VehicleTypeId, string VehicleType, long LotId, string LotName, string? OtherReceiverName, DateOnly DepartureDate,
    DateOnly ReturnDate, DateTime BookedAt, string? RequestNumber, string? ClosedByName, DateTime? ClosedAt, string? CancelReason, bool CanCancel);

public sealed record BookingCountsDto(int Waiting, int Received, int Cancelled);

public sealed record BookingListDto(PagedResult<BookingDto> Page, BookingCountsDto Counts);

/// <param name="Folder">"waiting", "received" or "cancelled"; anything else is all of them.</param>
public sealed record BookingQuery(string? Folder = null, string? Search = null, long? SiteId = null, int Page = 1, int PageSize = 25);

/// <summary>طلبات الحجز المسبق of the reader's crossing, or of every crossing for the accountant.</summary>
public interface IBookingService
{
    Task<BookingListDto> ListAsync(BookingQuery q, CancellationToken ct = default);
    Task<Result<BookingDto>> GetAsync(long id, CancellationToken ct = default);
    Task<Result<BookingDto>> CancelAsync(long id, string reason, CancellationToken ct = default);
}
