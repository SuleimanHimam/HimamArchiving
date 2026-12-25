using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Features.Parking;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers.Parking;

/// <summary>For the booking page on the authority's website, server to server. Nobody signs in here: the key is the permission.</summary>
[ApiController]
[Route("api/parking/booking-service")]
[AllowAnonymous]
[BookingServiceKey]
public sealed class BookingGatewayController(IBookingGateway gateway) : ControllerBase
{
    /// <summary>Crossings, their car parks with what is free now, and the vehicle types.</summary>
    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken ct) => Ok(await gateway.OptionsAsync(ct));

    [HttpPost("bookings")]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> Book([FromBody] NewBookingRequest r, CancellationToken ct) => this.From(await gateway.BookAsync(r, ct));
}

/// <summary>طلبات الحجز المسبق at the crossing.</summary>
[ApiController]
[Route("api/parking/bookings")]
[Authorize]
public sealed class ParkingBookingsController(IBookingService bookings) : ControllerBase
{
    /// <summary>A POST because the search may be a document number, which must not be in an address.</summary>
    [HttpPost("search")]
    [HasPermission("ParkingBookings.View")]
    public async Task<IActionResult> List([FromBody] BookingQuery q, CancellationToken ct) => Ok(await bookings.ListAsync(q, ct));

    [HttpGet("{id:long}")]
    [HasPermission("ParkingBookings.View")]
    public async Task<IActionResult> Get(long id, CancellationToken ct) => this.From(await bookings.GetAsync(id, ct));

    [HttpPost("{id:long}/cancel")]
    [HasPermission("ParkingBookings.Delete")]
    public async Task<IActionResult> Cancel(long id, [FromBody] ParkingReasonBody r, CancellationToken ct) => this.From(await bookings.CancelAsync(id, r.Reason ?? "", ct));
}

/// <summary>تقارير المبيت.</summary>
[ApiController]
[Route("api/parking/reports")]
[Authorize]
public sealed class ParkingReportsController(IParkingReportService reports) : ControllerBase
{
    [HttpGet("requests")]
    [HasPermission("ParkingReports.View")]
    public async Task<IActionResult> Requests([FromQuery] ParkingReportQuery q, CancellationToken ct) => this.From(await reports.RequestsAsync(q, ct));

    [HttpGet("summary")]
    [HasPermission("ParkingReports.View")]
    public async Task<IActionResult> Summary([FromQuery] ParkingReportQuery q, CancellationToken ct) => this.From(await reports.SummaryAsync(q, ct));

    [HttpGet("movements")]
    [HasPermission("ParkingReports.View")]
    public async Task<IActionResult> Movements([FromQuery] ParkingReportQuery q, CancellationToken ct) => this.From(await reports.MovementsAsync(q, ct));

    [HttpGet("present")]
    [HasPermission("ParkingReports.View")]
    public async Task<IActionResult> Present([FromQuery] ParkingReportQuery q, CancellationToken ct) => Ok(await reports.PresentAsync(q, ct));

    /// <summary>The report as a printed page or a workbook.</summary>
    [HttpGet("{report}/file")]
    [HasPermission("ParkingReports.View")]
    public async Task<IActionResult> ReportFile(string report, [FromQuery] ParkingReportQuery q, CancellationToken ct) => this.Sent(await reports.FileAsync(report, q, ct));
}
