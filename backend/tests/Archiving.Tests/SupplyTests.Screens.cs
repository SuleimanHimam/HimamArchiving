using Archiving.Application.Features.Supply;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>QA reports 52, 53 and 71: the receipt's labels, what a request was issued by, and fault reports made by mistake.</summary>
public partial class SupplyTests
{
    private static SaveDocumentLine Labelled(long item, string? barcode, string? condition = null) =>
        new(item, 1, null, null, barcode, condition, 3000, null, null, null, null, null);

    [Fact]
    public async Task A_received_piece_keeps_the_label_and_condition_it_was_received_with()
    {
        var f = NewDb();
        var docs = Documents(f.Db);
        var rcv = await docs.CreateAsync(Doc(DocumentType.RCV, [Labelled(f.Laptop.Id, " LBL-1 ", "NeedsMaintenance"), Labelled(f.Laptop.Id, null)], supplier: "مورد تجريبي"));
        Assert.True(rcv.Succeeded, rcv.Error);
        Assert.True((await docs.SubmitAsync(rcv.Value!.Id)).Succeeded);
        await ApproveAsync(f.Db, rcv.Value.Id);

        var pieces = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(("LBL-1", AssetCondition.NeedsMaintenance), (pieces[0].Barcode, pieces[0].Condition));
        Assert.Equal(("00000001", AssetCondition.Good), (pieces[1].Barcode, pieces[1].Condition));   // left empty: numbered by the system

        var twice = await docs.CreateAsync(Doc(DocumentType.RCV, [Labelled(f.Laptop.Id, "LBL-2"), Labelled(f.Laptop.Id, "LBL-2")], supplier: "مورد تجريبي"));
        Assert.Equal("باركود مكرر في المحضر", twice.Error);
        var used = await docs.CreateAsync(Doc(DocumentType.RCV, [Labelled(f.Laptop.Id, "LBL-1")], supplier: "مورد تجريبي"));
        Assert.Contains("LBL-1", used.Error);
    }

    private static MaintenanceService Maintenance(Fixture f, long user, params string[] perms) =>
        new(f.Db, new Scope(false, perms), new MutableCurrentUser { UserId = user }, new NoopAuditWriter(), Numbering(f.Db));

    [Fact]
    public async Task A_fault_reported_by_mistake_is_cancelled_by_its_reporter_until_maintenance_takes_it_up()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var laptop = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        var reporter = Maintenance(f, 6);

        var wo = (await reporter.ReportAsync(new ReportFaultRequest(laptop.Barcode, null, null, "بلاغ خاطئ"))).Value!;
        Assert.True(wo.CanCancel);
        Assert.False((await reporter.CancelAsync(wo.Id, new CancelWorkOrderRequest(" ", wo.RowVersion))).Succeeded);   // a reason is required
        Assert.False((await Maintenance(f, 5).CancelAsync(wo.Id, new CancelWorkOrderRequest("سبب", wo.RowVersion))).Succeeded);   // not theirs
        var cancelled = await reporter.CancelAsync(wo.Id, new CancelWorkOrderRequest("رقم خاطئ", wo.RowVersion));
        Assert.Equal(("Cancelled", "رقم خاطئ", false), (cancelled.Value!.Status, cancelled.Value.Outcome, cancelled.Value.CanCancel));
        Assert.Equal(AssetStatus.InStock, (await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == laptop.Id)).Status);
        Assert.False((await reporter.CancelAsync(wo.Id, new CancelWorkOrderRequest("ثانية", null))).Succeeded);

        // The piece is free again. Once assigned it is for maintenance to cancel, and the reporter is told.
        wo = (await reporter.ReportAsync(new ReportFaultRequest(laptop.Barcode, null, null, "بلاغ ثانٍ"))).Value!;
        var technician = Maintenance(f, 5, "SupplyMaintenance.Edit");
        Technicians(f, f.Keeper.Id);
        wo = (await technician.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(f.Keeper.Id, "InProgress", null, wo.RowVersion))).Value!;
        Assert.False((await reporter.GetAsync(wo.Id)).Value!.CanCancel);
        Assert.False((await reporter.CancelAsync(wo.Id, new CancelWorkOrderRequest("سبب", wo.RowVersion))).Succeeded);
        Assert.True((await technician.CancelAsync(wo.Id, new CancelWorkOrderRequest("مكرر", wo.RowVersion))).Succeeded);
        Assert.Contains(await f.Db.Notifications.ToListAsync(), n => n.RecipientUserId == 6 && n.Title == "أُلغي بلاغ العطل");
    }

    [Fact]
    public async Task An_order_supplies_were_issued_on_is_closed_not_cancelled()
    {
        var f = NewDb();
        var svc = Maintenance(f, 5, "SupplyMaintenance.Edit");
        var wo = (await svc.ReportAsync(new ReportFaultRequest(null, "قاعة تجريبية", null, "عطل"))).Value!;
        f.Db.SupplyDocuments.Add(new SupplyDocument { Type = DocumentType.ISS, Title = "مستلزمات", WorkOrderId = wo.Id, Status = DocumentStatus.Executed });
        await f.Db.SaveChangesAsync();
        Assert.False((await svc.GetAsync(wo.Id)).Value!.CanCancel);
        Assert.False((await svc.CancelAsync(wo.Id, new CancelWorkOrderRequest("سبب", wo.RowVersion))).Succeeded);
    }

    [Fact]
    public async Task The_report_form_names_the_piece_or_says_why_not()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var laptop = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        await IssueAsync(f, laptop.Id, employee: f.Staff.Id);
        var svc = Maintenance(f, 6);

        var found = await svc.FaultAssetAsync(laptop.Barcode);
        Assert.Equal(new FaultAssetDto(laptop.AssetNumber, "جهاز تجريبي", "موظف ب"), found.Value);
        Assert.False((await svc.FaultAssetAsync("NO-SUCH")).Succeeded);
        await svc.ReportAsync(new ReportFaultRequest(laptop.Barcode, null, null, "عطل"));
        Assert.Equal("للأصل أمر عمل مفتوح", (await svc.FaultAssetAsync(laptop.Barcode)).Error);
    }

    [Fact]
    public async Task A_request_lists_the_documents_it_was_issued_by()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var svc = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var r = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, "حاجة", [new(f.Paper.Id, 4)]))).Value!;
        Assert.Empty(r.Documents!);
        f.Db.SupplyDocuments.Add(new SupplyDocument { Type = DocumentType.ISS, Number = "SUP-ISS-2026-00009", Title = "صرف", IssueRequestId = r.Id, Status = DocumentStatus.Executed });
        await f.Db.SaveChangesAsync();
        Assert.Equal(("SUP-ISS-2026-00009", "Executed"), (await svc.GetAsync(r.Id)).Value!.Documents!.Select(d => (d.Number!, d.Status)).Single());
    }
}
