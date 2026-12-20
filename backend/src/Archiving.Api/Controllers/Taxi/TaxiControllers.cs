using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Taxi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers.Taxi;

// التكاسي والعمومي. Endpoints only: permission, call, result. Whose permits, which site and who may act live in the services.

public sealed record TaxiReasonBody(string? Reason);

/// <summary>The yard's side. No answer here carries an amount collected: the till is blind.</summary>
[ApiController]
[Route("api/taxi/desk")]
[Authorize]
public sealed class TaxiDeskController(IPermitDeskService desk) : ControllerBase
{
    [HttpGet]
    [HasPermission("TaxiPermits.Create")]
    public async Task<IActionResult> Desk(CancellationToken ct) => Ok(await desk.DeskAsync(ct));

    /// <summary>What is known of a plate, or null: as JSON, where Ok(null) would be an empty 204.</summary>
    [HttpGet("vehicle")]
    [HasPermission("TaxiPermits.Create")]
    public async Task<IActionResult> Vehicle([FromQuery] string? plate, CancellationToken ct) => new JsonResult(await desk.VehicleAsync(plate ?? "", ct));

    [HttpGet("permits")]
    [HasPermission("TaxiPermits.Create")]
    public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await desk.MineAsync(ct));

    [HttpPost("permits")]
    [HasPermission("TaxiPermits.Create")]
    public async Task<IActionResult> Issue([FromBody] IssuePermitRequest r, CancellationToken ct) => this.From(await desk.IssueAsync(r, ct));

    /// <summary>Printing is recorded on the permit, so it is not a GET.</summary>
    [HttpPost("permits/{id:long}/ticket")]
    [HasPermission("TaxiPermits.Create")]
    public async Task<IActionResult> Ticket(long id, CancellationToken ct) => this.Sent(await desk.TicketAsync(id, ct));
}

[ApiController]
[Route("api/taxi/gate")]
[Authorize]
public sealed class TaxiGateController(IGateService gate) : ControllerBase
{
    [HttpGet]
    [HasPermission("TaxiGate.Edit")]
    public async Task<IActionResult> Find([FromQuery] string? search, CancellationToken ct) => this.From(await gate.FindAsync(search, ct));

    [HttpPost("{id:long}/confirm")]
    [HasPermission("TaxiGate.Edit")]
    public async Task<IActionResult> Confirm(long id, [FromBody] ConfirmDepartureRequest r, CancellationToken ct) => this.From(await gate.ConfirmAsync(id, r, ct));
}

[ApiController]
[Route("api/taxi/permits")]
[Authorize]
public sealed class TaxiPermitsController(IPermitService permits) : ControllerBase
{
    [HttpGet]
    [HasPermission("TaxiPermits.View")]
    public async Task<IActionResult> List([FromQuery] PermitQuery q, CancellationToken ct) => Ok(await permits.ListAsync(q, ct));

    [HttpPost("{id:long}/cancel")]
    [HasPermission("TaxiPermits.Delete")]
    public async Task<IActionResult> Cancel(long id, [FromBody] TaxiReasonBody r, CancellationToken ct) => this.From(await permits.CancelAsync(id, r.Reason ?? "", ct));

    [HttpPost("{id:long}/reveal-mobile")]
    [HasPermission("TaxiSensitive.View")]
    public async Task<IActionResult> RevealMobile(long id, CancellationToken ct) => this.From(await permits.RevealMobileAsync(id, ct));
}

[ApiController]
[Route("api/taxi/reports")]
[Authorize]
public sealed class TaxiReportsController(IPermitReportService reports) : ControllerBase
{
    [HttpGet("tickets")]
    [HasPermission("TaxiReports.View")]
    public async Task<IActionResult> Tickets([FromQuery] PermitReportQuery q, CancellationToken ct) => this.From(await reports.TicketsAsync(q, ct));

    [HttpGet("summary")]
    [HasPermission("TaxiReports.View")]
    public async Task<IActionResult> Summary([FromQuery] PermitReportQuery q, CancellationToken ct) => this.From(await reports.SummaryAsync(q, ct));

    [HttpGet("gate")]
    [HasPermission("TaxiReports.View")]
    public async Task<IActionResult> GateIssues([FromQuery] PermitReportQuery q, CancellationToken ct) => this.From(await reports.GateIssuesAsync(q, ct));

    /// <summary>A report as an official PDF or an Excel file.</summary>
    [HttpGet("{report}/file")]
    [HasPermission("TaxiReports.View")]
    public async Task<IActionResult> ReportFile(string report, [FromQuery] PermitReportQuery q, CancellationToken ct) => this.Sent(await reports.FileAsync(report, q, ct));
}

internal static class TaxiFileResults
{
    public static IActionResult Sent(this ControllerBase c, Result<TaxiFile> r) =>
        r.Succeeded ? c.File(r.Value!.Content, r.Value.ContentType, r.Value.FileName) : c.BadRequest(new { error = r.Error });
}
