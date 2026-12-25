using Archiving.Application.Common.Models;

namespace Archiving.Application.Features.Parking;

/// <param name="Status">"New", "Waiting" or "Cancelled"; anything else is all of them.</param>
public sealed record ParkingReportQuery(DateOnly? From = null, DateOnly? To = null, long? SiteId = null, string? Status = null, string? Format = null, int Page = 1, int PageSize = 25);

public sealed record ParkingTotalDto(string Key, int Count);

/// <param name="Count">Requests without the cancelled ones; so are all the parts but <paramref name="ByStatus"/>.</param>
public sealed record ParkingSummaryDto(DateOnly From, DateOnly To, int Count, IReadOnlyList<ParkingTotalDto> ByStatus, IReadOnlyList<ParkingTotalDto> ByLot,
    IReadOnlyList<ParkingTotalDto> ByParkedBy, IReadOnlyList<ParkingTotalDto> ByVehicleType, IReadOnlyList<ParkingTotalDto> ByDay);

/// <param name="Kind">The act: see the request's own history.</param>
public sealed record ParkingMovementDto(long Id, DateTime At, string RequestNumber, string SiteName, string PlateNumber, string DriverName, string Kind, string ByName, string? Reason);

/// <summary>تقارير المبيت of the reader's crossing, or of every crossing for the accountant. No money: collecting is the next phase.</summary>
public interface IParkingReportService
{
    /// <summary>التقرير الشامل: every request received in the period.</summary>
    Task<Result<PagedResult<ParkingRequestDto>>> RequestsAsync(ParkingReportQuery q, CancellationToken ct = default);
    Task<Result<ParkingSummaryDto>> SummaryAsync(ParkingReportQuery q, CancellationToken ct = default);
    /// <summary>كشف الحركات: what was done to requests in the period, and by whom.</summary>
    Task<Result<PagedResult<ParkingMovementDto>>> MovementsAsync(ParkingReportQuery q, CancellationToken ct = default);
    /// <summary>الموجود الآن: the cars in the car parks now, the longest there first. The period does not matter.</summary>
    Task<PagedResult<ParkingRequestDto>> PresentAsync(ParkingReportQuery q, CancellationToken ct = default);
    /// <param name="report">"requests", "summary", "movements" or "present".</param>
    Task<Result<ParkingFile>> FileAsync(string report, ParkingReportQuery q, CancellationToken ct = default);
}
