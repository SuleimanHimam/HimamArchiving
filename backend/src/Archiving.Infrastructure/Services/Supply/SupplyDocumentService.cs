using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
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
/// المحاضر (§6.1): drafts, submission into the type's approval path, receipt confirmation for transfers
/// between warehouses. Execution — the stock and custody effect — happens in <see cref="SupplyDocumentEngine"/>.
/// </summary>
public sealed class SupplyDocumentService(
    AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, IApprovalService approvals,
    INumberingService numbering) : ISupplyDocumentService
{
    public const string RequestType = "supply.document";
    private const string NotFound = "المحضر غير موجود";
    internal const string DisposalReasonRequired = "سبب الإتلاف مطلوب";
    internal const string ReceiverRequired = "اسم المستلم الموقّع مطلوب عند الصرف";

    public async Task<PagedResult<SupplyDocumentDto>> ListAsync(DocumentQuery q, CancellationToken ct = default)
    {
        var query = await ScopedAsync(ct);
        if (Enum.TryParse<DocumentType>(q.Type, true, out var t)) query = query.Where(d => d.Type == t);
        if (Enum.TryParse<DocumentStatus>(q.Status, true, out var s)) query = query.Where(d => d.Status == s);
        var search = CoreGuards.Clean(q.Search);
        if (search.Length > 0) query = query.Where(d => (d.Number != null && d.Number.Contains(search)) || d.Title.Contains(search));
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var total = await query.CountAsync(ct);
        var rows = await query.Include(d => d.Lines).OrderByDescending(d => d.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<SupplyDocumentDto> { Items = await ToDtosAsync(db, rows, ct), Page = page, PageSize = size, TotalCount = total };
    }

    public async Task<DocumentCountsDto> CountsAsync(CancellationToken ct = default)
    {
        var rows = await (await ScopedAsync(ct)).GroupBy(d => d.Type).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        return new DocumentCountsDto(rows.ToDictionary(r => r.Key.ToString(), r => r.N), rows.Sum(r => r.N));
    }

    public async Task<Result<SupplyDocumentDto>> GetAsync(long id, CancellationToken ct = default)
    {
        var d = await (await ScopedAsync(ct)).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        return d is null ? Result<SupplyDocumentDto>.Fail(NotFound) : Result<SupplyDocumentDto>.Ok((await ToDtosAsync(db, [d], ct))[0]);
    }

    public async Task<Result<SupplyDocumentDto>> CreateAsync(SaveDocumentRequest r, CancellationToken ct = default)
    {
        if (!Enum.TryParse<DocumentType>(r.Type, true, out var type) || !DocumentRules.IsManual(type))
            return Result<SupplyDocumentDto>.Fail("نوع المحضر غير صالح");
        if (await MayWriteAsync(type, ct) is { } notTheirs) return Result<SupplyDocumentDto>.Fail(notTheirs);
        var d = new SupplyDocument { Type = type };
        var error = await ApplyAsync(d, r, ct);
        if (error is not null) return Result<SupplyDocumentDto>.Fail(error);
        db.SupplyDocuments.Add(d);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Created", "SupplyDocument", d.Id, $"{type}: {d.Title}", ct: ct);
        return await GetAsync(d.Id, ct);
    }

    public async Task<Result<SupplyDocumentDto>> UpdateAsync(long id, SaveDocumentRequest r, CancellationToken ct = default)
    {
        var d = await FindTrackedAsync(id, ct);
        if (d is null) return Result<SupplyDocumentDto>.Fail(NotFound);
        if (d.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return Result<SupplyDocumentDto>.Fail("لا يُعدَّل المحضر بعد تقديمه");
        if (!DocumentRules.IsManual(d.Type)) return Result<SupplyDocumentDto>.Fail("هذا المحضر يُولَّد آلياً ولا يُعدَّل يدوياً");
        if (await MayWriteAsync(d.Type, ct) is { } notTheirs) return Result<SupplyDocumentDto>.Fail(notTheirs);
        if (!CoreGuards.IsCurrent(d.RowVersion, r.RowVersion)) return Result<SupplyDocumentDto>.Fail(CoreGuards.Stale);
        var error = await ApplyAsync(d, r with { Type = d.Type.ToString() }, ct);
        if (error is not null) return Result<SupplyDocumentDto>.Fail(error);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<SupplyDocumentDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Updated", "SupplyDocument", d.Id, d.Title, ct: ct);
        return await GetAsync(d.Id, ct);
    }

    public async Task<Result<SupplyDocumentDto>> SubmitAsync(long id, CancellationToken ct = default)
    {
        var d = await FindTrackedAsync(id, ct);
        if (d is null) return Result<SupplyDocumentDto>.Fail(NotFound);
        // The count submits its own adjustment. A second one by hand would book the difference twice.
        if (d.CountCycleId is not null) return Result<SupplyDocumentDto>.Fail("محضر تسوية الجرد يُقدَّم من دورة الجرد نفسها");
        if (await MayWriteAsync(d.Type, ct) is { } notTheirs) return Result<SupplyDocumentDto>.Fail(notTheirs);
        // The keeper uploads it and the supply manager approves it: sent by the manager, it would go past them.
        if (d.Type == DocumentType.OPN && d.CreatedBy != user.UserId) return Result<SupplyDocumentDto>.Fail("يقدّم الرصيد الافتتاحي من رفعه، ويعتمده مدير اللوازم");
        var result = await SubmitCoreAsync(db, approvals, numbering, audit, d, ct);
        return result is null ? await GetAsync(d.Id, ct) : Result<SupplyDocumentDto>.Fail(result);
    }

    /// <summary>Taking stock out is the keeper's, by its own permission (QA 85). Null when the caller may write this kind.</summary>
    private async Task<string?> MayWriteAsync(DocumentType type, CancellationToken ct) =>
        type != DocumentType.ISS || await scope.HasPermissionAsync("SupplyIssue.Edit", ct) ? null : "الصرف لأمين المستودع، أو لمن أُعطي صلاحية «الصرف من المستودع»";

    /// <summary>Why a document of this type cannot be submitted yet: no approval path is set. Null when one is.</summary>
    internal static async Task<string?> PathErrorAsync(AppDbContext db, DocumentType type, CancellationToken ct) =>
        SupplyCommon.Long(await SupplyCommon.SettingsAsync(db, ct), SupplySettingKeys.Workflow(type.ToString())) is null
            ? $"لم يُحدَّد مسار اعتماد لمحاضر «{SupplyCommon.TypeName(type)}». يحدده مدير اللوازم من إعدادات اللوازم"
            : null;

    /// <summary>Shared by the count (ADJ) and opening (OPN) flows. Returns an error, or null on success.</summary>
    internal static async Task<string?> SubmitCoreAsync(AppDbContext db, IApprovalService approvals, INumberingService numbering,
        IAuditWriter audit, SupplyDocument d, CancellationToken ct, IReadOnlyCollection<long>? barred = null)
    {
        if (d.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return "المحضر مقدّم مسبقاً أو مغلق";
        if (d.Lines.Count == 0) return "المحضر بلا أسطر";
        if (await PathErrorAsync(db, d.Type, ct) is { } noPath) return noPath;
        if (await ObstacleAsync(db, d.Type, d.WarehouseId, d.Lines, ct) is { } obstacle) return obstacle;
        var settings = await SupplyCommon.SettingsAsync(db, ct);
        var workflowId = SupplyCommon.Long(settings, SupplySettingKeys.Workflow(d.Type.ToString()))!.Value;
        if (d.Type == DocumentType.OPN)
        {
            // One written before openings were kept per warehouse names its warehouses on its lines only.
            var into = d.WarehouseId is { } own ? [own] : d.Lines.Select(l => l.WarehouseId).OfType<long>().Distinct().ToList();
            if (await db.Warehouses.Where(w => into.Contains(w.Id) && w.OpeningLockedOn != null).Select(w => w.Name).FirstOrDefaultAsync(ct) is { } locked)
                return OpeningBalanceService.LockedMessage(locked);
        }
        if (d.Type == DocumentType.DSP && string.IsNullOrWhiteSpace(d.DisposalReason)) return DisposalReasonRequired;

        return await db.InTransactionAsync<string?>(async () =>
        {
            d.Number ??= await SupplyCommon.NumberAsync(numbering, SupplyCommon.DocumentNumbering(d.Type), "المحاضر", ct);
            var submitted = await approvals.SubmitAsync(new SubmitApprovalRequest(RequestType, "Supply", d.Id, $"{d.Number}: {d.Title}", workflowId, BarredUserIds: barred), ct);
            if (!submitted.Succeeded) return submitted.Error;
            d.Status = DocumentStatus.Submitted;
            d.ApprovalRequestId = submitted.Value!.Id;
            d.DecisionNote = null;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Submitted", "SupplyDocument", d.Id, d.Number, ct: ct);
            return null;
        }, e => e is null, ct);
    }

    public async Task<Result<SupplyDocumentDto>> CancelAsync(long id, CancellationToken ct = default)
    {
        var d = await FindTrackedAsync(id, ct);
        if (d is null) return Result<SupplyDocumentDto>.Fail(NotFound);
        if (d.Status is not (DocumentStatus.Draft or DocumentStatus.Returned)) return Result<SupplyDocumentDto>.Fail("لا يُلغى إلا محضر مسودة أو معاد");
        d.Status = DocumentStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Cancelled", "SupplyDocument", d.Id, d.Number ?? d.Title, ct: ct);
        return await GetAsync(d.Id, ct);
    }

    public Task<Result<SupplyDocumentDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            var d = await FindTrackedAsync(id, ct);
            if (d is null) return Result<SupplyDocumentDto>.Fail(NotFound);
            if (d.Status != DocumentStatus.Submitted || d.ApprovalRequestId is not { } requestId)
                return Result<SupplyDocumentDto>.Fail("لا يُسحب إلا محضر بانتظار الاعتماد");
            if (await ApprovalService.WithdrawErrorAsync(db, scope, user, requestId, ct) is { } notYours) return Result<SupplyDocumentDto>.Fail(notYours);
            var withdrawn = await approvals.WithdrawAsync(requestId, reason, ct);
            if (!withdrawn.Succeeded) return Result<SupplyDocumentDto>.Fail(withdrawn.Error!);
            d.Status = DocumentStatus.Draft;
            d.DecisionNote = CoreGuards.Clean(reason);
            // As when a settlement is refused: the count goes back to its result, and settling again writes a fresh document.
            if (d.Type == DocumentType.ADJ && d.CountCycleId is { } cid)
            {
                var cycle = await db.CountCycles.FirstAsync(c => c.Id == cid, ct);
                cycle.Status = CountStatus.Reconciled;
                cycle.AdjustmentDocumentId = null;
                d.Status = DocumentStatus.Cancelled;
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Withdrawn", "SupplyDocument", d.Id, d.Number, newValues: d.DecisionNote, ct: ct);
            return await GetAsync(d.Id, ct);
        }, x => x.Succeeded, ct);

    public async Task<Result<ApprovalProgressDto>> ProgressAsync(long id, CancellationToken ct = default)
    {
        var d = await (await ScopedAsync(ct)).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Result<ApprovalProgressDto>.Fail(NotFound);
        return Result<ApprovalProgressDto>.Ok((d.ApprovalRequestId is { } rid ? await approvals.ProgressAsync(rid, ct) : null)
            ?? new ApprovalProgressDto("NotSubmitted", null, null, null, []));
    }

    private const string KeepersWord = "التأكيد لأمين المستودع المستلم";

    public async Task<Result<string>> ReturnMineAsync(ReturnCustodyRequest r, CancellationToken ct = default)
    {
        var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
        if (me is null) return Result<string>.Fail("حسابك غير مرتبط بسجل موظف");
        var ids = (r.AssetIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > 100) return Result<string>.Fail("اختر القطع المُرجَعة");
        var note = CoreGuards.CleanOrNull(r.Note);
        if (note?.Length > 500) return Result<string>.Fail("الملاحظة أطول من 500 حرف");
        var warehouse = await db.Warehouses.AsNoTracking().FirstOrDefaultAsync(w => w.Id == r.WarehouseId && w.IsActive, ct);
        if (warehouse is null) return Result<string>.Fail("المستودع غير موجود");

        // One return per piece, however often the button is pressed.
        return await db.InTransactionAsync(async () =>
        {
            await DbTransactions.LockAsync(db, $"supply.return:{me.Id}", ct);
            var assets = await db.Assets.AsNoTracking().Where(a => ids.Contains(a.Id)).OrderBy(a => a.AssetNumber).ToListAsync(ct);
            var held = await db.Custodies.Where(c => ids.Contains(c.AssetId) && c.EmployeeId == me.Id && c.ToDate == null).Select(c => c.AssetId).ToListAsync(ct);
            var pending = await PendingReturnsAsync(db, ids, ct);
            foreach (var id in ids)
            {
                var a = assets.FirstOrDefault(x => x.Id == id);
                if (a is null || !held.Contains(id)) return Result<string>.Fail("القطعة ليست في عهدتك");
                if (a.Status != AssetStatus.InCustody) return Result<string>.Fail($"الأصل {a.AssetNumber} في الصيانة. أرجعه بعد انتهائها");
                if (pending.TryGetValue(id, out var number)) return Result<string>.Fail($"الأصل {a.AssetNumber} مُرجَع في {number} وبانتظار أمين المستودع");
            }
            var doc = new SupplyDocument
            {
                Type = DocumentType.RET, DocDate = SupplyCommon.Today(), WarehouseId = warehouse.Id, Notes = note,
                Title = $"إرجاع عهدة: {me.FullName}", Status = DocumentStatus.AwaitingReceipt,
                Number = await SupplyCommon.NumberAsync(numbering, SupplyCommon.DocumentNumbering(DocumentType.RET), "المحاضر", ct),
            };
            foreach (var a in assets)
                doc.Lines.Add(new SupplyDocumentLine { ItemId = a.ItemId, Quantity = 1, AssetId = a.Id, SerialNumber = a.SerialNumber, Condition = a.Condition, UnitValue = a.Value });
            db.SupplyDocuments.Add(doc);
            await db.SaveChangesAsync(ct);
            await SupplyCommon.NotifyKeeperAsync(db, warehouse.Id, "عهدة مُرجَعة بانتظار استلامك",
                $"{doc.Number}: {me.FullName}، {string.Join("، ", assets.Select(a => a.AssetNumber))}", "SupplyDocument", doc.Id, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Created", "SupplyDocument", doc.Id, doc.Number, ct: ct);
            return Result<string>.Ok(doc.Number!);
        }, x => x.Succeeded, ct);
    }

    public async Task<Result<SupplyDocumentDto>> RefuseReturnAsync(long id, string reason, CancellationToken ct = default)
    {
        var d = await FindTrackedAsync(id, ct);
        if (d is null) return Result<SupplyDocumentDto>.Fail(NotFound);
        if (d.Type != DocumentType.RET || d.Status != DocumentStatus.AwaitingReceipt) return Result<SupplyDocumentDto>.Fail("المحضر ليس بانتظار تأكيد الاستلام");
        if (!(await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct)).Contains(d.WarehouseId!.Value)) return Result<SupplyDocumentDto>.Fail(KeepersWord);
        var why = CoreGuards.Clean(reason);
        if (why.Length is 0 or > 1000) return Result<SupplyDocumentDto>.Fail("سبب الرفض مطلوب");
        d.Status = DocumentStatus.Rejected;
        d.DecisionNote = why;
        await SupplyCommon.NotifyEmployeeAsync(db, await CreatorEmployeeAsync(d, ct), "لم تُستلم العهدة المُرجَعة", $"{d.Number}: {why}", SupplyCommon.CustodyNotice, d.Id, ct);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<SupplyDocumentDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Rejected", "SupplyDocument", d.Id, d.Number, newValues: why, ct: ct);
        return await GetAsync(d.Id, ct);
    }

    /// <summary>The pieces already on their way back, and the number of the return each is on.</summary>
    internal static async Task<Dictionary<long, string>> PendingReturnsAsync(AppDbContext db, IReadOnlyCollection<long> assetIds, CancellationToken ct) =>
        (await (from l in db.SupplyDocumentLines.AsNoTracking()
                join d in db.SupplyDocuments.AsNoTracking() on l.DocumentId equals d.Id
                where l.AssetId != null && assetIds.Contains(l.AssetId.Value) && d.Type == DocumentType.RET
                    && (d.Status == DocumentStatus.AwaitingReceipt || d.Status == DocumentStatus.Submitted)
                select new { Asset = l.AssetId!.Value, d.Number }).ToListAsync(ct))
        .GroupBy(x => x.Asset).ToDictionary(g => g.Key, g => g.First().Number ?? string.Empty);

    public async Task<Result<SupplyDocumentDto>> ConfirmReceiptAsync(long id, ConfirmReceiptRequest? r = null, CancellationToken ct = default)
    {
        var d = await FindTrackedAsync(id, ct);
        if (d is null) return Result<SupplyDocumentDto>.Fail(NotFound);
        if (d.Type is not (DocumentType.MOV or DocumentType.RET) || d.Status != DocumentStatus.AwaitingReceipt)
            return Result<SupplyDocumentDto>.Fail("المحضر ليس بانتظار تأكيد الاستلام");
        var mine = await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct);
        if (!mine.Contains((d.Type == DocumentType.MOV ? d.TargetWarehouseId : d.WarehouseId)!.Value)) return Result<SupplyDocumentDto>.Fail(KeepersWord);
        // Nobody receives their own return: the keeper's custody goes back to somebody else.
        if (d.Type == DocumentType.RET && d.CreatedBy == user.UserId) return Result<SupplyDocumentDto>.Fail("لا تستلم عهدة أرجعتها بنفسك. يستلمها مدير اللوازم");
        if (d.Type == DocumentType.RET)
            foreach (var line in d.Lines)
                if (r?.Conditions is not null && r.Conditions.TryGetValue(line.Id, out var name))
                {
                    if (!Enum.TryParse<AssetCondition>(name, true, out var condition) || !Enum.IsDefined(condition)) return Result<SupplyDocumentDto>.Fail("الحالة غير صالحة");
                    line.Condition = condition;
                }
        try
        {
            await db.InTransactionAsync(async () =>
            {
                await new SupplyDocumentEngine(db, numbering).ExecuteAsync(d, ct);
                await audit.WriteAsync("ReceiptConfirmed", "SupplyDocument", d.Id, d.Number, ct: ct);
                return true;
            }, _ => true, ct);
        }
        catch (DomainException ex) { db.ChangeTracker.Clear(); return Result<SupplyDocumentDto>.Fail(ex.Message); }
        // Whoever returned a piece is told it left their custody.
        if (d.Type == DocumentType.MOV) await SupplyCommon.NotifyEmployeeAsync(db, await CreatorEmployeeAsync(d, ct), "تم استلام النقل", d.Number ?? string.Empty, "SupplyDocument", d.Id, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(d.Id, ct);
    }

    public async Task<Result<SupplyFile>> PrintAsync(long id, CancellationToken ct = default)
    {
        var d = await (await ScopedAsync(ct)).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return Result<SupplyFile>.Fail(NotFound);
        var dto = (await ToDtosAsync(db, [d], ct))[0];
        var steps = d.ApprovalRequestId is { } rid ? (await approvals.ProgressAsync(rid, ct))?.Steps ?? [] : [];
        var pdf = SupplyDocumentPdf.Render(dto, d.Type, await OfficialHead.LoadAsync(db, ct), steps, await SignatoriesAsync(d, dto, ct),
            await SupplyCommon.StampAsync(db, user, ct));
        await audit.WriteAsync("Printed", "SupplyDocument", d.Id, d.Number ?? d.Title, ct: ct);
        return Result<SupplyFile>.Ok(new SupplyFile(pdf, "application/pdf", $"{d.Number ?? $"draft-{d.Id}"}.pdf"));
    }

    /// <summary>Who signs each kind of document: whoever hands over and whoever receives; a count's adjustment, its committee.</summary>
    private async Task<IReadOnlyList<(string Role, string? Name)>> SignatoriesAsync(SupplyDocument d, SupplyDocumentDto dto, CancellationToken ct)
    {
        async Task<string?> KeeperAsync(long? warehouse) => warehouse is not { } w ? null
            : await (from h in db.Warehouses join e in db.Employees on h.KeeperEmployeeId equals e.Id where h.Id == w select e.FullName).FirstOrDefaultAsync(ct);
        var keeper = await KeeperAsync(d.WarehouseId);
        var holders = string.Join("، ", dto.Lines.Select(l => l.FromName).Where(n => n is not null).Distinct());
        var from = holders.Length == 0 ? null : holders;
        if (d.Type == DocumentType.ADJ && d.CountCycleId is { } cid)
        {
            var members = await (from m in db.CountCommitteeMembers join e in db.Employees on m.EmployeeId equals e.Id
                                 where m.CountCycleId == cid orderby e.FullName select e.FullName).ToListAsync(ct);
            return members.Select(m => ("عضو لجنة الجرد", (string?)m)).ToList();
        }
        return d.Type switch
        {
            DocumentType.ISS => [("أمين المستودع", keeper), ("المستلم", d.ReceivedByName ?? dto.RecipientName)],
            DocumentType.TRF => [("المسلِّم", from), ("المستلم", dto.RecipientName)],
            DocumentType.MOV => [("أمين المستودع المرسل", keeper), ("أمين المستودع المستلم", await KeeperAsync(d.TargetWarehouseId))],
            DocumentType.RET => [("المُرجِع", from), ("أمين المستودع", keeper)],
            DocumentType.RCV => [("المورد", dto.Supplier), ("أمين المستودع", keeper)],
            _ => [("أمين المستودع", keeper)],
        };
    }

    // ---- validation ----

    /// <summary>
    /// What would stop the document being carried out as things stand: said to whoever writes it, not first to its
    /// approver (QA 59, 63). The engine checks again when it runs. Null when nothing does.
    /// </summary>
    internal static async Task<string?> ObstacleAsync(AppDbContext db, DocumentType type, long? warehouseId,
        ICollection<SupplyDocumentLine> lines, CancellationToken ct)
    {
        if (type is DocumentType.ADJ or DocumentType.OPN) return null;
        if (type == DocumentType.RCV)
        {
            var serials = lines.Where(l => l.SerialNumber != null).Select(l => l.SerialNumber!).Distinct().ToList();
            if (serials.Count == 0) return null;
            var known = await db.Assets.AsNoTracking().Where(a => a.SerialNumber != null && serials.Contains(a.SerialNumber)).ToListAsync(ct);
            foreach (var l in lines)
                if (known.FirstOrDefault(a => a.ItemId == l.ItemId && string.Equals(a.SerialNumber, l.SerialNumber, StringComparison.OrdinalIgnoreCase)) is { } taken)
                    return $"الرقم التسلسلي {l.SerialNumber} مسجّل للأصل {taken.AssetNumber}";
            return null;
        }

        var assetIds = lines.Where(l => l.AssetId != null).Select(l => l.AssetId!.Value).ToList();
        foreach (var a in await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToListAsync(ct))
        {
            var wrong = type switch
            {
                DocumentType.ISS => SupplyCommon.WhyNotIssuable(a, warehouseId),
                DocumentType.MOV when a.WarehouseId != warehouseId || a.Status is AssetStatus.InCustody or AssetStatus.Disposed => "ليس في المستودع المرسل",
                DocumentType.TRF or DocumentType.RET when a.Status != AssetStatus.InCustody => "ليس في عهدة",
                DocumentType.DSP when a.Status == AssetStatus.Disposed => "مشطوب مسبقاً",
                DocumentType.DSP when await SupplyCommon.IsHeldAsync(db, a.Id, ct) => SupplyCommon.StillHeld,
                _ => null,
            };
            if (wrong is not null) return $"الأصل {a.AssetNumber} {wrong}";
        }

        if (type is not (DocumentType.ISS or DocumentType.MOV or DocumentType.DSP) || warehouseId is not { } wh) return null;
        var wanted = lines.Where(l => l.AssetId == null).GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        if (wanted.Count == 0) return null;
        var have = await SupplyCommon.BalancesAsync(db, wh, ct);
        foreach (var (item, qty) in wanted)
            if (have.GetValueOrDefault(item) is var left && left < qty)
                return $"الرصيد لا يكفي: {await db.Items.Where(i => i.Id == item).Select(i => i.Name).FirstAsync(ct)} — المتوفر {left:0.###}، المطلوب {qty:0.###}";
        return null;
    }

    private async Task<string?> ApplyAsync(SupplyDocument d, SaveDocumentRequest r, CancellationToken ct)
    {
        var title = CoreGuards.Clean(r.Title);
        if (title.Length > 500) return "البيان أطول من 500 حرف";
        var header = new DocumentRules.Header(d.Type, r.WarehouseId, r.TargetWarehouseId, r.RecipientEmployeeId, r.RecipientOrgUnitId, r.Supplier, title);
        if (DocumentRules.Validate(header) is { } headerError) return headerError;
        if (r.DocDate == default) return "تاريخ المحضر مطلوب";
        if (d.Type == DocumentType.ISS && CoreGuards.CleanOrNull(r.ReceivedByName) is null) return ReceiverRequired;
        var why = d.Type == DocumentType.DSP ? CoreGuards.CleanOrNull(r.DisposalReason) : null;
        if (d.Type == DocumentType.DSP && why is null) return DisposalReasonRequired;
        var committee = d.Type == DocumentType.DSP ? CoreGuards.CleanOrNull(r.DisposalCommittee) : null;
        if (why?.Length > 500 || committee?.Length > 500) return "سبب الإتلاف واللجنة 500 حرف كحد أقصى لكل منهما";
        if (r.Lines.Count is 0 or > 500) return "أضف صنفاً واحداً على الأقل (500 سطر كحد أقصى)";

        var mine = await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct);
        foreach (var w in new[] { r.WarehouseId, d.Type == DocumentType.MOV ? null : r.TargetWarehouseId })
            if (w is { } wid && !mine.Contains(wid)) return "المستودع خارج نطاق صلاحيتك";
        if (r.TargetWarehouseId is { } tw && !await db.Warehouses.AnyAsync(x => x.Id == tw && x.IsActive, ct)) return "المستودع المستلم غير موجود";
        if (r.WarehouseId is { } sw && !await db.Warehouses.AnyAsync(x => x.Id == sw && x.IsActive, ct)) return "المستودع غير موجود";
        if (r.RecipientEmployeeId is { } re && !await db.Employees.AnyAsync(e => e.Id == re && e.Status == EmployeeStatus.Active, ct))
            return "المستلم غير موجود أو ليس على رأس عمله";
        if (r.RecipientOrgUnitId is { } ru && !await db.OrgUnits.AnyAsync(u => u.Id == ru, ct)) return "الدائرة غير موجودة";

        var itemIds = r.Lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var assetIds = r.Lines.Where(l => l.AssetId != null).Select(l => l.AssetId!.Value).ToList();
        if (assetIds.Count != assetIds.Distinct().Count()) return "القطعة نفسها مكررة في المحضر";
        var assets = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);

        var lines = new List<SupplyDocumentLine>();
        foreach (var (l, i) in r.Lines.Select((l, i) => (l, i + 1)))
        {
            if (!items.TryGetValue(l.ItemId, out var item)) return $"السطر {i}: الصنف غير موجود";
            if (!item.IsActive && d.Type is DocumentType.RCV or DocumentType.ISS) return $"السطر {i}: الصنف غير مفعّل";
            var isAsset = item.Kind == ItemKind.FixedAsset;
            AssetCondition? condition = null;
            if (l.Condition is { Length: > 0 } cs)
            {
                if (!Enum.TryParse<AssetCondition>(cs, true, out var c)) return $"السطر {i}: الحالة غير صالحة";
                condition = c;
            }
            var qty = l.Quantity;
            if (isAsset)
            {
                if (d.Type == DocumentType.RCV)
                {
                    if (l.AssetId is not null) return $"السطر {i}: الاستلام ينشئ قطعة جديدة";
                    qty = 1;
                }
                else
                {
                    if (l.AssetId is not { } aid || !assets.TryGetValue(aid, out var a)) return $"السطر {i}: اختر القطعة بالباركود ({item.Name})";
                    if (a.ItemId != item.Id) return $"السطر {i}: القطعة لا تتبع الصنف";
                    qty = 1;
                }
            }
            else
            {
                if (d.Type == DocumentType.TRF) return $"السطر {i}: نقل العهدة للأصول الثابتة فقط";
                if (l.AssetId is not null) return $"السطر {i}: الصنف يُتتبع بالكمية لا بالقطعة";
                if (qty is <= 0 or > 1_000_000) return $"السطر {i}: الكمية غير صالحة";
            }
            if (l.UnitValue is < 0) return $"السطر {i}: القيمة غير صالحة";
            var serial = CoreGuards.CleanOrNull(l.SerialNumber);
            if (serial?.Length > 100) return $"السطر {i}: الرقم التسلسلي طويل";
            // Only a piece being received is labelled here. Left empty, the system numbers its label.
            var barcode = isAsset && d.Type == DocumentType.RCV ? CoreGuards.CleanOrNull(l.Barcode) : null;
            if (barcode?.Length > 64) return $"السطر {i}: الباركود طويل";
            var note = CoreGuards.CleanOrNull(l.Note);
            if (note?.Length > 500) return $"السطر {i}: الملاحظة طويلة";
            if (isAsset && d.Type == DocumentType.RCV && l.UnitValue is null or 0 && note is null)
                return $"السطر {i}: أدخل قيمة {item.Name}، أو سبب عدم وجود قيمة (مثل: هبة)";
            if (isAsset && d.Type == DocumentType.RCV && condition == AssetCondition.Damaged && note is null && CoreGuards.CleanOrNull(r.Notes) is null)
                return $"السطر {i}: اكتب سبب استلام قطعة تالفة من المورد (مثل: هبة، أو مطالبة قائمة)";
            // An existing piece is described on the document as it is now; a return defaults to "good", as it is carried out.
            var piece = isAsset && d.Type != DocumentType.RCV ? assets[l.AssetId!.Value] : null;
            lines.Add(new SupplyDocumentLine
            {
                ItemId = item.Id, Quantity = qty, AssetId = piece?.Id,
                SerialNumber = piece is not null ? piece.SerialNumber : d.Type == DocumentType.RCV ? serial : null, Barcode = barcode,
                Condition = condition ?? (piece is null ? null : d.Type == DocumentType.RET ? AssetCondition.Good : piece.Condition),
                UnitValue = l.UnitValue is { } v ? decimal.Round(v, 2, MidpointRounding.AwayFromZero) : piece?.Value,
                PurchaseDate = l.PurchaseDate, Note = note,
            });
        }
        if (d.Type == DocumentType.RCV)
        {
            var serials = lines.Where(l => l.SerialNumber != null).Select(l => (l.ItemId, l.SerialNumber)).ToList();
            if (serials.Count != serials.Distinct().Count()) return "رقم تسلسلي مكرر في المحضر";
            var labels = lines.Where(l => l.Barcode != null).Select(l => l.Barcode!).ToList();
            if (labels.Count != labels.Distinct().Count()) return "باركود مكرر في المحضر";
            if (await db.Assets.Where(a => labels.Contains(a.Barcode)).Select(a => a.Barcode).FirstOrDefaultAsync(ct) is { } used)
                return $"الباركود {used} مستخدم مسبقاً";
        }
        if (await ObstacleAsync(db, d.Type, r.WarehouseId, lines, ct) is { } obstacle) return obstacle;
        if (d.Type is DocumentType.ISS or DocumentType.TRF && r.RecipientEmployeeId is { } to && CoreGuards.CleanOrNull(r.Notes) is null
            && await SecondPieceAsync(to, lines, ct) is { } second) return second;

        d.DisposalReason = why;
        d.DisposalCommittee = committee;
        d.DocDate = r.DocDate;
        d.Title = title;
        d.Notes = CoreGuards.CleanOrNull(r.Notes);
        d.WarehouseId = d.Type == DocumentType.TRF ? null : r.WarehouseId;
        d.TargetWarehouseId = d.Type == DocumentType.MOV ? r.TargetWarehouseId : null;
        d.RecipientEmployeeId = d.Type is DocumentType.ISS or DocumentType.TRF ? r.RecipientEmployeeId : null;
        d.RecipientOrgUnitId = d.Type is DocumentType.ISS or DocumentType.TRF ? r.RecipientOrgUnitId : null;
        d.Supplier = d.Type == DocumentType.RCV ? CoreGuards.CleanOrNull(r.Supplier) : null;
        d.InvoiceNumber = d.Type == DocumentType.RCV ? CoreGuards.CleanOrNull(r.InvoiceNumber) : null;
        d.ReceivedByName = CoreGuards.CleanOrNull(r.ReceivedByName);
        // Lines are replaced wholesale on a draft; soft-deleted rows stay in the table.
        foreach (var old in d.Lines.ToList()) db.SupplyDocumentLines.Remove(old);
        d.Lines.Clear();
        foreach (var l in lines) d.Lines.Add(l);
        return null;
    }

    /// <summary>A second piece of an item for the same employee is not refused, but it takes a reason (management's decision on
    /// QA 47). Null when none of these is one.</summary>
    private async Task<string?> SecondPieceAsync(long employeeId, List<SupplyDocumentLine> lines, CancellationToken ct)
    {
        var given = lines.Where(l => l.AssetId is not null).GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.Count());
        var held = (await SupplyCommon.HeldByAsync(db, [employeeId], ct)).GetValueOrDefault(employeeId) ?? [];
        foreach (var (item, count) in given)
            if (held.GetValueOrDefault(item) + count > 1)
                return $"{await db.Items.Where(i => i.Id == item).Select(i => i.Name).FirstAsync(ct)}: أصل ثانٍ من الصنف نفسه للموظف. اكتب المبرر في الملاحظات";
        return null;
    }

    // ---- scope ----

    /// <summary>Supply manager: everything. Keeper: documents touching their warehouses. Anyone: what they created.</summary>
    private async Task<IQueryable<SupplyDocument>> ScopedAsync(CancellationToken ct)
    {
        var q = db.SupplyDocuments.AsNoTracking();
        if (await SupplyCommon.SeesAllAsync(scope, ct)) return q;
        var mine = (await SupplyCommon.WarehouseScopeAsync(db, scope, user, ct)).ToList();
        var uid = user.UserId ?? 0;
        return q.Where(d => d.CreatedBy == uid || (d.WarehouseId != null && mine.Contains(d.WarehouseId.Value))
            || (d.TargetWarehouseId != null && mine.Contains(d.TargetWarehouseId.Value)));
    }

    private async Task<SupplyDocument?> FindTrackedAsync(long id, CancellationToken ct)
    {
        if (!await (await ScopedAsync(ct)).AnyAsync(d => d.Id == id, ct)) return null;
        return await db.SupplyDocuments.Include(d => d.Lines).FirstOrDefaultAsync(d => d.Id == id, ct);
    }

    private async Task<long?> CreatorEmployeeAsync(SupplyDocument d, CancellationToken ct) =>
        d.CreatedBy is { } uid ? await db.Employees.Where(e => e.UserId == uid).Select(e => (long?)e.Id).FirstOrDefaultAsync(ct) : null;

    internal static async Task<IReadOnlyList<SupplyDocumentDto>> ToDtosAsync(AppDbContext db, IReadOnlyList<SupplyDocument> rows, CancellationToken ct)
    {
        var whs = await SupplyCommon.WarehouseNamesAsync(db, ct);
        var lines = rows.SelectMany(d => d.Lines).ToList();
        var itemIds = lines.Select(l => l.ItemId).Distinct().ToList();
        var items = await db.Items.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var assetIds = lines.Where(l => l.AssetId != null).Select(l => l.AssetId!.Value).Distinct().ToList();
        var assets = await db.Assets.AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        // Whom a piece was taken from: the custody this document ended, or the open one while it has not run yet.
        var docIds = rows.Select(d => d.Id).ToList();
        var held = await db.Custodies.AsNoTracking().Where(c => assetIds.Contains(c.AssetId)
            && (c.ToDate == null || (c.ClosedByDocumentId != null && docIds.Contains(c.ClosedByDocumentId.Value)))).ToListAsync(ct);
        Custody? TakenFrom(SupplyDocument d, long? assetId) => d.Type is not (DocumentType.RET or DocumentType.TRF or DocumentType.DSP) ? null
            : d.ExecutedAt != null ? held.FirstOrDefault(c => c.AssetId == assetId && c.ClosedByDocumentId == d.Id)
            : held.FirstOrDefault(c => c.AssetId == assetId && c.ToDate == null);
        var employees = await HrCommon.NamesAsync(db, rows.Where(d => d.RecipientEmployeeId != null).Select(d => d.RecipientEmployeeId!.Value)
            .Concat(held.Where(c => c.EmployeeId != null).Select(c => c.EmployeeId!.Value)), ct);
        var units = await SupplyCommon.UnitNamesAsync(db, rows.Where(d => d.RecipientOrgUnitId != null).Select(d => d.RecipientOrgUnitId!.Value)
            .Concat(held.Where(c => c.OrgUnitId != null).Select(c => c.OrgUnitId!.Value)), ct);
        var requesters = await SupplyCommon.RequestersAsync(db, rows.Select(d => d.ApprovalRequestId), ct);
        var userIds = rows.Where(d => d.CreatedBy != null).Select(d => d.CreatedBy!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(d => new SupplyDocumentDto(d.Id, d.Number, d.Type.ToString(), d.Status.ToString(), d.DocDate, d.Title, d.Notes,
            d.WarehouseId, d.WarehouseId is { } w ? whs.GetValueOrDefault(w) : null,
            d.TargetWarehouseId, d.TargetWarehouseId is { } t ? whs.GetValueOrDefault(t) : null,
            d.RecipientEmployeeId, d.RecipientOrgUnitId,
            d.RecipientEmployeeId is { } e ? employees.GetValueOrDefault(e) : d.RecipientOrgUnitId is { } u ? units.GetValueOrDefault(u) : null,
            d.Supplier, d.InvoiceNumber, d.ReceivedByName, d.IssueRequestId, d.CountCycleId, d.WorkOrderId, d.ApprovalRequestId,
            d.ExecutedAt, d.DecisionNote, d.CreatedBy is { } cb ? users.GetValueOrDefault(cb) : null, d.CreatedAt,
            d.Lines.OrderBy(l => l.Id).Select(l =>
            {
                var item = items.GetValueOrDefault(l.ItemId);
                var piece = l.AssetId is { } a ? assets.GetValueOrDefault(a) : null;
                var from = TakenFrom(d, l.AssetId);
                // Documents written before lines described their piece fall back to the piece itself.
                return new DocumentLineDto(l.Id, l.ItemId, item?.Name ?? string.Empty, item?.Kind.ToString() ?? string.Empty, item?.Unit ?? string.Empty,
                    l.Quantity, l.AssetId, piece?.AssetNumber, l.SerialNumber ?? piece?.SerialNumber, l.Barcode,
                    l.Condition?.ToString(), l.UnitValue ?? piece?.Value, l.PurchaseDate, l.WarehouseId, l.HolderEmployeeId, l.HolderOrgUnitId, l.Note,
                    from?.EmployeeId is { } fe ? employees.GetValueOrDefault(fe) : from?.OrgUnitId is { } fu ? units.GetValueOrDefault(fu) : null);
            }).ToList(),
            HrCommon.B64(d.RowVersion), d.ApprovalRequestId is { } ar ? requesters.GetValueOrDefault(ar) : null,
            d.DisposalReason, d.DisposalCommittee)).ToList();
    }
}

/// <summary>
/// Approved document → executed in the approval transaction (MOV → awaiting the receiving keeper).
/// ADJ closes its count; OPN marks its import. A broken rule throws and the approval rolls back.
/// </summary>
public sealed class SupplyDocumentEffectHandler(AppDbContext db, INumberingService numbering, IAuditWriter audit) : IApprovalEffect
{
    public string RequestType => SupplyDocumentService.RequestType;

    public async Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var d = await LoadAsync(request, ct);
        if (d.Status != DocumentStatus.Submitted) throw new DomainException("المحضر ليس بانتظار الاعتماد");
        if (d.Type == DocumentType.MOV)
        {
            await new SupplyDocumentEngine(db, numbering).EnsureNotFrozenAsync(d, ct);
            d.Status = DocumentStatus.AwaitingReceipt;
            await SupplyCommon.NotifyKeeperAsync(db, d.TargetWarehouseId!.Value, "نقل بانتظار تأكيد الاستلام", d.Number ?? d.Title, "SupplyDocument", d.Id, ct);
            await db.SaveChangesAsync(ct);
        }
        else await new SupplyDocumentEngine(db, numbering).ExecuteAsync(d, ct);

        if (d.Type == DocumentType.ADJ && d.CountCycleId is { } cid)
        {
            var cycle = await db.CountCycles.FirstAsync(c => c.Id == cid, ct);
            cycle.Status = CountStatus.Closed;   // also lifts the freeze
            cycle.ClosedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        await NotifyCreatorAsync(request, d, "اعتُمد المحضر", d.Number ?? d.Title, ct);
        await audit.WriteAsync("Approved", "SupplyDocument", d.Id, d.Number, ct: ct);
    }

    public async Task<ApprovalDescription> DescribeAsync(ApprovalRequest request, CancellationToken ct)
    {
        var doc = await db.SupplyDocuments.AsNoTracking().Include(x => x.Lines).FirstAsync(x => x.Id == request.SourceId, ct);
        var d = (await SupplyDocumentService.ToDtosAsync(db, [doc], ct))[0];
        return new ApprovalDescription(
            ApprovalDescription.Facts(("docType", d.Type), ("number", d.Number), ("date", $"{d.DocDate:yyyy-MM-dd}"), ("statement", d.Title),
                ("warehouse", d.WarehouseName), ("targetWarehouse", d.TargetWarehouseName), ("recipient", d.RecipientName), ("supplier", d.Supplier),
                ("disposalReason", d.DisposalReason), ("disposalCommittee", d.DisposalCommittee), ("notes", d.Notes)),
            ["item", "quantity", "asset", "serial", "value", "heldBy"],
            d.Lines.Select(l => (IReadOnlyList<string>)[l.ItemName, $"{l.Quantity:0.###} {l.Unit}", l.AssetNumber ?? "—", l.SerialNumber ?? "—",
                l.UnitValue is { } v ? $"{v:0.##} ₪" : "—", l.FromName ?? "—"]).ToList());
    }

    public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) =>
        DecideAsync(request, DocumentStatus.Rejected, reason, "رُفض المحضر", ct);

    public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) =>
        DecideAsync(request, DocumentStatus.Returned, reason, "أُعيد المحضر للتعديل", ct);

    private async Task DecideAsync(ApprovalRequest request, DocumentStatus status, string reason, string title, CancellationToken ct)
    {
        var d = await LoadAsync(request, ct);
        d.Status = status;
        d.DecisionNote = reason;
        // A refused settlement sends its count back to the justification step; settling again builds a fresh ADJ.
        if (d.Type == DocumentType.ADJ && d.CountCycleId is { } cid)
        {
            var cycle = await db.CountCycles.FirstAsync(c => c.Id == cid, ct);
            cycle.Status = CountStatus.Reconciled;
            cycle.AdjustmentDocumentId = null;
            if (status == DocumentStatus.Returned) d.Status = DocumentStatus.Cancelled;
        }
        await NotifyCreatorAsync(request, d, title, $"{d.Number}: {reason}", ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(status.ToString(), "SupplyDocument", d.Id, d.Number, newValues: reason, ct: ct);
    }

    /// <summary>The requester is told by the approval engine; whoever wrote the document only when it was somebody else.</summary>
    private async Task NotifyCreatorAsync(ApprovalRequest request, SupplyDocument d, string title, string body, CancellationToken ct)
    {
        if (d.CreatedBy is { } uid && uid != request.RequesterUserId) HrCommon.Notify(db, uid, title, body, "SupplyDocument", d.Id);
        await db.SaveChangesAsync(ct);
    }

    private async Task<SupplyDocument> LoadAsync(ApprovalRequest request, CancellationToken ct) =>
        await db.SupplyDocuments.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == request.SourceId, ct)
        ?? throw new DomainException("المحضر غير موجود");
}
