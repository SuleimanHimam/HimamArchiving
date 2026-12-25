using Archiving.Api.Authorization;
using Archiving.Api.Common;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers.Parking;

// المبيت. Endpoints only: permission, call, result. Whose requests, which crossing and until when live in the services.

public sealed record ParkingReasonBody(string? Reason);

/// <summary>Whoever takes cars in: the form, and their own requests while the half hour runs.</summary>
[ApiController]
[Route("api/parking/intake")]
[Authorize]
public sealed class ParkingIntakeController(IParkingIntakeService intake, IParkingRequestService requests) : ControllerBase
{
    [HttpGet]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Desk(CancellationToken ct) => Ok(await intake.DeskAsync(ct));

    /// <summary>A POST because the document number must not be in an address. The answer is JSON even when it is null.</summary>
    [HttpPost("driver")]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Driver([FromBody] DriverLookupRequest r, CancellationToken ct) =>
        await intake.DriverAsync(r, ct) is { Succeeded: true } known ? new JsonResult(known.Value) : new JsonResult(null);

    [HttpGet("present")]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Present([FromQuery] string? plate, CancellationToken ct) => new JsonResult(new { number = await intake.PresentAsync(plate ?? "", ct) });

    [HttpPost]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Receive([FromBody] ReceiveCarRequest r, CancellationToken ct) => this.From(await intake.ReceiveAsync(r, ct));

    [HttpGet("mine")]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await intake.MineAsync(ct));

    [HttpGet("{id:long}")]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Get(long id, CancellationToken ct) => this.From(await requests.GetAsync(id, ct));

    [HttpPut("{id:long}")]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Correct(long id, [FromBody] CorrectCarRequest r, CancellationToken ct) => this.From(await requests.CorrectAsync(id, r, ct));

    [HttpPost("{id:long}/photos")]
    [HasPermission("ParkingIntake.Create")]
    [RequestSizeLimit(11_000_000)]
    public Task<IActionResult> AddPhoto(long id, IFormFile file, CancellationToken ct) => this.AddPhotoAsync(requests, id, file, ct);

    [HttpGet("{id:long}/photos/{photoId:long}")]
    [HasPermission("ParkingIntake.Create")]
    public Task<IActionResult> Photo(long id, long photoId, CancellationToken ct) => this.PhotoAsync(requests, id, photoId, ct);

    /// <summary>Printing is recorded on the request, so it is not a GET.</summary>
    [HttpPost("{id:long}/slip")]
    [HasPermission("ParkingIntake.Create")]
    public async Task<IActionResult> Slip(long id, CancellationToken ct) => this.Sent(await requests.SlipAsync(id, ct));
}

/// <summary>طلبات الاصطفاف: the supervisor and the accountant.</summary>
[ApiController]
[Route("api/parking/requests")]
[Authorize]
public sealed class ParkingRequestsController(IParkingRequestService requests) : ControllerBase
{
    /// <summary>A POST because a driver is searched for by document number, which must not be in an address.</summary>
    [HttpPost("search")]
    [HasPermission("ParkingRequests.View")]
    public async Task<IActionResult> List([FromBody] ParkingQuery q, CancellationToken ct) => Ok(await requests.ListAsync(q, ct));

    [HttpGet("{id:long}")]
    [HasPermission("ParkingRequests.View")]
    public async Task<IActionResult> Get(long id, CancellationToken ct) => this.From(await requests.GetAsync(id, ct));

    [HttpGet("{id:long}/photos/{photoId:long}")]
    [HasPermission("ParkingRequests.View")]
    public Task<IActionResult> Photo(long id, long photoId, CancellationToken ct) => this.PhotoAsync(requests, id, photoId, ct);

    [HttpGet("{id:long}/options")]
    [HasPermission("ParkingRequests.Edit")]
    public async Task<IActionResult> Options(long id, CancellationToken ct) => this.From(await requests.OptionsAsync(id, ct));

    [HttpPut("{id:long}")]
    [HasPermission("ParkingRequests.Edit")]
    public async Task<IActionResult> Correct(long id, [FromBody] CorrectCarRequest r, CancellationToken ct) => this.From(await requests.CorrectAsync(id, r, ct));

    [HttpPost("{id:long}/photos")]
    [HasPermission("ParkingRequests.Edit")]
    [RequestSizeLimit(11_000_000)]
    public Task<IActionResult> AddPhoto(long id, IFormFile file, CancellationToken ct) => this.AddPhotoAsync(requests, id, file, ct);

    [HttpPost("{id:long}/photos/{photoId:long}/remove")]
    [HasPermission("ParkingRequests.Edit")]
    public async Task<IActionResult> RemovePhoto(long id, long photoId, [FromBody] ParkingReasonBody r, CancellationToken ct) =>
        this.Deleted(await requests.RemovePhotoAsync(id, photoId, r.Reason ?? "", ct));

    [HttpPost("{id:long}/slip")]
    [HasPermission("ParkingRequests.Edit")]
    public async Task<IActionResult> Slip(long id, CancellationToken ct) => this.Sent(await requests.SlipAsync(id, ct));

    [HttpPost("{id:long}/cancel")]
    [HasPermission("ParkingRequests.Delete")]
    public async Task<IActionResult> Cancel(long id, [FromBody] ParkingReasonBody r, CancellationToken ct) => this.From(await requests.CancelAsync(id, r.Reason ?? "", ct));

    [HttpPost("{id:long}/reveal/{field}")]
    [HasPermission("ParkingSensitive.View")]
    public async Task<IActionResult> Reveal(long id, string field, CancellationToken ct) => this.From(await requests.RevealAsync(id, field, ct));
}

/// <summary>المواقف: capacities and vehicle types.</summary>
[ApiController]
[Route("api/parking")]
[Authorize]
public sealed class ParkingLotsController(IParkingLotService lots) : ControllerBase
{
    [HttpGet("lots")]
    [HasPermission("ParkingLots.View")]
    public async Task<IActionResult> Lots(CancellationToken ct) => Ok(await lots.LotsAsync(ct));

    [HttpPut("lots/{locationId:long}")]
    [HasPermission("ParkingLots.Edit")]
    public async Task<IActionResult> SaveLot(long locationId, [FromBody] SaveLotRequest r, CancellationToken ct) => this.Deleted(await lots.SaveLotAsync(locationId, r, ct));

    [HttpGet("vehicle-types")]
    [HasPermission("ParkingLots.View")]
    public async Task<IActionResult> VehicleTypes(CancellationToken ct) => Ok(await lots.VehicleTypesAsync(ct));

    [HttpPost("vehicle-types")]
    [HasPermission("ParkingLots.Edit")]
    public async Task<IActionResult> AddVehicleType([FromBody] SaveVehicleTypeRequest r, CancellationToken ct) => this.From(await lots.SaveVehicleTypeAsync(null, r, ct));

    [HttpPut("vehicle-types/{id:long}")]
    [HasPermission("ParkingLots.Edit")]
    public async Task<IActionResult> SaveVehicleType(long id, [FromBody] SaveVehicleTypeRequest r, CancellationToken ct) => this.From(await lots.SaveVehicleTypeAsync(id, r, ct));
}

internal static class ParkingResults
{
    public static IActionResult Sent(this ControllerBase c, Result<ParkingFile> r) =>
        r.Succeeded ? c.File(r.Value!.Content, r.Value.ContentType, r.Value.FileName) : c.BadRequest(new { error = r.Error });

    public static async Task<IActionResult> AddPhotoAsync(this ControllerBase c, IParkingRequestService requests, long id, IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return c.BadRequest(new { error = "الصورة مطلوبة" });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        return c.From(await requests.AddPhotoAsync(id, ms.ToArray(), ct));
    }

    public static async Task<IActionResult> PhotoAsync(this ControllerBase c, IParkingRequestService requests, long id, long photoId, CancellationToken ct)
    {
        var r = await requests.OpenPhotoAsync(id, photoId, ct);
        return r.Succeeded ? c.File(r.Value!.Content, StoredFileHeaders.Apply(c.Response, r.Value.ContentType)) : c.NotFound(new { error = r.Error });
    }
}
