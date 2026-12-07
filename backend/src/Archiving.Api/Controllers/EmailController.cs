using Archiving.Api.Authorization;
using Archiving.Application.Features.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers;

/// <summary>E-mail notifications: what is sent, to which address, and what happened to each message.</summary>
[ApiController]
[Route("api/email")]
[Authorize]
public sealed class EmailController(IEmailAdminService email) : ControllerBase
{
    [HttpGet("status")]
    [HasPermission("Settings.View")]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(await email.StatusAsync(ct));

    [HttpPut("topics")]
    [HasPermission("Settings.Edit")]
    public async Task<IActionResult> Topics([FromBody] SaveEmailTopicsRequest request, CancellationToken ct)
    {
        var r = await email.SaveTopicsAsync(request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpPost("test")]
    [HasPermission("Settings.Edit")]
    public async Task<IActionResult> Test(CancellationToken ct)
    {
        var r = await email.SendTestAsync(ct);
        return r.Succeeded ? Ok(new { to = r.Value }) : BadRequest(new { error = r.Error });
    }

    [HttpGet("log")]
    [HasPermission("Settings.View")]
    public async Task<IActionResult> Log([FromQuery] EmailLogQuery query, CancellationToken ct) => Ok(await email.LogAsync(query, ct));

    [HttpPost("log/{id:long}/retry")]
    [HasPermission("Settings.Edit")]
    public async Task<IActionResult> Retry(long id, CancellationToken ct)
    {
        var r = await email.RetryAsync(id, ct);
        return r.Succeeded ? NoContent() : BadRequest(new { error = r.Error });
    }

    [HttpGet("users")]
    [HasPermission("Settings.View")]
    public async Task<IActionResult> Users([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        Ok(await email.UsersAsync(search, page, pageSize, ct));

    [HttpPut("users/{userId:long}")]
    [HasPermission("Settings.Edit")]
    public async Task<IActionResult> SaveUser(long userId, [FromBody] SaveUserEmailRequest request, CancellationToken ct)
    {
        var r = await email.SaveUserAsync(userId, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    /// <summary>The caller's own address and e-mails.</summary>
    [HttpGet("mine")]
    [HasPermission("SelfService.View")]
    public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await email.MineAsync(ct));
}
