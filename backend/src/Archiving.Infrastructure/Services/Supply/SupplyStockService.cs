using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Supply;
using Archiving.Domain.Core;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Supply;

/// <summary>Read side of supply: stock, assets and their history, custody, dashboard, alerts (§7.3) and reports (§7.4).</summary>
public sealed class SupplyStockService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit) : ISupplyStockService
{
    private static readonly IssueRequestStatus[] Waiting = [IssueRequestStatus.Approved, IssueRequestStatus.PartiallyIssued, IssueRequestStatus.Suspended];
    private static readonly WorkOrderStatus[] OpenOrders = [WorkOrderStatus.New, WorkOrderStatus.InProgress, WorkOrderStatus.AwaitingParts];

    public async Task<IReadOnlyList<SupplyEmployeeDto>> EmployeesAsync(CancellationToken ct = default)
    {
        var q = await KeepsStockAsync(ct) ? db.Employees.AsNoTracking() : await EmployeeService.ScopedQueryAsync(db, scope, ct);
        return await q.Where(e => e.Status == EmployeeStatus.Active).OrderBy(e => e.FullName)
            .Select(e => new SupplyEmployeeDto(e.Id, e.EmployeeNumber, e.FullName, e.JobTitle,
                db.OrgUnits.Where(u => u.Id == e.OrgUnitId).Select(u => u.Name).FirstOrDefault())).ToListAsync(ct);
    }

    /// <summary>The supply manager, or the keeper of a warehouse: custody passes through their hands whatever the unit.</summary>
    private async Task<bool> KeepsStockAsync(CancellationToken ct) =>
        await SupplyCommon.SeesAllAsync(scope, ct) || (await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct)).Count > 0;

    public async Task<BlindDto> BlindAsync(CancellationToken ct = default)
    {
        var (warehouses, units) = await SupplyCommon.BlindAsync(db, user, ct);
        if (warehouses.Count + units.Count == 0) return new BlindDto([]);
        var names = (await SupplyCommon.WarehouseNamesAsync(db, ct)).Where(w => warehouses.Contains(w.Key)).Select(w => w.Value)
            .Concat((await SupplyCommon.UnitNamesAsync(db, units, ct)).Values).Order().ToList();
        return new BlindDto(names);
    }

    public async Task<IReadOnlyList<ItemStockDto>> CatalogueStockAsync(CancellationToken ct = default)
    {
        var hidden = (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses;
        var items = await db.Items.AsNoTracking().Include(i => i.Category).OrderBy(i => i.Code).ToListAsync(ct);
        var stock = await db.StockMovements.AsNoTracking().GroupBy(m => new { m.ItemId, m.WarehouseId })
            .Select(g => new { g.Key.ItemId, g.Key.WarehouseId, Q = g.Sum(m => m.Quantity) }).ToListAsync(ct);
        var byItem = stock.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Where(x => x.Q != 0).ToDictionary(x => x.WarehouseId, x => x.Q));
        return items.Select(i =>
        {
            var per = byItem.GetValueOrDefault(i.Id) ?? [];
            // An item part of which is being counted is not called short on what is left to see.
            var partly = per.Keys.Any(hidden.Contains);
            if (partly) per = per.Where(p => !hidden.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            var total = per.Values.Sum();
            return new ItemStockDto(SupplyCatalogService.ToDto(i), per, total, !partly && i.ReorderLevel is { } r && total <= r);
        }).ToList();
    }

    public async Task<IReadOnlyDictionary<long, decimal>?> AvailableAsync(long warehouseId, CancellationToken ct = default) =>
        (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses.Contains(warehouseId) ? null : await SupplyCommon.IssuableAsync(db, warehouseId, ct);

    public async Task<PagedResult<AssetDto>> AssetsAsync(AssetQuery q, CancellationToken ct = default)
    {
        var query = db.Assets.AsNoTracking().AsQueryable();
        var search = CoreGuards.Clean(q.Search);
        if (search.Length > 0)
            query = query.Where(a => a.Barcode == search || a.AssetNumber.Contains(search) || (a.SerialNumber != null && a.SerialNumber.Contains(search))
                || a.Item.Name.Contains(search));
        if (Enum.TryParse<AssetStatus>(q.Status, true, out var st)) query = query.Where(a => a.Status == st);
        if (q.ItemId is { } item) query = query.Where(a => a.ItemId == item);
        if (q.WarehouseId is { } wh) query = query.Where(a => a.WarehouseId == wh);
        if (q.EmployeeId is { } emp)
            query = query.Where(a => db.Custodies.Any(c => c.AssetId == a.Id && c.ToDate == null && c.EmployeeId == emp));
        if (q.OrgUnitId is { } unit)
            query = query.Where(a => db.Custodies.Any(c => c.AssetId == a.Id && c.ToDate == null && c.OrgUnitId == unit));
        var (stores, units) = await SupplyCommon.BlindAsync(db, user, ct);
        if (stores.Count > 0) query = query.Where(a => a.WarehouseId == null || !stores.Contains(a.WarehouseId.Value));
        if (units.Count > 0)
            query = query.Where(a => !db.Custodies.Any(c => c.AssetId == a.Id && c.ToDate == null && ((c.OrgUnitId != null && units.Contains(c.OrgUnitId.Value))
                || (c.EmployeeId != null && db.Employees.Any(e => e.Id == c.EmployeeId && units.Contains(e.OrgUnitId))))));
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(a => a.AssetNumber).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<AssetDto> { Items = await SupplyCommon.AssetDtosAsync(db, rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<Result<AssetDto>> FindByBarcodeAsync(string barcode, CancellationToken ct = default)
    {
        var code = CoreGuards.Clean(barcode);
        var a = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Barcode == code || x.AssetNumber == code, ct);
        return a is null ? Result<AssetDto>.Fail("لا يوجد أصل بهذا الباركود") : Result<AssetDto>.Ok((await SupplyCommon.AssetDtosAsync(db, [a], ct))[0]);
    }

    public async Task<Result<AssetCardDto>> AssetCardAsync(long id, CancellationToken ct = default)
    {
        var a = await db.Assets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Result<AssetCardDto>.Fail("الأصل غير موجود");
        var dto = (await SupplyCommon.AssetDtosAsync(db, [a], ct))[0];

        // History: every executed document line on the piece, oldest first (§6.4 "full history").
        var events = await (from l in db.SupplyDocumentLines.AsNoTracking()
                            join d in db.SupplyDocuments.AsNoTracking() on l.DocumentId equals d.Id
                            where l.AssetId == id && d.Status == DocumentStatus.Executed
                            orderby d.ExecutedAt
                            select new { d.Id, d.Number, d.Type, d.ExecutedAt, d.Title, d.RecipientEmployeeId, d.RecipientOrgUnitId })
            .ToListAsync(ct);
        var names = await HrCommon.NamesAsync(db, events.Where(e => e.RecipientEmployeeId != null).Select(e => e.RecipientEmployeeId!.Value), ct);
        var units = await SupplyCommon.UnitNamesAsync(db, events.Where(e => e.RecipientOrgUnitId != null).Select(e => e.RecipientOrgUnitId!.Value), ct);
        var history = events.Select(e => new AssetEventDto(e.ExecutedAt ?? DateTime.MinValue, e.Type.ToString(), e.Number, e.Id,
            e.RecipientEmployeeId is { } re ? $"{e.Title} — {names.GetValueOrDefault(re)}" : e.RecipientOrgUnitId is { } ru ? $"{e.Title} — {units.GetValueOrDefault(ru)}" : e.Title))
            .ToList();
        var orders = await db.WorkOrders.AsNoTracking().Where(w => w.AssetId == id).OrderByDescending(w => w.Id).ToListAsync(ct);
        history.AddRange(orders.Select(w => new AssetEventDto(w.CreatedAt, "WO", w.Number, null, w.Description)));
        // Counted: by which count, and as what it was found (QA 91).
        var counted = await (from e in db.CountEntries.AsNoTracking() join c in db.CountCycles.AsNoTracking() on e.CountCycleId equals c.Id
                             where e.AssetId == id && c.Status != CountStatus.Counting && c.Status != CountStatus.Cancelled
                             select new { c.Id, c.Number, c.Name, e.CreatedAt, e.Condition }).ToListAsync(ct);
        history.AddRange(counted.GroupBy(c => c.Id).Select(g => g.OrderBy(c => c.CreatedAt).Last())
            .Select(c => new AssetEventDto(c.CreatedAt, "CNT", c.Number, null, c.Condition is { } k ? $"{c.Name} — {SupplyCommon.ConditionName(k.ToString())}" : c.Name)));
        // Put right by hand: who reads the card sees that its value is not the one it came with, and why (QA 19/12).
        var fixes = await db.AuditLogs.AsNoTracking().Where(x => x.EntityType == "Asset" && x.EntityId == id && x.Action == "Updated")
            .Select(x => new { x.CreatedAt, x.NewValues }).ToListAsync(ct);
        history.AddRange(fixes.Select(x => new AssetEventDto(x.CreatedAt, "FIX", null, null, ReasonOf(x.NewValues) ?? "—")));
        history = history.OrderBy(h => h.At).ToList();
        var cost = orders.Sum(w => w.LaborCost + w.PartsCost);
        var pct = SupplyCommon.Dec(await SupplyCommon.SettingsAsync(db, ct), SupplySettingKeys.ReplacementCostPercent);
        return Result<AssetCardDto>.Ok(new AssetCardDto(dto, history,
            orders.Select(w => new AssetWorkOrderDto(w.Id, w.Number, w.Description, w.Status.ToString(), w.LaborCost + w.PartsCost, w.CreatedAt)).ToList(),
            orders.Count, cost, ReplacementAdvisor.Suggest(cost, a.Value, pct)));
    }

    private static string? ReasonOf(string? values)
    {
        if (string.IsNullOrWhiteSpace(values)) return null;
        try
        {
            using var d = System.Text.Json.JsonDocument.Parse(values);
            return d.RootElement.TryGetProperty("reason", out var r) ? r.GetString() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public async Task<Result<AssetDto>> UpdateAssetAsync(long id, SaveAssetRequest r, CancellationToken ct = default)
    {
        var a = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Result<AssetDto>.Fail("الأصل غير موجود");
        if (!CoreGuards.IsCurrent(a.RowVersion, r.RowVersion)) return Result<AssetDto>.Fail(CoreGuards.Stale);
        if (a.Status == AssetStatus.Disposed) return Result<AssetDto>.Fail("الأصل مشطوب: يبقى سجله كما هو");
        var serial = CoreGuards.CleanOrNull(r.SerialNumber);
        if (serial?.Length > 100) return Result<AssetDto>.Fail("الرقم التسلسلي طويل");
        if (r.Value is < 0 or > 100_000_000) return Result<AssetDto>.Fail("القيمة غير صالحة");
        if (r.PurchaseDate > SupplyCommon.Today()) return Result<AssetDto>.Fail("تاريخ الشراء بعد اليوم");
        if (r.WarrantyEndDate is { } end && r.PurchaseDate is { } bought && end < bought) return Result<AssetDto>.Fail("نهاية الضمان قبل تاريخ الشراء");
        var reason = CoreGuards.Clean(r.Reason);
        if (reason.Length is 0 or > 500) return Result<AssetDto>.Fail("سبب التعديل مطلوب ولا يتجاوز 500 حرف");
        if (serial is not null && await db.Assets.AnyAsync(x => x.Id != id && x.ItemId == a.ItemId && x.SerialNumber == serial, ct))
            return Result<AssetDto>.Fail($"الرقم التسلسلي {serial} مسجّل لأصل آخر من الصنف نفسه");
        object Facts() => new { a.SerialNumber, a.Value, a.PurchaseDate, a.WarrantyEndDate };
        var before = CoreGuards.Json(Facts());
        a.SerialNumber = serial;
        a.Value = r.Value is { } v ? decimal.Round(v, 2, MidpointRounding.AwayFromZero) : null;
        a.PurchaseDate = r.PurchaseDate;
        a.WarrantyEndDate = r.WarrantyEndDate;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<AssetDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Updated", "Asset", a.Id, a.AssetNumber, before, CoreGuards.Json(new { changed = Facts(), reason }), ct);
        return Result<AssetDto>.Ok((await SupplyCommon.AssetDtosAsync(db, [a], ct))[0]);
    }

    public async Task<Result<CustodySheetDto>> CustodyAsync(CustodyQuery q, CancellationToken ct = default)
    {
        if (q.EmployeeId is null && q.OrgUnitId is null) return Result<CustodySheetDto>.Fail("اختر موظفاً أو دائرة");
        var of = q.OrgUnitId ?? await db.Employees.Where(e => e.Id == q.EmployeeId).Select(e => (long?)e.OrgUnitId).FirstOrDefaultAsync(ct);
        // A manager sees the custody of the units in their scope; whoever keeps stock sees everything.
        if (!await KeepsStockAsync(ct))
        {
            var units = (await scope.OrgUnitIdsAsync(ct)).Concat(await scope.ManagedOrgUnitIdsAsync(ct)).ToHashSet();
            if (of is null || !units.Contains(of.Value)) return Result<CustodySheetDto>.Fail("خارج نطاق صلاحيتك");
        }
        if (of is { } counted && (await SupplyCommon.BlindAsync(db, user, ct)).Units.Contains(counted))
            return Result<CustodySheetDto>.Fail("تُجرد هذه الدائرة الآن وأنت في لجنتها: لا تظهر عهدتها لك حتى ينتهي العدّ");
        var custodies = db.Custodies.AsNoTracking().Where(c => c.ToDate == null);
        if (q.EmployeeId is { } emp) custodies = custodies.Where(c => c.EmployeeId == emp);
        else
        {
            var unit = q.OrgUnitId!.Value;
            var staff = db.Employees.Where(e => e.OrgUnitId == unit).Select(e => e.Id);
            custodies = custodies.Where(c => c.OrgUnitId == unit || (q.IncludeStaff && c.EmployeeId != null && staff.Contains(c.EmployeeId.Value)));
        }
        var ids = await custodies.Select(c => c.AssetId).ToListAsync(ct);
        var assets = await db.Assets.AsNoTracking().Where(a => ids.Contains(a.Id)).OrderBy(a => a.AssetNumber).ToListAsync(ct);
        var dtos = await SupplyCommon.AssetDtosAsync(db, assets, ct);
        decimal consumption = 0;
        if (q.OrgUnitId is { } u)
        {
            var today = SupplyCommon.Today();
            var start = new DateOnly(today.Year, today.Month, 1);
            consumption = -await db.StockMovements.AsNoTracking().Where(m => m.OrgUnitId == u && m.MovementDate >= start && m.Quantity < 0)
                .SumAsync(m => m.Quantity, ct);
        }
        await audit.WriteAsync("Viewed", "Custody", q.EmployeeId ?? q.OrgUnitId ?? 0, q.EmployeeId is not null ? "employee" : "unit", ct: ct);
        return Result<CustodySheetDto>.Ok(new CustodySheetDto(dtos, dtos.Count, assets.Sum(a => a.Value ?? 0), consumption));
    }

    public async Task<IReadOnlyList<CustodyHolderDto>> CustodyHoldersAsync(CancellationToken ct = default)
    {
        var rows = await (from c in db.Custodies.AsNoTracking()
                          join a in db.Assets.AsNoTracking() on c.AssetId equals a.Id
                          where c.ToDate == null
                          group a by new { c.EmployeeId, c.OrgUnitId } into g
                          select new { g.Key.EmployeeId, g.Key.OrgUnitId, N = g.Count(), V = g.Sum(a => a.Value ?? 0) }).ToListAsync(ct);
        var people = rows.Where(r => r.EmployeeId != null).Select(r => r.EmployeeId!.Value).ToList();
        var employees = await db.Employees.AsNoTracking().Where(e => people.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        long? UnitOf(long? employee, long? unit) => employee is { } e ? employees.GetValueOrDefault(e)?.OrgUnitId : unit;
        var names = await SupplyCommon.UnitNamesAsync(db, rows.Select(r => UnitOf(r.EmployeeId, r.OrgUnitId)).OfType<long>(), ct);
        var mine = await KeepsStockAsync(ct) ? null : (await scope.OrgUnitIdsAsync(ct)).Concat(await scope.ManagedOrgUnitIdsAsync(ct)).ToHashSet();
        var hidden = (await SupplyCommon.BlindAsync(db, user, ct)).Units;
        return rows.Where(r => UnitOf(r.EmployeeId, r.OrgUnitId) is { } u && mine?.Contains(u) != false && !hidden.Contains(u))
            .Select(r =>
            {
                var unit = UnitOf(r.EmployeeId, r.OrgUnitId)!.Value;
                var e = r.EmployeeId is { } id ? employees[id] : null;
                return new CustodyHolderDto(r.EmployeeId, e?.EmployeeNumber, e?.FullName, unit, names.GetValueOrDefault(unit) ?? string.Empty, r.N, r.V);
            }).OrderBy(h => h.OrgUnitName).ThenBy(h => h.EmployeeName).ToList();
    }

    public async Task<IReadOnlyList<AssetDto>> MyCustodyAsync(CancellationToken ct = default)
    {
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return [];
        var mine = await EmployeeCustodyAsync(me.Id, ct);
        var pending = await SupplyDocumentService.PendingReturnsAsync(db, mine.Select(a => a.Id).ToList(), ct);
        return mine.Select(a => pending.TryGetValue(a.Id, out var number) ? a with { PendingReturn = number } : a).ToList();
    }

    public async Task<IReadOnlyList<AssetDto>> EmployeeCustodyAsync(long employeeId, CancellationToken ct = default)
    {
        var ids = await db.Custodies.AsNoTracking().Where(c => c.ToDate == null && c.EmployeeId == employeeId).Select(c => c.AssetId).ToListAsync(ct);
        var assets = await db.Assets.AsNoTracking().Where(a => ids.Contains(a.Id)).OrderBy(a => a.AssetNumber).ToListAsync(ct);
        return await SupplyCommon.AssetDtosAsync(db, assets, ct);
    }

    public async Task<SupplyDashboardDto> DashboardAsync(CancellationToken ct = default)
    {
        var settings = await SupplyCommon.SettingsAsync(db, ct);
        var today = SupplyCommon.Today();
        var stock = await CatalogueStockAsync(ct);
        var low = stock.Where(s => s.Low && s.Item.IsActive)
            .Select(s => new LowStockDto(s.Item.Id, s.Item.Name, s.Item.Unit, s.Total, s.Item.ReorderLevel, s.Item.MinLevel)).ToList();

        var mine = await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct);
        var waiting = await db.IssueRequests.AsNoTracking().Include(r => r.Lines)
            .Where(r => Waiting.Contains(r.Status) && mine.Contains(r.WarehouseId)).OrderBy(r => r.DecidedAt).Take(10).ToListAsync(ct);
        var pendingCount = await db.IssueRequests.CountAsync(r => Waiting.Contains(r.Status) && mine.Contains(r.WarehouseId), ct);
        var orders = await db.WorkOrders.AsNoTracking().Where(w => OpenOrders.Contains(w.Status)).OrderByDescending(w => w.Id).Take(10).ToListAsync(ct);
        var openOrders = await db.WorkOrders.CountAsync(w => OpenOrders.Contains(w.Status), ct);
        var inCustody = await db.Assets.CountAsync(a => a.Status == AssetStatus.InCustody, ct);

        // Consumption per department, last six months (pieces/units issued, any consumable).
        var from = new DateOnly(today.Year, today.Month, 1).AddMonths(-5);
        var cons = await db.StockMovements.AsNoTracking()
            .Where(m => m.OrgUnitId != null && m.Quantity < 0 && m.MovementDate >= from && m.AssetId == null)
            .GroupBy(m => new { m.OrgUnitId, m.MovementDate.Year, m.MovementDate.Month })
            .Select(g => new { Unit = g.Key.OrgUnitId!.Value, g.Key.Year, g.Key.Month, Q = -g.Sum(m => m.Quantity) }).ToListAsync(ct);
        var unitNames = await SupplyCommon.UnitNamesAsync(db, cons.Select(c => c.Unit), ct);
        var consumption = cons.Select(c => new ConsumptionPointDto(c.Year, c.Month, c.Unit, unitNames.GetValueOrDefault(c.Unit) ?? string.Empty, c.Q))
            .OrderBy(c => c.Year).ThenBy(c => c.Month).ToList();

        return new SupplyDashboardDto(low.Count, pendingCount, openOrders, inCustody, low.Take(10).ToList(), consumption,
            await IssueRequestService.ToDtosAsync(db, waiting, ct, (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses), await MaintenanceService.ToDtosAsync(db, orders, ct),
            await AlertsAsync(settings, today, ct));
    }

    /// <summary>§7.3 alerts other than low stock (listed separately).</summary>
    private async Task<IReadOnlyList<SupplyAlertDto>> AlertsAsync(Dictionary<string, string> settings, DateOnly today, CancellationToken ct)
    {
        var alerts = new List<SupplyAlertDto>();

        // Custody left behind: the holder's service ended, or they moved to another unit since it was handed over.
        var personal = await (from c in db.Custodies.AsNoTracking()
                              join e in db.Employees.AsNoTracking() on c.EmployeeId equals e.Id
                              where c.ToDate == null && (e.Status == EmployeeStatus.Terminated || (c.HolderOrgUnitId != null && e.OrgUnitId != c.HolderOrgUnitId))
                              select new { e.Id, e.FullName, e.Status }).Distinct().Take(50).ToListAsync(ct);
        alerts.AddRange(personal.Select(p => new SupplyAlertDto("PendingCustody", p.FullName,
            p.Status == EmployeeStatus.Terminated ? "انتهت خدمته وفي عهدته أصول" : "انتقل لدائرة أخرى وفي عهدته أصول", $"custody?employee={p.Id}")));

        var overdueDays = SupplyCommon.Int(settings, SupplySettingKeys.CountOverdueDays) ?? 365;
        var countBefore = today.AddDays(-overdueDays);
        var notCounted = await db.Assets.CountAsync(a => a.Status != AssetStatus.Disposed && a.Status != AssetStatus.Missing
            && (a.LastCountedDate == null || a.LastCountedDate < countBefore), ct);
        if (notCounted > 0) alerts.Add(new SupplyAlertDto("NotCounted", $"{notCounted}", $"أصل لم يُجرد منذ أكثر من {overdueDays} يوماً", "assets"));

        if (SupplyCommon.Int(settings, SupplySettingKeys.WarrantyAlertDays) is { } wd and > 0)
        {
            var until = today.AddDays(wd);
            var expiring = await db.Assets.AsNoTracking().Include(a => a.Item)
                .Where(a => a.WarrantyEndDate != null && a.WarrantyEndDate >= today && a.WarrantyEndDate <= until && a.Status != AssetStatus.Disposed)
                .OrderBy(a => a.WarrantyEndDate).Take(20).ToListAsync(ct);
            alerts.AddRange(expiring.Select(a => new SupplyAlertDto("Warranty", $"{a.AssetNumber} — {a.Item.Name}",
                $"ينتهي الضمان {a.WarrantyEndDate:yyyy-MM-dd}", $"assets/{a.Id}")));
        }

        if (SupplyCommon.Int(settings, SupplySettingKeys.SuspendedRequestDays) is { } sd and > 0)
        {
            var before = DateTime.UtcNow.AddDays(-sd);
            var stale = await db.IssueRequests.AsNoTracking()
                .Where(r => r.Status == IssueRequestStatus.Suspended && r.SuspendedAt < before).Take(20).ToListAsync(ct);
            alerts.AddRange(stale.Select(r => new SupplyAlertDto("SuspendedRequest", r.Number ?? string.Empty,
                $"معلّق لنقص منذ أكثر من {sd} يوماً", $"requests/{r.Id}")));
        }
        return alerts;
    }

    // ---- reports (§7.4) ----

    public async Task<IReadOnlyList<WarehouseBalanceDto>> BalancesReportAsync(long? warehouseId, CancellationToken ct = default)
    {
        var q = db.StockMovements.AsNoTracking().AsQueryable();
        if (warehouseId is { } w) q = q.Where(m => m.WarehouseId == w);
        var hidden = (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses;
        if (hidden.Count > 0) q = q.Where(m => !hidden.Contains(m.WarehouseId));
        var rows = await q.GroupBy(m => new { m.ItemId, m.WarehouseId }).Select(g => new { g.Key.ItemId, g.Key.WarehouseId, Q = g.Sum(m => m.Quantity) })
            .Where(x => x.Q != 0).ToListAsync(ct);
        var items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var whs = await SupplyCommon.WarehouseNamesAsync(db, ct);
        return rows.Select(r => new WarehouseBalanceDto(r.ItemId, items[r.ItemId].Code, items[r.ItemId].Name, items[r.ItemId].Unit,
                items[r.ItemId].Kind.ToString(), r.WarehouseId, whs.GetValueOrDefault(r.WarehouseId) ?? string.Empty, r.Q))
            .OrderBy(r => r.WarehouseName).ThenBy(r => r.ItemCode).ToList();
    }

    public async Task<Result<ItemCardDto>> ItemCardAsync(long itemId, long? warehouseId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from || to.DayNumber - from.DayNumber > 3660) return Result<ItemCardDto>.Fail("الفترة غير صالحة");
        var item = await db.Items.AsNoTracking().Include(i => i.Category).FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null) return Result<ItemCardDto>.Fail("الصنف غير موجود");
        var q = db.StockMovements.AsNoTracking().Where(m => m.ItemId == itemId);
        if (warehouseId is { } w) q = q.Where(m => m.WarehouseId == w);
        var hidden = (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses;
        if (hidden.Count > 0) q = q.Where(m => !hidden.Contains(m.WarehouseId));
        var opening = await q.Where(m => m.MovementDate < from).SumAsync(m => m.Quantity, ct);
        var period = q.Where(m => m.MovementDate >= from && m.MovementDate <= to);
        var moves = await (from m in period
                           join d in db.SupplyDocuments.AsNoTracking() on m.DocumentId equals d.Id
                           orderby m.MovementDate, m.Id
                           select new { m.MovementDate, d.Number, d.Id, d.Type, m.WarehouseId, m.Quantity }).ToListAsync(ct);
        var whs = await SupplyCommon.WarehouseNamesAsync(db, ct);
        var running = opening;
        var lines = moves.Select(m =>
        {
            running += m.Quantity;
            return new ItemCardLineDto(m.MovementDate, m.Number, m.Id, m.Type.ToString(), m.WarehouseId, whs.GetValueOrDefault(m.WarehouseId) ?? string.Empty,
                m.Quantity > 0 ? m.Quantity : 0, m.Quantity < 0 ? -m.Quantity : 0, running);
        }).ToList();
        return Result<ItemCardDto>.Ok(new ItemCardDto(SupplyCatalogService.ToDto(item), opening, lines, running));
    }

    public async Task<IReadOnlyList<ConsumptionRowDto>> ConsumptionReportAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (to < from) return [];
        // Compared with the period of the same length just before.
        var span = to.DayNumber - from.DayNumber + 1;
        var prevFrom = from.AddDays(-span);
        var rows = await db.StockMovements.AsNoTracking()
            .Where(m => m.OrgUnitId != null && m.Quantity < 0 && m.AssetId == null && m.MovementDate >= prevFrom && m.MovementDate <= to)
            .Select(m => new { Unit = m.OrgUnitId!.Value, m.ItemId, m.MovementDate, m.Quantity }).ToListAsync(ct);
        var items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var units = await SupplyCommon.UnitNamesAsync(db, rows.Select(r => r.Unit), ct);
        return rows.GroupBy(r => (r.Unit, r.ItemId)).Select(g => new ConsumptionRowDto(g.Key.Unit, units.GetValueOrDefault(g.Key.Unit) ?? string.Empty,
                g.Key.ItemId, items[g.Key.ItemId].Name, items[g.Key.ItemId].Unit,
                -g.Where(x => x.MovementDate >= from).Sum(x => x.Quantity), -g.Where(x => x.MovementDate < from).Sum(x => x.Quantity)))
            .Where(r => r.Quantity > 0 || r.PreviousQuantity > 0)
            .OrderBy(r => r.OrgUnitName).ThenByDescending(r => r.Quantity).ToList();
    }

    public async Task<IReadOnlyList<MaintenanceCostRowDto>> MaintenanceReportAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var rows = await db.WorkOrders.AsNoTracking().Where(w => w.CreatedAt >= start && w.CreatedAt < end)
            .GroupBy(w => w.AssetId).Select(g => new { g.Key, N = g.Count(), C = g.Sum(w => w.LaborCost + w.PartsCost) }).ToListAsync(ct);
        var ids = rows.Where(r => r.Key != null).Select(r => r.Key!.Value).ToList();
        var assets = await db.Assets.AsNoTracking().Include(a => a.Item).Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        return rows.Select(r =>
        {
            var a = r.Key is { } k ? assets.GetValueOrDefault(k) : null;
            return new MaintenanceCostRowDto(r.Key, a?.AssetNumber, a?.Item.Name, r.N, r.C);
        }).OrderByDescending(r => r.Cost).ToList();
    }

    public async Task<StagnantReportDto> StagnantReportAsync(int? days = null, CancellationToken ct = default)
    {
        var still = Math.Clamp(days ?? SupplyCommon.Int(await SupplyCommon.SettingsAsync(db, ct), SupplySettingKeys.StagnantDays) ?? 180, 1, 3650);
        var cutoff = SupplyCommon.Today().AddDays(-still);
        var hidden = (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses;
        var rows = await db.StockMovements.AsNoTracking().Where(m => !hidden.Contains(m.WarehouseId)).GroupBy(m => m.ItemId)
            .Select(g => new { g.Key, Q = g.Sum(m => m.Quantity), Last = g.Max(m => m.MovementDate) }).ToListAsync(ct);
        var items = await db.Items.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        return new StagnantReportDto(still, rows.Where(r => r.Q > 0 && r.Last < cutoff)
            .Select(r => new StagnantItemDto(r.Key, items[r.Key].Name, items[r.Key].Unit, r.Q, r.Last)).OrderBy(r => r.LastMovement).ToList());
    }

    public async Task<Result<SupplyFile>> ReportFileAsync(string report, ReportFileQuery q, CancellationToken ct = default)
    {
        var xlsx = string.Equals(q.Format, "xlsx", StringComparison.OrdinalIgnoreCase);
        var built = await SheetAsync(report, q, ct);
        if (!built.Succeeded) return Result<SupplyFile>.Fail(built.Error!);
        var sheet = built.Value!;
        var content = xlsx ? sheet.ToXlsx() : sheet.ToPdf(await OfficialHead.LoadAsync(db, ct), await SupplyCommon.StampAsync(db, user, ct));
        await audit.WriteAsync(xlsx ? "Exported" : "Printed", "SupplyReport", 0, sheet.Title,
            newValues: string.Join("؛ ", sheet.Filters.Select(f => $"{f.Label}: {f.Value}")), ct: ct);
        return Result<SupplyFile>.Ok(new SupplyFile(content,
            xlsx ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" : "application/pdf",
            $"supply-{report}-{SupplyCommon.Today():yyyy-MM-dd}.{(xlsx ? "xlsx" : "pdf")}"));
    }

    private async Task<Result<ReportSheet>> SheetAsync(string report, ReportFileQuery q, CancellationToken ct)
    {
        Result<ReportSheet> Ok(string title, IReadOnlyList<(string, string)> filters, IReadOnlyList<(string, float)> columns,
            IEnumerable<IReadOnlyList<object?>> rows, string? summary = null) => Result<ReportSheet>.Ok(new ReportSheet(title, filters, columns, rows.ToList(), summary));
        var today = SupplyCommon.Today();
        var from = q.From ?? new DateOnly(today.Year, today.Month, 1);
        var to = q.To ?? today;
        if (to < from) return Result<ReportSheet>.Fail("الفترة غير صالحة");
        (string, string)[] period = [("من", OfficialPdf.Day(from)), ("إلى", OfficialPdf.Day(to))];
        var warehouse = q.WarehouseId is { } w ? (await SupplyCommon.WarehouseNamesAsync(db, ct)).GetValueOrDefault(w) : null;

        switch (report)
        {
            case "balances":
                return Ok("أرصدة المستودعات", [("المستودع", warehouse ?? "الكل"), ("بتاريخ", OfficialPdf.Day(today))],
                    [("المستودع", 2.4f), ("الرمز", 1.4f), ("الصنف", 3), ("النوع", 1.6f), ("الرصيد", 1.3f), ("الوحدة", 1.2f)],
                    (await BalancesReportAsync(q.WarehouseId, ct)).Select(r => (IReadOnlyList<object?>)[r.WarehouseName, r.ItemCode, r.ItemName, SupplyCommon.KindName(r.Kind), r.Balance, r.Unit]));
            case "item-card":
            {
                if (q.ItemId is not { } itemId) return Result<ReportSheet>.Fail("اختر الصنف");
                var card = await ItemCardAsync(itemId, q.WarehouseId, from, to, ct);
                if (!card.Succeeded) return Result<ReportSheet>.Fail(card.Error!);
                var c = card.Value!;
                return Ok($"بطاقة صنف: {c.Item.Name}", [("المستودع", warehouse ?? "الكل"), .. period],
                    [("التاريخ", 1.4f), ("رقم المحضر", 2.2f), ("النوع", 1.8f), ("المستودع", 2), ("وارد", 1), ("صادر", 1), ("الرصيد", 1.1f)],
                    c.Lines.Select(l => (IReadOnlyList<object?>)[l.Date, l.DocumentNumber is { } n ? OfficialPdf.Ltr(n) : null,
                        Enum.TryParse<DocumentType>(l.DocumentType, out var t) ? SupplyCommon.TypeName(t) : l.DocumentType, l.WarehouseName,
                        l.In == 0 ? null : l.In, l.Out == 0 ? null : l.Out, l.Balance]),
                    $"الرصيد أول المدة: {OfficialPdf.Number(c.Opening)}   ·   الرصيد آخر المدة: {OfficialPdf.Number(c.Closing)} {c.Item.Unit}");
            }
            case "consumption":
                return Ok("استهلاك الدوائر", period, [("الدائرة", 3), ("الصنف", 3), ("الفترة", 1.3f), ("الفترة السابقة", 1.5f), ("الوحدة", 1.2f)],
                    (await ConsumptionReportAsync(from, to, ct)).Select(r => (IReadOnlyList<object?>)[r.OrgUnitName, r.ItemName, r.Quantity, r.PreviousQuantity, r.Unit]));
            case "maintenance":
            {
                var rows = await MaintenanceReportAsync(from, to, ct);
                return Ok("كلفة الصيانة", period, [("رقم الأصل", 2), ("الصنف", 3), ("عدد الأوامر", 1.3f), ("الكلفة (₪)", 1.5f)],
                    rows.Select(r => (IReadOnlyList<object?>)[r.AssetNumber ?? "أماكن (بلا أصل)", r.ItemName, r.Orders, r.Cost]),
                    $"المجموع: {OfficialPdf.Number(rows.Sum(r => r.Cost))} ₪");
            }
            case "stagnant":
            {
                var still = await StagnantReportAsync(q.Days, ct);
                return Ok("الأصناف الراكدة", [("بلا حركة منذ", $"{still.Days} يوماً أو أكثر"), ("بتاريخ", OfficialPdf.Day(today))],
                    [("الصنف", 4), ("الرصيد", 1.3f), ("الوحدة", 1.3f), ("آخر حركة", 1.6f)],
                    still.Items.Select(r => (IReadOnlyList<object?>)[r.ItemName, r.Balance, r.Unit, r.LastMovement]));
            }
            case "custody":
            {
                var sheet = await CustodyAsync(new CustodyQuery(q.EmployeeId, q.OrgUnitId), ct);
                if (!sheet.Succeeded) return Result<ReportSheet>.Fail(sheet.Error!);
                var holder = q.EmployeeId is { } e ? await db.Employees.Where(x => x.Id == e).Select(x => $"{x.FullName} ({x.EmployeeNumber})").FirstOrDefaultAsync(ct)
                    : await db.OrgUnits.Where(u => u.Id == q.OrgUnitId).Select(u => u.Name).FirstOrDefaultAsync(ct);
                return Ok("كشف عهدة", [(q.EmployeeId is null ? "الدائرة" : "الموظف", holder ?? "—"), ("بتاريخ", OfficialPdf.Day(today))],
                    [("رقم الأصل", 1.6f), ("الصنف", 2.6f), ("الرقم التسلسلي", 1.8f), ("صاحب العهدة", 2.6f), ("الحالة", 1.4f), ("القيمة (₪)", 1.4f)],
                    sheet.Value!.Assets.Select(a => (IReadOnlyList<object?>)[a.AssetNumber, a.ItemName, a.SerialNumber, a.HolderName, SupplyCommon.ConditionName(a.Condition), a.Value]),
                    $"عدد الأصول: {sheet.Value.AssetCount}   ·   مجموع القيمة: {OfficialPdf.Number(sheet.Value.TotalValue)} ₪");
            }
            default: return Result<ReportSheet>.Fail("التقرير غير موجود");
        }
    }
}
