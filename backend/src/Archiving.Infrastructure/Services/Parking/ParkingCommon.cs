using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Core;
using Archiving.Domain.Parking;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Parking;

/// <summary>Shared reads and rules for the parking services.</summary>
internal static class ParkingCommon
{
    public const string RequestNumbering = "ParkingRequest", BookingNumbering = "ParkingBooking";
    public const string Entity = "ParkingRequest", LotEntity = "ParkingLot", VehicleTypeEntity = "VehicleType", BookingEntity = "ParkingBooking", ReportEntity = "ParkingReport";

    public const string NotFound = "الطلب غير موجود";
    public const string AdminRefusal = "مدير النظام يدير الصلاحيات ولا ينفّذ حركات تشغيلية";
    public const string NoSite = "لا يوجد معبر محدد لمكان عملك اليوم، فلا يمكن استلام سيارة";

    /// <summary>Holds one request until the transaction ends; whoever takes it reads the request afterwards.</summary>
    public static Task LockAsync(AppDbContext db, long requestId, CancellationToken ct) => db.LockAsync($"parking.request:{requestId}", ct);

    /// <summary>Holds one booking: its car is taken in once, and not while somebody cancels it.</summary>
    public static Task LockBookingAsync(AppDbContext db, long bookingId, CancellationToken ct) => db.LockAsync($"parking.booking:{bookingId}", ct);

    public static string Closed(ParkingBooking b) => b.Status == BookingStatus.Received ? $"استُلمت سيارة الحجز {b.Number} مسبقاً" : $"الحجز {b.Number} ملغى";

    /// <summary>Whose rows the reader has: every crossing's for the accountant, else those of the crossing they work at today.</summary>
    public static async Task<(bool All, long? Site)> ReachAsync(AppDbContext db, IAccessScope scope, ICurrentUser user, CancellationToken ct)
    {
        if (await scope.HasPermissionAsync(FinanceCommon.SeesShifts, ct)) return (true, null);
        return await FinanceCommon.CashierAsync(db, user, ct) is { } me ? (false, await FinanceCommon.SiteTodayAsync(db, me, ct)) : (false, null);
    }

    /// <summary>The latest car in the crossing's car parks under this plate. A warning, never a refusal: plates are often typed in part,
    /// so two cars can share one.</summary>
    public static Task<string?> PresentNumberAsync(AppDbContext db, long siteId, string plateKey, CancellationToken ct) =>
        db.ParkingRequests.AsNoTracking().Where(p => p.SiteId == siteId && p.PlateKey == plateKey && p.Status == ParkingStatus.Parked)
            .OrderByDescending(p => p.Id).Select(p => p.Number).FirstOrDefaultAsync(ct);

    /// <summary>The employees in service who work at the crossing today, seconded ones included.</summary>
    public static async Task<List<Employee>> StaffAsync(AppDbContext db, long siteId, CancellationToken ct)
    {
        var today = HrCommon.TodayLocal();
        var secondments = await Secondments.LoadAsync(db, today, today, ct);
        var here = secondments.To(siteId);
        var rows = await db.Employees.AsNoTracking().Where(e => e.Status == EmployeeStatus.Active && (e.SiteId == siteId || here.Contains(e.Id)))
            .OrderBy(e => e.FullName).ToListAsync(ct);
        return rows.Where(e => secondments.SiteOn(e, today) == siteId).ToList();
    }

    /// <summary>How many cars are in each car park, counted from the requests: nothing keeps a running figure (golden rule 1).</summary>
    public static async Task<Dictionary<long, int>> PresentByLotAsync(AppDbContext db, CancellationToken ct) =>
        await db.ParkingRequests.AsNoTracking().Where(p => p.Status == ParkingStatus.Parked)
            .GroupBy(p => p.LotId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);

    /// <summary>What a car's form picks from at a crossing.</summary>
    public static async Task<IntakeDeskDto> DeskAsync(AppDbContext db, long siteId, string? refusal, CancellationToken ct)
    {
        var present = await PresentByLotAsync(db, ct);
        var lots = await db.ParkingLots.AsNoTracking().Where(l => l.Location.SiteId == siteId && l.Location.IsActive)
            .OrderBy(l => l.Location.Name).Select(l => new { l.Id, l.Location.Name, l.Capacity, l.IsVip }).ToListAsync(ct);
        return new IntakeDeskDto((await FinanceCommon.SiteNamesAsync(db, ct)).GetValueOrDefault(siteId, "—"), refusal,
            lots.Select(l => new LotDto(l.Id, l.Name, l.Capacity, present.GetValueOrDefault(l.Id), l.IsVip)).ToList(),
            await db.VehicleTypes.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).Select(t => new NamedDto(t.Id, t.Name)).ToListAsync(ct),
            (await StaffAsync(db, siteId, ct)).Select(e => new NamedDto(e.Id, e.FullName)).ToList());
    }

    public static async Task<Dictionary<long, string>> LotNamesAsync(AppDbContext db, CancellationToken ct) =>
        await db.ParkingLots.IgnoreQueryFilters().AsNoTracking().Select(l => new { l.Id, l.Location.Name }).ToDictionaryAsync(l => l.Id, l => l.Name, ct);

    public static RequestEvent Event(ParkingRequest p, RequestEventKind kind, IReadOnlyList<ChangeDto>? changes = null, string? reason = null) =>
        new() { RequestId = p.Id, Kind = kind, Changes = changes is { Count: > 0 } ? JsonSerializer.Serialize(changes) : null, Reason = reason };

    public static IReadOnlyList<ChangeDto> Changes(string? json) => json is null ? [] : JsonSerializer.Deserialize<List<ChangeDto>>(json) ?? [];

    /// <param name="may">Whether this reader may correct, and cancel, the given request.</param>
    public static async Task<IReadOnlyList<ParkingRequestDto>> ToDtosAsync(AppDbContext db, IReadOnlyList<ParkingRequest> rows, ISensitiveDataProtector protector,
        Func<ParkingRequest, (bool Correct, bool Cancel)> may, CancellationToken ct)
    {
        var (sites, lots) = (await FinanceCommon.SiteNamesAsync(db, ct), await LotNamesAsync(db, ct));
        var types = await db.VehicleTypes.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var names = await HrCommon.NamesAsync(db, rows.SelectMany(p => new[] { p.ParkedByEmployeeId, p.ReceivedByEmployeeId }), ct);
        var users = await FinanceCommon.UserNamesAsync(db, rows.Select(p => p.CancelledBy), ct);
        var ids = rows.Select(p => p.Id).ToList();
        var photos = await db.ParkingPhotos.AsNoTracking().Where(x => ids.Contains(x.RequestId)).GroupBy(x => x.RequestId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var plates = rows.Where(p => p.Status == ParkingStatus.Parked).Select(p => p.PlateKey).Distinct().ToList();
        var parked = (await db.ParkingRequests.AsNoTracking().Where(p => p.Status == ParkingStatus.Parked && plates.Contains(p.PlateKey))
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.SiteId, p.PlateKey, p.Number }).ToListAsync(ct)).ToLookup(p => (p.SiteId, p.PlateKey));
        var now = DateTime.UtcNow;
        async Task<string> Masked(byte[] value) => ISensitiveDataProtector.Mask(await protector.UnprotectAsync(value, ct));

        var list = new List<ParkingRequestDto>(rows.Count);
        foreach (var p in rows)
        {
            var (correct, cancel) = may(p);
            list.Add(new ParkingRequestDto(p.Id, p.Number, ParkingRules.KeyTag(p.Number), sites.GetValueOrDefault(p.SiteId, "—"), StatusOf(p, now),
                p.DocumentKind.ToString(), await Masked(p.DocumentNumberEnc), p.DriverName, await Masked(p.MobileEnc), p.PlateNumber, p.VehicleTypeId,
                types.GetValueOrDefault(p.VehicleTypeId, "—"), p.Color, p.LotId, lots.GetValueOrDefault(p.LotId, "—"), p.ParkedByEmployeeId,
                names.GetValueOrDefault(p.ParkedByEmployeeId, "—"), p.Odometer, p.PaperTicketNumber, p.OtherReceiverName,
                p.OtherReceiverDocumentEnc is { } d ? await Masked(d) : null, p.ExpectedReturnDate, p.Note, names.GetValueOrDefault(p.ReceivedByEmployeeId, "—"),
                p.ReceivedAt, p.ReceivedAt + ParkingRules.EditGrace, photos.GetValueOrDefault(p.Id), p.CancelledBy is { } c ? users.GetValueOrDefault(c) : null,
                p.CancelledAt, p.CancelReason,
                p.Status == ParkingStatus.Parked ? [.. parked[(p.SiteId, p.PlateKey)].Where(x => x.Id != p.Id).Select(x => x.Number)] : [], correct, cancel, HrCommon.B64(p.RowVersion)));
        }
        return list;
    }

    public static string StatusOf(ParkingRequest p, DateTime now) => StatusOf(p.Status, p.ReceivedAt, now);

    public static string StatusOf(ParkingStatus status, DateTime receivedAt, DateTime now) =>
        status != ParkingStatus.Parked ? status.ToString() : ParkingRules.IsEditable(status, receivedAt, now) ? "New" : "Waiting";
}

/// <summary>
/// Finds a driver by document without the number being readable in the database: a keyed hash, whose key is made once and
/// kept encrypted under the server's key store, like every other personal value.
/// </summary>
public sealed class DocumentHasher(AppDbContext db, ISensitiveDataProtector protector)
{
    private byte[]? _key;

    public async Task<byte[]> HashAsync(DriverDocument kind, string number, CancellationToken ct = default) =>
        HMACSHA256.HashData(_key ??= await KeyAsync(ct), Encoding.UTF8.GetBytes($"{(int)kind}:{number}"));

    /// <summary>The hashes of a search term that could be a document: as an ID and as a passport.</summary>
    public async Task<(byte[]? Id, byte[]? Passport)> TermAsync(string term, CancellationToken ct = default)
    {
        async Task<byte[]?> Of(DriverDocument kind) => ParkingRules.DocumentNumber(kind, term) is { } number ? await HashAsync(kind, number, ct) : null;
        return (await Of(DriverDocument.NationalId), await Of(DriverDocument.Passport));
    }

    private async Task<byte[]> KeyAsync(CancellationToken ct)
    {
        var stored = await StoredAsync(ct) ?? await db.InTransactionAsync(async () =>
        {
            await db.LockAsync("parking.document-hash-key", ct);
            if (await StoredAsync(ct) is { } other) return other;
            var made = new DocumentHashKey { KeyEnc = await protector.ProtectAsync(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), ct) };
            db.DocumentHashKeys.Add(made);
            await db.SaveChangesAsync(ct);
            return made.KeyEnc;
        }, _ => true, ct);
        return Convert.FromBase64String(await protector.UnprotectAsync(stored, ct));
    }

    private Task<byte[]?> StoredAsync(CancellationToken ct) =>
        db.DocumentHashKeys.AsNoTracking().OrderBy(k => k.Id).Select(k => k.KeyEnc).FirstOrDefaultAsync(ct);
}
