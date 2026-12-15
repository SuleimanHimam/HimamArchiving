using System.Reflection;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Supply;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Supply;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Supply;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DocumentStatus = Archiving.Domain.Supply.DocumentStatus;
using DocumentType = Archiving.Domain.Supply.DocumentType;

namespace Archiving.Tests;

/// <summary>اللوازم والمخازن. Every item, figure and name is illustrative test data.</summary>
public partial class SupplyTests
{
    private const long Unit = 10, Workflow = 7, W1 = 100, W2 = 200, WM = 300;

    private sealed class Scope(bool admin = true, params string[] perms) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(admin || perms.Contains(code));
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(Unit);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([Unit]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    private sealed class StubApprovals : IApprovalService
    {
        public SubmitApprovalRequest? Last { get; private set; }
        public Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest r, CancellationToken ct = default)
        {
            Last = r;
            return
            Task.FromResult(Result<ApprovalRequestDto>.Ok(new ApprovalRequestDto(0, "REQ", r.RequestType, r.SourceModule, r.SourceId, r.Title,
                "Pending", null, DateTime.UtcNow, null, null)));
        }
        public Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ApprovalRequestDto>>([]);
        public Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ApprovalInboxItem>>([]);
        public Task<ApprovalProgressDto?> ProgressAsync(long approvalRequestId, CancellationToken ct = default) => Task.FromResult<ApprovalProgressDto?>(null);
        public Task<Result<ApprovalRequestDto>> ResubmitAsync(long approvalRequestId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result<bool>> WithdrawAsync(long approvalRequestId, string reason, CancellationToken ct = default) =>
            Task.FromResult(Result<bool>.Ok(true));
    }

    private sealed record Fixture(AppDbContext Db, Item Laptop, Item Paper, Item Fuse, Employee Keeper, Employee Staff);

    private static Fixture NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(new TestCurrentUser())).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.Add(new OrgUnit { Id = Unit, InstitutionId = 1, Name = "دائرة أ", Code = "U-A" });
        db.Users.Add(new User { Id = 5, FullName = "أمين تجريبي", Email = "k@test.invalid" });
        db.Users.Add(new User { Id = 6, FullName = "موظف تجريبي", Email = "s@test.invalid" });
        db.WorkflowDefinitions.Add(new WorkflowDefinition { Id = Workflow, Name = "مسار تجريبي", IsActive = true });
        foreach (var t in Enum.GetNames<DocumentType>())
        {
            db.NumberingTemplates.Add(new NumberingTemplate { EntityType = $"SupplyDocument.{t}", Pattern = $"SUP-{t}-{{YYYY}}-{{SEQ:5}}" });
            db.SupplySettings.Add(new SupplySetting { Key = SupplySettingKeys.Workflow(t), Value = Workflow.ToString() });
        }
        db.SupplySettings.Add(new SupplySetting { Key = SupplySettingKeys.IssueRequestWorkflow, Value = Workflow.ToString() });
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = "SupplyIssueRequest", Pattern = "SR-{YYYY}-{SEQ:5}" });
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = "SupplyCount", Pattern = "CNT-{YYYY}-{SEQ:3}" });
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = "SupplyWorkOrder", Pattern = "WO-{YYYY}-{SEQ:5}" });
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = "SupplyAsset", Pattern = "AST-{SEQ:5}" });
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = "SupplyBarcode", Pattern = "{SEQ:8}" });

        var keeper = new Employee { EmployeeNumber = "T-1", FullName = "أمين أ", OrgUnitId = Unit, JobTitle = "أمين", UserId = 5 };
        var staff = new Employee { EmployeeNumber = "T-2", FullName = "موظف ب", OrgUnitId = Unit, JobTitle = "موظف", UserId = 6 };
        db.Employees.AddRange(keeper, staff);
        db.SaveChanges();
        db.Warehouses.Add(new Warehouse { Id = W1, Code = "W1", Name = "مستودع أ", KeeperEmployeeId = keeper.Id });
        db.Warehouses.Add(new Warehouse { Id = W2, Code = "W2", Name = "مستودع ب" });
        db.Warehouses.Add(new Warehouse { Id = WM, Code = "WM", Name = "مستودع الصيانة", Kind = WarehouseKind.Maintenance, KeeperEmployeeId = keeper.Id });
        var assets = new ItemCategory { Code = "C-A", Name = "أجهزة", Kind = ItemKind.FixedAsset };
        var consumables = new ItemCategory { Code = "C-C", Name = "قرطاسية", Kind = ItemKind.Consumable };
        var parts = new ItemCategory { Code = "C-M", Name = "قطع", Kind = ItemKind.MaintenanceSupply };
        db.ItemCategories.AddRange(assets, consumables, parts);
        db.SaveChanges();
        var laptop = new Item { Code = "I-1", Name = "جهاز تجريبي", CategoryId = assets.Id, Kind = ItemKind.FixedAsset, Unit = "جهاز", WarrantyMonths = 12 };
        var paper = new Item { Code = "I-2", Name = "ورق تجريبي", CategoryId = consumables.Id, Kind = ItemKind.Consumable, Unit = "رزمة", ReorderLevel = 5 };
        var fuse = new Item { Code = "I-3", Name = "قطعة تجريبية", CategoryId = parts.Id, Kind = ItemKind.MaintenanceSupply, Unit = "حبة" };
        db.Items.AddRange(laptop, paper, fuse);
        db.SaveChanges();
        return new Fixture(db, laptop, paper, fuse, keeper, staff);
    }

    private static NumberingService Numbering(AppDbContext db) => new(db, new NoopAuditWriter());
    private static SupplyDocumentService Documents(AppDbContext db, IAccessScope? scope = null) =>
        new(db, scope ?? new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(db));
    private static SupplyDocumentEffectHandler DocEffect(AppDbContext db) => new(db, Numbering(db), new NoopAuditWriter());

    private static async Task<SupplyDocumentDto> ApproveAsync(AppDbContext db, long documentId)
    {
        var d = await db.SupplyDocuments.FirstAsync(x => x.Id == documentId);
        await DocEffect(db).OnApprovedAsync(new ApprovalRequest { SourceId = d.Id, RequestType = SupplyDocumentService.RequestType }, default);
        return (await Documents(db).GetAsync(documentId)).Value!;
    }

    private static SaveDocumentRequest Doc(DocumentType type, IReadOnlyList<SaveDocumentLine> lines, long? wh = W1, long? target = null,
        long? employee = null, long? unit = null, string? supplier = null) =>
        new(type.ToString(), new DateOnly(2026, 11, 18), $"محضر {type}", null, wh, target, employee, unit, supplier, null, type == DocumentType.ISS ? "مستلم تجريبي" : null, lines,
            DisposalReason: type == DocumentType.DSP ? "تالف" : null);

    private static SaveDocumentLine L(long item, decimal qty, long? asset = null, string? serial = null, string? condition = null, decimal? value = null) =>
        new(item, qty, asset, serial, null, condition, value, null, null, null, null, null);

    /// <summary>Receives two laptops and 20 reams into W1 through an approved SUP-RCV.</summary>
    private static async Task<SupplyDocumentDto> ReceiveAsync(Fixture f)
    {
        var docs = Documents(f.Db);
        var created = await docs.CreateAsync(Doc(DocumentType.RCV,
            [L(f.Laptop.Id, 1, serial: "SN-A", value: 3000), L(f.Laptop.Id, 1, serial: "SN-B", value: 3000), L(f.Paper.Id, 20, value: 10), L(f.Fuse.Id, 10, value: 2)],
            supplier: "مورد تجريبي"));
        Assert.True(created.Succeeded, created.Error);
        Assert.True((await docs.SubmitAsync(created.Value!.Id)).Succeeded);
        return await ApproveAsync(f.Db, created.Value.Id);
    }

    private static Task<decimal> Balance(AppDbContext db, long item, long wh) =>
        db.StockMovements.Where(m => m.ItemId == item && m.WarehouseId == wh).SumAsync(m => m.Quantity);

    // ================= pure rules =================

    [Fact]
    public void Issue_planner_gives_full_partial_or_none()
    {
        var lines = new[] { new IssuePlanner.Line(1, 5), new IssuePlanner.Line(2, 3) };
        Assert.Equal(IssuePlanner.Outcome.Full, IssuePlanner.Plan(lines, new Dictionary<long, decimal> { [1] = 9, [2] = 3 }).Outcome);
        var partial = IssuePlanner.Plan(lines, new Dictionary<long, decimal> { [1] = 2 });
        Assert.Equal(IssuePlanner.Outcome.Partial, partial.Outcome);
        Assert.Equal((1L, 2m), Assert.Single(partial.Issue));
        Assert.Equal(IssuePlanner.Outcome.None, IssuePlanner.Plan(lines, new Dictionary<long, decimal> { [1] = -4 }).Outcome);
    }

    [Fact]
    public void Count_reconciler_finds_every_variance_kind_and_ignores_double_scans()
    {
        var expectedQty = new Dictionary<(long, long), decimal> { [(1, 9)] = 10, [(2, 9)] = 4 };
        var countedQty = new Dictionary<(long, long), decimal> { [(1, 9)] = 8, [(2, 9)] = 7 };
        var expected = new[]
        {
            new CountReconciler.ExpectedAsset(11, "B11", 5, AssetCondition.Good),
            new CountReconciler.ExpectedAsset(12, "B12", 5, AssetCondition.Good),
            new CountReconciler.ExpectedAsset(13, "B13", 5, AssetCondition.Good),
        };
        var scanned = new[]
        {
            new CountReconciler.ScannedAsset("B11", 11, 5, AssetCondition.Good, true),
            new CountReconciler.ScannedAsset("b11", 11, 5, AssetCondition.Good, true),            // scanned twice
            new CountReconciler.ScannedAsset("B12", 12, 5, AssetCondition.Damaged, true),
            new CountReconciler.ScannedAsset("B99", 99, 5, AssetCondition.Good, true),            // belongs elsewhere
            new CountReconciler.ScannedAsset("ZZZ", null, null, null, false),                      // unknown label
        };
        var v = CountReconciler.Compare(expectedQty, countedQty, expected, scanned);
        Assert.Contains(v, x => x is { Kind: VarianceKind.Shortage, ItemId: 1, Expected: 10, Counted: 8 });
        Assert.Contains(v, x => x is { Kind: VarianceKind.Surplus, ItemId: 2, Counted: 7 });
        Assert.Contains(v, x => x is { Kind: VarianceKind.ConditionChanged, AssetId: 12, CountedCondition: AssetCondition.Damaged });
        Assert.Contains(v, x => x is { Kind: VarianceKind.Missing, AssetId: 13 });
        Assert.Contains(v, x => x is { Kind: VarianceKind.Misplaced, AssetId: 99 });
        Assert.Contains(v, x => x is { Kind: VarianceKind.Surplus, Barcode: "ZZZ", ItemId: null });
        Assert.DoesNotContain(v, x => x.AssetId == 11);
        Assert.Equal(6, v.Count);
    }

    [Fact]
    public void Replacement_is_suggested_only_past_a_configured_percentage()
    {
        Assert.True(ReplacementAdvisor.Suggest(2600, 5000, 50));
        Assert.False(ReplacementAdvisor.Suggest(2500, 5000, 50));
        Assert.False(ReplacementAdvisor.Suggest(9999, 5000, null));
        Assert.False(ReplacementAdvisor.Suggest(9999, null, 50));
    }

    [Fact]
    public void Opening_template_reports_shape_number_and_duplicate_errors()
    {
        Assert.Contains(OpeningTemplate.Parse("item_code,quantity\nI-1,1").Errors, e => e.Message.Contains("warehouse_code"));
        var csv = OpeningTemplate.Header + "\n" +
                  "I-1,W1,1,SN-1,B-1,,,جيد,2024-01-15,1500\n" +
                  "I-1,W1,1,SN-1,B-2,,,,,\n" +            // duplicate serial
                  "I-2,W1,abc,,,,,,,\n" +                  // bad quantity
                  "I-1,W1,1,SN-3,B-1,,,,,\n" +            // duplicate barcode
                  "I-1,W1,1,SN-4,,,,مكسور,,\n" +          // unknown condition
                  "\"I-2\",\"W1\",\"12.5\",,,,,,,\n";
        var (rows, errors) = OpeningTemplate.Parse("﻿" + csv);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new DateOnly(2024, 1, 15), rows[0].PurchaseDate);
        Assert.Equal(12.5m, rows[1].Quantity);
        Assert.Equal(4, errors.Count);
        Assert.Contains(errors, e => e.Line == 3 && e.Message.Contains("مكرر"));
        Assert.Contains(errors, e => e.Line == 5 && e.Message.Contains("باركود"));
    }

    [Fact]
    public void Document_header_rules_per_type()
    {
        DocumentRules.Header H(DocumentType t, long? w = 1, long? tw = null, long? e = null, long? u = null, string? s = null) => new(t, w, tw, e, u, s, "بيان");
        Assert.NotNull(DocumentRules.Validate(H(DocumentType.RCV)));                       // supplier missing
        Assert.Null(DocumentRules.Validate(H(DocumentType.RCV, s: "مورد")));
        Assert.NotNull(DocumentRules.Validate(H(DocumentType.ISS)));                       // no recipient
        Assert.NotNull(DocumentRules.Validate(H(DocumentType.MOV, 1, 1)));                 // same warehouse
        Assert.NotNull(DocumentRules.Validate(H(DocumentType.TRF, null, null, 1, 2)));     // both holders
        Assert.False(DocumentRules.IsManual(DocumentType.ADJ));
    }

    // ================= documents =================

    [Fact]
    public async Task Receipt_creates_numbered_assets_and_stock_equals_sum_of_movements()
    {
        var f = NewDb();
        var doc = await ReceiveAsync(f);
        Assert.Equal("Executed", doc.Status);
        Assert.StartsWith("SUP-RCV-", doc.Number);
        var assets = await f.Db.Assets.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(2, assets.Count);
        Assert.Equal(["AST-00001", "AST-00002"], assets.Select(a => a.AssetNumber));
        Assert.All(assets, a => Assert.Equal((AssetStatus.InStock, (long?)W1), (a.Status, a.WarehouseId)));
        Assert.Equal(new DateOnly(2027, 11, 18), assets[0].WarrantyEndDate);
        Assert.Equal(2, await Balance(f.Db, f.Laptop.Id, W1));
        Assert.Equal(20, await Balance(f.Db, f.Paper.Id, W1));
        Assert.Equal(4, await f.Db.SupplyDocumentLines.CountAsync(l => l.DocumentId == doc.Id && (l.AssetId != null || l.ItemId != f.Laptop.Id)));
    }

    [Fact]
    public async Task Issue_of_more_than_on_hand_rolls_back_and_issue_creates_custody()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        Assert.Contains("الرصيد لا يكفي", (await docs.CreateAsync(Doc(DocumentType.ISS, [L(f.Paper.Id, 25)], unit: Unit))).Error);

        // Enough when it was written, not when it is approved: the stock went elsewhere in between.
        var late = (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Paper.Id, 20)]))).Value!;
        await docs.SubmitAsync(late.Id);
        f.Db.StockMovements.Add(new StockMovement { ItemId = f.Paper.Id, WarehouseId = W1, Quantity = -1, DocumentId = late.Id, MovementDate = new(2026, 11, 19) });
        await f.Db.SaveChangesAsync();
        var ex = await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(f.Db, late.Id));
        Assert.Contains("الرصيد لا يكفي", ex.Message);
        f.Db.StockMovements.Add(new StockMovement { ItemId = f.Paper.Id, WarehouseId = W1, Quantity = 1, DocumentId = late.Id, MovementDate = new(2026, 11, 19) });
        await f.Db.SaveChangesAsync();

        f.Db.ChangeTracker.Clear();
        var laptop = await f.Db.Assets.FirstAsync();
        var ok = (await docs.CreateAsync(Doc(DocumentType.ISS, [L(f.Laptop.Id, 1, laptop.Id), L(f.Paper.Id, 16)], employee: f.Staff.Id, unit: Unit))).Value!;
        await docs.SubmitAsync(ok.Id);
        await ApproveAsync(f.Db, ok.Id);
        var a = await f.Db.Assets.FirstAsync(x => x.Id == laptop.Id);
        Assert.Equal((AssetStatus.InCustody, (long?)null), (a.Status, a.WarehouseId));
        var c = await f.Db.Custodies.SingleAsync();
        Assert.Equal((CustodyHolder.Employee, (long?)f.Staff.Id, (long?)Unit), (c.HolderType, c.EmployeeId, c.HolderOrgUnitId));
        Assert.Equal(4, await Balance(f.Db, f.Paper.Id, W1));
        // Paper fell to 4 ≤ reorder level 5: the keeper (user 5) is told.
        Assert.True(await f.Db.Notifications.AnyAsync(n => n.RecipientUserId == 5 && n.Title == "مخزون حرج"));
        // Consumption is recorded on the department.
        Assert.Equal(-16, await f.Db.StockMovements.Where(m => m.OrgUnitId == Unit && m.ItemId == f.Paper.Id).SumAsync(m => m.Quantity));
    }

    [Fact]
    public async Task A_document_that_cannot_be_carried_out_is_refused_when_written_and_when_submitted()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var laptop = await f.Db.Assets.FirstAsync();

        Assert.Contains(laptop.AssetNumber, (await docs.CreateAsync(Doc(DocumentType.RCV, [L(f.Laptop.Id, 1, serial: "SN-A", value: 3000)], supplier: "مورد"))).Error);
        Assert.True((await docs.CreateAsync(Doc(DocumentType.RCV, [L(f.Laptop.Id, 1, serial: "SN-C", value: 3000)], supplier: "مورد"))).Succeeded);
        Assert.Contains("الرصيد لا يكفي", (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Paper.Id, 12), L(f.Paper.Id, 9)]))).Error);
        Assert.Contains("ليس في عهدة", (await docs.CreateAsync(Doc(DocumentType.RET, [L(f.Laptop.Id, 1, laptop.Id)]))).Error);
        Assert.Contains("ليس في عهدة", (await docs.CreateAsync(Doc(DocumentType.TRF, [L(f.Laptop.Id, 1, laptop.Id)], wh: null, employee: f.Staff.Id))).Error);

        var draft = (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Paper.Id, 20)]))).Value!;
        var first = (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Paper.Id, 1)]))).Value!;
        await docs.SubmitAsync(first.Id);
        await ApproveAsync(f.Db, first.Id);
        var late = await docs.SubmitAsync(draft.Id);
        Assert.Contains("المتوفر 19", late.Error);
        Assert.Equal("Draft", (await docs.GetAsync(draft.Id)).Value!.Status);
    }

    [Fact]
    public async Task A_piece_is_described_on_its_document_and_its_holders_are_told()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var laptop = await f.Db.Assets.FirstAsync();
        var iss = (await docs.CreateAsync(Doc(DocumentType.ISS, [L(f.Laptop.Id, 1, laptop.Id)], employee: f.Staff.Id))).Value!;
        await docs.SubmitAsync(iss.Id);
        await ApproveAsync(f.Db, iss.Id);

        var trf = (await docs.CreateAsync(Doc(DocumentType.TRF, [L(f.Laptop.Id, 1, laptop.Id)], wh: null, employee: f.Keeper.Id))).Value!;
        Assert.Equal((f.Staff.FullName, "SN-A", 3000m), (trf.Lines[0].FromName, trf.Lines[0].SerialNumber, trf.Lines[0].UnitValue));
        await docs.SubmitAsync(trf.Id);
        trf = await ApproveAsync(f.Db, trf.Id);
        Assert.Equal(f.Staff.FullName, trf.Lines[0].FromName);   // still, after the laptop changed hands
        Assert.Equal(["خرج أصل من عهدتك"], await f.Db.Notifications.Where(n => n.RecipientUserId == 6 && n.EntityType == "Custody").Select(n => n.Title).ToListAsync());
        Assert.Equal(["أُضيف أصل إلى عهدتك"], await f.Db.Notifications.Where(n => n.RecipientUserId == 5 && n.EntityType == "Custody").Select(n => n.Title).ToListAsync());

        var ret = (await docs.CreateAsync(Doc(DocumentType.RET, [L(f.Laptop.Id, 1, laptop.Id)]))).Value!;
        Assert.Equal((f.Keeper.FullName, "Good"), (ret.Lines[0].FromName, ret.Lines[0].Condition));
    }

    [Fact]
    public async Task Whoever_keeps_a_warehouse_picks_any_employee_and_opens_any_custody()
    {
        var f = NewDb();
        f.Db.OrgUnits.Add(new OrgUnit { Id = 77, InstitutionId = 1, Name = "دائرة أخرى" });
        var far = new Employee { EmployeeNumber = "T-9", FullName = "موظف بعيد", OrgUnitId = 77, JobTitle = "موظف" };
        f.Db.Employees.AddRange(far, new Employee { EmployeeNumber = "T-8", FullName = "متقاعد", OrgUnitId = 77, JobTitle = "موظف", Status = EmployeeStatus.Terminated });
        await f.Db.SaveChangesAsync();
        SupplyStockService Stock(long user) => new(f.Db, new Scope(false, "SupplyStock.View"), new MutableCurrentUser { UserId = user }, new NoopAuditWriter());

        Assert.Equal(["أمين أ", "موظف ب", "موظف بعيد"], (await Stock(5).EmployeesAsync()).Select(e => e.FullName).Order());
        Assert.True((await Stock(5).CustodyAsync(new CustodyQuery(far.Id, null))).Succeeded);
        Assert.DoesNotContain(await Stock(6).EmployeesAsync(), e => e.Id == far.Id);   // keeps nothing: own unit
        Assert.False((await Stock(6).CustodyAsync(new CustodyQuery(far.Id, null))).Succeeded);
    }

    [Fact]
    public async Task What_still_waits_for_approval_can_be_taken_back()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var requests = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var req = (await requests.CreateAsync(new SaveIssueRequest(null, false, W1, "مبرر", [new SaveIssueRequestLine(f.Paper.Id, 1)]))).Value!;
        Assert.False((await requests.WithdrawAsync(req.Id, "سبب")).Succeeded);   // a draft has nothing to take back
        await requests.SubmitAsync(req.Id);
        Assert.Equal(("Cancelled", "سبب"), ((await requests.WithdrawAsync(req.Id, "سبب")).Value!.Status, (await requests.GetAsync(req.Id)).Value!.DecisionNote));

        var docs = Documents(f.Db);
        var d = (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Paper.Id, 1)]))).Value!;
        await docs.SubmitAsync(d.Id);
        d = (await docs.WithdrawAsync(d.Id, "كمية خاطئة")).Value!;
        Assert.Equal("Draft", d.Status);                                         // to be corrected, on the same number
        Assert.Equal("Submitted", (await docs.SubmitAsync(d.Id)).Value!.Status);

        // A count's adjustment goes back to the count, which can settle again.
        var counts = new SupplyCountService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var c = (await counts.CreateAsync(new SaveCountCycleRequest("جرد", "Warehouse", W1, null, null, new DateOnly(2026, 11, 20), false, [f.Keeper.Id], CustodianEmployeeId: f.Staff.Id))).Value!;
        await counts.StartAsync(c.Id);
        await counts.EnterAsync(c.Id, new SaveCountEntry(f.Paper.Id, W1, 18, null, null, null));
        foreach (var v in (await counts.ReconcileAsync(c.Id)).Value!) await counts.JustifyAsync(c.Id, v.Id, "تبرير تجريبي");
        await counts.SettleAsync(c.Id);
        var adj = await f.Db.SupplyDocuments.SingleAsync(x => x.CountCycleId == c.Id);
        Assert.Equal("Cancelled", (await docs.WithdrawAsync(adj.Id, "إعادة العد")).Value!.Status);
        Assert.Equal((CountStatus.Reconciled, (long?)null), await f.Db.CountCycles.Where(x => x.Id == c.Id).Select(x => new ValueTuple<CountStatus, long?>(x.Status, x.AdjustmentDocumentId)).SingleAsync());
        Assert.True((await counts.SettleAsync(c.Id)).Succeeded);
    }

    [Fact]
    public async Task A_request_closes_with_what_was_issued_and_is_cancelled_when_nothing_was()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var svc = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        async Task<IssueRequestDto> ApprovedAsync()
        {
            var r = (await svc.CreateAsync(new SaveIssueRequest(f.Staff.Id, false, W1, "مبرر", [new SaveIssueRequestLine(f.Paper.Id, 30)]))).Value!;
            Assert.False((await svc.CloseAsync(r.Id, "سبب")).Succeeded);            // not approved yet
            await svc.SubmitAsync(r.Id);
            await new IssueRequestEffectHandler(f.Db, new NoopAuditWriter()).OnApprovedAsync(new ApprovalRequest { SourceId = r.Id, RequestType = IssueRequestService.RequestType }, default);
            return (await svc.GetAsync(r.Id)).Value!;
        }

        var part = await ApprovedAsync();
        await svc.FulfilAsync(part.Id, new FulfilIssueRequest([new FulfilLine(part.Lines[0].Id, 20, null)], "مستلم", part.RowVersion));
        Assert.Equal("أمين تجريبي", (await svc.SuspendAsync(part.Id, "نقص")).Value!.SuspendedByName);
        Assert.False((await svc.CancelAsync(part.Id)).Succeeded);                    // cancelling would hide what was issued
        Assert.False((await svc.CloseAsync(part.Id, "  ")).Succeeded);               // a reason is required
        var closed = (await svc.CloseAsync(part.Id, "تكفي")).Value!;
        Assert.Equal(("Issued", "أُغلق بما صُرف: تكفي", 20m), (closed.Status, closed.DecisionNote, closed.Lines[0].IssuedQuantity));
        Assert.Null(closed.SuspendedAt);
        Assert.Contains("20 من 30", (await f.Db.Notifications.SingleAsync(n => n.RecipientUserId == 6 && n.Title == "أُغلق طلبك بما صُرف منه")).Body);
        Assert.False((await svc.CloseAsync(part.Id, "ثانية")).Succeeded);

        var none = await ApprovedAsync();
        Assert.Equal(("Cancelled", "لا حاجة"), ((await svc.CloseAsync(none.Id, "لا حاجة")).Value!.Status, (await svc.GetAsync(none.Id)).Value!.DecisionNote));
        Assert.Equal(0, await Balance(f.Db, f.Paper.Id, W1));                        // closing moves nothing
    }

    [Fact]
    public async Task The_settings_name_the_paths_to_whoever_sets_them()
    {
        var f = NewDb();
        f.Db.WorkflowDefinitions.AddRange(
            new WorkflowDefinition { Id = 901, Name = "مسار اللوازم", IsActive = true, TriggerModule = "ApprovalRequest" },
            new WorkflowDefinition { Id = 902, Name = "معطّل", IsActive = false, TriggerModule = "ApprovalRequest" },
            new WorkflowDefinition { Id = 903, Name = "بريد", IsActive = true, TriggerModule = "InternalMail" });
        (await f.Db.WorkflowDefinitions.FindAsync(Workflow))!.IsActive = false;      // linked, then switched off
        await f.Db.SaveChangesAsync();
        var s = await new SupplyCatalogService(f.Db, new Scope(false, "SupplyItems.View"), new TestCurrentUser(), new NoopAuditWriter()).GetSettingsAsync();
        Assert.Equal([(901L, true), (Workflow, false)], s.Paths.Select(p => (p.Id, p.IsActive)).OrderByDescending(p => p.IsActive));
    }

    [Fact]
    public async Task Keeper_acts_only_on_his_own_warehouse()
    {
        var f = NewDb();
        var keeperDocs = Documents(f.Db, new Scope(false, "SupplyDocuments.Create"));
        var other = await keeperDocs.CreateAsync(Doc(DocumentType.RCV, [L(f.Paper.Id, 5)], wh: W2, supplier: "مورد"));
        Assert.False(other.Succeeded);
        Assert.Contains("خارج نطاق", other.Error);
        Assert.True((await keeperDocs.CreateAsync(Doc(DocumentType.RCV, [L(f.Paper.Id, 5)], wh: W1, supplier: "مورد"))).Succeeded);
    }

    [Fact]
    public async Task Transfer_between_warehouses_moves_only_after_the_receiving_keeper_confirms()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        f.Db.Warehouses.Find(W2)!.KeeperEmployeeId = f.Keeper.Id;
        await f.Db.SaveChangesAsync();
        var docs = Documents(f.Db);
        var mov = (await docs.CreateAsync(Doc(DocumentType.MOV, [L(f.Paper.Id, 6)], wh: W1, target: W2))).Value!;
        await docs.SubmitAsync(mov.Id);
        var approved = await ApproveAsync(f.Db, mov.Id);
        Assert.Equal("AwaitingReceipt", approved.Status);
        Assert.Equal(20, await Balance(f.Db, f.Paper.Id, W1));
        Assert.Equal(0, await Balance(f.Db, f.Paper.Id, W2));

        var confirmed = await docs.ConfirmReceiptAsync(mov.Id);
        Assert.True(confirmed.Succeeded, confirmed.Error);
        Assert.Equal("Executed", confirmed.Value!.Status);
        Assert.Equal(14, await Balance(f.Db, f.Paper.Id, W1));
        Assert.Equal(6, await Balance(f.Db, f.Paper.Id, W2));
    }

    [Fact]
    public async Task Damaged_return_goes_to_disposal_and_disposal_keeps_the_record()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var laptop = await f.Db.Assets.FirstAsync();
        var iss = (await docs.CreateAsync(Doc(DocumentType.ISS, [L(f.Laptop.Id, 1, laptop.Id)], employee: f.Staff.Id))).Value!;
        await docs.SubmitAsync(iss.Id);
        await ApproveAsync(f.Db, iss.Id);

        var ret = (await docs.CreateAsync(Doc(DocumentType.RET, [L(f.Laptop.Id, 1, laptop.Id, condition: "Damaged")]))).Value!;
        await docs.SubmitAsync(ret.Id);
        await ApproveAsync(f.Db, ret.Id);
        var a = await f.Db.Assets.AsNoTracking().FirstAsync(x => x.Id == laptop.Id);
        Assert.Equal((AssetStatus.PendingDisposal, (long?)W1), (a.Status, a.WarehouseId));
        Assert.NotNull((await f.Db.Custodies.SingleAsync()).ToDate);

        var dsp = (await docs.CreateAsync(Doc(DocumentType.DSP, [L(f.Laptop.Id, 1, laptop.Id)]))).Value!;
        await docs.SubmitAsync(dsp.Id);
        await ApproveAsync(f.Db, dsp.Id);
        a = await f.Db.Assets.AsNoTracking().FirstAsync(x => x.Id == laptop.Id);
        Assert.Equal(AssetStatus.Disposed, a.Status);   // never deleted (§6.5)
        Assert.Equal(1, await Balance(f.Db, f.Laptop.Id, W1));
    }

    [Fact]
    public async Task Return_needing_maintenance_opens_a_work_order()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var docs = Documents(f.Db);
        var laptop = await f.Db.Assets.FirstAsync();
        var iss = (await docs.CreateAsync(Doc(DocumentType.ISS, [L(f.Laptop.Id, 1, laptop.Id)], unit: Unit))).Value!;
        await docs.SubmitAsync(iss.Id);
        await ApproveAsync(f.Db, iss.Id);
        Assert.Equal(CustodyHolder.OrgUnit, (await f.Db.Custodies.SingleAsync()).HolderType);
        var ret = (await docs.CreateAsync(Doc(DocumentType.RET, [L(f.Laptop.Id, 1, laptop.Id, condition: "NeedsMaintenance")]))).Value!;
        await docs.SubmitAsync(ret.Id);
        await ApproveAsync(f.Db, ret.Id);
        var wo = await f.Db.WorkOrders.SingleAsync();
        Assert.Equal((laptop.Id, WorkOrderStatus.New), (wo.AssetId!.Value, wo.Status));
        Assert.Equal(AssetStatus.Maintenance, (await f.Db.Assets.AsNoTracking().FirstAsync(x => x.Id == laptop.Id)).Status);
    }

    [Fact]
    public async Task Submitting_without_an_approval_path_is_refused()
    {
        var f = NewDb();
        f.Db.SupplySettings.Remove(await f.Db.SupplySettings.FirstAsync(s => s.Key == "workflow.RCV"));
        await f.Db.SaveChangesAsync();
        var docs = Documents(f.Db);
        var d = (await docs.CreateAsync(Doc(DocumentType.RCV, [L(f.Paper.Id, 5)], supplier: "مورد"))).Value!;
        var r = await docs.SubmitAsync(d.Id);
        Assert.False(r.Succeeded);
        Assert.Contains("مسار اعتماد", r.Error);
    }

    // ================= issue requests =================

    [Fact]
    public async Task Issue_request_partial_fulfilment_then_rest_pending()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var svc = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var req = (await svc.CreateAsync(new SaveIssueRequest(null, false, W1, "موظف جديد",
            [new SaveIssueRequestLine(f.Laptop.Id, 1), new SaveIssueRequestLine(f.Paper.Id, 30)]))).Value!;
        Assert.Equal("Submitted", (await svc.SubmitAsync(req.Id)).Value!.Status);
        await new IssueRequestEffectHandler(f.Db, new NoopAuditWriter())
            .OnApprovedAsync(new ApprovalRequest { SourceId = req.Id, RequestType = IssueRequestService.RequestType }, default);
        req = (await svc.GetAsync(req.Id)).Value!;
        Assert.Equal("Approved", req.Status);
        Assert.Equal(20, req.Lines.Single(l => l.ItemId == f.Paper.Id).Available);

        var laptop = await f.Db.Assets.FirstAsync();
        var lapLine = req.Lines.Single(l => l.ItemId == f.Laptop.Id);
        var paperLine = req.Lines.Single(l => l.ItemId == f.Paper.Id);
        var noPiece = await svc.FulfilAsync(req.Id, new FulfilIssueRequest([new FulfilLine(lapLine.Id, 1, null)], "مستلم", req.RowVersion));
        Assert.False(noPiece.Succeeded);   // an asset needs its barcode scanned
        req = (await svc.GetAsync(req.Id)).Value!;
        var done = await svc.FulfilAsync(req.Id, new FulfilIssueRequest(
            [new FulfilLine(lapLine.Id, 1, [laptop.Id]), new FulfilLine(paperLine.Id, 20, null)], "مستلم", req.RowVersion));
        Assert.True(done.Succeeded, done.Error);
        Assert.Equal("PartiallyIssued", done.Value!.Status);
        Assert.Single(done.Value.DocumentIds);
        Assert.Equal(0, await Balance(f.Db, f.Paper.Id, W1));
        Assert.Equal(AssetStatus.InCustody, (await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == laptop.Id)).Status);

        var told = await f.Db.Notifications.SingleAsync(n => n.Title == "صُرف جزء من طلبك");
        Assert.Contains("ورق تجريبي 20 من 30", told.Body);

        f.Db.Roles.AddRange(new Role { Id = 50, Name = "مدير لوازم" }, new Role { Id = 51, Name = "System Administrator" });
        f.Db.Permissions.Add(new Permission { Id = 900, Code = "SupplyAdmin.View" });
        f.Db.RolePermissions.AddRange(new RolePermission { RoleId = 50, PermissionId = 900 }, new RolePermission { RoleId = 51, PermissionId = 900 });
        f.Db.Users.AddRange(new User { Id = 8, FullName = "مدير اللوازم", Email = "m@test.invalid" }, new User { Id = 9, FullName = "مدير النظام", Email = "z@test.invalid" });
        f.Db.UserRoles.AddRange(new UserRole { UserId = 8, RoleId = 50 }, new UserRole { UserId = 9, RoleId = 51 });
        await f.Db.SaveChangesAsync();
        var suspended = await svc.SuspendAsync(req.Id, "نفاد الورق");
        Assert.Equal("Suspended", suspended.Value!.Status);
        Assert.Equal([8L], await f.Db.Notifications.Where(n => n.Title == "تنبيه نقص").Select(n => n.RecipientUserId).ToListAsync());   // not the keeper who raised it

        var more = (await Documents(f.Db).CreateAsync(Doc(DocumentType.RCV, [L(f.Paper.Id, 10)], supplier: "مورد"))).Value!;
        await Documents(f.Db).SubmitAsync(more.Id);
        await ApproveAsync(f.Db, more.Id);
        req = (await svc.GetAsync(req.Id)).Value!;
        done = await svc.FulfilAsync(req.Id, new FulfilIssueRequest([new FulfilLine(paperLine.Id, 10, null)], "مستلم", req.RowVersion));
        Assert.Equal(("Issued", (string?)null), (done.Value!.Status, done.Value.DecisionNote));   // the shortage is over
    }

    [Fact]
    public async Task Monthly_quota_creates_one_request_per_department_per_month()
    {
        var f = NewDb();
        f.Db.MonthlyQuotas.Add(new MonthlyQuota { OrgUnitId = Unit, ItemId = f.Paper.Id, WarehouseId = W1, Quantity = 4 });
        await f.Db.SaveChangesAsync();
        var svc = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        Assert.Equal(1, (await svc.RunQuotasAsync(2026, 12)).Value!.Created);
        var r = await f.Db.IssueRequests.Include(x => x.Lines).SingleAsync();
        var again = (await svc.RunQuotasAsync(2026, 12)).Value!;
        Assert.Equal((0, new QuotaSkipDto("دائرة أ", "Exists", r.Number, "Submitted")), (again.Created, Assert.Single(again.Skipped)));
        Assert.Equal((IssueRequestStatus.Submitted, true, 4m), (r.Status, r.ForDepartment, r.Lines.Single().Quantity));
    }

    /// <summary>Records what is submitted for approval.</summary>
    private sealed class RecordingApprovals : IApprovalService
    {
        private readonly StubApprovals _stub = new();
        public List<SubmitApprovalRequest> Submitted { get; } = [];
        public Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest r, CancellationToken ct = default) { Submitted.Add(r); return _stub.SubmitAsync(r, ct); }
        public Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default) => _stub.ListMineAsync(ct);
        public Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default) => _stub.InboxAsync(ct);
        public Task<ApprovalProgressDto?> ProgressAsync(long id, CancellationToken ct = default) => _stub.ProgressAsync(id, ct);
        public Task<Result<ApprovalRequestDto>> ResubmitAsync(long id, CancellationToken ct = default) => _stub.ResubmitAsync(id, ct);
        public Task<Result<bool>> WithdrawAsync(long id, string reason, CancellationToken ct = default) => _stub.WithdrawAsync(id, reason, ct);
    }

    [Theory]
    [InlineData(true)]    // placed by a personnel action: the seat is on the employee
    [InlineData(false)]   // seated by hand on the departments screen: only the seat knows
    public async Task Monthly_quota_is_the_departments_request_not_the_one_who_pressed_the_button(bool byAction)
    {
        var f = NewDb();
        f.Db.Positions.Add(new Position { Id = 500, Title = "رئيس", OrgUnitId = Unit, CurrentOccupantUserId = 6 });
        f.Db.OrgUnits.Find(Unit)!.ManagerPositionId = 500;
        if (byAction) f.Staff.PositionId = 500;
        f.Db.MonthlyQuotas.Add(new MonthlyQuota { OrgUnitId = Unit, ItemId = f.Paper.Id, WarehouseId = W1, Quantity = 4 });
        await f.Db.SaveChangesAsync();
        var approvals = new RecordingApprovals();
        var svc = new IssueRequestService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), approvals, Numbering(f.Db));   // user 5 presses it

        await svc.RunQuotasAsync(2026, 12);

        Assert.Equal(f.Staff.Id, (await f.Db.IssueRequests.SingleAsync()).RequesterEmployeeId);
        Assert.Equal(6, Assert.Single(approvals.Submitted).RequesterUserId);
    }

    // ================= counts =================

    [Fact]
    public async Task A_count_without_an_approval_path_says_so_and_leaves_nothing_behind()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var counts = new SupplyCountService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var c = (await counts.CreateAsync(new SaveCountCycleRequest("جرد", "Warehouse", W1, null, null, new DateOnly(2026, 11, 20), false, [f.Keeper.Id], CustodianEmployeeId: f.Staff.Id))).Value!;
        await counts.StartAsync(c.Id);
        await counts.EnterAsync(c.Id, new SaveCountEntry(f.Paper.Id, W1, 19, null, null, null));
        foreach (var v in (await counts.ReconcileAsync(c.Id)).Value!) await counts.JustifyAsync(c.Id, v.Id, "تبرير تجريبي");
        var path = await f.Db.SupplySettings.SingleAsync(s => s.Key == SupplySettingKeys.Workflow("ADJ"));
        f.Db.SupplySettings.Remove(path);
        await f.Db.SaveChangesAsync();

        for (var i = 0; i < 3; i++) Assert.Contains("تسوية جرد", (await counts.SettleAsync(c.Id)).Error);
        Assert.Equal(0, await f.Db.SupplyDocuments.CountAsync(d => d.CountCycleId == c.Id));

        // A draft an earlier version left behind: it cannot be submitted by hand, and settling retires it.
        var stray = new SupplyDocument { Type = DocumentType.ADJ, DocDate = new DateOnly(2026, 11, 20), Title = "تسوية", CountCycleId = c.Id, WarehouseId = W1,
            Lines = { new SupplyDocumentLine { ItemId = f.Paper.Id, WarehouseId = W1, Quantity = -1 } } };
        f.Db.SupplyDocuments.Add(stray);
        f.Db.SupplySettings.Add(new SupplySetting { Key = SupplySettingKeys.Workflow("ADJ"), Value = Workflow.ToString() });
        await f.Db.SaveChangesAsync();
        Assert.Equal("محضر تسوية الجرد يُقدَّم من دورة الجرد نفسها", (await Documents(f.Db).SubmitAsync(stray.Id)).Error);

        var settling = (await counts.SettleAsync(c.Id)).Value!;
        Assert.Equal("Settling", settling.Status);
        Assert.Equal(DocumentStatus.Cancelled, (await f.Db.SupplyDocuments.AsNoTracking().SingleAsync(d => d.Id == stray.Id)).Status);
        Assert.Equal(1, await f.Db.SupplyDocuments.CountAsync(d => d.CountCycleId == c.Id && d.Status == DocumentStatus.Submitted));
        Assert.False((await counts.SettleAsync(c.Id)).Succeeded);   // once
    }

    // QA 84, decision 66: the committee counts and submits, the supply manager only approves.
    [Fact]
    public async Task The_committee_counts_ends_the_count_and_submits_it_and_nobody_else_does()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        f.Db.Users.Add(new User { Id = 9, FullName = "مدير اللوازم", Email = "m@test.invalid" });
        f.Db.Roles.Add(new Role { Id = 60, Name = "مدير لوازم تجريبي" });
        f.Db.Permissions.Add(new Permission { Id = 600, Resource = "SupplyAdmin", Action = PermissionAction.View, Code = "SupplyAdmin.View", Description = "كل المستودعات" });
        f.Db.RolePermissions.Add(new RolePermission { RoleId = 60, PermissionId = 600 });
        f.Db.UserRoles.Add(new UserRole { UserId = 9, RoleId = 60 });
        var boss = new Employee { EmployeeNumber = "T-9", FullName = "مدير ج", OrgUnitId = Unit, JobTitle = "مدير", UserId = 9 };
        var noLogin = new Employee { EmployeeNumber = "T-8", FullName = "موظف د", OrgUnitId = Unit, JobTitle = "موظف" };
        f.Db.Employees.AddRange(boss, noLogin);
        await f.Db.SaveChangesAsync();
        var approvals = new StubApprovals();
        SupplyCountService As(long user, Scope scope) => new(f.Db, scope, new MutableCurrentUser { UserId = user }, new NoopAuditWriter(), approvals, Numbering(f.Db));
        var manager = As(9, new Scope(false, "SupplyAdmin.View", "SupplyCount.View", "SupplyCount.Create", "SupplyCount.Edit"));
        var member = As(6, new Scope(false));          // an ordinary employee: no supply right at all
        var admin = As(5, new Scope());                // not on the committee either
        SaveCountCycleRequest Cycle(params long[] members) => new("جرد", "Warehouse", W1, null, null, new DateOnly(2026, 11, 20), true, members, CustodianEmployeeId: f.Keeper.Id);

        // The keeper attends and is not a member, and the count does not start without naming one.
        Assert.Contains("صاحب العهدة يحضر", (await manager.CreateAsync(Cycle(f.Keeper.Id))).Error);
        var unattended = (await manager.CreateAsync(Cycle(f.Staff.Id) with { CustodianEmployeeId = null })).Value!;
        Assert.Contains("صاحب العهدة الحاضر", (await manager.StartAsync(unattended.Id)).Error);
        Assert.True((await manager.CancelAsync(unattended.Id)).Succeeded);
        Assert.Empty(f.Db.SupplyDocuments.Where(d => d.CountCycleId == unattended.Id));   // cancelling makes no document

        // Whoever will approve the result is not put on the committee, and one nobody can sign in to does not start.
        Assert.Contains("مدير ج", (await manager.CreateAsync(Cycle(boss.Id, f.Staff.Id))).Error);
        var stuck = (await manager.CreateAsync(Cycle(noLogin.Id))).Value!;
        Assert.Contains("حساب دخول", (await manager.StartAsync(stuck.Id)).Error);

        var c = (await manager.CreateAsync(Cycle(f.Staff.Id))).Value!;
        Assert.True((await manager.StartAsync(c.Id)).Succeeded);
        Assert.Equal([c.Id], (await member.ListAsync()).Where(x => x.Status == "Counting").Select(x => x.Id));   // their own only
        Assert.False((await member.GetAsync(stuck.Id)).Succeeded);

        foreach (var outsider in new[] { manager, admin })
        {
            Assert.False((await outsider.SheetAsync(c.Id)).Succeeded);
            Assert.False((await outsider.EnterAsync(c.Id, new SaveCountEntry(f.Paper.Id, W1, 18, null, null, null))).Succeeded);
            Assert.False((await outsider.ReconcileAsync(c.Id)).Succeeded);
        }
        Assert.Contains((await member.SheetAsync(c.Id)).Value!, l => l.ItemId == f.Paper.Id && l.WarehouseId == W1);
        Assert.True((await member.EnterAsync(c.Id, new SaveCountEntry(f.Paper.Id, W1, 18, null, null, null))).Succeeded);
        var found = (await member.ReconcileAsync(c.Id)).Value!;
        Assert.True((await manager.VariancesAsync(c.Id)).Succeeded);          // they read the result they will decide on
        foreach (var v in found)
        {
            Assert.False((await manager.JustifyAsync(c.Id, v.Id, "تبرير تجريبي")).Succeeded);
            Assert.True((await member.JustifyAsync(c.Id, v.Id, "تبرير تجريبي")).Succeeded);
        }
        Assert.False((await manager.SettleAsync(c.Id)).Succeeded);
        Assert.Equal("Settling", (await member.SettleAsync(c.Id)).Value!.Status);
        // Nobody who organised it or took part in it approves what it found.
        Assert.Contains(6, approvals.Last!.BarredUserIds!);
    }

    [Fact]
    public async Task Blind_count_hides_expected_then_settles_by_an_approved_adjustment()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        var counts = new SupplyCountService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals(), Numbering(f.Db));
        var cycle = (await counts.CreateAsync(new SaveCountCycleRequest("جرد تجريبي", "Warehouse", W1, null, null,
            new DateOnly(2026, 11, 20), true, [f.Keeper.Id], CustodianEmployeeId: f.Staff.Id))).Value!;
        Assert.StartsWith("CNT-", cycle.Number);
        await counts.StartAsync(cycle.Id);

        // Freeze: no issue on the warehouse while counting.
        var docs = Documents(f.Db);
        var iss = (await docs.CreateAsync(Doc(DocumentType.ISS, [L(f.Paper.Id, 1)], unit: Unit))).Value!;
        await docs.SubmitAsync(iss.Id);
        Assert.Contains("مجمّدة", (await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(f.Db, iss.Id))).Message);
        f.Db.ChangeTracker.Clear();

        var sheet = (await counts.SheetAsync(cycle.Id)).Value!;
        Assert.Contains(sheet, l => l.ItemId == f.Paper.Id && l.WarehouseId == W1);
        Assert.False((await counts.VariancesAsync(cycle.Id)).Succeeded);   // blind until counting ends

        var a1 = await f.Db.Assets.OrderBy(a => a.Id).FirstAsync();
        await counts.EnterAsync(cycle.Id, new SaveCountEntry(f.Paper.Id, W1, 17, null, null, null));
        await counts.EnterAsync(cycle.Id, new SaveCountEntry(null, null, null, a1.Barcode, "Good", null));
        await counts.EnterAsync(cycle.Id, new SaveCountEntry(f.Fuse.Id, W1, 10, null, null, null));

        var variances = (await counts.ReconcileAsync(cycle.Id)).Value!;
        Assert.Contains(variances, v => v is { Kind: "Shortage", Expected: 20, Counted: 17 });
        Assert.Contains(variances, v => v.Kind == "Missing");
        Assert.Equal(2, variances.Count);
        Assert.False((await counts.SettleAsync(cycle.Id)).Succeeded);   // justification first
        foreach (var v in variances) await counts.JustifyAsync(cycle.Id, v.Id, "تبرير تجريبي");
        var settling = (await counts.SettleAsync(cycle.Id)).Value!;
        Assert.Equal("Settling", settling.Status);

        await ApproveAsync(f.Db, settling.AdjustmentDocumentId!.Value);
        Assert.Equal(17, await Balance(f.Db, f.Paper.Id, W1));
        Assert.Equal(1, await Balance(f.Db, f.Laptop.Id, W1));
        Assert.Equal(AssetStatus.Missing, (await f.Db.Assets.AsNoTracking().OrderBy(a => a.Id).Skip(1).FirstAsync()).Status);
        Assert.Equal("Closed", (await counts.GetAsync(cycle.Id)).Value!.Status);
        Assert.NotNull((await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == a1.Id)).LastCountedDate);
    }

    // ================= maintenance =================

    [Fact]
    public async Task Work_order_parts_come_from_the_maintenance_store_and_cost_is_tracked()
    {
        var f = NewDb();
        await ReceiveAsync(f);
        // Move parts into the maintenance store first.
        f.Db.Warehouses.Find(WM)!.KeeperEmployeeId = f.Keeper.Id;
        await f.Db.SaveChangesAsync();
        var docs = Documents(f.Db);
        var mov = (await docs.CreateAsync(Doc(DocumentType.MOV, [L(f.Fuse.Id, 10)], wh: W1, target: WM))).Value!;
        await docs.SubmitAsync(mov.Id);
        await ApproveAsync(f.Db, mov.Id);
        Assert.True((await docs.ConfirmReceiptAsync(mov.Id)).Succeeded);

        var svc = new MaintenanceService(f.Db, new Scope(), new TestCurrentUser(), new NoopAuditWriter(), Numbering(f.Db));
        var laptop = await f.Db.Assets.FirstAsync();
        var wo = (await svc.ReportAsync(new ReportFaultRequest(laptop.Barcode, null, null, "لا يعمل"))).Value!;
        Assert.StartsWith("WO-", wo.Number);
        Assert.Equal(AssetStatus.Maintenance, (await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == laptop.Id)).Status);
        Assert.False((await svc.ReportAsync(new ReportFaultRequest(laptop.Barcode, null, null, "مرة ثانية"))).Succeeded);

        wo = (await svc.UpdateAsync(wo.Id, new UpdateWorkOrderRequest(f.Keeper.Id, "InProgress", "تقييم", wo.RowVersion))).Value!;
        Assert.False((await svc.IssuePartsAsync(wo.Id, new WorkOrderPartsRequest(W1, [new(f.Fuse.Id, 1)], wo.RowVersion))).Succeeded);
        var withParts = await svc.IssuePartsAsync(wo.Id, new WorkOrderPartsRequest(WM, [new(f.Fuse.Id, 3)], wo.RowVersion));
        Assert.True(withParts.Succeeded, withParts.Error);
        Assert.Equal(6m, withParts.Value!.PartsCost);   // 3 × 2.00 receipt value
        Assert.Equal(7, await Balance(f.Db, f.Fuse.Id, WM));

        var closed = await svc.CloseAsync(wo.Id, new CloseWorkOrderRequest(true, 1.5m, 40, "استُبدلت القطعة", withParts.Value.RowVersion));
        Assert.Equal("Closed", closed.Value!.Status);
        Assert.Equal(AssetStatus.InStock, (await f.Db.Assets.AsNoTracking().FirstAsync(a => a.Id == laptop.Id)).Status);
    }

    // ================= opening =================

    [Fact]
    public async Task Opening_import_reports_errors_then_posts_balances_and_custody_and_locks()
    {
        var f = NewDb();
        var svc = Opening(f);
        var bad = await svc.UploadAsync(new UploadOpeningRequest("o.csv", W1, "دائرة أ", OpeningTemplate.Header + "\nI-1,,1,SN-9,,T-404,,,,\nI-X,W1,1,,,,,,,\n"));
        Assert.Equal("Failed", bad.Value!.Status);
        Assert.Contains(bad.Value.Errors, e => e.Message.Contains("موظف غير موجود"));
        Assert.Contains(bad.Value.Errors, e => e.Message.Contains("صنف غير معرّف"));

        var good = await svc.UploadAsync(new UploadOpeningRequest("o.csv", W1, "دائرة أ", OpeningTemplate.Header +
            "\nI-1,,1,SN-9,LBL-1,T-2,,جيد,2023-05-01,2000\nI-1,W1,1,SN-8,,,,تالف,,\nI-2,W1,12,,,,,,,\n"));
        Assert.Equal("DocumentCreated", good.Value!.Status);
        var docs = Documents(f.Db);
        Assert.True((await docs.SubmitAsync(good.Value.DocumentId!.Value)).Succeeded);
        await ApproveAsync(f.Db, good.Value.DocumentId!.Value);

        var held = await f.Db.Assets.SingleAsync(a => a.SerialNumber == "SN-9");
        Assert.Equal(("LBL-1", AssetStatus.InCustody), (held.Barcode, held.Status));
        Assert.Equal(f.Staff.Id, (await f.Db.Custodies.SingleAsync(c => c.AssetId == held.Id)).EmployeeId);
        Assert.Equal(AssetStatus.PendingDisposal, (await f.Db.Assets.SingleAsync(a => a.SerialNumber == "SN-8")).Status);
        Assert.Equal(12, await Balance(f.Db, f.Paper.Id, W1));

        Assert.True((await svc.LockAsync(W1)).Succeeded);
        Assert.Equal(W1, Assert.Single((await svc.StatusAsync()).Warehouses, w => w.LockedOn is not null).Id);   // the others stay open
        Assert.False((await svc.UploadAsync(new UploadOpeningRequest("o.csv", W1, null, OpeningTemplate.Header + "\nI-2,W1,1,,,,,,,\n"))).Succeeded);
    }

    private static OpeningBalanceService Opening(Fixture f, long user = 5, IAccessScope? scope = null) =>
        new(f.Db, scope ?? new Scope(), new MutableCurrentUser { UserId = user }, new NoopAuditWriter());

    // ================= endpoints & roles =================

    private static readonly Type[] Controllers =
    [
        typeof(SupplyCatalogController), typeof(SupplyStockController), typeof(SupplyDocumentsController), typeof(SupplyRequestsController),
        typeof(SupplyCountsController), typeof(SupplyMaintenanceController), typeof(SupplyOpeningController),
    ];

    [Fact]
    public void Every_supply_endpoint_declares_a_known_permission_and_writes_are_not_view_only()
    {
        foreach (var controller in Controllers)
        foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var attr = action.GetCustomAttribute<HasPermissionAttribute>();
            Assert.True(attr is not null, $"{controller.Name}.{action.Name} has no permission");
            var code = attr!.Policy![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, PermissionCatalog.AllCodes);
            var verb = action.GetCustomAttributes<HttpMethodAttribute>().FirstOrDefault()?.HttpMethods.Single();
            if (verb is null or "GET") continue;
            Assert.False(code.EndsWith(".View"), $"{controller.Name}.{action.Name} ({verb}) is guarded only by a View permission");
        }
    }

    [Fact]
    public void Every_role_may_request_supplies_but_only_the_supply_manager_sees_all_warehouses()
    {
        Permission P(string r, PermissionAction a) => new() { Resource = r, Action = a };
        foreach (var role in PermissionCatalog.RoleDefaults)
            Assert.True(role.Pick(P("SupplyRequests", PermissionAction.Create)), role.Name);
        Assert.False(PermissionCatalog.RoleDefaults.Single(r => r.Name == "Manager").Pick(P("SupplyAdmin", PermissionAction.View)));
        Assert.False(PermissionCatalog.RoleDefaults.Single(r => r.Name == "Warehouse Keeper").Pick(P("SupplyAdmin", PermissionAction.View)));
        var (manager, keeper) = (PermissionCatalog.RoleDefaults.Single(r => r.Name == "Supply Manager"), PermissionCatalog.RoleDefaults.Single(r => r.Name == "Warehouse Keeper"));
        Assert.True(manager.Pick(P("SupplyAdmin", PermissionAction.View)));
        // QA 85: the keeper issues and uploads the opening balance; the supply manager approves, and locks it.
        Assert.Equal((false, true), (manager.Pick(P("SupplyIssue", PermissionAction.Edit)), keeper.Pick(P("SupplyIssue", PermissionAction.Edit))));
        Assert.Equal((false, true), (manager.Pick(P("SupplyOpening", PermissionAction.Create)), keeper.Pick(P("SupplyOpening", PermissionAction.Create))));
        Assert.Equal((true, false), (manager.Pick(P("SupplyOpening", PermissionAction.Edit)), keeper.Pick(P("SupplyOpening", PermissionAction.Edit))));
    }
}
