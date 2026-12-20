using Archiving.Application.Features.Supply;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DocumentStatus = Archiving.Domain.Supply.DocumentStatus;
using DocumentType = Archiving.Domain.Supply.DocumentType;

namespace Archiving.Tests;

/// <summary>QA 85, the supply notes sent with it, and management's decisions of 2026-12-15 (interim until the authority answers).</summary>
public partial class SupplyTests
{
    private static readonly string[] ManagerRights = ["SupplyAdmin.View", "SupplyStock.View", "SupplyDocuments.View", "SupplyDocuments.Create",
        "SupplyRequests.View", "SupplyRequests.Edit", "SupplyMaintenance.Edit", "SupplyOpening.View", "SupplyOpening.Edit"];

    private static SupplyStockService StockAs(Fixture f, long user, params string[] perms) =>
        new(f.Db, new Scope(false, perms), new MutableCurrentUser { UserId = user }, new NoopAuditWriter());

    [Fact]
    public async Task Taking_stock_out_is_the_keepers_and_the_supply_manager_has_it_only_if_given_it()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var issue = Doc(DocumentType.ISS, [L(f.Paper.Id, 1)], unit: Unit);
        Assert.Contains("أمين المستودع", (await DocumentsAs(f, 9, ManagerRights).CreateAsync(issue)).Error);
        Assert.True((await DocumentsAs(f, 9, [.. ManagerRights, "SupplyIssue.Edit"]).CreateAsync(issue)).Succeeded);
        var draft = await DocumentsAs(f, 5, "SupplyDocuments.Create", "SupplyIssue.Edit").CreateAsync(issue);
        Assert.True(draft.Succeeded, draft.Error);
        Assert.False((await DocumentsAs(f, 9, ManagerRights).SubmitAsync(draft.Value!.Id)).Succeeded);
        // Receiving and the rest stay open to them.
        Assert.True((await DocumentsAs(f, 9, ManagerRights).CreateAsync(Doc(DocumentType.RCV, [L(f.Paper.Id, 1)], supplier: "مورد"))).Succeeded);
    }

    [Fact]
    public async Task When_issuing_becomes_a_right_of_its_own_whoever_had_it_keeps_it_but_the_supply_manager()
    {
        var f = NewDb();
        Permission P(long id, string resource, PermissionAction a) => new() { Id = id, Resource = resource, Action = a, Code = $"{resource}.{a}", Description = resource };
        f.Db.Permissions.AddRange(P(1, "SupplyRequests", PermissionAction.Edit), P(2, "SupplyAdmin", PermissionAction.View), P(3, "SupplyIssue", PermissionAction.Edit));
        f.Db.Roles.AddRange(new Role { Id = 70, Name = "أمين مخصص" }, new Role { Id = 71, Name = "مدير مخصص" }, new Role { Id = 72, Name = "غيرهما" });
        f.Db.RolePermissions.AddRange(new RolePermission { RoleId = 70, PermissionId = 1 }, new RolePermission { RoleId = 71, PermissionId = 1 }, new RolePermission { RoleId = 71, PermissionId = 2 });
        f.Db.UserPermissionGrants.Add(new UserPermissionGrant { UserId = 6, PermissionId = 1 });
        await f.Db.SaveChangesAsync();

        await DbSeeder.CarryIssuingAsync(f.Db, 3, default);

        Assert.Equal([70L], await f.Db.RolePermissions.Where(p => p.PermissionId == 3).Select(p => p.RoleId).ToListAsync());
        Assert.Equal([6L], await f.Db.UserPermissionGrants.Where(p => p.PermissionId == 3).Select(p => p.UserId).ToListAsync());
    }

    [Fact]
    public async Task Parts_are_issued_by_the_maintenance_stores_keeper_who_sees_the_orders_for_it()
    {
        var f = NewDb();
        var rcv = (await Documents(f.Db).CreateAsync(Doc(DocumentType.RCV, [L(f.Fuse.Id, 5)], wh: WM, supplier: "مورد"))).Value!;
        await Documents(f.Db).SubmitAsync(rcv.Id);
        await ApproveAsync(f.Db, rcv.Id);
        var (reporter, manager, keeper) = (Maintenance(f, 6), Maintenance(f, 9, ManagerRights), Maintenance(f, 5, "SupplyIssue.Edit"));
        var wo = (await reporter.ReportAsync(new ReportFaultRequest(null, "قاعة", null, "عطل"))).Value!;
        Technicians(f, f.Staff.Id);
        wo = (await manager.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(f.Staff.Id, "AwaitingParts", null, wo.RowVersion))).Value!;
        Assert.False(wo.CanIssueParts);

        var seen = (await keeper.GetAsync(wo.Id)).Value!;
        Assert.Equal((true, false), (seen.CanIssueParts, seen.CanWork));
        Assert.True((await keeper.IssuePartsAsync(wo.Id, new WorkOrderPartsRequest(WM, [new(f.Fuse.Id, 2)], seen.RowVersion))).Succeeded);
        Assert.Equal(3, await Balance(f.Db, f.Fuse.Id, WM));
        // Given the right but keeping no maintenance store.
        Assert.False((await Maintenance(f, 6, "SupplyIssue.Edit").IssuePartsAsync(wo.Id, new WorkOrderPartsRequest(WM, [new(f.Fuse.Id, 1)], null))).Succeeded);
    }

    [Fact]
    public async Task An_order_is_given_to_somebody_who_can_sign_in_to_close_it()
    {
        var f = NewDb();
        var noLogin = new Employee { EmployeeNumber = "T-8", FullName = "فني د", OrgUnitId = Unit, JobTitle = "فني" };
        f.Db.Employees.Add(noLogin);
        await f.Db.SaveChangesAsync();
        Technicians(f, noLogin.Id);
        var admin = Maintenance(f, 5, "SupplyMaintenance.Edit");
        var wo = (await admin.ReportAsync(new ReportFaultRequest(null, "قاعة", null, "عطل"))).Value!;
        Assert.Contains("كلّف فنياً", (await admin.CloseAsync(wo.Id, new CloseWorkOrderRequest(true, null, 0, "تم", wo.RowVersion))).Error);
        Assert.Contains("حساب دخول", (await admin.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(noLogin.Id, "New", null, wo.RowVersion))).Error);
    }

    [Fact]
    public async Task A_fault_is_reported_on_a_piece_of_ones_own_custody_or_by_its_serial_number()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var pieces = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        await IssueAsync(f, pieces[0].Id, employee: f.Staff.Id);
        var staff = Maintenance(f, 6);
        Assert.Contains("ليس في عهدتك", (await staff.ReportAsync(new ReportFaultRequest(null, null, null, "عطل", pieces[1].Id))).Error);
        var mine = await staff.ReportAsync(new ReportFaultRequest(null, null, null, "عطل", pieces[0].Id));
        Assert.Equal(pieces[0].Id, mine.Value!.AssetId);
        Assert.Contains("أمر عمل مفتوح", (await staff.ReportAsync(new ReportFaultRequest(null, null, null, "عطل", pieces[0].Id))).Error);
        Assert.Equal(pieces[1].AssetNumber, (await staff.FaultAssetAsync("SN-B")).Value!.AssetNumber);

        pieces[0].SerialNumber = "SN-B";   // unique within an item only
        await f.Db.SaveChangesAsync();
        Assert.Contains("أكثر من أصل", (await staff.FaultAssetAsync("SN-B")).Error);
    }

    [Fact]
    public async Task The_opening_balance_is_uploaded_by_the_warehouses_keeper_and_each_warehouse_is_locked_alone()
    {
        var f = NewDb();
        var rights = new Scope(false, "SupplyOpening.View", "SupplyOpening.Create", "SupplyDocuments.Create");
        var keeper = Opening(f, 5, rights);
        UploadOpeningRequest File(long warehouse, string code) => new("o.csv", warehouse, null, OpeningTemplate.Header + $"\nI-2,{code},12,,,,,,,\n");
        Assert.Equal([W1, WM], (await keeper.StatusAsync()).Warehouses.Select(w => w.Id).Order());
        Assert.Contains("أمين المستودع نفسه", (await keeper.UploadAsync(File(W2, "W2"))).Error);
        Assert.Contains((await keeper.UploadAsync(File(W1, "W2"))).Value!.Errors, e => e.Message.Contains("لمستودع آخر"));

        var doc = (await keeper.UploadAsync(File(W1, "W1"))).Value!.DocumentId!.Value;
        // Sent by whoever uploaded it: the supply manager's part is to approve it.
        await CreatedByAsync(f, doc, 5);
        Assert.Contains("من رفعه", (await DocumentsAs(f, 9, ManagerRights).SubmitAsync(doc)).Error);
        Assert.True((await DocumentsAs(f, 5, "SupplyDocuments.Create").SubmitAsync(doc)).Succeeded);
        var manager = Opening(f, 9, new Scope(false, ManagerRights));
        Assert.Contains("لم يُعتمد", (await manager.LockAsync(W1)).Error);
        await ApproveAsync(f.Db, doc);
        Assert.Contains("لا يوجد رصيد", (await manager.LockAsync(W2)).Error);
        Assert.True((await manager.LockAsync(W1)).Succeeded);
        Assert.Contains("مقفل على مستودع أ", (await keeper.UploadAsync(File(W1, "W1"))).Error);

        f.Db.Warehouses.Find(W2)!.KeeperEmployeeId = f.Keeper.Id;
        await f.Db.SaveChangesAsync();
        Assert.Equal("DocumentCreated", (await keeper.UploadAsync(File(W2, "W2"))).Value!.Status);
    }

    [Fact]
    public async Task Opening_custody_lands_with_its_holder_and_not_in_the_warehouse_it_was_uploaded_for()
    {
        var f = NewDb();
        var up = (await Opening(f).UploadAsync(new UploadOpeningRequest("o.csv", W1, null, OpeningTemplate.Header + "\nI-1,,1,SN-9,,T-2,,,,100\n"))).Value!;
        await Documents(f.Db).SubmitAsync(up.DocumentId!.Value);
        await ApproveAsync(f.Db, up.DocumentId.Value);
        var a = await f.Db.Assets.SingleAsync();
        Assert.Equal((AssetStatus.InCustody, (long?)null), (a.Status, a.WarehouseId));
        Assert.Equal(0, await Balance(f.Db, f.Laptop.Id, W1));
    }

    [Fact]
    public async Task A_cancelled_quota_request_does_not_stand_for_the_month()
    {
        var f = NewDb();
        f.Db.MonthlyQuotas.Add(new MonthlyQuota { OrgUnitId = Unit, ItemId = f.Paper.Id, WarehouseId = W1, Quantity = 4 });
        await f.Db.SaveChangesAsync();
        var svc = Requests(f);
        await svc.RunQuotasAsync(2026, 12);
        (await f.Db.IssueRequests.SingleAsync()).Status = IssueRequestStatus.Cancelled;
        await f.Db.SaveChangesAsync();
        Assert.Equal(1, (await svc.RunQuotasAsync(2026, 12)).Value!.Created);
        Assert.Equal("Submitted", Assert.Single((await svc.RunQuotasAsync(2026, 12)).Value!.Skipped).RequestStatus);
        // Nobody to raise it for, said as such.
        var nobody = new IssueRequestService(f.Db, new Scope(), new MutableCurrentUser { UserId = 99 }, new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        Assert.Equal("NoHead", Assert.Single((await nobody.RunQuotasAsync(2027, 1)).Value!.Skipped).Reason);
    }

    [Fact]
    public async Task Asking_past_the_departments_quota_for_the_month_takes_a_reason()
    {
        var f = NewDb();
        f.Db.MonthlyQuotas.Add(new MonthlyQuota { OrgUnitId = Unit, ItemId = f.Paper.Id, WarehouseId = W1, Quantity = 5 });
        await f.Db.SaveChangesAsync();
        var svc = Requests(f);
        async Task<(long Id, string? Error)> Ask(long item, decimal qty, string why = "")
        {
            var id = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, why, [new(item, qty)]))).Value!.Id;
            return (id, (await svc.SubmitAsync(id)).Error);
        }
        var first = await Ask(f.Paper.Id, 3);
        Assert.Null(first.Error);
        Assert.Contains("وحصتها 5", (await Ask(f.Paper.Id, 3)).Error);       // 6 in the month, though each alone is under
        Assert.Null((await Ask(f.Paper.Id, 3, "فعالية")).Error);
        Assert.Null((await Ask(f.Fuse.Id, 50)).Error);                        // no quota for it

        foreach (var r in f.Db.IssueRequests) r.Status = IssueRequestStatus.Rejected;
        await f.Db.SaveChangesAsync();
        Assert.Null((await Ask(f.Paper.Id, 5)).Error);                        // what was refused does not count
    }

    [Fact]
    public async Task A_second_piece_of_the_same_item_is_shown_and_takes_a_reason()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var pieces = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        var docs = Documents(f.Db);
        Assert.Contains("أصل ثانٍ", (await docs.CreateAsync(Doc(DocumentType.ISS, pieces.Select(p => L(f.Laptop.Id, 1, p.Id)).ToList(), employee: f.Staff.Id))).Error);
        await IssueAsync(f, pieces[0].Id, employee: f.Staff.Id);
        var second = Doc(DocumentType.ISS, [L(f.Laptop.Id, 1, pieces[1].Id)], employee: f.Staff.Id);
        Assert.Contains("أصل ثانٍ", (await docs.CreateAsync(second)).Error);
        Assert.True((await docs.CreateAsync(second with { Notes = "للمناوبة" })).Succeeded);
        Assert.True((await docs.CreateAsync(second with { RecipientEmployeeId = null, RecipientOrgUnitId = Unit })).Succeeded);

        var svc = Requests(f);
        var personal = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, "بديل", [new(f.Laptop.Id, 1)]))).Value!;
        var shared = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, true, W1, "للدائرة", [new(f.Laptop.Id, 1)]))).Value!;
        Assert.Equal((1, 0), (personal.Lines[0].AlreadyHeld, shared.Lines[0].AlreadyHeld));
    }

    [Fact]
    public async Task A_disposal_says_why_and_names_its_committee_only_if_there_was_one()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var dsp = Doc(DocumentType.DSP, [L(f.Paper.Id, 1)]);
        Assert.Equal(SupplyDocumentService.DisposalReasonRequired, (await docs.CreateAsync(dsp with { DisposalReason = " " })).Error);
        var written = (await docs.CreateAsync(dsp with { DisposalCommittee = "موظف أ، موظف ب" })).Value!;
        Assert.Equal(("تالف", "موظف أ، موظف ب"), (written.DisposalReason, written.DisposalCommittee));
        // One drafted before the reason was asked for.
        (await f.Db.SupplyDocuments.FirstAsync(d => d.Id == written.Id)).DisposalReason = null;
        await f.Db.SaveChangesAsync();
        Assert.Equal(SupplyDocumentService.DisposalReasonRequired, (await docs.SubmitAsync(written.Id)).Error);
        Assert.Null((await docs.CreateAsync(Doc(DocumentType.RCV, [L(f.Paper.Id, 1)], supplier: "مورد") with { DisposalReason = "لا يخصه" })).Value!.DisposalReason);
    }

    [Fact]
    public async Task Custody_is_listed_by_holder_with_its_count_and_value()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var pieces = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        await IssueAsync(f, pieces[0].Id, employee: f.Staff.Id);
        await IssueAsync(f, pieces[1].Id, unit: Unit);
        var all = await StockAs(f, 9, ManagerRights).CustodyHoldersAsync();
        Assert.Equal([new CustodyHolderDto(f.Staff.Id, "T-2", "موظف ب", Unit, "دائرة أ", 1, 3000), new CustodyHolderDto(null, null, null, Unit, "دائرة أ", 1, 3000)],
            all.OrderByDescending(h => h.EmployeeId));
        (await f.Db.Employees.FirstAsync(e => e.Id == f.Staff.Id)).OrgUnitId = 11;   // outside the units of the caller
        f.Db.OrgUnits.Add(new OrgUnit { Id = 11, InstitutionId = 1, Name = "دائرة ب" });
        await f.Db.SaveChangesAsync();
        Assert.Null(Assert.Single(await StockAs(f, 6).CustodyHoldersAsync()).EmployeeId);
    }

    // QA 68: while counting, a member reads no quantity of what is counted from any other screen.
    [Fact]
    public async Task What_is_being_counted_is_left_out_of_what_its_committee_is_shown()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var counts = new SupplyCountService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var c = (await counts.CreateAsync(new SaveCountCycleRequest("جرد", "Warehouse", W1, null, null, new DateOnly(2026, 11, 20), false, [f.Staff.Id], CustodianEmployeeId: f.Keeper.Id))).Value!;
        var (member, other) = (StockAs(f, 6, "SupplyAdmin.View"), StockAs(f, 5, "SupplyAdmin.View"));
        Assert.Equal(20, (await member.AvailableAsync(W1))![f.Paper.Id]);
        await counts.StartAsync(c.Id);

        Assert.Equal(["مستودع أ"], (await member.BlindAsync()).Names);
        Assert.Null(await member.AvailableAsync(W1));
        Assert.Empty(await member.BalancesReportAsync(null));
        Assert.Empty((await member.AssetsAsync(new AssetQuery(null, null, null, null, null, null))).Items);
        Assert.All(await member.CatalogueStockAsync(), s => Assert.Equal((0m, false), (s.Total, s.Low)));
        var today = SupplyCommon.Today();
        Assert.Empty((await member.ItemCardAsync(f.Paper.Id, W1, today.AddDays(-1), today)).Value!.Lines);
        var asMember = new IssueRequestService(f.Db, new Scope(), new MutableCurrentUser { UserId = 6 }, new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        Assert.Null((await asMember.CreateAsync(new SaveIssueRequest(null, false, W1, "حاجة", [new(f.Paper.Id, 1)]))).Value!.Lines[0].Available);

        Assert.Empty((await other.BlindAsync()).Names);
        Assert.Equal(20, (await other.AvailableAsync(W1))![f.Paper.Id]);
        await counts.CancelAsync(c.Id);
        Assert.Equal(20, (await member.AvailableAsync(W1))![f.Paper.Id]);
    }

    [Fact]
    public async Task A_department_being_counted_keeps_its_custody_from_its_committee()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        await IssueAsync(f, (await f.Db.Assets.OrderBy(a => a.Id).FirstAsync()).Id, employee: f.Keeper.Id);
        var counts = new SupplyCountService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var c = (await counts.CreateAsync(new SaveCountCycleRequest("جرد", "OrgUnit", null, Unit, null, new DateOnly(2026, 11, 20), false, [f.Staff.Id], CustodianEmployeeId: f.Keeper.Id))).Value!;
        await counts.StartAsync(c.Id);
        var member = StockAs(f, 6, "SupplyAdmin.View");
        Assert.Empty(await member.CustodyHoldersAsync());
        Assert.Contains("ينتهي العدّ", (await member.CustodyAsync(new CustodyQuery(f.Keeper.Id, null))).Error);
        Assert.Single((await member.AssetsAsync(new AssetQuery(null, null, null, null, null, null))).Items);   // the one still in the store
    }
}
