using Archiving.Api.Authorization;
using Archiving.Application.Features.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers.Core;

// Every action declares its permission explicitly; CorePermissionTests fails the build otherwise.

[ApiController]
[Route("api/core/sites")]
[Authorize]
public sealed class SitesController(ISiteService sites) : ControllerBase
{
    [HttpGet]
    [HasPermission("Sites.View")]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await sites.ListAsync(ct));

    [HttpPost]
    [HasPermission("Sites.Create")]
    public async Task<IActionResult> Create([FromBody] SaveSiteRequest request, CancellationToken ct)
    {
        var r = await sites.CreateAsync(request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpPut("{id:long}")]
    [HasPermission("Sites.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] SaveSiteRequest request, CancellationToken ct)
    {
        var r = await sites.UpdateAsync(id, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpDelete("{id:long}")]
    [HasPermission("Sites.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await sites.DeleteAsync(id, ct);
        return r.Succeeded ? NoContent() : BadRequest(new { error = r.Error });
    }

    [HttpGet("{siteId:long}/locations")]
    [HasPermission("Sites.View")]
    public async Task<IActionResult> Locations(long siteId, CancellationToken ct) =>
        Ok(await sites.ListLocationsAsync(siteId, ct));

    [HttpPost("{siteId:long}/locations")]
    [HasPermission("Sites.Create")]
    public async Task<IActionResult> CreateLocation(long siteId, [FromBody] SaveSiteLocationRequest request, CancellationToken ct)
    {
        var r = await sites.CreateLocationAsync(siteId, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpPut("locations/{id:long}")]
    [HasPermission("Sites.Edit")]
    public async Task<IActionResult> UpdateLocation(long id, [FromBody] SaveSiteLocationRequest request, CancellationToken ct)
    {
        var r = await sites.UpdateLocationAsync(id, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpDelete("locations/{id:long}")]
    [HasPermission("Sites.Delete")]
    public async Task<IActionResult> DeleteLocation(long id, CancellationToken ct)
    {
        var r = await sites.DeleteLocationAsync(id, ct);
        return r.Succeeded ? NoContent() : BadRequest(new { error = r.Error });
    }
}

[ApiController]
[Route("api/core/employees")]
[Authorize]
public sealed class EmployeesController(IEmployeeService employees) : ControllerBase
{
    [HttpGet]
    [HasPermission("Employees.View")]
    public async Task<IActionResult> List([FromQuery] EmployeeListQuery query, CancellationToken ct) =>
        Ok(await employees.ListAsync(query, ct));

    [HttpGet("{id:long}")]
    [HasPermission("Employees.View")]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var r = await employees.GetAsync(id, ct);
        return r.Succeeded ? Ok(r.Value) : NotFound(new { error = r.Error });
    }

    [HttpPost]
    [HasPermission("Employees.Create")]
    public async Task<IActionResult> Create([FromBody] SaveEmployeeRequest request, CancellationToken ct)
    {
        var r = await employees.CreateAsync(request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpPut("{id:long}")]
    [HasPermission("Employees.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] SaveEmployeeRequest request, CancellationToken ct)
    {
        var r = await employees.UpdateAsync(id, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    /// <summary>Accounts already linked to an employee, so the link picker can mark them as taken.</summary>
    [HttpGet("linked-accounts")]
    [HasPermission("Employees.Edit")]
    public async Task<IActionResult> LinkedAccounts(CancellationToken ct) => Ok(await employees.LinkedAccountsAsync(ct));

    /// <summary>Fills in the place of work of several employees registered without one.</summary>
    [HttpPut("sites")]
    [HasPermission("Employees.Edit")]
    public async Task<IActionResult> FillSites([FromBody] FillEmployeeSitesRequest request, CancellationToken ct)
    {
        var r = await employees.FillSitesAsync(request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    /// <summary>Corrects a category filed wrongly, with the reason.</summary>
    [HttpPut("{id:long}/category")]
    [HasPermission("Employees.Edit")]
    public async Task<IActionResult> SetCategory(long id, [FromBody] SetEmployeeCategoryRequest request, CancellationToken ct)
    {
        var r = await employees.SetCategoryAsync(id, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    /// <summary>Fills in the place of work of an employee registered without one. Changing it is a transfer.</summary>
    [HttpPut("{id:long}/site")]
    [HasPermission("Employees.Edit")]
    public async Task<IActionResult> SetSite(long id, [FromBody] SetEmployeeSiteRequest request, CancellationToken ct)
    {
        var r = await employees.SetSiteAsync(id, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    /// <summary>Links the employee to a login account, or unlinks it. Whoever holds the account acts as
    /// this employee in self-service and approvals, so it is an edit of the employee and is audited.</summary>
    [HttpPut("{id:long}/account")]
    [HasPermission("Employees.Edit")]
    public async Task<IActionResult> LinkAccount(long id, [FromBody] LinkEmployeeAccountRequest request, CancellationToken ct)
    {
        var r = await employees.LinkAccountAsync(id, request, ct);
        return r.Succeeded ? Ok(r.Value) : BadRequest(new { error = r.Error });
    }

    [HttpDelete("{id:long}")]
    [HasPermission("Employees.Delete")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var r = await employees.DeleteAsync(id, ct);
        return r.Succeeded ? NoContent() : BadRequest(new { error = r.Error });
    }
}
