using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Parking;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Archiving.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>
/// طلبات الاصطفاف. Two people reach a request: whoever took the car in, for its half hour, and the supervisor of its
/// crossing. The accountant reads every crossing. Which one the caller is decides what each call allows.
/// </summary>
public sealed class ParkingRequestService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, IFileStorage storage,
    ISensitiveDataProtector protector, DocumentHasher hasher, CarForm form) : IParkingRequestService
{
    private const int MaxPageSize = 200;
    private Reader? _reader;

    /// <param name="SiteId">The crossing whose requests are read; null with <paramref name="AllSites"/> or for who reads none.</param>
    private sealed record Reader(long? EmployeeId, long? SiteId, bool IsAdmin, bool Reads, bool AllSites, bool Receives, bool Edits, bool Cancels)
    {
        public bool Supervises(ParkingRequest p) => Reads && (AllSites || p.SiteId == SiteId);
        public bool IsMineNow(ParkingRequest p) => Receives && p.ReceivedByEmployeeId == EmployeeId && ParkingRules.IsEditable(p.Status, p.ReceivedAt, DateTime.UtcNow);
        public bool MayCorrect(ParkingRequest p) => !IsAdmin && p.Status == ParkingStatus.Parked && (IsMineNow(p) || Edits && Supervises(p));
        public bool MayCancel(ParkingRequest p) => !IsAdmin && p.Status == ParkingStatus.Parked && Cancels && Supervises(p);
    }

    public async Task<ParkingListDto> ListAsync(ParkingQuery q, CancellationToken ct = default)
    {
        var reader = await ReaderAsync(ct);
        var query = db.ParkingRequests.AsNoTracking().Where(p => reader.Reads && (reader.AllSites || p.SiteId == reader.SiteId));
        foreach (var term in SearchText.Terms(q.Search))
        {
            // A search term comes folded to lower case. One that could be a document is looked for as that too, by its hash.
            var (plate, number) = (Permits.PlateKey(term), term.ToUpperInvariant());
            async Task<byte[]?> Hash(DriverDocument kind) => ParkingRules.DocumentNumber(kind, term) is { } document ? await hasher.HashAsync(kind, document, ct) : null;
            var (id, passport) = (await Hash(DriverDocument.NationalId), await Hash(DriverDocument.Passport));
            query = plate.Length == 0 ? query.Where(p => p.SearchKey.Contains(term))
                : query.Where(p => p.SearchKey.Contains(term) || p.Number.Contains(number) || p.PlateKey.Contains(plate) || p.DocumentHash == id || p.DocumentHash == passport);
        }
        if (q.SiteId is { } site) query = query.Where(p => p.SiteId == site);
        if (q.LotId is { } lot) query = query.Where(p => p.LotId == lot);

        var since = DateTime.UtcNow - ParkingRules.EditGrace;
        var counts = new ParkingCountsDto(
            await query.CountAsync(p => p.Status == ParkingStatus.Parked && p.ReceivedAt > since, ct),
            await query.CountAsync(p => p.Status == ParkingStatus.Parked && p.ReceivedAt <= since, ct),
            await query.CountAsync(p => p.Status == ParkingStatus.Cancelled, ct));
        query = q.Folder?.ToLowerInvariant() switch
        {
            "new" => query.Where(p => p.Status == ParkingStatus.Parked && p.ReceivedAt > since),
            "waiting" => query.Where(p => p.Status == ParkingStatus.Parked && p.ReceivedAt <= since),
            "cancelled" => query.Where(p => p.Status == ParkingStatus.Cancelled),
            _ => query,
        };
        var (page, size) = (Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, MaxPageSize));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(p => p.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new ParkingListDto(new PagedResult<ParkingRequestDto> { Items = await ToDtosAsync(rows, ct), Page = page, PageSize = size, TotalCount = total }, counts);
    }

    public async Task<Result<ParkingRequestDetailDto>> GetAsync(long id, CancellationToken ct = default)
    {
        if (await FindAsync(id, ct) is not { } p) return Result<ParkingRequestDetailDto>.Fail(ParkingCommon.NotFound);
        var photos = await db.ParkingPhotos.AsNoTracking().Where(x => x.RequestId == id).OrderBy(x => x.Id).ToListAsync(ct);
        var events = await db.ParkingEvents.AsNoTracking().Where(x => x.RequestId == id).OrderByDescending(x => x.Id).ToListAsync(ct);
        var names = await FinanceCommon.UserNamesAsync(db, photos.Select(x => x.CreatedBy).Concat(events.Select(x => x.CreatedBy)), ct);
        string By(long? u) => u is { } x ? names.GetValueOrDefault(x, "—") : "—";
        return Result<ParkingRequestDetailDto>.Ok(new ParkingRequestDetailDto((await ToDtosAsync([p], ct))[0],
            photos.Select(x => new PhotoDto(x.Id, By(x.CreatedBy), x.CreatedAt)).ToList(),
            events.Select(x => new RequestEventDto(x.Kind.ToString(), By(x.CreatedBy), x.CreatedAt, ParkingCommon.Changes(x.Changes), x.Reason)).ToList()));
    }

    public async Task<Result<IntakeDeskDto>> OptionsAsync(long id, CancellationToken ct = default) => await FindAsync(id, ct) is { } p
        ? Result<IntakeDeskDto>.Ok(await ParkingCommon.DeskAsync(db, p.SiteId, null, ct))
        : Result<IntakeDeskDto>.Fail(ParkingCommon.NotFound);

    public Task<Result<ParkingRequestDto>> CorrectAsync(long id, CorrectCarRequest r, CancellationToken ct = default) =>
        ChangeAsync(id, async (p, reader) =>
        {
            if (r.Car is null || !reader.MayCorrect(p)) return Result<ParkingRequestDto>.Fail(Uncorrectable(p));
            if (!CoreGuards.IsCurrent(p.RowVersion, r.RowVersion)) return Result<ParkingRequestDto>.Fail(CoreGuards.Stale);
            var reason = FinanceCommon.Reason(r.Reason);
            if (reason is null && !reader.IsMineNow(p)) return Result<ParkingRequestDto>.Fail("سبب التعديل مطلوب، بطول 1000 حرف على الأكثر");
            var (error, changes) = await form.ApplyAsync(p, r.Car, ct);
            if (error is not null) return Result<ParkingRequestDto>.Fail(error);
            if (changes.Count > 0)
            {
                db.ParkingEvents.Add(ParkingCommon.Event(p, RequestEventKind.Edited, changes, reason));
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("Updated", ParkingCommon.Entity, p.Id, p.Number, newValues: CoreGuards.Json(new { Changes = changes, Reason = reason }), ct: ct);
            }
            return Result<ParkingRequestDto>.Ok((await ToDtosAsync([p], ct))[0]);
        }, ct);

    public Task<Result<ParkingRequestDto>> CancelAsync(long id, string reason, CancellationToken ct = default) =>
        ChangeAsync(id, async (p, reader) =>
        {
            if (p.Status == ParkingStatus.Cancelled) return Result<ParkingRequestDto>.Fail("الطلب ملغى مسبقاً");
            if (!reader.MayCancel(p)) return Result<ParkingRequestDto>.Fail(reader.IsAdmin ? ParkingCommon.AdminRefusal : "الإلغاء لمشرف المعبر");
            if (FinanceCommon.Reason(reason) is not { } why) return Result<ParkingRequestDto>.Fail("سبب الإلغاء مطلوب، بطول 1000 حرف على الأكثر");
            (p.Status, p.CancelledAt, p.CancelledBy, p.CancelReason) = (ParkingStatus.Cancelled, DateTime.UtcNow, user.UserId, why);
            db.ParkingEvents.Add(ParkingCommon.Event(p, RequestEventKind.Cancelled, reason: why));
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Cancelled", ParkingCommon.Entity, p.Id, p.Number, newValues: why, ct: ct);
            return Result<ParkingRequestDto>.Ok((await ToDtosAsync([p], ct))[0]);
        }, ct);

    public async Task<Result<PhotoDto>> AddPhotoAsync(long id, byte[] content, CancellationToken ct = default)
    {
        if (content.Length is 0 or > ParkingRules.MaxPhotoBytes) return Result<PhotoDto>.Fail("الصورة مطلوبة، وحتى 10 ميغابايت");
        if (FileSignature.PdfOrImage(content) is not { } kind || kind == "application/pdf") return Result<PhotoDto>.Fail("الصورة بصيغة JPG أو PNG فقط");
        return await ChangeAsync(id, async (p, reader) =>
        {
            if (!reader.MayCorrect(p)) return Result<PhotoDto>.Fail(Uncorrectable(p));
            if (await db.ParkingPhotos.CountAsync(x => x.RequestId == id, ct) >= ParkingRules.MaxPhotos) return Result<PhotoDto>.Fail($"للطلب {ParkingRules.MaxPhotos} صور على الأكثر");
            using var ms = new MemoryStream(content);
            var stored = await storage.SaveAsync($"parking/{id}", "car" + FileSignature.Extension(kind), ms, ct);
            var photo = new RequestPhoto { RequestId = id, StorageKey = stored.StorageKey, ContentType = kind, Checksum = stored.Checksum };
            db.ParkingPhotos.Add(photo);
            db.ParkingEvents.Add(ParkingCommon.Event(p, RequestEventKind.PhotoAdded));
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("PhotoAdded", ParkingCommon.Entity, p.Id, p.Number, newValues: CoreGuards.Json(new { photo.Id, photo.Checksum }), ct: ct);
            var by = await FinanceCommon.UserNamesAsync(db, [photo.CreatedBy], ct);
            return Result<PhotoDto>.Ok(new PhotoDto(photo.Id, photo.CreatedBy is { } u ? by.GetValueOrDefault(u, "—") : "—", photo.CreatedAt));
        }, ct);
    }

    public async Task<Result<PhotoFile>> OpenPhotoAsync(long id, long photoId, CancellationToken ct = default)
    {
        var photo = await FindAsync(id, ct) is null ? null : await db.ParkingPhotos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == photoId && x.RequestId == id, ct);
        if (photo is null) return Result<PhotoFile>.Fail("الصورة غير موجودة");
        return await storage.OpenAsync(photo.StorageKey, ct) is { } stream
            ? Result<PhotoFile>.Ok(new PhotoFile(stream, photo.ContentType))
            : Result<PhotoFile>.Fail("ملف الصورة غير موجود في وحدة التخزين");
    }

    public Task<Result<bool>> RemovePhotoAsync(long id, long photoId, string reason, CancellationToken ct = default) =>
        ChangeAsync(id, async (p, reader) =>
        {
            // Evidence of the car's state: the supervisor's to remove, not whoever took it in.
            if (reader.IsAdmin || !reader.Edits || !reader.Supervises(p) || p.Status != ParkingStatus.Parked) return Result<bool>.Fail("حذف الصورة لمشرف المعبر، والسيارة في الموقف");
            if (FinanceCommon.Reason(reason) is not { } why) return Result<bool>.Fail("سبب حذف الصورة مطلوب، بطول 1000 حرف على الأكثر");
            if (await db.ParkingPhotos.FirstOrDefaultAsync(x => x.Id == photoId && x.RequestId == id, ct) is not { } photo) return Result<bool>.Fail("الصورة غير موجودة");
            photo.RemoveReason = why;
            db.ParkingPhotos.Remove(photo);   // soft: the file stays in the store
            db.ParkingEvents.Add(ParkingCommon.Event(p, RequestEventKind.PhotoRemoved, reason: why));
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("PhotoRemoved", ParkingCommon.Entity, p.Id, p.Number, newValues: CoreGuards.Json(new { photo.Id, Reason = why }), ct: ct);
            return Result<bool>.Ok(true);
        }, ct);

    public Task<Result<ParkingFile>> SlipAsync(long id, CancellationToken ct = default) =>
        ChangeAsync(id, async (p, _) =>
        {
            if (p.Status == ParkingStatus.Cancelled) return Result<ParkingFile>.Fail("الطلب ملغى، فلا يُطبع وصله");
            var site = (await FinanceCommon.SiteNamesAsync(db, ct)).GetValueOrDefault(p.SiteId, "—");
            var lot = (await ParkingCommon.LotNamesAsync(db, ct)).GetValueOrDefault(p.LotId, "—");
            // Kept in the history, not on the request: a print must not make the form open beside it out of date.
            var prints = await db.ParkingEvents.CountAsync(x => x.RequestId == id && x.Kind == RequestEventKind.Printed, ct);
            var pdf = IntakeSlipPdf.Render(p, site, lot, await OfficialHead.LoadAsync(db, ct), isCopy: prints > 0);
            db.ParkingEvents.Add(ParkingCommon.Event(p, RequestEventKind.Printed));
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Printed", ParkingCommon.Entity, p.Id, p.Number, newValues: CoreGuards.Json(new { PrintCount = prints + 1 }), ct: ct);
            return Result<ParkingFile>.Ok(new ParkingFile(pdf, "application/pdf", $"{p.Number}.pdf"));
        }, ct);

    public async Task<Result<RevealedValueDto>> RevealAsync(long id, string field, CancellationToken ct = default)
    {
        if (await FindAsync(id, ct) is not { } p) return Result<RevealedValueDto>.Fail(ParkingCommon.NotFound);
        var blob = field switch { "document" => p.DocumentNumberEnc, "mobile" => p.MobileEnc, "receiver" => p.OtherReceiverDocumentEnc, _ => null };
        if (blob is null) return Result<RevealedValueDto>.Fail("لا توجد قيمة لعرضها");
        var value = await protector.UnprotectAsync(blob, ct);
        await audit.WriteAsync("SensitiveRevealed", ParkingCommon.Entity, p.Id, p.Number, newValues: field, ct: ct);   // never the value
        return Result<RevealedValueDto>.Ok(new RevealedValueDto(value));
    }

    private static string Uncorrectable(ParkingRequest p) => p.Status == ParkingStatus.Cancelled
        ? "الطلب ملغى، فلا يُعدّل"
        : "انتهت مدة التعديل. التعديل الآن لمشرف المعبر";

    /// <summary>Runs a change on one request this reader may see, held until it is saved.</summary>
    private async Task<Result<T>> ChangeAsync<T>(long id, Func<ParkingRequest, Reader, Task<Result<T>>> change, CancellationToken ct)
    {
        try
        {
            return await db.InTransactionAsync(async () =>
            {
                await ParkingCommon.LockAsync(db, id, ct);
                var reader = await ReaderAsync(ct);
                var p = await db.ParkingRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
                return p is null || !reader.Supervises(p) && !reader.IsMineNow(p) ? Result<T>.Fail(ParkingCommon.NotFound) : await change(p, reader);
            }, x => x.Succeeded, ct);
        }
        catch (DbUpdateConcurrencyException) { return Result<T>.Fail(CoreGuards.Stale); }
    }

    private async Task<ParkingRequest?> FindAsync(long id, CancellationToken ct)
    {
        var reader = await ReaderAsync(ct);
        var p = await db.ParkingRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is not null && (reader.Supervises(p) || reader.IsMineNow(p)) ? p : null;
    }

    private async Task<IReadOnlyList<ParkingRequestDto>> ToDtosAsync(IReadOnlyList<ParkingRequest> rows, CancellationToken ct)
    {
        var reader = await ReaderAsync(ct);
        return await ParkingCommon.ToDtosAsync(db, rows, protector, p => (reader.MayCorrect(p), reader.MayCancel(p)), ct);
    }

    private async Task<Reader> ReaderAsync(CancellationToken ct)
    {
        if (_reader is not null) return _reader;
        var me = await FinanceCommon.CashierAsync(db, user, ct);
        return _reader = new Reader(me?.Id, me is null ? null : await FinanceCommon.SiteTodayAsync(db, me, ct), await scope.IsSystemAdminAsync(ct),
            await scope.HasPermissionAsync("ParkingRequests.View", ct), await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct),
            await scope.HasPermissionAsync("ParkingIntake.Create", ct), await scope.HasPermissionAsync("ParkingRequests.Edit", ct),
            await scope.HasPermissionAsync("ParkingRequests.Delete", ct));
    }
}
