using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Finance;

// The shared cash desk (الصندوق المشترك). Enum values travel as names.

// ---- Tariffs ----

/// <param name="InForce">The price charged today for its kind.</param>
/// <param name="IsUsed">A receipt was issued on it: it can no longer be edited or removed.</param>
public sealed record TariffDto(long Id, string Kind, string Stream, decimal Amount, DateOnly FromDate, string? DecisionNumber,
    DateOnly? DecisionDate, string? Note, bool InForce, bool IsUsed, string RowVersion);

public sealed record SaveTariffRequest(string Kind, decimal Amount, DateOnly FromDate, string? DecisionNumber, DateOnly? DecisionDate,
    string? Note, string? RowVersion = null);

public interface ITariffService
{
    Task<IReadOnlyList<TariffDto>> ListAsync(CancellationToken ct = default);
    Task<Result<TariffDto>> SaveAsync(long? id, SaveTariffRequest r, CancellationToken ct = default);
    Task<Result<bool>> DeleteAsync(long id, CancellationToken ct = default);
}

// ---- The cashier's side: blind ----

/// <summary>A shift as its own cashier sees it. No total, expected amount or difference: the count is blind (standards §8.3),
/// before it and after it.</summary>
/// <param name="ReturnReason">Set while the accountant is asking for another count.</param>
public sealed record MyShiftDto(long Id, string Number, string Stream, string SiteName, string Status, DateTime OpenedAt, DateTime? ClosedAt,
    DateTime? CountedAt, decimal? CountedCash, string? ReturnReason);

/// <summary>A receipt as its own cashier sees it, to find and reprint it: without its amount, for the same reason.</summary>
public sealed record MyReceiptDto(long Id, string Number, string Kind, string Reference, string Method, DateTime IssuedAt, bool IsVoided);

/// <param name="IsEmployee">False for a login without an active employee record: it cannot open a shift.</param>
/// <param name="SiteId">Where the employee works today.</param>
public sealed record MyCashDeskDto(bool IsEmployee, long? SiteId, IReadOnlyList<MyShiftDto> Shifts);

public sealed record OpenShiftRequest(string Stream, long SiteId);
public sealed record CountCashRequest(decimal Amount, string? Note);

// ---- The accountant's side ----

/// <param name="ExpectedCash">Null until the cashier has counted.</param>
/// <param name="IsMine">The reader was its cashier, so the figures are withheld and the decision is somebody else's.</param>
public sealed record ShiftListItemDto(long Id, string Number, string Stream, string SiteName, string CashierName, string Status, DateTime OpenedAt,
    DateTime? ClosedAt, decimal? CountedCash, decimal? ExpectedCash, decimal? ExpectedCard, decimal? Difference, string? DepositNumber, bool IsMine);

public sealed record CashCountDto(decimal Amount, string? Note, DateTime At);

public sealed record FeeTotalDto(string Kind, string Method, int Count, decimal Amount);

public sealed record ShiftReviewDto(ShiftListItemDto Shift, string? DifferenceReason, string? ReturnReason, string? ReconciledByName,
    DateTime? ReconciledAt, IReadOnlyList<CashCountDto> Counts, IReadOnlyList<FeeTotalDto> Totals, IReadOnlyList<ReceiptDto> Receipts);

public sealed record ShiftQuery(string? Stream = null, long? SiteId = null, string? Status = null, bool OnlyDifferences = false,
    DateOnly? From = null, DateOnly? To = null, int Page = 1, int PageSize = 25);

public sealed record ApproveShiftRequest(string? DifferenceReason);

public interface ICashShiftService
{
    Task<MyCashDeskDto> MineAsync(CancellationToken ct = default);
    Task<Result<IReadOnlyList<MyReceiptDto>>> MyReceiptsAsync(long shiftId, CancellationToken ct = default);
    Task<Result<MyShiftDto>> OpenAsync(OpenShiftRequest r, CancellationToken ct = default);
    /// <summary>Ends collecting. The count follows on its own, so an interrupted one can be finished later.</summary>
    Task<Result<MyShiftDto>> CloseAsync(long id, CancellationToken ct = default);
    Task<Result<MyShiftDto>> CountAsync(long id, CountCashRequest r, CancellationToken ct = default);

    Task<PagedResult<ShiftListItemDto>> ListAsync(ShiftQuery q, CancellationToken ct = default);
    Task<Result<ShiftReviewDto>> ReviewAsync(long id, CancellationToken ct = default);
    Task<Result<ShiftReviewDto>> ApproveAsync(long id, ApproveShiftRequest r, CancellationToken ct = default);
    /// <summary>Back to the cashier for another count, with a reason.</summary>
    Task<Result<ShiftReviewDto>> ReturnAsync(long id, string reason, CancellationToken ct = default);
}

// ---- Receipts ----

public sealed record ReceiptDto(long Id, string Number, long ShiftId, string ShiftNumber, string SiteName, string CashierName, string Kind,
    string Reference, int Quantity, decimal UnitAmount, decimal Amount, string Method, string? CardReference, DateTime IssuedAt,
    bool IsVoided, long? ReversesReceiptId, string? VoidReason, bool CanVoid);

public sealed record ReceiptQuery(string? Search = null, string? Kind = null, DateOnly? From = null, DateOnly? To = null, int Page = 1, int PageSize = 25);

/// <summary>What a module asks the cash desk to collect. It names the fee, never the amount: the server prices it.</summary>
/// <param name="Kind">A <c>FeeKind</c> name.</param>
/// <param name="Quantity">Days, or tickets.</param>
/// <param name="PriceOn">The day whose tariff applies (Palestine date).</param>
/// <param name="SourceType">The collecting module's record type, e.g. "parking.request".</param>
/// <param name="Reference">That record's number, for people.</param>
public sealed record CollectRequest(string Kind, int Quantity, DateOnly PriceOn, string Method, string SourceType, long SourceId,
    string Reference, string? CardReference = null);

/// <summary>What was collected, for the module that asked: it prints the amount on the customer's receipt.</summary>
public sealed record CollectedDto(long ReceiptId, string Number, int Quantity, decimal UnitAmount, decimal Amount, DateTime IssuedAt);

/// <summary>The caller's open shift of one system: which till, and where it stands.</summary>
public sealed record OpenTillDto(string Number, long SiteId, string SiteName, DateTime OpenedAt);

/// <summary>
/// The only way in for money (standards §3.3: modules talk through declared interfaces). There is no endpoint for it:
/// parking and taxis call it inside the transaction that delivers the car or issues the permit.
/// </summary>
public interface ICashDesk
{
    /// <summary>The price in force on a day, to show before collecting; null = none was entered.</summary>
    Task<decimal?> PriceAsync(string kind, DateOnly day, CancellationToken ct = default);

    /// <summary>The caller's open shift for a <c>RevenueStream</c>, or null.</summary>
    Task<OpenTillDto?> OpenTillAsync(string stream, CancellationToken ct = default);

    /// <summary>Issues a receipt in the caller's open shift. Refused without one (golden rule 8).</summary>
    Task<Result<CollectedDto>> CollectAsync(CollectRequest r, CancellationToken ct = default);
}

/// <summary>
/// A module whose records are paid for at the cash desk. Voiding a receipt takes its record along, in the same transaction
/// and from whichever screen the void started: otherwise the record would stand unpaid.
/// </summary>
public interface IReceiptSource
{
    /// <summary>The <see cref="CollectRequest.SourceType"/> of its receipts.</summary>
    string SourceType { get; }

    /// <summary>Which of these records can no longer be undone, so their receipts are not offered for voiding.</summary>
    Task<IReadOnlySet<long>> SettledAsync(IReadOnlyCollection<long> sourceIds, CancellationToken ct = default);

    /// <summary>Called with the shift held, before the money goes back. An answer is the reason the void is refused.</summary>
    Task<string?> OnVoidingAsync(long sourceId, string reason, CancellationToken ct = default);
}

public interface IReceiptService
{
    Task<PagedResult<ReceiptDto>> ListAsync(ReceiptQuery q, CancellationToken ct = default);
    /// <summary>Which of these receipts still stand in a shift that is collecting, so a void is possible.</summary>
    Task<IReadOnlySet<long>> VoidableAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default);
    Task<Result<ReceiptDto>> VoidAsync(long id, string reason, CancellationToken ct = default);
}

// ---- Bank deposits ----

public sealed record DepositShiftDto(long Id, string Number, string CashierName, DateTime OpenedAt, decimal CountedCash);

/// <param name="Difference">Slip − deposit: null until the slip is attached.</param>
/// <param name="CanMatch">The reader neither recorded it nor was the cashier of a shift in it.</param>
public sealed record BankDepositDto(long Id, string Number, string Stream, long SiteId, string SiteName, DateOnly DepositDate, decimal Amount,
    string Status, string? Note, string? SlipNumber, decimal? SlipAmount, bool HasSlip, decimal? Difference, string? DifferenceReason,
    string? RecordedByName, string? MatchedByName, DateTime? MatchedAt, string? CancelReason, IReadOnlyList<DepositShiftDto> Shifts,
    bool CanMatch, bool CanEdit);

public sealed record DepositQuery(string? Stream = null, long? SiteId = null, string? Status = null, int Page = 1, int PageSize = 25);

public sealed record CreateDepositRequest(string Stream, long SiteId, DateOnly DepositDate, IReadOnlyList<long> ShiftIds, string? Note);

public interface IBankDepositService
{
    /// <summary>Approved shifts whose cash has not gone to the bank: the caller's own, or all of them for the accountant.</summary>
    Task<Result<IReadOnlyList<DepositShiftDto>>> PendingShiftsAsync(string stream, long siteId, CancellationToken ct = default);
    Task<PagedResult<BankDepositDto>> ListAsync(DepositQuery q, CancellationToken ct = default);
    Task<Result<BankDepositDto>> CreateAsync(CreateDepositRequest r, CancellationToken ct = default);
    Task<Result<BankDepositDto>> AttachSlipAsync(long id, string slipNumber, decimal slipAmount, byte[] content, CancellationToken ct = default);
    Task<Result<AttachmentDownload>> OpenSlipAsync(long id, CancellationToken ct = default);
    Task<Result<BankDepositDto>> MatchAsync(long id, string? differenceReason, CancellationToken ct = default);
    Task<Result<BankDepositDto>> CancelAsync(long id, string reason, CancellationToken ct = default);
}
