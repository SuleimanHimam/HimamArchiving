using Archiving.Api.Authorization;
using Archiving.Api.Common;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Features.Finance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Archiving.Api.Controllers.Finance;

// الصندوق المشترك. Endpoints only: permission, call, result. Whose shift, which site and who may decide live in the services.
// There is no endpoint that collects money: parking and taxis do it through ICashDesk.

public sealed record FinanceReasonBody(string? Reason);

[ApiController]
[Route("api/finance/tariffs")]
[Authorize]
public sealed class FinanceTariffsController(ITariffService tariffs) : ControllerBase
{
    [HttpGet]
    [HasPermission("FinTariffs.View")]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await tariffs.ListAsync(ct));

    [HttpPost]
    [HasPermission("FinTariffs.Edit")]
    public async Task<IActionResult> Create([FromBody] SaveTariffRequest r, CancellationToken ct) => this.From(await tariffs.SaveAsync(null, r, ct));

    [HttpPut("{id:long}")]
    [HasPermission("FinTariffs.Edit")]
    public async Task<IActionResult> Update(long id, [FromBody] SaveTariffRequest r, CancellationToken ct) => this.From(await tariffs.SaveAsync(id, r, ct));

    [HttpDelete("{id:long}")]
    [HasPermission("FinTariffs.Edit")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) => this.Deleted(await tariffs.DeleteAsync(id, ct));
}

/// <summary>The cashier's own shifts. No answer here carries a total, an expected amount or a difference.</summary>
[ApiController]
[Route("api/finance/my-shifts")]
[Authorize]
public sealed class FinanceMyShiftsController(ICashShiftService shifts) : ControllerBase
{
    [HttpGet]
    [HasPermission("FinShifts.Create")]
    public async Task<IActionResult> Mine(CancellationToken ct) => Ok(await shifts.MineAsync(ct));

    [HttpGet("{id:long}/receipts")]
    [HasPermission("FinShifts.Create")]
    public async Task<IActionResult> Receipts(long id, CancellationToken ct) => this.From(await shifts.MyReceiptsAsync(id, ct));

    [HttpPost]
    [HasPermission("FinShifts.Create")]
    public async Task<IActionResult> Open([FromBody] OpenShiftRequest r, CancellationToken ct) => this.From(await shifts.OpenAsync(r, ct));

    [HttpPost("{id:long}/close")]
    [HasPermission("FinShifts.Create")]
    public async Task<IActionResult> Close(long id, CancellationToken ct) => this.From(await shifts.CloseAsync(id, ct));

    [HttpPost("{id:long}/count")]
    [HasPermission("FinShifts.Create")]
    public async Task<IActionResult> Count(long id, [FromBody] CountCashRequest r, CancellationToken ct) => this.From(await shifts.CountAsync(id, r, ct));
}

[ApiController]
[Route("api/finance/shifts")]
[Authorize]
public sealed class FinanceShiftsController(ICashShiftService shifts) : ControllerBase
{
    [HttpGet]
    [HasPermission("FinShifts.View")]
    public async Task<IActionResult> List([FromQuery] ShiftQuery q, CancellationToken ct) => Ok(await shifts.ListAsync(q, ct));

    [HttpGet("{id:long}")]
    [HasPermission("FinShifts.View")]
    public async Task<IActionResult> Review(long id, CancellationToken ct) => this.From(await shifts.ReviewAsync(id, ct));

    [HttpPost("{id:long}/approve")]
    [HasPermission("FinShifts.Approve")]
    public async Task<IActionResult> Approve(long id, [FromBody] ApproveShiftRequest r, CancellationToken ct) => this.From(await shifts.ApproveAsync(id, r, ct));

    [HttpPost("{id:long}/return")]
    [HasPermission("FinShifts.Approve")]
    public async Task<IActionResult> Return(long id, [FromBody] FinanceReasonBody r, CancellationToken ct) => this.From(await shifts.ReturnAsync(id, r.Reason ?? "", ct));
}

[ApiController]
[Route("api/finance/receipts")]
[Authorize]
public sealed class FinanceReceiptsController(IReceiptService receipts) : ControllerBase
{
    [HttpGet]
    [HasPermission("FinReceipts.View")]
    public async Task<IActionResult> List([FromQuery] ReceiptQuery q, CancellationToken ct) => Ok(await receipts.ListAsync(q, ct));

    [HttpPost("{id:long}/void")]
    [HasPermission("FinReceipts.Delete")]
    public async Task<IActionResult> Void(long id, [FromBody] FinanceReasonBody r, CancellationToken ct) => this.From(await receipts.VoidAsync(id, r.Reason ?? "", ct));
}

[ApiController]
[Route("api/finance/deposits")]
[Authorize]
public sealed class FinanceDepositsController(IBankDepositService deposits) : ControllerBase
{
    [HttpGet]
    [HasPermission("FinDeposits.View")]
    public async Task<IActionResult> List([FromQuery] DepositQuery q, CancellationToken ct) => Ok(await deposits.ListAsync(q, ct));

    /// <summary>Approved shifts whose cash is still to be deposited.</summary>
    [HttpGet("pending-shifts")]
    [HasPermission("FinDeposits.Create")]
    public async Task<IActionResult> Pending([FromQuery] string stream, [FromQuery] long siteId, CancellationToken ct) =>
        this.From(await deposits.PendingShiftsAsync(stream, siteId, ct));

    [HttpPost]
    [HasPermission("FinDeposits.Create")]
    public async Task<IActionResult> Create([FromBody] CreateDepositRequest r, CancellationToken ct) => this.From(await deposits.CreateAsync(r, ct));

    [HttpPost("{id:long}/slip")]
    [HasPermission("FinDeposits.Create")]
    [RequestSizeLimit(21_000_000)]
    public async Task<IActionResult> AttachSlip(long id, IFormFile file, [FromForm] string slipNumber, [FromForm] decimal slipAmount, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "ملف الإشعار مطلوب" });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        return this.From(await deposits.AttachSlipAsync(id, slipNumber, slipAmount, ms.ToArray(), ct));
    }

    [HttpGet("{id:long}/slip")]
    [HasPermission("FinDeposits.View")]
    public async Task<IActionResult> Slip(long id, CancellationToken ct)
    {
        var r = await deposits.OpenSlipAsync(id, ct);
        return r.Succeeded ? File(r.Value!.Content, StoredFileHeaders.Apply(Response, r.Value.ContentType), r.Value.FileName) : NotFound(new { error = r.Error });
    }

    [HttpPost("{id:long}/match")]
    [HasPermission("FinDeposits.Approve")]
    public async Task<IActionResult> Match(long id, [FromBody] FinanceReasonBody r, CancellationToken ct) => this.From(await deposits.MatchAsync(id, r.Reason, ct));

    [HttpPost("{id:long}/cancel")]
    [HasPermission("FinDeposits.Create")]
    public async Task<IActionResult> Cancel(long id, [FromBody] FinanceReasonBody r, CancellationToken ct) => this.From(await deposits.CancelAsync(id, r.Reason ?? "", ct));
}
