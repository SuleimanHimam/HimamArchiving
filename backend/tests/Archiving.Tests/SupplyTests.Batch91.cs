using Archiving.Application.Features.Supply;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DocumentStatus = Archiving.Domain.Supply.DocumentStatus;
using DocumentType = Archiving.Domain.Supply.DocumentType;

namespace Archiving.Tests;

/// <summary>QA 88, 89 and 91: the maintenance order from the technician to the disposal, what a freeze stops, and a missing piece found.</summary>
public sealed partial class SupplyTests
{
    private static SupplyCountService Counts(Fixture f) =>
        new(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));

    /// <summary>Whom the supply manager named as technicians: nobody else is given an order.</summary>
    private static void Technicians(Fixture f, params long[] staff)
    {
        f.Db.SupplySettings.Add(new SupplySetting { Key = SupplySettingKeys.Technicians, Value = string.Join(',', staff) });
        f.Db.SaveChanges();
    }

    private static Employee AddTechnician(Fixture f)
    {
        f.Db.Users.Add(new User { Id = 7, FullName = "فني تجريبي", Email = "t@test.invalid" });
        var t = new Employee { EmployeeNumber = "T-7", FullName = "فني ج", OrgUnitId = Unit, JobTitle = "فني", UserId = 7 };
        f.Db.Employees.Add(t);
        f.Db.SaveChanges();
        return t;
    }

    [Fact]
    public async Task One_place_has_one_open_count_and_other_places_go_on()
    {
        var f = NewDb();
        f.Db.Users.Add(new User { Id = 8, FullName = "عضو لجنة", Email = "c@test.invalid" });
        var member = new Employee { EmployeeNumber = "T-9", FullName = "عضو", OrgUnitId = Unit, JobTitle = "عضو", UserId = 8 };
        f.Db.Employees.Add(member);
        f.Db.SaveChanges();
        var counts = Counts(f);
        async Task<long> Plan(string scope, long? store) =>
            (await counts.CreateAsync(new SaveCountCycleRequest("جرد", scope, store, null, null, new(2026, 12, 20), true, [member.Id], CustodianEmployeeId: f.Keeper.Id))).Value!.Id;
        var (first, second, elsewhere, all) = (await Plan("Warehouse", W1), await Plan("Warehouse", W1), await Plan("Warehouse", W2), await Plan("All", null));
        Assert.True((await counts.StartAsync(first)).Succeeded);
        Assert.Contains("ما زال مفتوحاً", (await counts.StartAsync(second)).Error);
        Assert.Contains("ما زال مفتوحاً", (await counts.StartAsync(all)).Error);
        Assert.True((await counts.StartAsync(elsewhere)).Succeeded);

        // The store says so to whoever writes a document for it.
        var stores = await new SupplyCatalogService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter()).WarehousesAsync();
        var number = (await counts.GetAsync(first)).Value!.Number;
        Assert.Equal((number, null), (stores.Single(w => w.Id == W1).FrozenBy, stores.Single(w => w.Id == WM).FrozenBy));

        Assert.True((await counts.CancelAsync(first)).Succeeded);
        Assert.True((await counts.StartAsync(second)).Succeeded);
    }

    private static Task<List<string>> ToldAsync(Fixture f, long user) =>
        f.Db.Notifications.AsNoTracking().Where(n => n.RecipientUserId == user).OrderBy(n => n.Id).Select(n => n.Title).ToListAsync();

    [Fact]
    public async Task An_order_goes_to_a_technician_who_asks_for_parts_and_is_told_when_they_come()
    {
        var f = NewDb();
        var technician = AddTechnician(f);
        await ReceiveAsync(f);
        var fuses = (await Documents(f.Db).CreateAsync(Doc(DocumentType.RCV, [L(f.Fuse.Id, 2, value: 5)], wh: WM, supplier: "مورد"))).Value!;
        await Documents(f.Db).SubmitAsync(fuses.Id);
        await ApproveAsync(f.Db, fuses.Id);
        var catalog = new SupplyCatalogService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter());
        var settings = await catalog.GetSettingsAsync();
        SaveSupplySettingsRequest With(params long[] staff) => new(settings.Workflows, null, null, null, null, null, staff);
        Assert.Empty(await Maintenance(f, 9, "SupplyMaintenance.Edit").TechniciansAsync());   // nobody named: nobody offered
        Assert.Contains("حساب دخول", (await catalog.SaveSettingsAsync(With(999))).Error);
        Assert.True((await catalog.SaveSettingsAsync(With(technician.Id))).Succeeded);

        var manager = Maintenance(f, 9, "SupplyMaintenance.Edit", "SupplyAdmin.View");
        var tech = Maintenance(f, 7);
        var keeper = Maintenance(f, 5, "SupplyIssue.Edit");
        Assert.Equal([technician.Id], (await manager.TechniciansAsync()).Select(t => t.Id));
        var wo = (await Maintenance(f, 6).ReportAsync(new ReportFaultRequest(null, "المكتب", null, "انقطاع الكهرباء"))).Value!;
        Assert.Contains("فنيي الصيانة", (await manager.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(f.Staff.Id, "New", null, wo.RowVersion))).Error);
        wo = (await manager.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(technician.Id, "New", null, wo.RowVersion))).Value!;
        Assert.Equal("InProgress", wo.Status);
        Assert.Contains("كُلّفت بأمر عمل", await ToldAsync(f, 7));

        // More than the store has: the keeper is told, issues what there is, and says what is missing.
        Assert.False((await Maintenance(f, 6).RequestPartsAsync(wo.Id, new RequestPartsRequest([new(f.Fuse.Id, 3)], wo.RowVersion))).Succeeded);
        Assert.False((await tech.RequestPartsAsync(wo.Id, new RequestPartsRequest([new(f.Laptop.Id, 1)], wo.RowVersion))).Succeeded);
        wo = (await tech.RequestPartsAsync(wo.Id, new RequestPartsRequest([new(f.Fuse.Id, 3)], wo.RowVersion))).Value!;
        Assert.Equal("AwaitingParts", wo.Status);
        Assert.Null(Assert.Single(wo.RequestedParts!).Stores);      // where there is stock is not the technician's to see
        Assert.Contains("مواد مطلوبة لأمر عمل", await ToldAsync(f, 5));
        var seen = (await keeper.GetAsync(wo.Id)).Value!;
        Assert.Equal([("مستودع الصيانة", 2m), ("مستودع أ", 10m)], Assert.Single(seen.RequestedParts!).Stores!.Select(s => (s.WarehouseName, s.Quantity)));
        var given = await keeper.IssuePartsAsync(wo.Id, new WorkOrderPartsRequest(WM, [new(f.Fuse.Id, 2)], wo.RowVersion));
        Assert.True(given.Succeeded, given.Error);
        seen = given.Value!;
        Assert.Equal(("AwaitingParts", 2m), (seen.Status, seen.RequestedParts![0].Issued));
        var issued = Assert.Single(seen.IssuedParts!);
        Assert.Equal((f.Fuse.Name, 2m, true), (issued.ItemName, issued.Quantity, issued.DocumentNumber!.StartsWith("SUP-ISS-")));
        Assert.Contains("صُرفت مستلزمات على أمر العمل", await ToldAsync(f, 7));
        Assert.False((await tech.ReportShortageAsync(wo.Id, new ShortageRequest("لا يوجد", wo.RowVersion))).Succeeded);
        Assert.Equal("ينقص واحد، ويلزم نقل من مستودع أ", (await keeper.ReportShortageAsync(wo.Id, new ShortageRequest("ينقص واحد، ويلزم نقل من مستودع أ", wo.RowVersion))).Value!.ShortageNote);
        Assert.Contains("مواد أمر العمل غير متوفرة", await ToldAsync(f, 7));

        // Nobody closes it by leaving a tick where it was.
        Assert.Contains("أُصلح أو لم يُصلح", (await tech.CloseAsync(wo.Id, new CloseWorkOrderRequest(null, null, 0, "تم", wo.RowVersion))).Error);
        Assert.True((await tech.CloseAsync(wo.Id, new CloseWorkOrderRequest(true, null, 0, "تم", wo.RowVersion))).Succeeded);
    }

    [Fact]
    public async Task Beyond_repair_it_leaves_its_holder_for_the_maintenance_store_and_those_who_dispose_of_it_are_told()
    {
        var f = NewDb();
        var technician = AddTechnician(f);
        Technicians(f, technician.Id);
        f.Db.Users.Add(new User { Id = 9, FullName = "مدير تجريبي", Email = "m@test.invalid" });
        f.Db.Permissions.Add(new Permission { Id = 1, Resource = "SupplyAdmin", Action = Archiving.Domain.Enums.PermissionAction.View, Code = "SupplyAdmin.View" });
        f.Db.UserPermissionGrants.Add(new UserPermissionGrant { UserId = 9, PermissionId = 1 });
        await ReceiveAsync(f);
        var laptop = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        await IssueAsync(f, laptop.Id, employee: f.Staff.Id);
        var manager = Maintenance(f, 9, "SupplyMaintenance.Edit");
        var tech = Maintenance(f, 7);
        var wo = (await Maintenance(f, 6).ReportAsync(new ReportFaultRequest(null, null, null, "لا يقلع", laptop.Id))).Value!;
        await manager.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(technician.Id, "New", null, wo.RowVersion));
        var ended = await tech.CloseAsync(wo.Id, new CloseWorkOrderRequest(false, 1, 0, "اللوحة الأم تالفة", wo.RowVersion));
        Assert.True(ended.Succeeded, ended.Error);

        var now = await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == laptop.Id);
        Assert.Equal((AssetStatus.PendingDisposal, AssetCondition.Damaged, (long?)WM), (now.Status, now.Condition, now.WarehouseId));
        Assert.False(await f.Db.Custodies.AnyAsync(c => c.AssetId == laptop.Id && c.ToDate == null));
        var ret = await f.Db.SupplyDocuments.SingleAsync(d => d.Type == DocumentType.RET);
        Assert.Equal((DocumentStatus.Executed, (long?)wo.Id), (ret.Status, ret.WorkOrderId));
        Assert.Equal(1, await Balance(f.Db, f.Laptop.Id, WM));
        Assert.Contains("توصية بإتلاف أصل", await ToldAsync(f, 9));
        Assert.Contains("أصل محال للإتلاف في مستودعك", await ToldAsync(f, 5));
        Assert.Contains("خرج أصل من عهدتك", await ToldAsync(f, 6));

        // In the store and its balance, and nobody can be given it or report it again; its disposal goes through.
        Assert.Equal(0, (await Stock(f.Db).AvailableAsync(WM))![f.Laptop.Id]);
        Assert.Contains("محال للإتلاف ولا يُصرف", (await Documents(f.Db).CreateAsync(Doc(DocumentType.ISS, [L(f.Laptop.Id, 1, laptop.Id)], wh: WM, employee: f.Staff.Id))).Error);
        Assert.Contains(wo.Number, (await Maintenance(f, 6).ReportAsync(new ReportFaultRequest(laptop.Barcode, null, null, "مرة أخرى"))).Error);
        Assert.True((await Documents(f.Db).CreateAsync(Doc(DocumentType.DSP, [L(f.Laptop.Id, 1, laptop.Id)], wh: WM))).Succeeded);
    }

    [Fact]
    public async Task A_freeze_holds_every_movement_until_the_count_is_approved()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var counts = Counts(f);
        var c = (await counts.CreateAsync(new SaveCountCycleRequest("جرد", "Warehouse", W1, null, null, new DateOnly(2026, 12, 15), true, [f.Keeper.Id], CustodianEmployeeId: f.Staff.Id))).Value!;
        await counts.StartAsync(c.Id);
        foreach (var a in await f.Db.Assets.ToListAsync()) await counts.EnterAsync(c.Id, new SaveCountEntry(null, null, null, a.Barcode, "Good", null));
        await counts.EnterAsync(c.Id, new SaveCountEntry(f.Paper.Id, W1, 18, null, null, null));
        await counts.EnterAsync(c.Id, new SaveCountEntry(f.Fuse.Id, W1, 10, null, null, null));

        async Task RefusedAsync()
        {
            foreach (var d in new[] { Doc(DocumentType.RCV, [L(f.Paper.Id, 1)], supplier: "مورد"), Doc(DocumentType.ISS, [L(f.Paper.Id, 1)], unit: Unit) })
            {
                var made = (await Documents(f.Db).CreateAsync(d)).Value!;
                await Documents(f.Db).SubmitAsync(made.Id);
                Assert.Contains("مجمّدة", (await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(f.Db, made.Id))).Message);
                f.Db.ChangeTracker.Clear();
            }
        }
        await RefusedAsync();
        var v = Assert.Single((await counts.ReconcileAsync(c.Id)).Value!);
        await RefusedAsync();                                                           // counted, the differences not settled
        Assert.Contains("لا يقل", (await counts.JustifyAsync(c.Id, v.Id, "يي")).Error);
        Assert.True((await counts.JustifyAsync(c.Id, v.Id, "رزمتان تالفتان من الرطوبة")).Succeeded);
        var settling = (await counts.SettleAsync(c.Id)).Value!;
        await RefusedAsync();                                                           // waiting for the approval
        await ApproveAsync(f.Db, settling.AdjustmentDocumentId!.Value);
        var after = (await Documents(f.Db).CreateAsync(Doc(DocumentType.ISS, [L(f.Paper.Id, 1)], unit: Unit))).Value!;
        await Documents(f.Db).SubmitAsync(after.Id);
        Assert.Equal("Executed", (await ApproveAsync(f.Db, after.Id)).Status);
        Assert.Equal(17, await Balance(f.Db, f.Paper.Id, W1));
    }

    [Fact]
    public async Task A_piece_missing_in_one_count_and_found_in_the_next_is_back_in_the_store()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var counts = Counts(f);
        var pieces = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        async Task<IReadOnlyList<CountVarianceDto>> CountAsync(params Asset[] found)
        {
            var c = (await counts.CreateAsync(new SaveCountCycleRequest("جرد", "Warehouse", W1, null, null, new DateOnly(2026, 12, 15), true, [f.Keeper.Id], CustodianEmployeeId: f.Staff.Id))).Value!;
            await counts.StartAsync(c.Id);
            foreach (var a in found) await counts.EnterAsync(c.Id, new SaveCountEntry(null, null, null, a.Barcode, "Good", null));
            await counts.EnterAsync(c.Id, new SaveCountEntry(f.Paper.Id, W1, 20, null, null, null));
            await counts.EnterAsync(c.Id, new SaveCountEntry(f.Fuse.Id, W1, 10, null, null, null));
            var variances = (await counts.ReconcileAsync(c.Id)).Value!;
            foreach (var v in variances) await counts.JustifyAsync(c.Id, v.Id, "تبرير تجريبي");
            await ApproveAsync(f.Db, (await counts.SettleAsync(c.Id)).Value!.AdjustmentDocumentId!.Value);
            f.Db.ChangeTracker.Clear();
            return variances;
        }

        await CountAsync(pieces[0]);
        Assert.Equal(AssetStatus.Missing, (await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == pieces[1].Id)).Status);
        var found = Assert.Single(await CountAsync([.. pieces]));
        Assert.Equal(("مفقود سابقاً — وُجد", (long?)W1), (found.Description, found.WarehouseId));
        var back = await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == pieces[1].Id);
        Assert.Equal((AssetStatus.InStock, (long?)W1, 2m), (back.Status, back.WarehouseId, await Balance(f.Db, f.Laptop.Id, W1)));
        Assert.Contains((await Stock(f.Db).AssetCardAsync(back.Id)).Value!.History, h => h.Kind == "CNT");
    }

    [Fact]
    public async Task A_damaged_piece_is_received_for_a_reason_and_what_was_bought_can_be_put_right()
    {
        var f = NewDb();
        var docs = Documents(f.Db);
        Assert.Contains("قطعة تالفة", (await docs.CreateAsync(Doc(DocumentType.RCV, [L(f.Laptop.Id, 1, value: 10, condition: "Damaged")], supplier: "مورد"))).Error);
        Assert.True((await docs.CreateAsync(Doc(DocumentType.RCV, [L(f.Laptop.Id, 1, value: 10, condition: "Damaged") with { Note = "هبة" }], supplier: "مورد"))).Succeeded);

        await ReceiveAsync(f);
        var stock = Stock(f.Db);
        var a = (await stock.AssetsAsync(new AssetQuery(null, null, null, null, null, null))).Items[0];
        SaveAssetRequest Put(string? serial, decimal? value, string? reason) => new(serial, value, new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1), reason, a.RowVersion);
        Assert.Contains("سبب التعديل", (await stock.UpdateAssetAsync(a.Id, Put(a.SerialNumber, 3500, " "))).Error);
        Assert.Contains("لأصل آخر", (await stock.UpdateAssetAsync(a.Id, Put("SN-B", 3500, "تصحيح"))).Error);
        var saved = (await stock.UpdateAssetAsync(a.Id, Put(a.SerialNumber, 3500, "من الفاتورة"))).Value!;
        Assert.Equal((3500m, new DateOnly(2027, 1, 1)), (saved.Value, saved.WarrantyEndDate));
    }

    [Fact]
    public async Task A_draft_request_is_seen_by_nobody_but_its_writer()
    {
        var f = NewDb();
        IssueRequestService As(long user, params string[] perms) =>
            new(f.Db, new Scope(false, perms), new MutableCurrentUser { UserId = user }, new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var draft = (await As(6).CreateAsync(new SaveIssueRequest(null, false, W1, "سبب", [new(f.Paper.Id, 1)]))).Value!;
        var manager = As(9, "SupplyAdmin.View", "SupplyRequests.View");
        Assert.Equal((1, 0), ((await As(6).ListAsync(new IssueRequestQuery(null, false))).TotalCount, (await manager.ListAsync(new IssueRequestQuery(null, false))).TotalCount));
        Assert.False((await manager.GetAsync(draft.Id)).Succeeded);
        Assert.True((await As(6).SubmitAsync(draft.Id)).Succeeded);
        Assert.Equal(1, (await manager.ListAsync(new IssueRequestQuery(null, false))).TotalCount);
    }
}
