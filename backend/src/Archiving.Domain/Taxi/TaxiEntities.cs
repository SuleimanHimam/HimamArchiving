using Archiving.Domain.Core;
using Archiving.Domain.Finance;

namespace Archiving.Domain.Taxi;

// التكاسي والعمومي: the yard fills in the permit and collects its fee, then the gate lets the vehicle out
// (operations sequence §11.2). The money is the shared cash desk's; nothing here holds a balance.

public enum PermitStatus
{
    Issued = 0,      // بانتظار البوابة: paid, and the vehicle may leave
    Departed = 1,    // غادرت: final
    Cancelled = 2,   // ملغى: its receipt was voided; final
}

/// <summary>نوع الحركة, as the old system lists it. Recorded and reported; it does not change the fee.</summary>
public enum TaxiMovement
{
    Internal = 1,    // نقل داخلي
    Remaining = 2,   // باقي حمل
    Private = 3,     // تكسي خاص
    FullLoad = 4,    // تسكير حمل
}

/// <summary>
/// إذن مغادرة. Issued and paid in one transaction, so there is no permit without a receipt. The paper is in the driver's
/// hand from then on, so it is never edited: a wrong one is cancelled and another is issued.
/// </summary>
public class DeparturePermit : CoreEntity
{
    /// <summary>The receipt's number, which is also the permit's, as on the old paper. Null only inside the transaction that issues it.</summary>
    public string? Number { get; set; }
    public long? ReceiptId { get; set; }
    /// <summary>Made by the screen for each new permit: a request sent twice over a bad connection issues and charges once.</summary>
    public Guid RequestKey { get; set; }
    public long SiteId { get; set; }

    /// <summary>رقم البيرمت: the driver's own permit, as they show it. Not checked against any register yet.</summary>
    public string DriverPermitNumber { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string PlateNumber { get; set; } = string.Empty;
    /// <summary><see cref="Permits.PlateKey"/>: how the same plate is found however it was typed.</summary>
    public string PlateKey { get; set; } = string.Empty;
    /// <summary>What the list is searched in, folded to one Arabic spelling.</summary>
    public string SearchKey { get; set; } = string.Empty;
    /// <summary>The driver's mobile, encrypted (standards §7.3).</summary>
    public byte[]? MobileEnc { get; set; }

    public FeeKind Kind { get; set; }
    public TaxiMovement Movement { get; set; }
    public int PassengerCount { get; set; }
    /// <summary>What the cash desk charged and how, as printed on the paper.</summary>
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }

    public PermitStatus Status { get; set; } = PermitStatus.Issued;
    public long IssuedByEmployeeId { get; set; }
    public DateTime IssuedAt { get; set; }
    public int PrintCount { get; set; }

    public long? GateEmployeeId { get; set; }
    public DateTime? DepartedAt { get; set; }
    /// <summary>How many passengers the gate counted. A difference is recorded, not refused.</summary>
    public int? GatePassengerCount { get; set; }

    public DateTime? CancelledAt { get; set; }
    public long? CancelledBy { get; set; }
    public string? CancelReason { get; set; }
}
