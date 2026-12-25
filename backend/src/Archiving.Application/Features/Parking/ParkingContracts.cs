using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Parking;

// المبيت: taking a car in. Enum values travel as names. Document and mobile numbers leave the server masked; the whole
// value is its own audited call.

/// <param name="Present">Cars in it now, counted from the requests themselves.</param>
public sealed record LotDto(long Id, string Name, int Capacity, int Present, bool IsVip);

public sealed record NamedDto(long Id, string Name);

/// <param name="SiteName">Where the reader works today; null = nothing can be taken in, and <paramref name="Refusal"/> says why.</param>
/// <param name="Staff">Who may have driven the car to its place: the employees working at this crossing today.</param>
public sealed record IntakeDeskDto(string? SiteName, string? Refusal, IReadOnlyList<LotDto> Lots, IReadOnlyList<NamedDto> VehicleTypes, IReadOnlyList<NamedDto> Staff);

/// <summary>In a body, not in an address: an address is logged.</summary>
public sealed record DriverLookupRequest(string DocumentKind, string DocumentNumber);

/// <summary>What was last entered at this crossing for a document, offered to save typing.</summary>
/// <param name="MobileMasked">Kept as it is when the form is sent without a mobile.</param>
public sealed record KnownDriverDto(string DriverName, string MobileMasked, string PlateNumber, long VehicleTypeId, string? Color);

/// <summary>What is typed about a car, when it comes in and when it is corrected.</summary>
/// <param name="DocumentNumber">Empty in a correction = as it was.</param>
/// <param name="Mobile">Empty = as it was, or as this driver's last time.</param>
/// <param name="OtherReceiverDocument">Empty in a correction = as it was, for the same receiver.</param>
public sealed record CarDetails(string DocumentKind, string? DocumentNumber, string DriverName, string? Mobile, string PlateNumber, long VehicleTypeId,
    string? Color, long LotId, long ParkedByEmployeeId, int? Odometer, string? PaperTicketNumber, string? OtherReceiverName, string? OtherReceiverDocument,
    DateOnly? ExpectedReturnDate, string? Note);

/// <param name="RequestKey">Made once per form: sending it again returns the request already recorded.</param>
/// <param name="BookingId">The booking this car came by. Its document and mobile stand in for ones left empty.</param>
public sealed record ReceiveCarRequest(Guid RequestKey, CarDetails Car, long? BookingId = null);

/// <param name="Reason">Needed from the supervisor; not from whoever took the car in, inside their half hour.</param>
public sealed record CorrectCarRequest(CarDetails Car, string RowVersion, string? Reason);

public sealed record PhotoDto(long Id, string AddedByName, DateTime AddedAt);

public sealed record ChangeDto(string Field, string? Before, string? After);

public sealed record RequestEventDto(string Kind, string ByName, DateTime At, IReadOnlyList<ChangeDto> Changes, string? Reason);

/// <param name="Status">"New" while its half hour runs, then "Waiting"; or "Cancelled".</param>
/// <param name="SamePlateNumbers">Other cars in the crossing's car parks under the same plate: the same car twice, or a plate typed in part.</param>
/// <param name="CanCorrect">This reader may correct it now.</param>
public sealed record ParkingRequestDto(long Id, string Number, string KeyTag, string SiteName, string Status, string DocumentKind, string DocumentMasked,
    string DriverName, string MobileMasked, string PlateNumber, long VehicleTypeId, string VehicleType, string? Color, long LotId, string LotName,
    long ParkedByEmployeeId, string ParkedByName, int? Odometer, string? PaperTicketNumber, string? OtherReceiverName, string? OtherReceiverDocumentMasked,
    DateOnly? ExpectedReturnDate, string? Note, string ReceivedByName, DateTime ReceivedAt, DateTime EditableUntil, int PhotoCount, string? CancelledByName,
    DateTime? CancelledAt, string? CancelReason, IReadOnlyList<string> SamePlateNumbers, bool CanCorrect, bool CanCancel, string RowVersion);

public sealed record ParkingRequestDetailDto(ParkingRequestDto Request, IReadOnlyList<PhotoDto> Photos, IReadOnlyList<RequestEventDto> Events);

public sealed record ParkingCountsDto(int New, int Waiting, int Cancelled);

public sealed record ParkingListDto(PagedResult<ParkingRequestDto> Page, ParkingCountsDto Counts);

/// <param name="Folder">"new", "waiting" or "cancelled"; anything else is all of them.</param>
public sealed record ParkingQuery(string? Folder = null, string? Search = null, long? LotId = null, long? SiteId = null, int Page = 1, int PageSize = 25);

public sealed record RevealedValueDto(string Value);

public sealed record ParkingFile(byte[] Content, string ContentType, string FileName);

public sealed record PhotoFile(Stream Content, string ContentType);

/// <summary>استلام سيارة: whoever takes cars in, at the crossing they work at today.</summary>
public interface IParkingIntakeService
{
    Task<IntakeDeskDto> DeskAsync(CancellationToken ct = default);
    Task<Result<KnownDriverDto?>> DriverAsync(DriverLookupRequest r, CancellationToken ct = default);
    /// <summary>The number of the request a car is parked under now, or null.</summary>
    Task<string?> PresentAsync(string plate, CancellationToken ct = default);
    Task<Result<ParkingRequestDto>> ReceiveAsync(ReceiveCarRequest r, CancellationToken ct = default);
    /// <summary>What the reader took in and may still correct.</summary>
    Task<IReadOnlyList<ParkingRequestDto>> MineAsync(CancellationToken ct = default);
}

/// <summary>
/// One request, for whoever may have it: the supervisor and the accountant by site, and whoever took the car in while its
/// half hour runs. The same rules answer both screens.
/// </summary>
public interface IParkingRequestService
{
    Task<ParkingListDto> ListAsync(ParkingQuery q, CancellationToken ct = default);
    Task<Result<ParkingRequestDetailDto>> GetAsync(long id, CancellationToken ct = default);
    /// <summary>What a correction of it picks from: the lists of its own crossing.</summary>
    Task<Result<IntakeDeskDto>> OptionsAsync(long id, CancellationToken ct = default);
    Task<Result<ParkingRequestDto>> CorrectAsync(long id, CorrectCarRequest r, CancellationToken ct = default);
    Task<Result<ParkingRequestDto>> CancelAsync(long id, string reason, CancellationToken ct = default);
    Task<Result<PhotoDto>> AddPhotoAsync(long id, byte[] content, CancellationToken ct = default);
    Task<Result<PhotoFile>> OpenPhotoAsync(long id, long photoId, CancellationToken ct = default);
    Task<Result<bool>> RemovePhotoAsync(long id, long photoId, string reason, CancellationToken ct = default);
    /// <summary>وصل الاستلام, one for the traveller and one for the keys. Every print after the first says it is a copy.</summary>
    Task<Result<ParkingFile>> SlipAsync(long id, CancellationToken ct = default);
    /// <param name="field">"document", "mobile" or "receiver".</param>
    Task<Result<RevealedValueDto>> RevealAsync(long id, string field, CancellationToken ct = default);
}

/// <param name="Capacity">Null = not a car park of this system yet: nothing can be parked there.</param>
public sealed record LotSettingDto(long LocationId, string Name, long SiteId, string SiteName, int? Capacity, int Present, bool IsVip);

public sealed record SaveLotRequest(int Capacity, bool IsVip);

public sealed record VehicleTypeDto(long Id, string Name, bool IsActive);

public sealed record SaveVehicleTypeRequest(string Name, bool IsActive);

/// <summary>المواقف: capacities and the list of vehicle types.</summary>
public interface IParkingLotService
{
    /// <summary>Every car park the reader's sites have in core, with what is in it now.</summary>
    Task<IReadOnlyList<LotSettingDto>> LotsAsync(CancellationToken ct = default);
    Task<Result<bool>> SaveLotAsync(long locationId, SaveLotRequest r, CancellationToken ct = default);
    Task<IReadOnlyList<VehicleTypeDto>> VehicleTypesAsync(CancellationToken ct = default);
    /// <param name="id">Null = a new one.</param>
    Task<Result<VehicleTypeDto>> SaveVehicleTypeAsync(long? id, SaveVehicleTypeRequest r, CancellationToken ct = default);
}
