using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Taxi;

// التكاسي والعمومي. Enum values travel as names. Amounts are sent to the supervisor and the accountant only: the yard's
// till is blind (standards §8.3), and the gate has no business with money.

// ---- The yard: issue and collect ----

public sealed record PermitPriceDto(string Kind, decimal? Amount);

/// <param name="ShiftNumber">The reader's open taxi shift; null = nothing can be issued until one is opened.</param>
/// <param name="Prices">Today's price of each departure ticket; a null amount cannot be collected.</param>
public sealed record PermitDeskDto(string? ShiftNumber, string? SiteName, IReadOnlyList<PermitPriceDto> Prices);

/// <summary>What was last entered for a plate at this site, offered to save typing.</summary>
/// <param name="WaitingNumber">A permit of this vehicle that is paid and has not left yet.</param>
public sealed record KnownVehicleDto(string DriverName, string DriverPermitNumber, string Kind, string? WaitingNumber);

/// <param name="RequestKey">Made once per form: sending it again returns the permit already issued.</param>
/// <param name="Kind">One of the four departure tickets (<c>FeeKind</c>).</param>
/// <param name="CardReference">The terminal's approval number, when paid by card.</param>
public sealed record IssuePermitRequest(Guid RequestKey, string DriverPermitNumber, string DriverName, string PlateNumber, string? Mobile,
    string Kind, int PassengerCount, string Movement, string Method, string? CardReference);

/// <summary>A permit as whoever issued it sees it: no amount.</summary>
public sealed record MyPermitDto(long Id, string Number, string DriverName, string PlateNumber, string Kind, int PassengerCount,
    string Status, DateTime IssuedAt);

public sealed record TaxiFile(byte[] Content, string ContentType, string FileName);

public interface IPermitDeskService
{
    Task<PermitDeskDto> DeskAsync(CancellationToken ct = default);
    Task<KnownVehicleDto?> VehicleAsync(string plate, CancellationToken ct = default);
    /// <summary>The permits issued in the reader's open shift, to print one again.</summary>
    Task<IReadOnlyList<MyPermitDto>> MineAsync(CancellationToken ct = default);
    /// <summary>Issues the permit and collects its fee together, or does neither.</summary>
    Task<Result<MyPermitDto>> IssueAsync(IssuePermitRequest r, CancellationToken ct = default);
    /// <summary>The paper for the driver. Every print after the first says it is a copy.</summary>
    Task<Result<TaxiFile>> TicketAsync(long id, CancellationToken ct = default);
}

// ---- The gate ----

/// <param name="Refusal">Why this reader cannot let it out; null = they can.</param>
public sealed record GatePermitDto(long Id, string Number, string DriverName, string DriverPermitNumber, string PlateNumber, string Kind,
    int PassengerCount, string Movement, string Status, DateTime IssuedAt, DateTime? DepartedAt, int? GatePassengerCount, bool IsLate, string? Refusal);

public sealed record ConfirmDepartureRequest(int PassengerCount);

public interface IGateService
{
    /// <summary>Without a search, what waits at the reader's gate. With a receipt number or a plate, that vehicle's permits whatever
    /// their state: a paper already used must say so.</summary>
    Task<Result<IReadOnlyList<GatePermitDto>>> FindAsync(string? search, CancellationToken ct = default);
    Task<Result<GatePermitDto>> ConfirmAsync(long id, ConfirmDepartureRequest r, CancellationToken ct = default);
}

// ---- The supervisor and the accountant ----

/// <param name="IsLate">Paid on an earlier day and still not out.</param>
public sealed record PermitDto(long Id, string Number, string SiteName, string DriverName, string DriverPermitNumber, string PlateNumber,
    string? MobileMasked, string Kind, int PassengerCount, string Movement, decimal Amount, string Method, string Status, string IssuedByName,
    DateTime IssuedAt, string? GateEmployeeName, DateTime? DepartedAt, int? GatePassengerCount, string? CancelledByName, DateTime? CancelledAt,
    string? CancelReason, bool IsLate, bool CanCancel);

public sealed record PermitCountsDto(int Issued, int Late, int Departed, int Cancelled);

public sealed record PermitListDto(PagedResult<PermitDto> Page, PermitCountsDto Counts);

/// <param name="Folder">"issued", "late", "departed" or "cancelled"; anything else is all of them.</param>
public sealed record PermitQuery(string? Folder = null, string? Search = null, string? Kind = null, long? SiteId = null,
    DateOnly? From = null, DateOnly? To = null, int Page = 1, int PageSize = 25);

public sealed record RevealedMobileDto(string Value);

public interface IPermitService
{
    Task<PermitListDto> ListAsync(PermitQuery q, CancellationToken ct = default);
    /// <summary>Cancels the permit by voiding its receipt: the two always go together.</summary>
    Task<Result<PermitDto>> CancelAsync(long id, string reason, CancellationToken ct = default);
    Task<Result<RevealedMobileDto>> RevealMobileAsync(long id, CancellationToken ct = default);
}

// ---- Reports ----

public sealed record PermitReportQuery(DateOnly? From = null, DateOnly? To = null, long? SiteId = null, string? Format = null, int Page = 1, int PageSize = 25);

public sealed record PermitTotalDto(string Key, int Count, decimal Amount);

/// <summary>Cancelled permits are counted under <paramref name="ByStatus"/> only, at no amount: their money went back.</summary>
/// <param name="OwnLeftOut">The reader issued permits in this period; their till is blind to them, so they are not in the figures.</param>
public sealed record PermitSummaryDto(DateOnly From, DateOnly To, int Count, decimal Amount, IReadOnlyList<PermitTotalDto> ByStatus,
    IReadOnlyList<PermitTotalDto> ByKind, IReadOnlyList<PermitTotalDto> ByMovement, IReadOnlyList<PermitTotalDto> ByDay, bool OwnLeftOut);

/// <param name="Issue">"Passengers", "NotLeft" or "Cancelled".</param>
public sealed record GateIssueDto(string Issue, PermitDto Permit);

public interface IPermitReportService
{
    Task<Result<PagedResult<PermitDto>>> TicketsAsync(PermitReportQuery q, CancellationToken ct = default);
    Task<Result<PermitSummaryDto>> SummaryAsync(PermitReportQuery q, CancellationToken ct = default);
    Task<Result<IReadOnlyList<GateIssueDto>>> GateIssuesAsync(PermitReportQuery q, CancellationToken ct = default);
    /// <summary>"tickets", "summary" or "gate" on paper or in Excel. Audited.</summary>
    Task<Result<TaxiFile>> FileAsync(string report, PermitReportQuery q, CancellationToken ct = default);
}
