using Archiving.Domain.Core;

namespace Archiving.Domain.Parking;

// المبيت: a traveller leaves the car at the crossing until they are back (parking procedures guide; operations sequence
// §11.1). This is the first phase, the intake; handing the car back and collecting for it come with the day rule.

public enum ParkingStatus
{
    /// <summary>In the car park. Shown as new or waiting by its age: <see cref="ParkingRules.IsEditable"/>.</summary>
    Parked = 0,
    // 1 is kept for the hand-over (مسلّمة), which is the next phase.
    /// <summary>ملغى: recorded by mistake; final.</summary>
    Cancelled = 2,
}

public enum DriverDocument
{
    NationalId = 0,   // هوية
    Passport = 1,     // جواز سفر
}

/// <summary>What the parking system adds to a car park. Its name and crossing are core's (<see cref="SiteLocation"/>).</summary>
public class ParkingLot : CoreEntity
{
    public long SiteLocationId { get; set; }
    public int Capacity { get; set; }
    public bool IsVip { get; set; }

    public SiteLocation Location { get; set; } = null!;
}

/// <summary>نوع السيارة: a list the administrator keeps.</summary>
public class VehicleType : CoreEntity
{
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

/// <summary>طلب اصطفاف: one stay of one car.</summary>
public class ParkingRequest : CoreEntity
{
    public string Number { get; set; } = string.Empty;   // PRK-YYYY-NNNNNN
    /// <summary>Made by the screen for each new form: sent twice over a bad connection, it is still one car.</summary>
    public Guid RequestKey { get; set; }
    public long SiteId { get; set; }
    public long LotId { get; set; }

    public DriverDocument DocumentKind { get; set; }
    /// <summary>Encrypted (standards §7.3).</summary>
    public byte[] DocumentNumberEnc { get; set; } = [];
    /// <summary>A keyed hash of kind and number, so a driver is found without the number being readable.</summary>
    public byte[] DocumentHash { get; set; } = [];
    public string DriverName { get; set; } = string.Empty;
    public byte[] MobileEnc { get; set; } = [];
    /// <summary>What the list is searched in, folded to one Arabic spelling.</summary>
    public string SearchKey { get; set; } = string.Empty;

    public string PlateNumber { get; set; } = string.Empty;
    /// <summary>How the same plate is found however it was typed: <see cref="Taxi.Permits.PlateKey"/>.</summary>
    public string PlateKey { get; set; } = string.Empty;
    public long VehicleTypeId { get; set; }
    public string? Color { get; set; }
    public int? Odometer { get; set; }
    public string? PaperTicketNumber { get; set; }
    /// <summary>موظف المصف: who drove it to its place.</summary>
    public long ParkedByEmployeeId { get; set; }

    /// <summary>المستلم البديل: who may take the car besides the driver.</summary>
    public string? OtherReceiverName { get; set; }
    public byte[]? OtherReceiverDocumentEnc { get; set; }
    /// <summary>A reminder only. It never enters the fee.</summary>
    public DateOnly? ExpectedReturnDate { get; set; }
    public string? Note { get; set; }

    public ParkingStatus Status { get; set; } = ParkingStatus.Parked;
    public long ReceivedByEmployeeId { get; set; }
    /// <summary>The server's clock, never typed: the fee will be counted from it.</summary>
    public DateTime ReceivedAt { get; set; }

    public DateTime? CancelledAt { get; set; }
    public long? CancelledBy { get; set; }
    public string? CancelReason { get; set; }

    public ParkingLot Lot { get; set; } = null!;
    public VehicleType VehicleType { get; set; } = null!;
}

/// <summary>A picture of the car as it came in. The file is in the encrypted store; removing it is a soft delete with a reason.</summary>
public class RequestPhoto : CoreEntity
{
    public long RequestId { get; set; }
    public string StorageKey { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string Checksum { get; set; } = string.Empty;
    public string? RemoveReason { get; set; }
}

public enum RequestEventKind { Received = 0, Edited = 1, PhotoAdded = 2, PhotoRemoved = 3, Cancelled = 4, Printed = 5 }

/// <summary>What happened to a request, who did it (<c>created_by</c>) and when. Only ever added to.</summary>
public class RequestEvent : CoreEntity
{
    public long RequestId { get; set; }
    public RequestEventKind Kind { get; set; }
    /// <summary>Each changed field with its value before and after, as JSON. Personal numbers are masked.</summary>
    public string? Changes { get; set; }
    public string? Reason { get; set; }
}

/// <summary>The key of <see cref="ParkingRequest.DocumentHash"/>, itself encrypted under the server's key store. One row, made on first use.</summary>
public class DocumentHashKey : CoreEntity
{
    public byte[] KeyEnc { get; set; } = [];
}
