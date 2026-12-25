using System.Globalization;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Parking;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>What is typed about a car: checked the same way when it comes in and when it is corrected, and put on the request
/// with a note of every field that changed.</summary>
public sealed class CarForm(AppDbContext db, ISensitiveDataProtector protector, DocumentHasher hasher)
{
    /// <summary>Puts the form on <paramref name="p"/>. A new request (id 0) needs every required field; an existing one keeps the
    /// personal numbers left empty. Answers why it cannot, or what changed. The caller holds the transaction.</summary>
    public async Task<(string? Error, IReadOnlyList<ChangeDto> Changes)> ApplyAsync(ParkingRequest p, CarDetails r, CancellationToken ct)
    {
        var isNew = p.Id == 0;
        var (driver, plate) = (CoreGuards.Clean(r.DriverName), CoreGuards.Clean(r.PlateNumber));
        var (color, ticket, note) = (CoreGuards.CleanOrNull(r.Color), CoreGuards.CleanOrNull(r.PaperTicketNumber), CoreGuards.CleanOrNull(r.Note));
        var (receiver, receiverDocument) = (CoreGuards.CleanOrNull(r.OtherReceiverName), CoreGuards.CleanOrNull(r.OtherReceiverDocument));

        if (!Enum.TryParse<DriverDocument>(r.DocumentKind, true, out var kind) || !Enum.IsDefined(kind)) return Fail("اختر نوع الوثيقة");
        var typedDocument = CoreGuards.CleanOrNull(r.DocumentNumber);
        var document = typedDocument is null ? null : ParkingRules.DocumentNumber(kind, typedDocument);
        if (document is null && (isNew || typedDocument is not null || kind != p.DocumentKind))
            return Fail(kind == DriverDocument.NationalId ? "رقم الهوية 8 أو 9 أرقام" : "رقم الجواز غير صالح: أرقام وحروف إنجليزية، من 5 إلى 20 خانة");
        if (driver.Length is 0 or > 200) return Fail("اسم السائق مطلوب، بطول 200 حرف على الأكثر");
        var plateKey = Permits.PlateKey(plate);
        if (plateKey.Length == 0 || plate.Length > 20) return Fail("رقم السيارة مطلوب، بطول 20 حرفاً على الأكثر");
        if (color?.Length > 50) return Fail("اللون أطول من 50 حرفاً");
        if (ticket?.Length > 32) return Fail("رقم التذكرة الورقية أطول من 32 حرفاً");
        if (note?.Length > 1000) return Fail("الملاحظات أطول من 1000 حرف");
        if (r.Odometer is < 0 or > ParkingRules.MaxOdometer) return Fail("قراءة العداد غير صالحة");
        if (receiver?.Length > 200) return Fail("اسم المستلم البديل أطول من 200 حرف");
        if (receiverDocument?.Length > 32) return Fail("رقم وثيقة المستلم البديل أطول من 32 حرفاً");
        if (receiver is null && receiverDocument is not null) return Fail("اكتب اسم المستلم البديل مع رقم وثيقته");
        var keepsReceiverDocument = receiver is not null && receiverDocument is null && receiver == p.OtherReceiverName;

        string? mobile = null;
        if (CoreGuards.CleanOrNull(r.Mobile) is { } typed && (mobile = Permits.Mobile(typed)) is null) return Fail("رقم الجوال غير صالح");

        // A car park, a type or an employee that has gone out of use stays on the requests that have it; it is not picked again.
        if (r.LotId != p.LotId && !await db.ParkingLots.AnyAsync(l => l.Id == r.LotId && l.Location.SiteId == p.SiteId && l.Location.IsActive, ct)) return Fail("اختر الموقف");
        if (r.VehicleTypeId != p.VehicleTypeId && !await db.VehicleTypes.AnyAsync(t => t.Id == r.VehicleTypeId && t.IsActive, ct)) return Fail("اختر نوع السيارة");
        if (r.ParkedByEmployeeId != p.ParkedByEmployeeId && (await ParkingCommon.StaffAsync(db, p.SiteId, ct)).All(e => e.Id != r.ParkedByEmployeeId)) return Fail("اختر موظف المصف");

        var hash = document is null ? p.DocumentHash : await hasher.HashAsync(kind, document, ct);
        if (mobile is null && isNew)
        {
            // Left as the screen showed it: this driver's number from last time.
            var last = await LastOfAsync(p.SiteId, hash, ct);
            if (last is null) return Fail("رقم الجوال مطلوب");
            mobile = await protector.UnprotectAsync(last.MobileEnc, ct);
        }

        var changes = isNew ? [] : await DiffAsync();

        (p.DocumentKind, p.DocumentHash) = (kind, hash);
        if (document is not null) p.DocumentNumberEnc = await protector.ProtectAsync(document, ct);
        if (mobile is not null) p.MobileEnc = await protector.ProtectAsync(mobile, ct);
        if (!keepsReceiverDocument) p.OtherReceiverDocumentEnc = receiverDocument is null ? null : await protector.ProtectAsync(receiverDocument, ct);
        (p.DriverName, p.PlateNumber, p.PlateKey, p.VehicleTypeId, p.Color, p.LotId) = (driver, plate, plateKey, r.VehicleTypeId, color, r.LotId);
        (p.ParkedByEmployeeId, p.Odometer, p.PaperTicketNumber, p.OtherReceiverName) = (r.ParkedByEmployeeId, r.Odometer, ticket, receiver);
        (p.ExpectedReturnDate, p.Note) = (r.ExpectedReturnDate, note);
        p.SearchKey = SearchText.Of($"{driver} {plate} {ticket}");
        return (null, changes);

        async Task<List<ChangeDto>> DiffAsync()
        {
            var list = new List<ChangeDto>();
            void Note(string name, string? before, string? after) { if (before != after) list.Add(new ChangeDto(name, before, after)); }
            async Task NotePersonal(string name, byte[]? before, string? after)
            {
                var was = before is null ? null : await protector.UnprotectAsync(before, ct);
                if (was != after) list.Add(new ChangeDto(name, was is null ? null : ISensitiveDataProtector.Mask(was), after is null ? null : ISensitiveDataProtector.Mask(after)));
            }

            Note("documentKind", p.DocumentKind.ToString(), kind.ToString());
            if (document is not null) await NotePersonal("document", p.DocumentNumberEnc, document);
            Note("driver", p.DriverName, driver);
            if (mobile is not null) await NotePersonal("mobile", p.MobileEnc, mobile);
            Note("plate", p.PlateNumber, plate);
            if (r.VehicleTypeId != p.VehicleTypeId)
            {
                var types = await db.VehicleTypes.IgnoreQueryFilters().AsNoTracking().Where(t => t.Id == p.VehicleTypeId || t.Id == r.VehicleTypeId).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
                Note("vehicleType", types.GetValueOrDefault(p.VehicleTypeId), types.GetValueOrDefault(r.VehicleTypeId));
            }
            Note("color", p.Color, color);
            if (r.LotId != p.LotId)
            {
                var lots = await ParkingCommon.LotNamesAsync(db, ct);
                Note("lot", lots.GetValueOrDefault(p.LotId), lots.GetValueOrDefault(r.LotId));
            }
            if (r.ParkedByEmployeeId != p.ParkedByEmployeeId)
            {
                var names = await Hr.HrCommon.NamesAsync(db, [p.ParkedByEmployeeId, r.ParkedByEmployeeId], ct);
                Note("parkedBy", names.GetValueOrDefault(p.ParkedByEmployeeId), names.GetValueOrDefault(r.ParkedByEmployeeId));
            }
            Note("odometer", p.Odometer?.ToString(CultureInfo.InvariantCulture), r.Odometer?.ToString(CultureInfo.InvariantCulture));
            Note("paperTicket", p.PaperTicketNumber, ticket);
            Note("receiver", p.OtherReceiverName, receiver);
            if (!keepsReceiverDocument) await NotePersonal("receiverDocument", p.OtherReceiverDocumentEnc, receiverDocument);
            Note("expectedReturn", p.ExpectedReturnDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.ExpectedReturnDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Note("note", p.Note, note);
            return list;
        }
    }

    /// <summary>The last car this document came with at the crossing. Not a cancelled one: that was a mistake.</summary>
    public Task<ParkingRequest?> LastOfAsync(long siteId, byte[] documentHash, CancellationToken ct) =>
        db.ParkingRequests.AsNoTracking().Where(p => p.SiteId == siteId && p.DocumentHash == documentHash && p.Status != ParkingStatus.Cancelled)
            .OrderByDescending(p => p.Id).FirstOrDefaultAsync(ct);

    private static (string?, IReadOnlyList<ChangeDto>) Fail(string error) => (error, []);
}
