using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Parking;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Parking;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Security.Crypto;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Parking;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Archiving.Tests;

/// <summary>المبيت: taking a car in. Every name, plate and number is illustrative test data.</summary>
public sealed partial class ParkingTests
{
    private const long East = 1, West = 2, Unit = 10;
    private const long Attendant = 21, OtherAttendant = 22, Supervisor = 23, WestSupervisor = 24, Accountant = 25, Admin = 26, Homeless = 27;
    private const string Id = "900000001", Passport = "X1234567";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private static readonly string[] SupervisorRights =
        ["ParkingRequests.View", "ParkingRequests.Edit", "ParkingRequests.Delete", "ParkingSensitive.View", "ParkingLots.View",
         "ParkingBookings.View", "ParkingBookings.Delete", "ParkingReports.View"];

    private static string[] RightsOf(long user) => user switch
    {
        Attendant or OtherAttendant or Homeless => ["ParkingIntake.Create", "ParkingBookings.View"],
        Supervisor or WestSupervisor => SupervisorRights,
        Accountant => ["ParkingRequests.View", "ParkingLots.View", "ParkingBookings.View", "ParkingReports.View", "FinShifts.View"],
        _ => [],
    };

    private sealed class Scope(bool admin, string[] rights) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(admin || rights.Contains(code));
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(Unit);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([Unit]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    private sealed class RecordingAudit : IAuditWriter
    {
        public List<(string Action, string? New)> Entries { get; } = [];
        public Task WriteAsync(string action, string entityType, long entityId, string? entityTitle = null, string? oldValues = null, string? newValues = null, CancellationToken ct = default)
        {
            Entries.Add((action, newValues));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeKms : IKeyManagementService
    {
        public string ActiveKekId => "k";
        public Task<DataKey> GenerateDataKeyAsync(CancellationToken ct = default)
        {
            var key = RandomNumberGenerator.GetBytes(32);
            return Task.FromResult(new DataKey(key, key.ToArray(), "k"));
        }
        public Task<byte[]> UnwrapAsync(string kekId, byte[] wrapped, CancellationToken ct = default) => Task.FromResult(wrapped.ToArray());
        public Task<(byte[] Wrapped, string KekId)> RewrapAsync(string kekId, byte[] wrapped, CancellationToken ct = default) => Task.FromResult((wrapped, kekId));
        public Task<string> CreateKekVersionAsync(CancellationToken ct = default) => Task.FromResult("k");
        public Task<KmsHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new KmsHealth(true, "fake", "k", 1, null));
    }

    /// <summary>One database, entered as different people.</summary>
    private sealed class Lots
    {
        public MutableCurrentUser User { get; } = new();
        public AppDbContext Db { get; }
        public RecordingAudit Audit { get; } = new();
        public long Lot { get; }
        public long WestLot { get; }
        public long Type { get; }
        private readonly SensitiveDataProtector _protector = new(new FakeKms());

        public Lots()
        {
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableEntityInterceptor(User)).Options);
            Db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
            Db.OrgUnits.Add(new OrgUnit { Id = Unit, InstitutionId = 1, Name = "دائرة أ", Code = "U-A" });
            Db.Sites.AddRange(new Site { Id = East, Name = "موقع أ", Code = "E" }, new Site { Id = West, Name = "موقع ب", Code = "W" });
            foreach (var (id, name, site) in new (long, string, long?)[]
                { (Attendant, "استلام أ", East), (OtherAttendant, "استلام ب", East), (Supervisor, "مشرف أ", East), (WestSupervisor, "مشرف ب", West),
                  (Accountant, "محاسب", West), (Admin, "مدير", East), (Homeless, "بلا موقع", null) })
            {
                Db.Users.Add(new User { Id = id, FullName = name, Email = $"u{id}@test.invalid" });
                Db.Employees.Add(new Employee { Id = id, EmployeeNumber = $"T-{id}", FullName = name, OrgUnitId = Unit, JobTitle = "تجريبي", UserId = id, SiteId = site });
            }
            Db.NumberingTemplates.Add(new NumberingTemplate { EntityType = ParkingCommon.RequestNumbering, Pattern = "PRK-{YYYY}-{SEQ:6}" });
            Db.NumberingTemplates.Add(new NumberingTemplate { EntityType = ParkingCommon.BookingNumbering, Pattern = "BKG-{YYYY}-{SEQ:6}" });
            var east = new ParkingLot { Capacity = 1, Location = new SiteLocation { SiteId = East, Name = "موقف أ", Code = "P1", Kind = SiteLocationKind.Parking } };
            var west = new ParkingLot { Capacity = 9, Location = new SiteLocation { SiteId = West, Name = "موقف ب", Code = "P2", Kind = SiteLocationKind.Parking } };
            var type = new VehicleType { Name = "خصوصي" };
            Db.AddRange(east, west, type);
            Db.SaveChanges();
            (Lot, WestLot, Type) = (east.Id, west.Id, type.Id);
        }

        private Scope As(long user) { User.UserId = user; return new Scope(user == Admin, RightsOf(user)); }
        private DocumentHasher Hasher => new(Db, _protector);
        private CarForm Form => new(Db, _protector, Hasher);

        public ParkingIntakeService Intake(long user) { var s = As(user); return new(Db, s, User, Audit, new NumberingService(Db, new NoopAuditWriter()), _protector, Hasher, Form); }
        public ParkingRequestService Requests(long user) { var s = As(user); return new(Db, s, User, Audit, new NoopFileStorage(), _protector, Hasher, Form); }
        public ParkingLotService Settings(long user) { var s = As(user); return new(Db, s, User, Audit); }

        public BookingGateway Website() { User.UserId = null; return new(Db, Audit, new NumberingService(Db, new NoopAuditWriter()), _protector, Hasher); }
        public BookingService Bookings(long user) { var s = As(user); return new(Db, s, User, Audit, _protector, Hasher); }
        public ParkingReportService Reports(long user) { var s = As(user); return new(Db, s, User, Audit, _protector); }

        public CarDetails Car(Func<CarDetails, CarDetails>? change = null)
        {
            var car = new CarDetails("NationalId", Id, "سائق تجريبي", "0590000001", "9-1234", Type, null, Lot, Attendant, null, null, null, null, null, null);
            return change?.Invoke(car) ?? car;
        }

        public Task<Result<ParkingRequestDto>> TryReceiveAsync(Func<CarDetails, CarDetails>? change = null, long user = Attendant, Guid? key = null) =>
            Intake(user).ReceiveAsync(new ReceiveCarRequest(key ?? Guid.NewGuid(), Car(change)));

        public async Task<ParkingRequestDto> ReceiveAsync(Func<CarDetails, CarDetails>? change = null, long user = Attendant)
        {
            var r = await TryReceiveAsync(change, user);
            Assert.True(r.Succeeded, r.Error);
            return r.Value!;
        }

        public Task<Result<ParkingRequestDto>> CorrectAsync(long user, long id, Func<CarDetails, CarDetails> change, string? reason = null) =>
            Requests(user).CorrectAsync(id, new CorrectCarRequest(Car(c => change(c with { DocumentNumber = null, Mobile = null })), "", reason));

        public async Task AgeAsync(long id, int minutes)
        {
            var p = await Db.ParkingRequests.SingleAsync(x => x.Id == id);
            p.ReceivedAt = p.ReceivedAt.AddMinutes(-minutes);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }
    }

    // ================= pure rules =================

    [Theory]
    [InlineData(DriverDocument.NationalId, "900000001", "900000001")]
    [InlineData(DriverDocument.NationalId, "٩٠٠ ٠٠٠-٠٠١", "900000001")]
    [InlineData(DriverDocument.NationalId, "90000000", "90000000")]
    [InlineData(DriverDocument.NationalId, "9000000", null)]
    [InlineData(DriverDocument.NationalId, "9000000011", null)]
    [InlineData(DriverDocument.NationalId, "X90000001", null)]
    [InlineData(DriverDocument.Passport, "x 1234567", "X1234567")]
    [InlineData(DriverDocument.Passport, "ABCDEF", null)]
    [InlineData(DriverDocument.Passport, "A12", null)]
    [InlineData(DriverDocument.Passport, "أ1234567", null)]
    [InlineData(DriverDocument.Passport, null, null)]
    public void A_document_number_is_read_by_its_kind(DriverDocument kind, string? typed, string? number) => Assert.Equal(number, ParkingRules.DocumentNumber(kind, typed));

    [Fact]
    public void A_request_is_editable_for_half_an_hour()
    {
        var at = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        Assert.True(ParkingRules.IsEditable(ParkingStatus.Parked, at, at.AddMinutes(30).AddTicks(-1)));
        Assert.False(ParkingRules.IsEditable(ParkingStatus.Parked, at, at.AddMinutes(30)));
        Assert.False(ParkingRules.IsEditable(ParkingStatus.Cancelled, at, at));
        Assert.Equal("0042", ParkingRules.KeyTag("PRK-2026-000042"));
    }

    // ================= taking a car in =================

    [Fact]
    public async Task A_car_is_taken_in_at_the_attendants_crossing_and_its_personal_numbers_stay_hidden()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync(c => c with { OtherReceiverName = "مستلم", OtherReceiverDocument = "900000002" });
        Assert.Equal($"PRK-{DateTime.UtcNow.Year}-000001", p.Number);
        Assert.Equal(("0001", "New", "موقع أ", "موقف أ"), (p.KeyTag, p.Status, p.SiteName, p.LotName));
        Assert.Equal(("••••0001", "••••0001", "••••0002"), (p.DocumentMasked, p.MobileMasked, p.OtherReceiverDocumentMasked));
        Assert.True(p.CanCorrect);
        Assert.False(p.CanCancel);

        var row = await y.Db.ParkingRequests.AsNoTracking().SingleAsync();
        Assert.DoesNotContain(Id, System.Text.Encoding.UTF8.GetString(row.DocumentNumberEnc));
        Assert.DoesNotContain(Id, Convert.ToHexString(row.DocumentHash));
        Assert.All(y.Audit.Entries, e => Assert.DoesNotContain(Id, e.New ?? ""));
        Assert.Equal(RequestEventKind.Received, (await y.Db.ParkingEvents.SingleAsync()).Kind);
    }

    [Fact]
    public async Task What_is_required_is_required()
    {
        var y = new Lots();
        async Task Refused(string because, Func<CarDetails, CarDetails> change) => Assert.Contains(because, (await y.TryReceiveAsync(change)).Error);
        await Refused("رقم الهوية 8 أو 9 أرقام", c => c with { DocumentNumber = "123" });
        await Refused("رقم الهوية 8 أو 9 أرقام", c => c with { DocumentNumber = null });
        await Refused("رقم الجواز", c => c with { DocumentKind = "Passport", DocumentNumber = "123" });
        await Refused("نوع الوثيقة", c => c with { DocumentKind = "7" });
        await Refused("اسم السائق", c => c with { DriverName = " " });
        await Refused("رقم السيارة", c => c with { PlateNumber = " - " });
        await Refused("رقم الجوال غير صالح", c => c with { Mobile = "12" });
        await Refused("رقم الجوال مطلوب", c => c with { Mobile = null });
        await Refused("نوع السيارة", c => c with { VehicleTypeId = 999 });
        await Refused("الموقف", c => c with { LotId = y.WestLot });   // another crossing's
        await Refused("موظف المصف", c => c with { ParkedByEmployeeId = WestSupervisor });
        await Refused("المستلم البديل", c => c with { OtherReceiverDocument = "900000002" });
        Assert.Empty(y.Db.ParkingRequests);
        Assert.True((await y.TryReceiveAsync(c => c with { DocumentKind = "Passport", DocumentNumber = Passport })).Succeeded);
    }

    [Fact]
    public async Task Nobody_takes_cars_in_without_a_crossing_and_the_administrator_never_does()
    {
        var y = new Lots();
        Assert.Equal(ParkingCommon.NoSite, (await y.TryReceiveAsync(user: Homeless)).Error);
        Assert.Equal(ParkingCommon.AdminRefusal, (await y.TryReceiveAsync(user: Admin)).Error);
        Assert.Null((await y.Intake(Homeless).DeskAsync()).SiteName);
        var desk = await y.Intake(Attendant).DeskAsync();
        Assert.Equal("موقف أ", Assert.Single(desk.Lots).Name);
        Assert.DoesNotContain(desk.Staff, e => e.Id == WestSupervisor);
    }

    [Fact]
    public async Task A_plate_already_in_the_car_park_warns_and_does_not_refuse()
    {
        var y = new Lots();
        var first = await y.ReceiveAsync();
        Assert.Empty(first.SamePlateNumbers);
        Assert.Equal(first.Number, await y.Intake(OtherAttendant).PresentAsync("91234"));
        var second = await y.ReceiveAsync(c => c with { PlateNumber = "٩ ١٢٣٤" }, OtherAttendant);
        Assert.Equal([first.Number], second.SamePlateNumbers);
        Assert.Equal([second.Number], (await y.Requests(Supervisor).GetAsync(first.Id)).Value!.Request.SamePlateNumbers);

        // A cancelled one was never a second car.
        Assert.Empty((await y.Requests(Supervisor).CancelAsync(second.Id, "تسجيل مكرر")).Value!.SamePlateNumbers);
        Assert.Empty((await y.Requests(Supervisor).GetAsync(first.Id)).Value!.Request.SamePlateNumbers);
        Assert.Equal(first.Number, await y.Intake(OtherAttendant).PresentAsync("91234"));
    }

    [Fact]
    public async Task The_same_plate_at_another_crossing_is_not_mentioned()
    {
        var y = new Lots();
        var here = await y.ReceiveAsync();
        var there = await y.ReceiveAsync(c => c with { PlateNumber = "5-5555" });
        var row = await y.Db.ParkingRequests.SingleAsync(x => x.Id == there.Id);
        (row.SiteId, row.PlateKey) = (West, "91234");
        await y.Db.SaveChangesAsync();
        Assert.Empty((await y.Requests(Supervisor).GetAsync(here.Id)).Value!.Request.SamePlateNumbers);
    }

    [Fact]
    public async Task A_form_sent_twice_is_one_car()
    {
        var y = new Lots();
        var key = Guid.NewGuid();
        var (one, two) = (await y.TryReceiveAsync(key: key), await y.TryReceiveAsync(key: key));
        Assert.Equal(one.Value!.Id, two.Value!.Id);
        Assert.Contains("ببيانات أخرى", (await y.TryReceiveAsync(c => c with { PlateNumber = "5-5555" }, key: key)).Error);
        Assert.Single(y.Db.ParkingRequests);
    }

    [Fact]
    public async Task A_full_car_park_warns_and_does_not_refuse()
    {
        var y = new Lots();
        await y.ReceiveAsync();
        var lot = Assert.Single((await y.Intake(Attendant).DeskAsync()).Lots);
        Assert.Equal((1, 1), (lot.Capacity, lot.Present));
        await y.ReceiveAsync(c => c with { PlateNumber = "5-5555" });
    }

    [Fact]
    public async Task A_known_driver_fills_the_form_and_keeps_the_mobile()
    {
        var y = new Lots();
        await y.ReceiveAsync();
        var known = (await y.Intake(OtherAttendant).DriverAsync(new DriverLookupRequest("NationalId", "٩٠٠٠٠٠٠٠١"))).Value!;
        Assert.Equal(("سائق تجريبي", "••••0001", "9-1234"), (known.DriverName, known.MobileMasked, known.PlateNumber));
        Assert.Null((await y.Intake(OtherAttendant).DriverAsync(new DriverLookupRequest("Passport", Id))).Value);   // the same digits on another document
        var again = await y.ReceiveAsync(c => c with { PlateNumber = "5-5555", Mobile = null });
        Assert.Equal("0590000001", (await y.Requests(Supervisor).RevealAsync(again.Id, "mobile")).Value!.Value);
    }

    // ================= correcting =================

    [Fact]
    public async Task Whoever_took_it_in_corrects_it_for_half_an_hour_then_only_the_supervisor_with_a_reason()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync();
        var ok = await y.CorrectAsync(Attendant, p.Id, c => c with { DriverName = "اسم آخر", Color = "أبيض" });
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal(ParkingCommon.NotFound, (await y.CorrectAsync(OtherAttendant, p.Id, c => c)).Error);   // a colleague's

        await y.AgeAsync(p.Id, 30);
        Assert.Equal(ParkingCommon.NotFound, (await y.CorrectAsync(Attendant, p.Id, c => c)).Error);
        Assert.Empty(await y.Intake(Attendant).MineAsync());
        Assert.Contains("سبب التعديل", (await y.CorrectAsync(Supervisor, p.Id, c => c with { Odometer = 5 })).Error);
        Assert.Equal(ParkingCommon.NotFound, (await y.CorrectAsync(WestSupervisor, p.Id, c => c, "سبب")).Error);
        Assert.Equal("موقف أ", Assert.Single((await y.Requests(Supervisor).OptionsAsync(p.Id)).Value!.Lots).Name);
        Assert.False((await y.Requests(WestSupervisor).OptionsAsync(p.Id)).Succeeded);
        Assert.True((await y.CorrectAsync(Supervisor, p.Id, c => c with { Odometer = 5 }, "قراءة ناقصة")).Succeeded);

        var detail = (await y.Requests(Supervisor).GetAsync(p.Id)).Value!;
        Assert.Equal(["Edited", "Edited", "Received"], detail.Events.Select(e => e.Kind));
        Assert.Equal(("مشرف أ", "قراءة ناقصة"), (detail.Events[0].ByName, detail.Events[0].Reason));
        Assert.Contains(new ChangeDto("odometer", null, "5"), detail.Events[0].Changes);
        Assert.Contains(new ChangeDto("driver", "سائق تجريبي", "اسم آخر"), detail.Events[1].Changes);
        Assert.Equal("Waiting", detail.Request.Status);
    }

    [Fact]
    public async Task A_corrected_document_is_masked_in_the_history_and_found_by_its_new_number()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync();
        Assert.True((await y.CorrectAsync(Attendant, p.Id, c => c with { DocumentNumber = "900000009" })).Succeeded);
        Assert.Equal([new ChangeDto("document", "••••0001", "••••0009")], (await y.Requests(Supervisor).GetAsync(p.Id)).Value!.Events[0].Changes);
        Assert.Empty((await y.Requests(Supervisor).ListAsync(new ParkingQuery(Search: Id))).Page.Items);
        Assert.Single((await y.Requests(Supervisor).ListAsync(new ParkingQuery(Search: "900000009"))).Page.Items);
        // Another kind of document needs its own number: the old one is not carried over.
        Assert.Contains("رقم الجواز", (await y.CorrectAsync(Attendant, p.Id, c => c with { DocumentKind = "Passport" })).Error);
    }

    [Fact]
    public async Task A_receiver_changed_without_a_document_does_not_keep_the_old_ones()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync(c => c with { OtherReceiverName = "مستلم", OtherReceiverDocument = "900000002" });
        Assert.Equal("••••0002", (await y.CorrectAsync(Attendant, p.Id, c => c with { OtherReceiverName = "مستلم" })).Value!.OtherReceiverDocumentMasked);
        Assert.Null((await y.CorrectAsync(Attendant, p.Id, c => c with { OtherReceiverName = "غيره" })).Value!.OtherReceiverDocumentMasked);
    }

    [Fact]
    public async Task A_plate_corrected_into_one_that_is_already_in_says_so()
    {
        var y = new Lots();
        var first = await y.ReceiveAsync();
        var second = await y.ReceiveAsync(c => c with { PlateNumber = "5-5555" });
        Assert.Equal([first.Number], (await y.CorrectAsync(Attendant, second.Id, c => c with { PlateNumber = "9 1234" })).Value!.SamePlateNumbers);
    }

    // ================= cancelling, photos, paper =================

    [Fact]
    public async Task The_supervisor_of_the_crossing_cancels_with_a_reason_and_it_is_final()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync();
        Assert.Contains("لمشرف المعبر", (await y.Requests(Attendant).CancelAsync(p.Id, "خطأ")).Error);
        Assert.Contains("لمشرف المعبر", (await y.Requests(Accountant).CancelAsync(p.Id, "خطأ")).Error);
        Assert.Equal(ParkingCommon.AdminRefusal, (await y.Requests(Admin).CancelAsync(p.Id, "خطأ")).Error);
        Assert.Equal(ParkingCommon.NotFound, (await y.Requests(WestSupervisor).CancelAsync(p.Id, "خطأ")).Error);
        Assert.Contains("سبب الإلغاء", (await y.Requests(Supervisor).CancelAsync(p.Id, " ")).Error);
        var done = (await y.Requests(Supervisor).CancelAsync(p.Id, "خطأ")).Value!;
        Assert.Equal(("Cancelled", "خطأ", "مشرف أ", false), (done.Status, done.CancelReason, done.CancelledByName, done.CanCorrect));
        Assert.Contains("مسبقاً", (await y.Requests(Supervisor).CancelAsync(p.Id, "خطأ")).Error);
        Assert.Contains("ملغى", (await y.CorrectAsync(Supervisor, p.Id, c => c, "سبب")).Error);
        Assert.Contains("ملغى", (await y.Requests(Supervisor).SlipAsync(p.Id)).Error);
        Assert.Single(y.Db.ParkingRequests);   // kept
    }

    [Fact]
    public async Task Photos_are_pictures_up_to_ten_and_only_the_supervisor_removes_one()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync();
        Assert.Contains("JPG", (await y.Requests(Attendant).AddPhotoAsync(p.Id, "%PDF-1"u8.ToArray())).Error);
        Assert.Contains("JPG", (await y.Requests(Attendant).AddPhotoAsync(p.Id, "<svg/>"u8.ToArray())).Error);
        Assert.Contains("مطلوبة", (await y.Requests(Attendant).AddPhotoAsync(p.Id, [])).Error);
        for (var i = 0; i < ParkingRules.MaxPhotos; i++) Assert.True((await y.Requests(Attendant).AddPhotoAsync(p.Id, Jpeg)).Succeeded);
        Assert.Contains("10 صور", (await y.Requests(Attendant).AddPhotoAsync(p.Id, Jpeg)).Error);

        var photo = (await y.Requests(Supervisor).GetAsync(p.Id)).Value!.Photos[0];
        Assert.Contains("لمشرف المعبر", (await y.Requests(Attendant).RemovePhotoAsync(p.Id, photo.Id, "سبب")).Error);
        Assert.Contains("سبب حذف", (await y.Requests(Supervisor).RemovePhotoAsync(p.Id, photo.Id, "")).Error);
        Assert.True((await y.Requests(Supervisor).RemovePhotoAsync(p.Id, photo.Id, "ليست السيارة")).Succeeded);
        Assert.Equal(9, (await y.Requests(Supervisor).GetAsync(p.Id)).Value!.Photos.Count);
        Assert.Equal("ليست السيارة", (await y.Db.ParkingPhotos.IgnoreQueryFilters().SingleAsync(x => x.IsDeleted)).RemoveReason);

        await y.AgeAsync(p.Id, 31);
        Assert.Equal(ParkingCommon.NotFound, (await y.Requests(Attendant).AddPhotoAsync(p.Id, Jpeg)).Error);
        Assert.False((await y.Requests(Attendant).OpenPhotoAsync(p.Id, photo.Id)).Succeeded);
    }

    [Fact]
    public async Task The_slip_prints_and_a_second_print_is_counted()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync(c => c with { Odometer = 1200 });
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString((await y.Requests(Attendant).SlipAsync(p.Id)).Value!.Content, 0, 4));
        Assert.True((await y.Requests(Supervisor).SlipAsync(p.Id)).Succeeded);
        Assert.Equal(2, await y.Db.ParkingEvents.CountAsync(e => e.Kind == RequestEventKind.Printed));
        Assert.Null((await y.Db.ParkingRequests.AsNoTracking().SingleAsync()).UpdatedAt);   // printing leaves the request as it was, so a form open on it still saves
        Assert.Equal(2, y.Audit.Entries.Count(e => e.Action == "Printed"));
    }

    // ================= who reads what =================

    [Fact]
    public async Task The_list_is_the_readers_crossing_and_the_accountants_every_crossing()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync();
        var old = await y.ReceiveAsync(c => c with { PlateNumber = "5-5555", DocumentKind = "Passport", DocumentNumber = Passport });
        await y.AgeAsync(old.Id, 45);
        var list = await y.Requests(Supervisor).ListAsync(new ParkingQuery());
        Assert.Equal(new ParkingCountsDto(1, 1, 0), list.Counts);
        Assert.Equal(2, (await y.Requests(Accountant).ListAsync(new ParkingQuery())).Page.TotalCount);
        Assert.Empty((await y.Requests(WestSupervisor).ListAsync(new ParkingQuery())).Page.Items);
        Assert.Empty((await y.Requests(Attendant).ListAsync(new ParkingQuery())).Page.Items);
        Assert.False((await y.Requests(Accountant).GetAsync(p.Id)).Value!.Request.CanCorrect);

        async Task<string> Found(string search, string? folder = null) =>
            string.Join(",", (await y.Requests(Supervisor).ListAsync(new ParkingQuery(folder, search))).Page.Items.Select(x => x.PlateNumber));
        Assert.Equal("5-5555", await Found("", "waiting"));
        Assert.Equal("9-1234", await Found("", "new"));
        Assert.Equal("9-1234", await Found(Id));
        Assert.Equal("5-5555", await Found("x1234567"));
        Assert.Equal("9-1234", await Found("9 1234"));
        Assert.Equal("5-5555", await Found(old.Number));
        Assert.Equal("", await Found("900000008"));
    }

    [Fact]
    public async Task Revealing_a_number_is_recorded_without_it()
    {
        var y = new Lots();
        var p = await y.ReceiveAsync();
        Assert.Equal(Id, (await y.Requests(Supervisor).RevealAsync(p.Id, "document")).Value!.Value);
        Assert.Contains(("SensitiveRevealed", "document"), y.Audit.Entries);
        Assert.False((await y.Requests(Supervisor).RevealAsync(p.Id, "receiver")).Succeeded);
        Assert.False((await y.Requests(WestSupervisor).RevealAsync(p.Id, "document")).Succeeded);
    }

    [Fact]
    public async Task Car_parks_get_a_capacity_and_types_a_unique_name()
    {
        var y = new Lots();
        Assert.Equal("موقف أ", Assert.Single(await y.Settings(Supervisor).LotsAsync()).Name);
        Assert.Equal(2, (await y.Settings(Accountant).LotsAsync()).Count);
        var place = (await y.Settings(Admin).LotsAsync())[0].LocationId;
        Assert.False((await y.Settings(Admin).SaveLotAsync(place, new SaveLotRequest(0, false))).Succeeded);
        Assert.False((await y.Settings(Admin).SaveLotAsync(999, new SaveLotRequest(5, false))).Succeeded);
        Assert.True((await y.Settings(Admin).SaveLotAsync(place, new SaveLotRequest(50, true))).Succeeded);
        Assert.Equal((50, true), (await y.Settings(Admin).LotsAsync()).Where(l => l.LocationId == place).Select(l => (l.Capacity!.Value, l.IsVip)).Single());
        Assert.Contains("موجود", (await y.Settings(Admin).SaveVehicleTypeAsync(null, new SaveVehicleTypeRequest(" خصوصي ", true))).Error);
        Assert.True((await y.Settings(Admin).SaveVehicleTypeAsync(y.Type, new SaveVehicleTypeRequest("خصوصي", false))).Succeeded);
        Assert.Contains("نوع السيارة", (await y.TryReceiveAsync()).Error);   // out of use
    }

    [Fact]
    public async Task Every_endpoint_declares_its_permission_and_refuses_without_it()
    {
        var endpoints = typeof(ParkingIntakeController).Assembly.GetTypes().Where(t => t.Namespace == typeof(ParkingIntakeController).Namespace && t.Name.EndsWith("Controller")
                && t != typeof(BookingGatewayController))   // no one signs in there: see The_website_enters_with_its_key_only
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)).ToList();
        Assert.Equal(33, endpoints.Count);
        var codes = PermissionCatalog.AllCodes.Where(c => c.StartsWith("Parking")).ToArray();
        await using var services = new ServiceCollection().AddLogging().AddAuthorization()
            .AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>().AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>().BuildServiceProvider();
        var (provider, authz) = (services.GetRequiredService<IAuthorizationPolicyProvider>(), services.GetRequiredService<IAuthorizationService>());
        ClaimsPrincipal With(params string[] rights) => new(new ClaimsIdentity(rights.Select(r => new Claim("permission", r)), "test"));
        foreach (var action in endpoints)
        {
            var name = action.GetCustomAttribute<HasPermissionAttribute>()?.Policy;
            Assert.True(name is not null, $"{action.DeclaringType!.Name}.{action.Name} has no permission");
            var code = name![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, codes);
            var policy = (await provider.GetPolicyAsync(name))!;
            Assert.False((await authz.AuthorizeAsync(With([.. codes.Where(c => c != code)]), null, policy)).Succeeded, $"{action.Name}: passed without {code}");
            Assert.True((await authz.AuthorizeAsync(With(code), null, policy)).Succeeded, $"{action.Name}: {code} refused");
        }
    }

    [Fact]
    public void Roles_keep_taking_in_and_cancelling_apart()
    {
        string[] Of(string role) => [.. PermissionCatalog.Resources.Where(r => r.Resource.StartsWith("Parking"))
            .SelectMany(r => r.Actions.Select(a => new Permission { Resource = r.Resource, Action = a }))
            .Where(PermissionCatalog.RoleDefaults.Single(r => r.Name == role).Pick).Select(p => $"{p.Resource}.{p.Action}").Order()];
        Assert.Equal(["ParkingBookings.View", "ParkingIntake.Create"], Of("Parking Attendant"));
        Assert.Equal(SupervisorRights.Order(), Of("Shift Supervisor"));
        Assert.Equal(["ParkingBookings.View", "ParkingLots.View", "ParkingReports.View", "ParkingRequests.View"], Of("Chief Accountant"));
        foreach (var role in new[] { "Manager", "Archive Manager", "Archive Officer", "Employee", "Supply Manager", "Warehouse Keeper", "Cashier", "Gate Officer" }) Assert.Empty(Of(role));
    }
}
