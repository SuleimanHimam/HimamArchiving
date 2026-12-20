using Archiving.Application.Features.Supply;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>The rules decided on 8 December 2026, until the authority's own (QA 44, 46, 52, 53, 61, 70, 71).</summary>
public partial class SupplyTests
{
    private static IssueRequestService Requests(Fixture f) =>
        new(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));

    [Fact]
    public async Task Asking_for_a_fixed_asset_takes_a_reason_and_for_supplies_does_not()
    {
        var f = NewDb();
        var svc = Requests(f);
        async Task<string?> Submit(long item, string why)
        {
            var r = await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, why, [new(item, 1)]));
            return (await svc.SubmitAsync(r.Value!.Id)).Error;
        }
        Assert.Equal("المبرر مطلوب لطلب أصل ثابت", await Submit(f.Laptop.Id, " "));
        Assert.Null(await Submit(f.Laptop.Id, "موظف جديد"));
        Assert.Null(await Submit(f.Paper.Id, ""));
    }

    [Fact]
    public async Task Nothing_is_issued_without_the_name_of_whoever_signed_for_it()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var issue = await Documents(f.Db).CreateAsync(Doc(DocumentType.ISS, [L(f.Paper.Id, 1)], unit: Unit) with { ReceivedByName = " " });
        Assert.Equal(SupplyDocumentService.ReceiverRequired, issue.Error);

        var svc = Requests(f);
        var r = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, "حاجة", [new(f.Paper.Id, 1)]))).Value!;
        (await f.Db.IssueRequests.FirstAsync(x => x.Id == r.Id)).Status = IssueRequestStatus.Approved;
        await f.Db.SaveChangesAsync();
        var fulfil = await svc.FulfilAsync(r.Id, new FulfilIssueRequest([new FulfilLine(r.Lines[0].Id, 1, null)], null, r.RowVersion));
        Assert.Equal(SupplyDocumentService.ReceiverRequired, fulfil.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task An_asset_is_received_at_a_value_or_with_the_reason_it_has_none(int? value)
    {
        var f = NewDb();
        var docs = Documents(f.Db);
        SaveDocumentRequest Receipt(string? note) =>
            Doc(DocumentType.RCV, [new(f.Laptop.Id, 1, null, "SN-1", null, null, value, null, null, null, null, note), L(f.Paper.Id, 5)], supplier: "مورد تجريبي");
        Assert.Contains("سبب عدم وجود قيمة", (await docs.CreateAsync(Receipt(null))).Error);
        var gift = await docs.CreateAsync(Receipt("هبة"));
        Assert.True(gift.Succeeded, gift.Error);
        Assert.Equal("هبة", gift.Value!.Lines.Single(l => l.ItemId == f.Laptop.Id).Note);
    }

    [Fact]
    public async Task A_piece_somebody_answers_for_is_returned_before_it_is_disposed_of()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var laptop = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        var disposal = Doc(DocumentType.DSP, [L(f.Laptop.Id, 1, laptop.Id)]);
        var early = (await docs.CreateAsync(disposal)).Value!;   // written while it was still in the store
        await docs.SubmitAsync(early.Id);
        await IssueAsync(f, laptop.Id, employee: f.Staff.Id);

        Assert.Contains("في عهدة", (await docs.CreateAsync(disposal)).Error);
        await Assert.ThrowsAsync<Archiving.Domain.Common.DomainException>(() => ApproveAsync(f.Db, early.Id));
    }

    [Fact]
    public async Task The_monthly_quota_takes_its_own_path_when_one_is_set()
    {
        var f = NewDb();
        f.Db.MonthlyQuotas.Add(new MonthlyQuota { OrgUnitId = Unit, ItemId = f.Paper.Id, WarehouseId = W1, Quantity = 5 });
        await f.Db.SaveChangesAsync();
        var approvals = new RecordingApprovals();
        var svc = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), approvals, Numbering(f.Db));
        await svc.RunQuotasAsync(2026, 11);
        f.Db.SupplySettings.Add(new SupplySetting { Key = SupplySettingKeys.QuotaWorkflow, Value = "99" });
        await f.Db.SaveChangesAsync();
        await svc.RunQuotasAsync(2026, 12);
        var ordinary = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, "فوق الحصة", [new(f.Paper.Id, 1)]))).Value!;
        await svc.SubmitAsync(ordinary.Id);
        Assert.Equal([Workflow, 99, Workflow], approvals.Submitted.Select(s => s.WorkflowDefinitionId));
    }

    private static SupplyDocumentService DocumentsAs(Fixture f, long user, params string[] perms) =>
        new(f.Db, new Scope(false, perms), new MutableCurrentUser { UserId = user }, new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));

    /// <summary>The document as if saved by the account: the tests' interceptor stamps every row with one user.</summary>
    private static async Task CreatedByAsync(Fixture f, long documentId, long user)
    {
        (await f.Db.SupplyDocuments.FirstAsync(d => d.Id == documentId)).CreatedBy = user;
        await f.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task An_employee_returns_a_piece_and_it_leaves_their_custody_when_the_keeper_receives_it()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var pieces = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        await IssueAsync(f, pieces[0].Id, employee: f.Staff.Id);
        var (staff, keeper) = (DocumentsAs(f, 6), DocumentsAs(f, 5, "SupplyDocuments.Edit"));

        Assert.Equal("القطعة ليست في عهدتك", (await staff.ReturnMineAsync(new([pieces[1].Id], W1, null))).Error);
        var sent = await staff.ReturnMineAsync(new([pieces[0].Id], W1, "لم أعد أحتاجه"));
        Assert.StartsWith("SUP-RET-", sent.Value);
        Assert.Contains(sent.Value!, (await staff.ReturnMineAsync(new([pieces[0].Id], W1, null))).Error);   // once
        var mine = await new SupplyStockService(f.Db, new Scope(false), new MutableCurrentUser { UserId = 6 }, new NoopAuditWriter()).MyCustodyAsync();
        Assert.Equal(sent.Value, Assert.Single(mine).PendingReturn);
        Assert.Contains(await f.Db.Notifications.ToListAsync(), n => n.RecipientUserId == 5 && n.Title == "عهدة مُرجَعة بانتظار استلامك");

        var doc = await f.Db.SupplyDocuments.SingleAsync(d => d.Type == DocumentType.RET);
        await CreatedByAsync(f, doc.Id, 6);
        Assert.False((await staff.ConfirmReceiptAsync(doc.Id)).Succeeded);
        var line = (await f.Db.SupplyDocumentLines.SingleAsync(l => l.DocumentId == doc.Id)).Id;
        var received = await keeper.ConfirmReceiptAsync(doc.Id, new ConfirmReceiptRequest(new Dictionary<long, string> { [line] = "Damaged" }));
        Assert.True(received.Succeeded, received.Error);
        var a = await f.Db.Assets.AsNoTracking().FirstAsync(x => x.Id == pieces[0].Id);
        Assert.Equal((AssetStatus.PendingDisposal, AssetCondition.Damaged, (long?)W1), (a.Status, a.Condition, a.WarehouseId));
        Assert.False(await f.Db.Custodies.AnyAsync(c => c.EmployeeId == f.Staff.Id && c.ToDate == null));
    }

    [Fact]
    public async Task A_return_the_keeper_did_not_receive_changes_nothing_and_can_be_sent_again()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var piece = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        await IssueAsync(f, piece.Id, employee: f.Staff.Id);
        var (staff, keeper) = (DocumentsAs(f, 6), DocumentsAs(f, 5, "SupplyDocuments.Edit"));
        await staff.ReturnMineAsync(new([piece.Id], W1, null));
        var doc = await f.Db.SupplyDocuments.SingleAsync(d => d.Type == DocumentType.RET);
        await CreatedByAsync(f, doc.Id, 6);

        Assert.False((await keeper.RefuseReturnAsync(doc.Id, " ")).Succeeded);
        var refused = await keeper.RefuseReturnAsync(doc.Id, "لم تصل");
        Assert.Equal(("Rejected", "لم تصل"), (refused.Value!.Status, refused.Value.DecisionNote));
        Assert.Equal(AssetStatus.InCustody, (await f.Db.Assets.AsNoTracking().FirstAsync(x => x.Id == piece.Id)).Status);
        Assert.Contains(await f.Db.Notifications.ToListAsync(), n => n.RecipientUserId == 6 && n.Body!.Contains("لم تصل"));
        Assert.True((await staff.ReturnMineAsync(new([piece.Id], W1, null))).Succeeded);
    }

    [Fact]
    public async Task Nobody_receives_the_custody_they_returned_themselves()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var piece = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        await IssueAsync(f, piece.Id, employee: f.Keeper.Id);
        var keeper = DocumentsAs(f, 5, "SupplyDocuments.Edit");
        await keeper.ReturnMineAsync(new([piece.Id], W1, null));
        var doc = await f.Db.SupplyDocuments.SingleAsync(d => d.Type == DocumentType.RET);
        Assert.Contains("بنفسك", (await keeper.ConfirmReceiptAsync(doc.Id)).Error);
    }

    [Fact]
    public async Task The_technician_moves_their_order_on_and_closes_it_but_gives_it_to_nobody()
    {
        var f = NewDb();
        var other = new Archiving.Domain.Core.Employee { EmployeeNumber = "T-3", FullName = "موظف ج", OrgUnitId = Unit, JobTitle = "فني", UserId = 7 };
        f.Db.Users.Add(new Archiving.Domain.Entities.User { Id = 7, FullName = "فني تجريبي", Email = "t@test.invalid" });
        f.Db.Employees.Add(other);
        await f.Db.SaveChangesAsync();
        var (reporter, manager, technician) = (Maintenance(f, 6), Maintenance(f, 5, "SupplyMaintenance.Edit"), Maintenance(f, 7));
        Technicians(f, other.Id);

        var wo = (await reporter.ReportAsync(new ReportFaultRequest(null, "قاعة تجريبية", null, "عطل"))).Value!;
        Assert.False((await technician.GetAsync(wo.Id)).Succeeded);
        Assert.False((await technician.CloseAsync(wo.Id, new CloseWorkOrderRequest(true, null, 0, "تم", wo.RowVersion))).Succeeded);

        wo = (await manager.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(other.Id, "New", null, wo.RowVersion))).Value!;
        Assert.Contains(await f.Db.Notifications.ToListAsync(), n => n.RecipientUserId == 7 && n.Title == "كُلّفت بأمر عمل");
        Assert.True((await technician.GetAsync(wo.Id)).Value!.CanWork);
        Assert.False((await reporter.GetAsync(wo.Id)).Value!.CanWork);

        Assert.Equal("التكليف لمسؤول الصيانة", (await technician.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(f.Keeper.Id, "InProgress", null, wo.RowVersion))).Error);
        Assert.False((await reporter.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(other.Id, "InProgress", null, wo.RowVersion))).Succeeded);
        wo = (await technician.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(other.Id, "InProgress", "يحتاج قطعة", wo.RowVersion))).Value!;
        // Decision 71: maintenance runs the order, and only the technician says it is done.
        var seen = (await manager.GetAsync(wo.Id)).Value!;
        Assert.Equal((true, false), (seen.CanWork, seen.CanClose));
        Assert.Contains("الفني المكلّف", (await manager.CloseAsync(wo.Id, new CloseWorkOrderRequest(true, 1, 20, "أُصلح", wo.RowVersion))).Error);
        Assert.Equal("Closed", (await technician.CloseAsync(wo.Id, new CloseWorkOrderRequest(true, 1, 20, "أُصلح", wo.RowVersion))).Value!.Status);
    }
}
