using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Features.InternalMail;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers;

/// <summary>Internal correspondence by the structure: whom the caller reaches, exceptions to it, and its settings.
/// Rules live in <see cref="IMailHierarchyService"/>.</summary>
[ApiController]
[Route("api/internal-mail/hierarchy")]
[Authorize]
public sealed class MailHierarchyController(IMailHierarchyService service) : ControllerBase
{
    [HttpGet("reach")]
    [HasPermission("Correspondence.Create")]
    public async Task<IActionResult> Reach(CancellationToken ct) => Ok(await service.ReachAsync(ct));

    [HttpGet("exceptions/mine")]
    [HasPermission("Correspondence.Create")]
    public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await service.MineAsync(ct));

    [HttpPost("exceptions")]
    [HasPermission("Correspondence.Create")]
    public async Task<IActionResult> Request([FromBody] RequestMailExceptionRequest request, CancellationToken ct) =>
        this.From(await service.RequestAsync(request, ct));

    [HttpGet("settings")]
    [HasPermission("Settings.View")]
    public async Task<IActionResult> Settings(CancellationToken ct) => Ok(await service.SettingsAsync(ct));

    [HttpPut("settings")]
    [HasPermission("Settings.Edit")]
    public async Task<IActionResult> SaveSettings([FromBody] SaveMailHierarchySettingsRequest request, CancellationToken ct) =>
        this.From(await service.SaveSettingsAsync(request, ct));

    [HttpGet("exceptions/active")]
    [HasPermission("Settings.View")]
    public async Task<IActionResult> Active(CancellationToken ct) => Ok(await service.ActiveAsync(ct));

    [HttpPost("exceptions/{id:long}/revoke")]
    [HasPermission("Settings.Edit")]
    public async Task<IActionResult> Revoke(long id, [FromBody] RevokeMailExceptionRequest request, CancellationToken ct) =>
        this.From(await service.RevokeAsync(id, request, ct));
}
