using Archiving.Domain.Core;

namespace Archiving.Domain.Finance;

// The shared cash desk (operations sequence §11.3): dated tariff → shift → receipts → blind count → reconciliation →
// bank deposit. Parking and taxis are separate systems that collect through it; neither has a till of its own.

/// <summary>The system money is collected for. A shift belongs to one, so each has its own till, reconciliation and deposits.</summary>
public enum RevenueStream
{
    Parking = 0,   // المبيت
    Taxi = 1,      // التكاسي والعمومي
}

/// <summary>What is being charged for. Prices are data (<see cref="Tariff"/>); only the kinds are code. Parking and the
/// four public transport tickets are those of the Authority's fee statement of 2026-12-06.</summary>
public enum FeeKind
{
    ParkingDay = 0,            // مبيت، لليوم
    ParkingViolationDay = 1,   // مخالفة اصطفاف، لليوم

    // A public vehicle leaves on one of these, by its size and where it takes its passengers.
    TaxiSevenSeat = 10,        // عمومي 7 ركاب، إلى المحافظات
    TaxiFourSeatOutside = 11,  // عمومي 4 ركاب، خارجي: إلى المحافظات
    TaxiFourSeatInside = 12,   // عمومي 4 ركاب، داخلي: إلى محافظة أريحا
    Bus = 13,                  // حافلة، إلى المحافظات

    PassengerReception = 20,   // تذكرة استقبال مسافر
}

public enum PaymentMethod { Cash = 0, Card = 1 }

/// <summary>A price from a date on. The one in force on a day is the latest that had started by then. Once a receipt
/// was issued on it, it never changes: a new price is a new row.</summary>
public class Tariff : CoreEntity
{
    public FeeKind Kind { get; set; }
    public decimal Amount { get; set; }
    public DateOnly FromDate { get; set; }
    /// <summary>The official decision behind the price, when known.</summary>
    public string? DecisionNumber { get; set; }
    public DateOnly? DecisionDate { get; set; }
    public string? Note { get; set; }
}

public enum CashShiftStatus
{
    Open = 0,         // collecting
    Closed = 1,       // no more receipts; the cashier has still to count (or to count again)
    Counted = 2,      // waiting for the accountant
    Reconciled = 3,   // approved; its cash can be deposited
}

/// <summary>وردية صندوق: one cashier, one system, one site, from opening to approval.</summary>
public class CashShift : CoreEntity
{
    public string Number { get; set; } = string.Empty;   // SH-YYYY-NNNN
    public RevenueStream Stream { get; set; }
    public long SiteId { get; set; }
    public long CashierEmployeeId { get; set; }
    public CashShiftStatus Status { get; set; } = CashShiftStatus.Open;
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }

    /// <summary>The last count. Earlier ones stay in <see cref="CashCount"/>.</summary>
    public decimal? CountedCash { get; set; }
    public DateTime? CountedAt { get; set; }
    /// <summary>What the receipts add up to, taken by the server when the count came in. Never sent to the cashier.</summary>
    public decimal? ExpectedCash { get; set; }
    public decimal? ExpectedCard { get; set; }
    /// <summary>Counted − expected: negative is a shortage. Never sent to the cashier.</summary>
    public decimal? Difference { get; set; }
    public string? DifferenceReason { get; set; }
    /// <summary>Why the accountant sent it back for another count.</summary>
    public string? ReturnReason { get; set; }

    public long? ReconciledBy { get; set; }
    public DateTime? ReconciledAt { get; set; }
    public long? BankDepositId { get; set; }

    public ICollection<Receipt> Receipts { get; set; } = new List<Receipt>();
    public ICollection<CashCount> Counts { get; set; } = new List<CashCount>();
}

/// <summary>One count of the till, as entered. A second count is a second row.</summary>
public class CashCount : CoreEntity
{
    public long CashShiftId { get; set; }
    public decimal Amount { get; set; }
    public string? Note { get; set; }

    public CashShift CashShift { get; set; } = null!;
}

/// <summary>
/// One movement of money in a shift. The till is the sum of these (golden rule 1), so a receipt is never edited or
/// removed: voiding adds a second one for the same amount with the opposite sign.
/// </summary>
public class Receipt : CoreEntity
{
    public string Number { get; set; } = string.Empty;
    public long CashShiftId { get; set; }
    public FeeKind Kind { get; set; }
    public long TariffId { get; set; }
    /// <summary>The record it was paid for, in the module that collected: "parking.request" + its id.</summary>
    public string SourceType { get; set; } = string.Empty;
    public long SourceId { get; set; }
    /// <summary>That record's own number, as people know it.</summary>
    public string Reference { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public decimal UnitAmount { get; set; }
    public decimal Amount { get; set; }                  // signed
    public PaymentMethod Method { get; set; }
    /// <summary>The terminal's approval number. Never a card number.</summary>
    public string? CardReference { get; set; }
    public DateTime IssuedAt { get; set; }

    public bool IsVoided { get; set; }
    /// <summary>Set on the opposite movement that voids another receipt, with the reason.</summary>
    public long? ReversesReceiptId { get; set; }
    public string? VoidReason { get; set; }

    public CashShift CashShift { get; set; } = null!;
}

public enum BankDepositStatus
{
    AwaitingSlip = 0,    // recorded; the bank's slip is missing
    AwaitingMatch = 1,   // slip attached; the accountant has still to match it
    Matched = 2,
    Cancelled = 3,
}

/// <summary>Cash of approved shifts taken to the bank together.</summary>
public class BankDeposit : CoreEntity
{
    public string Number { get; set; } = string.Empty;
    public RevenueStream Stream { get; set; }
    public long SiteId { get; set; }
    public DateOnly DepositDate { get; set; }
    /// <summary>The counted cash of its shifts, added up by the server.</summary>
    public decimal Amount { get; set; }
    public string? Note { get; set; }
    public BankDepositStatus Status { get; set; } = BankDepositStatus.AwaitingSlip;

    // The bank's slip.
    public string? SlipNumber { get; set; }
    public decimal? SlipAmount { get; set; }
    public string? SlipStorageKey { get; set; }
    public string? SlipContentType { get; set; }
    public string? SlipChecksum { get; set; }

    public string? DifferenceReason { get; set; }
    public long? MatchedBy { get; set; }
    public DateTime? MatchedAt { get; set; }
    public string? CancelReason { get; set; }

    public ICollection<CashShift> Shifts { get; set; } = new List<CashShift>();
}
