using Archiving.Domain.Core;

namespace Archiving.Domain.Parking;

public enum BookingStatus
{
    /// <summary>بانتظار الوصول: the traveller booked, the car has not come.</summary>
    Waiting = 0,
    /// <summary>The car came and was taken in: <see cref="ParkingBooking.RequestId"/>.</summary>
    Received = 1,
    Cancelled = 2,
}

/// <summary>طلب حجز مسبق: what a traveller typed on the authority's website before travelling. It is a wish, not a car: it holds no
/// place and is counted in no car park until the attendant takes the car in from it.</summary>
public class ParkingBooking : CoreEntity
{
    public string Number { get; set; } = string.Empty;   // BKG-YYYY-NNNNNN
    /// <summary>The website's own number for it. Sent twice, it is still one booking.</summary>
    public string ExternalReference { get; set; } = string.Empty;
    public long SiteId { get; set; }
    public long LotId { get; set; }

    public DriverDocument DocumentKind { get; set; }
    /// <summary>Encrypted (standards §7.3), like <see cref="MobileEnc"/>.</summary>
    public byte[] DocumentNumberEnc { get; set; } = [];
    public byte[] DocumentHash { get; set; } = [];
    public string DriverName { get; set; } = string.Empty;
    public byte[] MobileEnc { get; set; } = [];
    public string SearchKey { get; set; } = string.Empty;

    public string PlateNumber { get; set; } = string.Empty;
    public string PlateKey { get; set; } = string.Empty;
    public long VehicleTypeId { get; set; }
    public string? OtherReceiverName { get; set; }
    public DateOnly DepartureDate { get; set; }
    public DateOnly ReturnDate { get; set; }

    public BookingStatus Status { get; set; } = BookingStatus.Waiting;
    public long? RequestId { get; set; }
    public DateTime? ClosedAt { get; set; }
    public long? ClosedBy { get; set; }
    public string? CancelReason { get; set; }

    public ParkingLot Lot { get; set; } = null!;
    public VehicleType VehicleType { get; set; } = null!;
}
