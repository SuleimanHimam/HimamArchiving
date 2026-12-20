using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Supply;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Supply;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Supply;

/// <summary>
/// الصيانة الداخلية (§7.2): any employee reports a fault on an asset (barcode) or a place; maintenance assesses,
/// issues supplies from the maintenance store on the work order, and closes it with time and cost — or
/// recommends disposal, which then goes by a SUP-DSP document.
/// </summary>
public sealed class MaintenanceService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, INumberingService numbering)
    : IMaintenanceService
{
    private const string NotFound = "أمر العمل غير موجود";
    private static readonly WorkOrderStatus[] Open = [WorkOrderStatus.New, WorkOrderStatus.InProgress, WorkOrderStatus.AwaitingParts];

    public async Task<PagedResult<WorkOrderDto>> ListAsync(WorkOrderQuery q, CancellationToken ct = default)
    {
        var query = await ScopedAsync(ct);
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;
        query = q.Folder switch
        {
            "mine" => query.Where(w => w.ReporterEmployeeId == me),
            "closed" => query.Where(w => !Open.Contains(w.Status)),
            _ => query.Where(w => Open.Contains(w.Status)),
        };
        var search = CoreGuards.Clean(q.Search);
        if (search.Length > 0) query = query.Where(w => w.Number.Contains(search) || w.Description.Contains(search));
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(w => w.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<WorkOrderDto> { Items = await DtosAsync(rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<WorkOrderCountsDto> CountsAsync(CancellationToken ct = default)
    {
        var query = await ScopedAsync(ct);
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;
        return new WorkOrderCountsDto(await query.CountAsync(w => Open.Contains(w.Status), ct),
            await query.CountAsync(w => w.ReporterEmployeeId == me, ct), await query.CountAsync(w => !Open.Contains(w.Status), ct));
    }

    public async Task<Result<WorkOrderDto>> GetAsync(long id, CancellationToken ct = default)
    {
        var w = await (await ScopedAsync(ct)).FirstOrDefaultAsync(x => x.Id == id, ct);
        return w is null ? Result<WorkOrderDto>.Fail(NotFound) : Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<Result<WorkOrderDto>> ReportAsync(ReportFaultRequest r, CancellationToken ct = default)
    {
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return Result<WorkOrderDto>.Fail("حسابك غير مرتبط بسجل موظف");
        var description = CoreGuards.Clean(r.Description);
        if (description.Length is 0 or > 1000) return Result<WorkOrderDto>.Fail("وصف العطل مطلوب");
        var location = CoreGuards.CleanOrNull(r.Location);
        if (location?.Length > 200) return Result<WorkOrderDto>.Fail("المكان أطول من 200 حرف");
        Asset? asset = null;
        if (r.AssetId is not null || CoreGuards.CleanOrNull(r.Barcode) is not null)
        {
            // Picked from one's own custody, or named by what is written on it.
            if (r.AssetId is { } mine && !await db.Custodies.AnyAsync(c => c.AssetId == mine && c.EmployeeId == me.Id && c.ToDate == null, ct))
                return Result<WorkOrderDto>.Fail("الأصل ليس في عهدتك. اكتب رقمه أو باركوده");
            var found = r.AssetId is { } id ? await ReportableAsync(await db.Assets.FirstAsync(a => a.Id == id, ct), ct)
                : await ReportableAsync(CoreGuards.Clean(r.Barcode), ct);
            if (!found.Succeeded) return Result<WorkOrderDto>.Fail(found.Error!);
            asset = found.Value;
        }
        else if (location is null) return Result<WorkOrderDto>.Fail("اختر الأصل أو اكتب المكان");
        if (r.SiteId is { } sid && !await db.Sites.AnyAsync(s => s.Id == sid, ct)) return Result<WorkOrderDto>.Fail("المعبر غير موجود");

        var w = new WorkOrder
        {
            Number = await SupplyCommon.NumberAsync(numbering, SupplyCommon.WorkOrderNumbering, "أوامر العمل", ct),
            AssetId = asset?.Id, Location = location, SiteId = r.SiteId ?? me.SiteId, Description = description, ReporterEmployeeId = me.Id,
        };
        if (asset is not null)
        {
            asset.StatusBeforeMaintenance = asset.Status;
            asset.Status = AssetStatus.Maintenance;
        }
        db.WorkOrders.Add(w);
        await db.SaveChangesAsync(ct);
        // The supply manager runs maintenance and gives the order to a technician.
        await SupplyCommon.NotifyManagersAsync(db, user.UserId, "بلاغ عطل جديد", $"{w.Number}: {description}", "WorkOrder", w.Id, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Reported", "WorkOrder", w.Id, w.Number, newValues: description, ct: ct);
        return Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<Result<WorkOrderDto>> UpdateAsync(long id, UpdateWorkOrderRequest r, CancellationToken ct = default)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return Result<WorkOrderDto>.Fail(NotFound);
        if (!await WorksOnAsync(w, ct)) return Result<WorkOrderDto>.Fail(NotTheirs);
        if (!Open.Contains(w.Status)) return Result<WorkOrderDto>.Fail("أمر العمل مغلق");
        if (!CoreGuards.IsCurrent(w.RowVersion, r.RowVersion)) return Result<WorkOrderDto>.Fail(CoreGuards.Stale);
        if (r.AssigneeEmployeeId != w.AssigneeEmployeeId && !await ManagesAsync(ct)) return Result<WorkOrderDto>.Fail("التكليف لمسؤول الصيانة");
        if (!Enum.TryParse<WorkOrderStatus>(r.Status, true, out var status) || !Open.Contains(status))
            return Result<WorkOrderDto>.Fail("الحالة غير صالحة. للإغلاق استخدم «إغلاق الأمر»");
        if (r.AssigneeEmployeeId is { } a && a != w.AssigneeEmployeeId)
        {
            var technician = await db.Employees.Where(e => e.Id == a).Select(e => new { e.UserId }).FirstOrDefaultAsync(ct);
            if (technician is null) return Result<WorkOrderDto>.Fail("الفني غير موجود");
            if (!SupplyCommon.Technicians(await SupplyCommon.SettingsAsync(db, ct)).Contains(a))
                return Result<WorkOrderDto>.Fail("يُكلَّف أحد فنيي الصيانة. يحددهم مدير اللوازم من إعدادات اللوازم");
            // Only they close the order: given to somebody who cannot sign in, it would never end.
            if (technician.UserId is null) return Result<WorkOrderDto>.Fail("الفني بلا حساب دخول، والأمر لا يغلقه غيره. اختر فنياً له حساب");
        }
        var assessment = CoreGuards.CleanOrNull(r.Assessment);
        if (assessment?.Length > 1000) return Result<WorkOrderDto>.Fail("التقييم طويل");
        if (r.AssigneeEmployeeId != w.AssigneeEmployeeId)
            await SupplyCommon.NotifyEmployeeAsync(db, r.AssigneeEmployeeId, "كُلّفت بأمر عمل", $"{w.Number}: {w.Description}", "WorkOrder", w.Id, ct);
        // Given to somebody, it is no longer waiting to be taken up.
        if (status == WorkOrderStatus.New && r.AssigneeEmployeeId is not null) status = WorkOrderStatus.InProgress;
        if (status == WorkOrderStatus.AwaitingParts && w.Status != status)
            await SupplyCommon.NotifyMaintenanceKeepersAsync(db, "أمر عمل بانتظار المواد", $"{w.Number}: {assessment ?? w.Description}", w.Id, ct);
        if (status != WorkOrderStatus.AwaitingParts) (w.ShortageNote, w.ShortageAt) = (null, null);
        w.AssigneeEmployeeId = r.AssigneeEmployeeId;
        w.Status = status;
        w.Assessment = assessment;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<WorkOrderDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Updated", "WorkOrder", w.Id, w.Number, newValues: status.ToString(), ct: ct);
        return Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<Result<WorkOrderDto>> IssuePartsAsync(long id, WorkOrderPartsRequest r, CancellationToken ct = default)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return Result<WorkOrderDto>.Fail(NotFound);
        if (!Open.Contains(w.Status)) return Result<WorkOrderDto>.Fail("أمر العمل مغلق");
        if (!CoreGuards.IsCurrent(w.RowVersion, r.RowVersion)) return Result<WorkOrderDto>.Fail(CoreGuards.Stale);
        var wh = await db.Warehouses.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.WarehouseId && x.IsActive, ct);
        if (wh is null) return Result<WorkOrderDto>.Fail("المستودع غير موجود");
        if (wh.Kind != WarehouseKind.Maintenance) return Result<WorkOrderDto>.Fail("المستلزمات تُصرف من مستودع الصيانة");
        if (!(await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct)).Contains(wh.Id))
            return Result<WorkOrderDto>.Fail("صرف المستلزمات لأمين مستودع الصيانة");
        if (r.Lines.Count is 0 or > 50) return Result<WorkOrderDto>.Fail("أضف صنفاً واحداً على الأقل");
        var ids = r.Lines.Select(l => l.ItemId).ToList();
        var items = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var doc = new SupplyDocument
        {
            Type = DocumentType.ISS, DocDate = SupplyCommon.Today(), WarehouseId = wh.Id, WorkOrderId = w.Id,
            Title = $"مستلزمات صيانة على أمر العمل {w.Number}", RecipientEmployeeId = w.AssigneeEmployeeId,
            RecipientOrgUnitId = w.AssigneeEmployeeId is null ? await UnitOfReporterAsync(w, ct) : null,
        };
        foreach (var l in r.Lines)
        {
            if (!items.TryGetValue(l.ItemId, out var item) || item.Kind == ItemKind.FixedAsset)
                return Result<WorkOrderDto>.Fail("أمر العمل يُصرف عليه مستلزمات ومستهلكات فقط");
            if (l.Quantity is <= 0 or > 100000) return Result<WorkOrderDto>.Fail($"{item.Name}: الكمية غير صالحة");
            doc.Lines.Add(new SupplyDocumentLine { ItemId = item.Id, Quantity = l.Quantity });
        }
        if (doc.RecipientEmployeeId is null && doc.RecipientOrgUnitId is null) return Result<WorkOrderDto>.Fail("عيّن الفني أولاً");

        try
        {
            await db.InTransactionAsync(async () =>
            {
                db.SupplyDocuments.Add(doc);
                doc.Number = await SupplyCommon.NumberAsync(numbering, SupplyCommon.DocumentNumbering(DocumentType.ISS), "المحاضر", ct);
                doc.Status = DocumentStatus.Submitted;   // authorised by the open work order
                await db.SaveChangesAsync(ct);
                await new SupplyDocumentEngine(db, numbering).ExecuteAsync(doc, ct);
                w.PartsCost = await PartsCostAsync(w.Id, ct);
                // What the technician asked for may come in parts: it waits for the rest.
                var needs = await NeedsAsync([w.Id], ct);
                if (w.Status == WorkOrderStatus.AwaitingParts && needs.All(n => n.Issued >= n.Quantity)) w.Status = WorkOrderStatus.InProgress;
                (w.ShortageNote, w.ShortageAt) = (null, null);
                await SupplyCommon.NotifyEmployeeAsync(db, w.AssigneeEmployeeId, "صُرفت مستلزمات على أمر العمل",
                    $"{w.Number}: {string.Join("، ", doc.Lines.Select(l => $"{items[l.ItemId].Name} {l.Quantity:0.###}"))}", "WorkOrder", w.Id, ct);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("PartsIssued", "WorkOrder", w.Id, w.Number, newValues: doc.Number, ct: ct);
                return true;
            }, _ => true, ct);
        }
        catch (DomainException ex) { db.ChangeTracker.Clear(); return Result<WorkOrderDto>.Fail(ex.Message); }
        return await GetAsync(w.Id, ct);
    }

    public async Task<Result<WorkOrderDto>> CloseAsync(long id, CloseWorkOrderRequest r, CancellationToken ct = default)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return Result<WorkOrderDto>.Fail(NotFound);
        // Decision 71: whoever did the work says it is done. Maintenance gives it to somebody else if they cannot.
        if (!await AssignedToCallerAsync(w, ct)) return Result<WorkOrderDto>.Fail(w.AssigneeEmployeeId is null ? "كلّف فنياً بالأمر أولاً، وهو من يغلقه" : "يغلق أمر العمل الفني المكلّف به فقط");
        if (!Open.Contains(w.Status)) return Result<WorkOrderDto>.Fail("أمر العمل مغلق");
        if (!CoreGuards.IsCurrent(w.RowVersion, r.RowVersion)) return Result<WorkOrderDto>.Fail(CoreGuards.Stale);
        var outcome = CoreGuards.Clean(r.Outcome);
        if (outcome.Length is 0 or > 1000) return Result<WorkOrderDto>.Fail("نتيجة العمل مطلوبة");
        if (r.LaborCost < 0 || r.LaborHours is < 0 or > 10000) return Result<WorkOrderDto>.Fail("الوقت أو الكلفة غير صالحين");
        if (r.Repaired is not { } repaired) return Result<WorkOrderDto>.Fail("حدّد النتيجة: أُصلح أو لم يُصلح");
        try { return await db.InTransactionAsync(() => CloseCoreAsync(w, r, repaired, outcome, ct), x => x.Succeeded, ct); }
        catch (DomainException ex) { db.ChangeTracker.Clear(); return Result<WorkOrderDto>.Fail(ex.Message); }
        catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); return Result<WorkOrderDto>.Fail(CoreGuards.Stale); }
    }

    private async Task<Result<WorkOrderDto>> CloseCoreAsync(WorkOrder w, CloseWorkOrderRequest r, bool repaired, string outcome, CancellationToken ct)
    {
        w.Status = repaired ? WorkOrderStatus.Closed : WorkOrderStatus.RecommendedDisposal;
        w.LaborHours = r.LaborHours;
        w.LaborCost = decimal.Round(r.LaborCost, 2, MidpointRounding.AwayFromZero);
        w.PartsCost = await PartsCostAsync(w.Id, ct);
        w.Outcome = outcome;
        w.ClosedAt = DateTime.UtcNow;
        (w.ShortageNote, w.ShortageAt) = (null, null);
        long? store = null;
        if (w.AssetId is { } aid)
        {
            var asset = await db.Assets.FirstAsync(a => a.Id == aid, ct);
            if (repaired)
            {
                asset.Status = asset.StatusBeforeMaintenance ?? AssetStatus.InStock;
                asset.Condition = AssetCondition.Good;
            }
            else
            {
                // Not repairable. It is with maintenance, so it leaves the custody it was in for the maintenance store, by a
                // return of its own, and waits there for the disposal committee (QA 88).
                asset.Condition = AssetCondition.Damaged;
                if (asset.StatusBeforeMaintenance != AssetStatus.InCustody) (asset.Status, store) = (AssetStatus.PendingDisposal, asset.WarehouseId);
                else
                {
                    asset.Status = AssetStatus.InCustody;
                    store = await DisposalStoreAsync(w, ct);
                    if (store is { } into)
                    {
                        var doc = new SupplyDocument
                        {
                            Type = DocumentType.RET, DocDate = SupplyCommon.Today(), WarehouseId = into, WorkOrderId = w.Id, Status = DocumentStatus.Submitted,
                            Title = $"إرجاع للإتلاف بموجب أمر العمل {w.Number}", Notes = outcome.Length > 500 ? outcome[..500] : outcome,
                            Number = await SupplyCommon.NumberAsync(numbering, SupplyCommon.DocumentNumbering(DocumentType.RET), "المحاضر", ct),
                        };
                        doc.Lines.Add(new SupplyDocumentLine
                        {
                            ItemId = asset.ItemId, AssetId = asset.Id, Quantity = 1, SerialNumber = asset.SerialNumber, UnitValue = asset.Value, Condition = AssetCondition.Damaged,
                        });
                        db.SupplyDocuments.Add(doc);
                        await db.SaveChangesAsync(ct);
                        await new SupplyDocumentEngine(db, numbering).ExecuteAsync(doc, ct);
                    }
                }
            }
            asset.StatusBeforeMaintenance = null;
        }
        await SupplyCommon.NotifyEmployeeAsync(db, w.ReporterEmployeeId, repaired ? "أُغلق بلاغ العطل" : "لم يُصلَح العطل، والتوصية إتلاف الأصل", $"{w.Number}: {outcome}", "WorkOrder", w.Id, ct);
        if (!repaired)
        {
            // Those who start the disposal, not the employee who reported it.
            var body = $"{w.Number}: {outcome}";
            await SupplyCommon.NotifyManagersAsync(db, user.UserId, "توصية بإتلاف أصل", body, "WorkOrder", w.Id, ct);
            if (store is { } kept) await SupplyCommon.NotifyKeeperAsync(db, kept, "أصل محال للإتلاف في مستودعك", body, "WorkOrder", w.Id, ct);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Closed", "WorkOrder", w.Id, w.Number, newValues: $"{w.Status}; cost={w.LaborCost + w.PartsCost}", ct: ct);
        return Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<Result<WorkOrderDto>> RequestPartsAsync(long id, RequestPartsRequest r, CancellationToken ct = default)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return Result<WorkOrderDto>.Fail(NotFound);
        if (!await WorksOnAsync(w, ct)) return Result<WorkOrderDto>.Fail(NotTheirs);
        if (!Open.Contains(w.Status)) return Result<WorkOrderDto>.Fail("أمر العمل مغلق");
        if (!CoreGuards.IsCurrent(w.RowVersion, r.RowVersion)) return Result<WorkOrderDto>.Fail(CoreGuards.Stale);
        var lines = r.Lines ?? [];
        if (lines.Count is 0 or > 30) return Result<WorkOrderDto>.Fail("أضف صنفاً واحداً على الأقل");
        if (lines.Select(l => l.ItemId).Distinct().Count() != lines.Count) return Result<WorkOrderDto>.Fail("الصنف مكرر في الطلب");
        var ids = lines.Select(l => l.ItemId).ToList();
        var items = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id) && i.IsActive && i.Kind != ItemKind.FixedAsset).ToDictionaryAsync(i => i.Id, ct);
        foreach (var l in lines)
        {
            if (!items.TryGetValue(l.ItemId, out var item)) return Result<WorkOrderDto>.Fail("أمر العمل يُصرف عليه مستلزمات ومستهلكات فقط");
            if (l.Quantity is <= 0 or > 100000) return Result<WorkOrderDto>.Fail($"{item.Name}: الكمية غير صالحة");
        }
        // The list says what the order needs in all: asked again, it replaces the one before.
        foreach (var old in await db.WorkOrderParts.Where(p => p.WorkOrderId == id).ToListAsync(ct)) db.WorkOrderParts.Remove(old);
        foreach (var l in lines) db.WorkOrderParts.Add(new WorkOrderPart { WorkOrderId = id, ItemId = l.ItemId, Quantity = l.Quantity });
        w.Status = WorkOrderStatus.AwaitingParts;
        (w.ShortageNote, w.ShortageAt) = (null, null);
        var asked = string.Join("، ", lines.Select(l => $"{items[l.ItemId].Name} {l.Quantity:0.###} {items[l.ItemId].Unit}"));
        await SupplyCommon.NotifyMaintenanceKeepersAsync(db, "مواد مطلوبة لأمر عمل", $"{w.Number}: {asked}", w.Id, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<WorkOrderDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("PartsRequested", "WorkOrder", w.Id, w.Number, newValues: asked, ct: ct);
        return Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<Result<WorkOrderDto>> ReportShortageAsync(long id, ShortageRequest r, CancellationToken ct = default)
    {
        var w = await db.WorkOrders.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return Result<WorkOrderDto>.Fail(NotFound);
        if (!await IssuesPartsAsync(ct)) return Result<WorkOrderDto>.Fail("التعليق لأمين مستودع الصيانة");
        if (!Open.Contains(w.Status)) return Result<WorkOrderDto>.Fail("أمر العمل مغلق");
        if (!CoreGuards.IsCurrent(w.RowVersion, r.RowVersion)) return Result<WorkOrderDto>.Fail(CoreGuards.Stale);
        var note = CoreGuards.Clean(r.Note);
        if (note.Length is 0 or > 500) return Result<WorkOrderDto>.Fail("اكتب الناقص وما يلزم لتوفيره");
        w.Status = WorkOrderStatus.AwaitingParts;
        (w.ShortageNote, w.ShortageAt) = (note, DateTime.UtcNow);
        await SupplyCommon.NotifyEmployeeAsync(db, w.AssigneeEmployeeId, "مواد أمر العمل غير متوفرة", $"{w.Number}: {note}", "WorkOrder", w.Id, ct);
        await SupplyCommon.NotifyManagersAsync(db, user.UserId, "تنبيه نقص لأمر عمل", $"{w.Number}: {note}", "WorkOrder", w.Id, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<WorkOrderDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Suspended", "WorkOrder", w.Id, w.Number, newValues: note, ct: ct);
        return Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<IReadOnlyList<SupplyEmployeeDto>> TechniciansAsync(CancellationToken ct = default)
    {
        var staff = SupplyCommon.Technicians(await SupplyCommon.SettingsAsync(db, ct));
        return await db.Employees.AsNoTracking().Where(e => e.Status == EmployeeStatus.Active && e.UserId != null && staff.Contains(e.Id))
            .OrderBy(e => e.FullName).Select(e => new SupplyEmployeeDto(e.Id, e.EmployeeNumber, e.FullName, e.JobTitle,
                db.OrgUnits.Where(u => u.Id == e.OrgUnitId).Select(u => u.Name).FirstOrDefault())).ToListAsync(ct);
    }

    public async Task<Result<WorkOrderDto>> CancelAsync(long id, CancelWorkOrderRequest r, CancellationToken ct = default)
    {
        var w = await (await ScopedAsync(ct)).AsTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return Result<WorkOrderDto>.Fail(NotFound);
        if (!Open.Contains(w.Status)) return Result<WorkOrderDto>.Fail("أمر العمل مغلق");
        if (!CoreGuards.IsCurrent(w.RowVersion, r.RowVersion)) return Result<WorkOrderDto>.Fail(CoreGuards.Stale);
        var reason = CoreGuards.Clean(r.Reason);
        if (reason.Length is 0 or > 1000) return Result<WorkOrderDto>.Fail("سبب الإلغاء مطلوب");
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id;
        if (!CanCancel(w, me, await ManagesAsync(ct))) return Result<WorkOrderDto>.Fail("يلغي البلاغَ مقدّمُه قبل أن تبدأ الصيانة به، أو مسؤول الصيانة");
        if (await db.SupplyDocuments.AnyAsync(d => d.WorkOrderId == id, ct)) return Result<WorkOrderDto>.Fail("صُرفت مستلزمات على الأمر: أغلقه بنتيجته");
        w.Status = WorkOrderStatus.Cancelled;
        w.Outcome = reason;
        w.ClosedAt = DateTime.UtcNow;
        if (w.AssetId is { } aid)
        {
            var asset = await db.Assets.FirstAsync(a => a.Id == aid, ct);
            asset.Status = asset.StatusBeforeMaintenance ?? AssetStatus.InStock;
            asset.StatusBeforeMaintenance = null;
        }
        if (w.ReporterEmployeeId != me)
            await SupplyCommon.NotifyEmployeeAsync(db, w.ReporterEmployeeId, "أُلغي بلاغ العطل", $"{w.Number}: {reason}", "WorkOrder", w.Id, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<WorkOrderDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Cancelled", "WorkOrder", w.Id, w.Number, newValues: reason, ct: ct);
        return Result<WorkOrderDto>.Ok((await DtosAsync([w], ct))[0]);
    }

    public async Task<Result<FaultAssetDto>> FaultAssetAsync(string code, CancellationToken ct = default)
    {
        var found = await ReportableAsync(CoreGuards.Clean(code), ct);
        if (!found.Succeeded) return Result<FaultAssetDto>.Fail(found.Error!);
        var a = (await SupplyCommon.AssetDtosAsync(db, [found.Value!], ct))[0];
        return Result<FaultAssetDto>.Ok(new FaultAssetDto(a.AssetNumber, a.ItemName, a.HolderName));
    }

    // ---- helpers ----

    private async Task<Result<Asset>> ReportableAsync(string code, CancellationToken ct)
    {
        var asset = await db.Assets.FirstOrDefaultAsync(a => a.Barcode == code || a.AssetNumber == code, ct);
        if (asset is null)
        {
            // What an employee can read on the piece is usually its serial number. It is unique within an item only.
            var same = await db.Assets.Where(a => a.SerialNumber == code).Take(2).ToListAsync(ct);
            if (same.Count > 1) return Result<Asset>.Fail("الرقم التسلسلي مسجّل لأكثر من أصل. اكتب رقم الأصل أو الباركود");
            asset = same.FirstOrDefault();
        }
        return asset is null ? Result<Asset>.Fail("لا يوجد أصل بهذا الباركود أو الرقم") : await ReportableAsync(asset, ct);
    }

    private async Task<Result<Asset>> ReportableAsync(Asset asset, CancellationToken ct)
    {
        if (asset.Status is AssetStatus.Disposed or AssetStatus.Missing) return Result<Asset>.Fail("الأصل مشطوب أو مفقود");
        // Found beyond repair before, and nothing has been decided about it since (QA 91).
        var last = asset.Condition != AssetCondition.Damaged ? null
            : await db.WorkOrders.AsNoTracking().Where(w => w.AssetId == asset.Id).OrderByDescending(w => w.Id).FirstOrDefaultAsync(ct);
        if (asset.Status == AssetStatus.PendingDisposal || last?.Status == WorkOrderStatus.RecommendedDisposal)
            return Result<Asset>.Fail($"الأصل {asset.AssetNumber} محال للإتلاف{(last is null ? "" : $" بموجب {last.Number}")}، فلا يُبلَّغ عن عطل فيه");
        return await db.WorkOrders.AnyAsync(w => w.AssetId == asset.Id && Open.Contains(w.Status), ct)
            ? Result<Asset>.Fail("للأصل أمر عمل مفتوح") : Result<Asset>.Ok(asset);
    }

    /// <summary>Where a piece nobody can repair waits: the maintenance store of the order's crossing, or the first there is.
    /// Null when there is none: it then stays with whoever holds it, as it did.</summary>
    private async Task<long?> DisposalStoreAsync(WorkOrder w, CancellationToken ct) =>
        await db.Warehouses.AsNoTracking().Where(x => x.Kind == WarehouseKind.Maintenance && x.IsActive)
            .OrderByDescending(x => x.SiteId == w.SiteId).ThenBy(x => x.Id).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);

    private sealed record Need(long WorkOrderId, long ItemId, decimal Quantity, decimal Issued);

    private Task<List<Need>> NeedsAsync(IReadOnlyCollection<long> orders, CancellationToken ct) =>
        db.WorkOrderParts.AsNoTracking().Where(p => orders.Contains(p.WorkOrderId)).OrderBy(p => p.Id)
            .Select(p => new Need(p.WorkOrderId, p.ItemId, p.Quantity,
                -db.StockMovements.Where(m => m.WorkOrderId == p.WorkOrderId && m.ItemId == p.ItemId && m.AssetId == null).Sum(m => m.Quantity))).ToListAsync(ct);

    private Task<bool> ManagesAsync(CancellationToken ct) => scope.HasPermissionAsync("SupplyMaintenance.Edit", ct);

    /// <summary>The technician an order was given to works on it: its state and its end, not whose it is.</summary>
    private async Task<bool> WorksOnAsync(WorkOrder w, CancellationToken ct) => await ManagesAsync(ct) || await AssignedToCallerAsync(w, ct);

    private async Task<bool> AssignedToCallerAsync(WorkOrder w, CancellationToken ct) =>
        w.AssigneeEmployeeId is { } assignee && (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id == assignee;

    /// <summary>Whoever issues from a maintenance store: its keeper, by the issuing permission.</summary>
    private async Task<bool> IssuesPartsAsync(CancellationToken ct)
    {
        if (!await scope.HasPermissionAsync("SupplyIssue.Edit", ct)) return false;
        var mine = await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct);
        return await db.Warehouses.AnyAsync(w => mine.Contains(w.Id) && w.Kind == WarehouseKind.Maintenance && w.IsActive, ct);
    }

    private const string NotTheirs = "أمر العمل لمن كُلّف به أو لمسؤول الصيانة";

    private static bool CanCancel(WorkOrder w, long? employeeId, bool manages) => Open.Contains(w.Status)
        && (manages || (w.Status == WorkOrderStatus.New && w.AssigneeEmployeeId is null && employeeId is not null && w.ReporterEmployeeId == employeeId));

    private async Task<IReadOnlyList<WorkOrderDto>> DtosAsync(IReadOnlyList<WorkOrder> rows, CancellationToken ct)
    {
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id;
        var manages = await ManagesAsync(ct);
        var issues = await IssuesPartsAsync(ct);

        var ids = rows.Select(w => w.Id).ToList();
        var needs = await NeedsAsync(ids, ct);
        var issued = await (from m in db.StockMovements.AsNoTracking() join d in db.SupplyDocuments.AsNoTracking() on m.DocumentId equals d.Id
                            where m.WorkOrderId != null && ids.Contains(m.WorkOrderId.Value) && m.AssetId == null && m.Quantity < 0
                            orderby m.Id select new { W = m.WorkOrderId!.Value, m.ItemId, m.Quantity, d.Id, d.Number, d.DocDate }).ToListAsync(ct);
        var itemIds = needs.Select(n => n.ItemId).Concat(issued.Select(i => i.ItemId)).Distinct().ToList();
        var items = await db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        // Where the rest could come from, for whoever can do something about it.
        var waiting = !(issues || manages) ? [] : needs.Where(n => n.Issued < n.Quantity).Select(n => n.ItemId).Distinct().ToList();
        var blind = waiting.Count == 0 ? [] : (await SupplyCommon.BlindAsync(db, user, ct)).Warehouses;
        var stock = waiting.Count == 0 ? [] : (await (from m in db.StockMovements.AsNoTracking() join h in db.Warehouses.AsNoTracking() on m.WarehouseId equals h.Id
                                                      where waiting.Contains(m.ItemId) && h.IsActive && !blind.Contains(h.Id)
                                                      group m.Quantity by new { m.ItemId, h.Id, h.Name, h.Kind } into g
                                                      select new { g.Key.ItemId, g.Key.Name, g.Key.Kind, Q = g.Sum() }).ToListAsync(ct)).Where(x => x.Q > 0).ToList();

        return (await ToDtosAsync(db, rows, ct)).Zip(rows, (dto, w) => dto with
        {
            ShortageNote = w.ShortageNote, ShortageAt = w.ShortageAt,
            RequestedParts = needs.Where(n => n.WorkOrderId == w.Id).Select(n => new WorkOrderPartDto(n.ItemId, items[n.ItemId].Name, items[n.ItemId].Unit, n.Quantity, n.Issued,
                !(issues || manages) || n.Issued >= n.Quantity ? null : stock.Where(s => s.ItemId == n.ItemId).OrderByDescending(s => s.Kind == WarehouseKind.Maintenance)
                    .Select(s => new PartStoreDto(s.Name, s.Q, s.Kind == WarehouseKind.Maintenance)).ToList())).ToList(),
            IssuedParts = issued.Where(i => i.W == w.Id).Select(i => new WorkOrderIssueDto(items[i.ItemId].Name, items[i.ItemId].Unit, -i.Quantity, i.Id, i.Number, i.DocDate)).ToList(),
            CanCancel = CanCancel(w, me, manages) && dto.DocumentIds.Count == 0,
            CanWork = Open.Contains(w.Status) && (manages || (me is not null && w.AssigneeEmployeeId == me)),
            CanClose = Open.Contains(w.Status) && me is not null && w.AssigneeEmployeeId == me,
            CanIssueParts = Open.Contains(w.Status) && issues,
        }).ToList();
    }

    /// <summary>Parts cost: issued quantities at the latest receipt value of each item (no costing method fixed yet).</summary>
    private async Task<decimal> PartsCostAsync(long workOrderId, CancellationToken ct)
    {
        var used = await db.StockMovements.AsNoTracking().Where(m => m.WorkOrderId == workOrderId)
            .GroupBy(m => m.ItemId).Select(g => new { g.Key, Q = -g.Sum(m => m.Quantity) }).ToListAsync(ct);
        decimal total = 0;
        foreach (var u in used)
        {
            var price = await (from l in db.SupplyDocumentLines.AsNoTracking()
                               join d in db.SupplyDocuments.AsNoTracking() on l.DocumentId equals d.Id
                               where l.ItemId == u.Key && l.UnitValue != null && d.Status == DocumentStatus.Executed
                                   && (d.Type == DocumentType.RCV || d.Type == DocumentType.OPN)
                               orderby d.ExecutedAt descending
                               select l.UnitValue).FirstOrDefaultAsync(ct);
            total += u.Q * (price ?? 0);
        }
        return decimal.Round(total, 2, MidpointRounding.AwayFromZero);
    }

    private async Task<long?> UnitOfReporterAsync(WorkOrder w, CancellationToken ct) =>
        w.ReporterEmployeeId is { } r ? await db.Employees.Where(e => e.Id == r).Select(e => (long?)e.OrgUnitId).FirstOrDefaultAsync(ct) : null;

    /// <summary>Maintenance staff (SupplyMaintenance.Edit) see all orders, and so does the maintenance store's keeper, who issues
    /// on them; everyone else their own reports.</summary>
    private async Task<IQueryable<WorkOrder>> ScopedAsync(CancellationToken ct)
    {
        var q = db.WorkOrders.AsNoTracking();
        if (await SupplyCommon.SeesAllAsync(scope, ct) || await scope.HasPermissionAsync("SupplyMaintenance.Edit", ct)
            || await IssuesPartsAsync(ct)) return q;
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;
        return q.Where(w => w.ReporterEmployeeId == me || w.AssigneeEmployeeId == me);
    }

    internal static async Task<IReadOnlyList<WorkOrderDto>> ToDtosAsync(AppDbContext db, IReadOnlyList<WorkOrder> rows, CancellationToken ct)
    {
        var names = await HrCommon.NamesAsync(db, rows.Where(w => w.ReporterEmployeeId != null).Select(w => w.ReporterEmployeeId!.Value)
            .Concat(rows.Where(w => w.AssigneeEmployeeId != null).Select(w => w.AssigneeEmployeeId!.Value)), ct);
        var assetIds = rows.Where(w => w.AssetId != null).Select(w => w.AssetId!.Value).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Include(a => a.Item).Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var costs = await db.WorkOrders.AsNoTracking().Where(w => w.AssetId != null && assetIds.Contains(w.AssetId.Value))
            .GroupBy(w => w.AssetId!.Value).Select(g => new { g.Key, C = g.Sum(w => w.LaborCost + w.PartsCost) })
            .ToDictionaryAsync(x => x.Key, x => x.C, ct);
        var pct = SupplyCommon.Dec(await SupplyCommon.SettingsAsync(db, ct), SupplySettingKeys.ReplacementCostPercent);
        var ids = rows.Select(w => w.Id).ToList();
        var docs = await db.SupplyDocuments.AsNoTracking().Where(d => d.WorkOrderId != null && ids.Contains(d.WorkOrderId.Value))
            .Select(d => new { d.Id, W = d.WorkOrderId!.Value }).ToListAsync(ct);
        return rows.Select(w =>
        {
            var asset = w.AssetId is { } a ? assets.GetValueOrDefault(a) : null;
            return new WorkOrderDto(w.Id, w.Number, w.AssetId, asset?.AssetNumber, asset?.Item?.Name, w.Location, w.SiteId, w.Description,
                w.ReporterEmployeeId ?? 0, w.ReporterEmployeeId is { } r ? names.GetValueOrDefault(r) : null, w.AssigneeEmployeeId,
                w.AssigneeEmployeeId is { } s ? names.GetValueOrDefault(s) : null, w.Status.ToString(), w.Assessment, w.LaborHours,
                w.LaborCost, w.PartsCost, w.CreatedAt, w.ClosedAt, w.Outcome,
                asset is not null && ReplacementAdvisor.Suggest(costs.GetValueOrDefault(asset.Id), asset.Value, pct),
                docs.Where(d => d.W == w.Id).Select(d => d.Id).ToList(), HrCommon.B64(w.RowVersion));
        }).ToList();
    }
}
