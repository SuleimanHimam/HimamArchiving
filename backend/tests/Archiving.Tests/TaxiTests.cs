using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Taxi;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Application.Features.Taxi;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Finance;
using Archiving.Domain.Taxi;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Security.Crypto;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Taxi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Archiving.Tests;

/// <summary>التكاسي والعمومي: the departure permit. Every price, name and plate is illustrative test data.</summary>
public sealed class TaxiTests
{
    private const long East = 1, West = 2, Unit = 10;
    private const long Yard = 21, OtherYard = 22, Gate = 23, WestGate = 24, Supervisor = 25, WestSupervisor = 26, Accountant = 27, Admin = 28;

    private static readonly string[] YardRights = ["TaxiPermits.Create", "FinShifts.Create"];
    private static readonly string[] GateRights = ["TaxiGate.Edit"];
    private static readonly string[] SupervisorRights = ["TaxiPermits.View", "TaxiPermits.Delete", "TaxiSensitive.View", "TaxiReports.View", "FinReceipts.View", "FinReceipts.Delete"];
    private static readonly string[] AccountantRights = ["TaxiPermits.View", "TaxiReports.View", "FinShifts.View"];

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
        public List<(string Action, string Entity, string? New)> Entries { get; } = [];
        public Task WriteAsync(string action, string entityType, long entityId, string? entityTitle = null, string? oldValues = null, string? newValues = null, CancellationToken ct = default)
        {
            Entries.Add((action, entityType, newValues));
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
    private sealed class Yards
    {
        public MutableCurrentUser User { get; } = new();
        public AppDbContext Db { get; }
        public RecordingAudit Audit { get; } = new();
        private readonly SensitiveDataProtector _protector = new(new FakeKms());

        public Yards()
        {
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableEntityInterceptor(User)).Options);
            Db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
            Db.OrgUnits.Add(new OrgUnit { Id = Unit, InstitutionId = 1, Name = "دائرة أ", Code = "U-A" });
            Db.Sites.AddRange(new Site { Id = East, Name = "موقع أ", Code = "E" }, new Site { Id = West, Name = "موقع ب", Code = "W" });
            foreach (var (id, name, site) in new[]
                { (Yard, "ساحة أ", East), (OtherYard, "ساحة ب", East), (Gate, "بوابة أ", East), (WestGate, "بوابة ب", West),
                  (Supervisor, "مشرف أ", East), (WestSupervisor, "مشرف ب", West), (Accountant, "محاسب", West), (Admin, "مدير", East) })
            {
                Db.Users.Add(new User { Id = id, FullName = name, Email = $"u{id}@test.invalid" });
                Db.Employees.Add(new Employee { EmployeeNumber = $"T-{id}", FullName = name, OrgUnitId = Unit, JobTitle = "تجريبي", UserId = id, SiteId = site });
            }
            Db.NumberingTemplates.AddRange(
                new NumberingTemplate { EntityType = FinanceCommon.ShiftNumbering, Pattern = "SH-{YYYY}-{SEQ:4}" },
                new NumberingTemplate { EntityType = FinanceCommon.ReceiptNumbering, Pattern = "RCT-{YYYY}-{SEQ:6}" });
            foreach (var (kind, amount) in new[] { (FeeKind.TaxiSevenSeat, 71m), (FeeKind.TaxiFourSeatOutside, 41m), (FeeKind.TaxiFourSeatInside, 31m) })
                Db.Tariffs.Add(new Tariff { Kind = kind, Amount = amount, FromDate = new DateOnly(2026, 1, 1) });   // no price for a bus
            Db.SaveChanges();
        }

        private static string[] RightsOf(long user) => user switch
        {
            Yard or OtherYard => YardRights,
            Gate or WestGate => GateRights,
            Supervisor or WestSupervisor => SupervisorRights,
            Accountant => AccountantRights,
            _ => [],
        };

        private Scope As(long user, string[]? rights = null)
        {
            User.UserId = user;
            return new Scope(user == Admin, rights ?? RightsOf(user));
        }

        private NumberingService Numbers => new(Db, new NoopAuditWriter());
        private CashDesk Till => new(Db, User, Audit, Numbers);

        public PermitDeskService Desk(long user) { var s = As(user); return new(Db, s, User, Audit, Till, _protector); }
        public GateService AtGate(long user) { var s = As(user); return new(Db, s, User, Audit); }
        public CashShiftService Shifts(long user) { var s = As(user); return new(Db, s, User, Audit, Numbers); }
        public ReceiptService Receipts(long user, string[]? rights = null)
        {
            var s = As(user, rights);
            return new(Db, s, User, Audit, Numbers, [new PermitReceiptSource(Db, User, Audit)]);
        }
        public PermitService Permits(long user, string[]? rights = null) { var r = Receipts(user, rights); return new(Db, As(user, rights), User, Audit, r, _protector); }
        public PermitReportService Reports(long user, string[]? rights = null) { var s = As(user, rights); return new(Db, s, User, Audit, _protector); }

        public async Task<long> OpenAsync(long user = Yard, long site = East, RevenueStream stream = RevenueStream.Taxi)
        {
            var r = await Shifts(user).OpenAsync(new OpenShiftRequest(stream.ToString(), site));
            Assert.True(r.Succeeded, r.Error);
            return r.Value!.Id;
        }

        public Task<Result<MyPermitDto>> TryIssueAsync(long user = Yard, Func<IssuePermitRequest, IssuePermitRequest>? change = null)
        {
            var r = new IssuePermitRequest(Guid.NewGuid(), "333", "سائق تجريبي", "9-1234", null, nameof(FeeKind.TaxiSevenSeat), 7, nameof(TaxiMovement.Internal), "Cash", null);
            return Desk(user).IssueAsync(change?.Invoke(r) ?? r);
        }

        public async Task<MyPermitDto> IssueAsync(long user = Yard, Func<IssuePermitRequest, IssuePermitRequest>? change = null)
        {
            var r = await TryIssueAsync(user, change);
            Assert.True(r.Succeeded, r.Error);
            return r.Value!;
        }

        public async Task AgeAsync(long permit, int days)
        {
            var p = await Db.DeparturePermits.SingleAsync(x => x.Id == permit);
            p.IssuedAt = p.IssuedAt.AddDays(-days);
            await Db.SaveChangesAsync();
        }
    }

    // ================= pure rules =================

    [Theory]
    [InlineData("9-1234-أ", "91234أ")]
    [InlineData(" 9 1234 أ ", "91234أ")]
    [InlineData("٩-١٢٣٤ أ", "91234أ")]
    [InlineData("rct-2026-000001", "RCT2026000001")]
    [InlineData(" - ", "")]
    [InlineData(null, "")]
    public void A_plate_is_the_same_however_it_is_typed(string? typed, string key) => Assert.Equal(key, Permits.PlateKey(typed));

    [Theory]
    [InlineData("0590-000 001", "0590000001")]
    [InlineData("+970 590000001", "+970590000001")]
    [InlineData("٠٥٩٠٠٠٠٠٠١", "0590000001")]
    [InlineData("12345", null)]
    [InlineData("0590x00001", null)]
    public void A_mobile_is_digits(string typed, string? mobile) => Assert.Equal(mobile, Permits.Mobile(typed));

    [Theory]
    [InlineData(FeeKind.TaxiSevenSeat, 1, true)]
    [InlineData(FeeKind.TaxiFourSeatInside, 10, true)]   // over its four seats: warned of on the screen, not refused
    [InlineData(FeeKind.TaxiSevenSeat, 11, false)]
    [InlineData(FeeKind.Bus, 45, true)]
    [InlineData(FeeKind.Bus, 0, false)]
    public void The_yard_enters_one_to_ten_passengers_and_a_bus_more(FeeKind kind, int count, bool valid) =>
        Assert.Equal(valid, Permits.IsPassengerCountValid(kind, count));

    // ================= the yard =================

    [Fact]
    public async Task No_permit_is_issued_without_an_open_taxi_shift()
    {
        var y = new Yards();
        Assert.Contains("وردية", (await y.TryIssueAsync()).Error);
        await y.OpenAsync(stream: RevenueStream.Parking);
        Assert.Contains("وردية", (await y.TryIssueAsync()).Error);   // a parking till takes no taxi money
        Assert.Null((await y.Desk(Yard).DeskAsync()).ShiftNumber);
        await y.OpenAsync();
        await y.IssueAsync();
        Assert.Contains("وردية", (await y.TryIssueAsync(OtherYard)).Error);   // nor is a colleague's shift theirs
        Assert.Contains("مدير النظام", (await y.TryIssueAsync(Admin)).Error);
    }

    [Fact]
    public async Task The_permit_carries_the_number_and_the_price_of_its_receipt_and_the_site_of_the_shift()
    {
        var y = new Yards();
        await y.OpenAsync(site: West);   // today the shift is at the other crossing, wherever the employee's record says
        var mine = await y.IssueAsync(change: r => r with { Kind = nameof(FeeKind.TaxiFourSeatInside), PassengerCount = 4 });
        var p = await y.Db.DeparturePermits.SingleAsync();
        var receipt = await y.Db.Receipts.SingleAsync();
        Assert.Equal((receipt.Number, receipt.Id, 31m, West), (p.Number, p.ReceiptId!.Value, p.Amount, p.SiteId));
        Assert.Equal((mine.Number, "taxi.permit", p.Id), (receipt.Number, receipt.SourceType, receipt.SourceId));
    }

    [Fact]
    public async Task The_same_form_sent_twice_is_charged_once()
    {
        var y = new Yards();
        await y.OpenAsync();
        var key = Guid.NewGuid();
        var first = await y.IssueAsync(change: r => r with { RequestKey = key });
        var again = await y.IssueAsync(change: r => r with { RequestKey = key });
        Assert.Equal(first.Id, again.Id);
        Assert.Equal(1, await y.Db.Receipts.CountAsync());
        // Changed after it had gone through: not the same permit, and not silently the old one either.
        Assert.Contains(first.Number, (await y.TryIssueAsync(change: r => r with { RequestKey = key, PlateNumber = "8-8888" })).Error);
        Assert.False((await y.TryIssueAsync(change: r => r with { RequestKey = Guid.Empty })).Succeeded);
    }

    [Fact]
    public async Task What_is_missing_or_impossible_is_refused()
    {
        var y = new Yards();
        await y.OpenAsync();
        async Task Refused(string about, Func<IssuePermitRequest, IssuePermitRequest> change) => Assert.Contains(about, (await y.TryIssueAsync(change: change)).Error);
        await Refused("البيرمت", r => r with { DriverPermitNumber = " " });
        await Refused("السائق", r => r with { DriverName = "" });
        await Refused("السيارة", r => r with { PlateNumber = "--" });
        await Refused("الجوال", r => r with { Mobile = "123" });
        await Refused("الركاب", r => r with { PassengerCount = 0 });
        await Refused("نوع المركبة", r => r with { Kind = nameof(FeeKind.PassengerReception) });   // out of scope until the Authority answers
        await Refused("نوع المركبة", r => r with { Kind = nameof(FeeKind.ParkingDay) });
        await Refused("نوع الحركة", r => r with { Movement = "9" });
        await Refused("الدفع", r => r with { Method = "Cheque" });
        Assert.Empty(await y.Db.DeparturePermits.ToListAsync());
        await Refused("تعرفة", r => r with { Kind = nameof(FeeKind.Bus), PassengerCount = 40 });   // no price was entered for a bus
        await Refused("موافقة", r => r with { Method = "Card", CardReference = "4111111111111111" });
        Assert.Empty(await y.Db.Receipts.ToListAsync());
    }

    [Fact]
    public async Task The_yard_is_never_told_what_it_collected()
    {
        var y = new Yards();
        await y.OpenAsync();
        var issued = await y.IssueAsync();
        Assert.DoesNotContain("71", JsonSerializer.Serialize(new { issued.Kind, issued.Status, issued.PassengerCount, issued.PlateNumber, issued.DriverName }));
        foreach (var type in new[] { typeof(MyPermitDto), typeof(KnownVehicleDto), typeof(GatePermitDto) })
            Assert.DoesNotContain(type.GetProperties(), p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?));
        // Their own permits are kept out of the list and the reports whatever else they may do.
        string[] everything = [.. YardRights, .. SupervisorRights, .. AccountantRights];
        Assert.Empty((await y.Permits(Yard, everything).ListAsync(new PermitQuery())).Page.Items);
        var sum = (await y.Reports(Yard, everything).SummaryAsync(new PermitReportQuery())).Value!;
        Assert.Equal((0, 0m, true), (sum.Count, sum.Amount, sum.OwnLeftOut));
    }

    [Fact]
    public async Task A_known_plate_offers_its_driver_and_tells_of_a_permit_still_waiting()
    {
        var y = new Yards();
        Assert.Null(await y.Desk(Yard).VehicleAsync("9-1234"));
        await y.OpenAsync();
        var p = await y.IssueAsync();
        var known = (await y.Desk(Yard).VehicleAsync("٩ ١٢٣٤"))!;
        Assert.Equal(("سائق تجريبي", "333", p.Number), (known.DriverName, known.DriverPermitNumber, known.WaitingNumber));
        Assert.True((await y.AtGate(Gate).ConfirmAsync(p.Id, new(7))).Succeeded);
        Assert.Null((await y.Desk(Yard).VehicleAsync("91234"))!.WaitingNumber);
        Assert.Null(await y.Desk(Yard).VehicleAsync("55"));
    }

    private static Func<IssuePermitRequest, IssuePermitRequest> On(string plate) => r => r with { PlateNumber = plate };

    [Fact]
    public async Task A_vehicle_with_a_paid_permit_gets_no_other_until_it_leaves_or_the_permit_is_cancelled()
    {
        var y = new Yards();
        await y.OpenAsync();
        await y.OpenAsync(OtherYard);
        var first = await y.IssueAsync();
        var refused = await y.TryIssueAsync(OtherYard, r => r with { PlateNumber = "٩ ١٢٣٤" });   // another yard, typed otherwise
        Assert.Equal(TaxiCommon.WaitingRefusal(first.Number), refused.Error);
        Assert.Equal((1, 1), (await y.Db.DeparturePermits.CountAsync(), await y.Db.Receipts.CountAsync()));   // nothing collected

        Assert.True((await y.Permits(Supervisor).CancelAsync(first.Id, "سبب")).Succeeded);
        var second = await y.IssueAsync();
        Assert.False((await y.TryIssueAsync()).Succeeded);
        Assert.True((await y.AtGate(Gate).ConfirmAsync(second.Id, new(7))).Succeeded);
        await y.IssueAsync();
    }

    [Fact]
    public async Task The_same_vehicle_at_another_crossing_is_not_held_by_it()
    {
        var y = new Yards();
        await y.OpenAsync();
        await y.OpenAsync(OtherYard, West);
        await y.IssueAsync();
        await y.IssueAsync(OtherYard);
    }

    [Fact]
    public async Task The_mobile_is_stored_encrypted_shown_masked_and_revealed_on_the_record()
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync(change: r => r with { Mobile = "0590 000 123" });
        var stored = (await y.Db.DeparturePermits.SingleAsync()).MobileEnc!;
        Assert.DoesNotContain("0590000123", System.Text.Encoding.UTF8.GetString(stored));
        Assert.Equal("••••0123", Assert.Single((await y.Permits(Supervisor).ListAsync(new PermitQuery())).Page.Items).MobileMasked);
        Assert.Equal("0590000123", (await y.Permits(Supervisor).RevealMobileAsync(p.Id)).Value!.Value);
        Assert.Single(y.Audit.Entries, e => e.Action == "SensitiveRevealed");
        Assert.DoesNotContain(y.Audit.Entries, e => e.New?.Contains("0590000123") == true);
        Assert.False((await y.Permits(WestSupervisor).RevealMobileAsync(p.Id)).Succeeded);
    }

    [Fact]
    public async Task Only_its_issuer_prints_it_and_the_second_print_is_a_copy()
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync();
        var file = (await y.Desk(Yard).TicketAsync(p.Id)).Value!;
        Assert.Equal("application/pdf", FileSignatureOf(file.Content));
        Assert.True((await y.Desk(Yard).TicketAsync(p.Id)).Succeeded);
        Assert.Equal(2, (await y.Db.DeparturePermits.SingleAsync()).PrintCount);
        Assert.Equal(2, y.Audit.Entries.Count(e => e is { Action: "Printed", Entity: "DeparturePermit" }));
        Assert.False((await y.Desk(OtherYard).TicketAsync(p.Id)).Succeeded);
        Assert.True((await y.Permits(Supervisor).CancelAsync(p.Id, "خطأ")).Succeeded);
        Assert.Contains("ملغى", (await y.Desk(Yard).TicketAsync(p.Id)).Error);
    }

    private static string? FileSignatureOf(byte[] content) => Infrastructure.Storage.FileSignature.PdfOrImage(content);

    // ================= the gate =================

    [Fact]
    public async Task The_gate_lets_a_vehicle_out_once()
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync();
        Assert.False((await y.AtGate(Gate).ConfirmAsync(p.Id, new(-1))).Succeeded);
        var done = (await y.AtGate(Gate).ConfirmAsync(p.Id, new(5))).Value!;   // fewer than the seven on the paper: recorded, not refused
        Assert.Equal(("Departed", 7, 5), (done.Status, done.PassengerCount, done.GatePassengerCount!.Value));
        Assert.Contains("مرة أخرى", (await y.AtGate(Gate).ConfirmAsync(p.Id, new(5))).Error);
        Assert.Contains("مرة أخرى", Assert.Single((await y.AtGate(Gate).FindAsync(p.Number)).Value!).Refusal);
        Assert.Empty((await y.AtGate(Gate).FindAsync(null)).Value!);
    }

    [Fact]
    public async Task Whoever_issued_it_does_not_confirm_it_and_neither_does_another_site_or_the_administrator()
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync();
        Assert.Contains("موظف آخر", (await y.AtGate(Yard).ConfirmAsync(p.Id, new(7))).Error);
        Assert.Equal(TaxiCommon.NotFound, (await y.AtGate(WestGate).ConfirmAsync(p.Id, new(7))).Error);
        Assert.Empty((await y.AtGate(WestGate).FindAsync(p.Number)).Value!);
        Assert.Equal(TaxiCommon.AdminRefusal, (await y.AtGate(Admin).ConfirmAsync(p.Id, new(7))).Error);
        Assert.Equal(PermitStatus.Issued, (await y.Db.DeparturePermits.SingleAsync()).Status);
    }

    [Fact]
    public async Task The_gate_finds_a_permit_by_its_number_its_last_digits_or_the_plate()
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync();
        await y.IssueAsync(change: r => r with { PlateNumber = "7-7777" });
        foreach (var typed in new[] { p.Number, p.Number.ToLowerInvariant(), "1", "٠٠٠٠٠١", "91234", "9-1234" })
            Assert.Equal(p.Id, Assert.Single((await y.AtGate(Gate).FindAsync(typed)).Value!).Id);
        Assert.Empty((await y.AtGate(Gate).FindAsync("9-12")).Value!);
        Assert.Equal(2, (await y.AtGate(Gate).FindAsync("  ")).Value!.Count);
    }

    // ================= cancelling =================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelling_the_permit_and_voiding_its_receipt_are_one_act(bool fromTheReceipts)
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync();
        var receipt = (await y.Db.Receipts.SingleAsync()).Id;
        var error = fromTheReceipts ? (await y.Receipts(Supervisor).VoidAsync(receipt, "نوع خاطئ")).Error : (await y.Permits(Supervisor).CancelAsync(p.Id, "نوع خاطئ")).Error;
        Assert.Null(error);
        var after = await y.Db.DeparturePermits.AsNoTracking().SingleAsync();
        Assert.Equal((PermitStatus.Cancelled, "نوع خاطئ", Supervisor), (after.Status, after.CancelReason, after.CancelledBy!.Value));
        Assert.Equal(0, await y.Db.Receipts.SumAsync(r => r.Amount));
        Assert.Contains("ملغى", (await y.AtGate(Gate).ConfirmAsync(p.Id, new(7))).Error);
        Assert.Contains("مسبقاً", (await y.Permits(Supervisor).CancelAsync(p.Id, "مرة ثانية")).Error);
    }

    [Fact]
    public async Task A_vehicle_that_left_is_neither_cancelled_nor_refunded()
    {
        var y = new Yards();
        await y.OpenAsync();
        var p = await y.IssueAsync();
        Assert.True(Assert.Single((await y.Receipts(Supervisor).ListAsync(new ReceiptQuery())).Items).CanVoid);
        await y.AtGate(Gate).ConfirmAsync(p.Id, new(7));
        Assert.False(Assert.Single((await y.Receipts(Supervisor).ListAsync(new ReceiptQuery())).Items).CanVoid);   // no button to be refused by
        Assert.Equal(TaxiCommon.DepartedRefusal, (await y.Permits(Supervisor).CancelAsync(p.Id, "سبب")).Error);
        Assert.Equal(TaxiCommon.DepartedRefusal, (await y.Receipts(Supervisor).VoidAsync((await y.Db.Receipts.SingleAsync()).Id, "سبب")).Error);
        Assert.False((await y.Db.Receipts.AsNoTracking().SingleAsync()).IsVoided);
    }

    [Fact]
    public async Task Only_that_sites_supervisor_cancels_with_a_reason_and_while_the_shift_collects()
    {
        var y = new Yards();
        var shift = await y.OpenAsync();
        var p = await y.IssueAsync();
        Assert.Contains("سبب", (await y.Permits(Supervisor).CancelAsync(p.Id, " ")).Error);
        Assert.Equal(TaxiCommon.NotFound, (await y.Permits(WestSupervisor).CancelAsync(p.Id, "سبب")).Error);
        Assert.Equal(TaxiCommon.NotFound, (await y.Permits(Yard, SupervisorRights).CancelAsync(p.Id, "سبب")).Error);   // their own
        Assert.Equal(TaxiCommon.AdminRefusal, (await y.Permits(Admin).CancelAsync(p.Id, "سبب")).Error);
        Assert.True(Assert.Single((await y.Permits(Supervisor).ListAsync(new PermitQuery())).Page.Items).CanCancel);
        Assert.False(Assert.Single((await y.Permits(Accountant).ListAsync(new PermitQuery())).Page.Items).CanCancel);
        await y.Shifts(Yard).CloseAsync(shift);
        Assert.False(Assert.Single((await y.Permits(Supervisor).ListAsync(new PermitQuery())).Page.Items).CanCancel);
        Assert.Contains("أُغلقت", (await y.Permits(Supervisor).CancelAsync(p.Id, "سبب")).Error);
        Assert.Equal(PermitStatus.Issued, (await y.Db.DeparturePermits.AsNoTracking().SingleAsync()).Status);
        Assert.True((await y.AtGate(Gate).ConfirmAsync(p.Id, new(7))).Succeeded);   // it was paid, so it still leaves
    }

    // ================= the list and the reports =================

    [Fact]
    public async Task The_list_counts_its_folders_and_finds_whatever_the_spelling()
    {
        var y = new Yards();
        await y.OpenAsync();
        var waiting = await y.IssueAsync(change: r => r with { DriverName = "أحمد التجريبي", PlateNumber = "1-1111" });
        var late = await y.IssueAsync(change: On("2-2222"));
        var gone = await y.IssueAsync(change: On("3-3333"));
        var wrong = await y.IssueAsync(change: On("4-4444"));
        await y.AgeAsync(late.Id, 2);
        await y.AtGate(Gate).ConfirmAsync(gone.Id, new(7));
        await y.Permits(Supervisor).CancelAsync(wrong.Id, "سبب");

        async Task<long[]> In(string? folder = null, string? search = null) =>
            [.. (await y.Permits(Supervisor).ListAsync(new PermitQuery(folder, search))).Page.Items.Select(p => p.Id)];
        Assert.Equal(new PermitCountsDto(2, 1, 1, 1), (await y.Permits(Supervisor).ListAsync(new PermitQuery("late"))).Counts);
        Assert.Equal([late.Id, waiting.Id], await In("issued"));
        Assert.Equal([late.Id], await In("late"));
        Assert.Equal([gone.Id], await In("departed"));
        Assert.Equal([wrong.Id], await In("cancelled"));
        Assert.Equal([waiting.Id], await In(search: "احمد"));
        Assert.Equal([waiting.Id], await In(search: "11111"));
        Assert.Equal([gone.Id], await In(search: gone.Number));
        Assert.Empty((await y.Permits(WestSupervisor).ListAsync(new PermitQuery())).Page.Items);
        Assert.Equal(4, (await y.Permits(Accountant).ListAsync(new PermitQuery())).Page.TotalCount);   // every site, though they sit at the other one
    }

    [Fact]
    public async Task The_reports_add_up_without_the_cancelled_and_name_what_the_gate_saw_differently()
    {
        var y = new Yards();
        await y.OpenAsync();
        var late = await y.IssueAsync();
        var fewer = await y.IssueAsync(change: r => r with { PlateNumber = "2-2222", Kind = nameof(FeeKind.TaxiFourSeatOutside), PassengerCount = 4, Movement = nameof(TaxiMovement.Private) });
        var same = await y.IssueAsync(change: On("3-3333"));
        var wrong = await y.IssueAsync(change: On("4-4444"));
        await y.AgeAsync(late.Id, 1);
        await y.AtGate(Gate).ConfirmAsync(fewer.Id, new(3));
        await y.AtGate(Gate).ConfirmAsync(same.Id, new(7));
        await y.Permits(Supervisor).CancelAsync(wrong.Id, "نوع خاطئ");

        var today = Infrastructure.Services.Hr.HrCommon.TodayLocal();
        var period = new PermitReportQuery(today.AddDays(-5), today);
        var sum = (await y.Reports(Accountant).SummaryAsync(period)).Value!;
        Assert.Equal((3, 183m, false), (sum.Count, sum.Amount, sum.OwnLeftOut));
        Assert.Equal([new("Issued", 1, 71), new("Departed", 2, 112), new("Cancelled", 1, 0)], sum.ByStatus);
        Assert.Equal([new("TaxiSevenSeat", 2, 142), new("TaxiFourSeatOutside", 1, 41)], sum.ByKind);
        Assert.Equal([new("Internal", 2, 142), new("Private", 1, 41)], sum.ByMovement);
        Assert.Equal(2, sum.ByDay.Count);

        var issues = (await y.Reports(Supervisor).GateIssuesAsync(period)).Value!;
        Assert.Equal([("Cancelled", wrong.Id), ("Passengers", fewer.Id), ("NotLeft", late.Id)], issues.Select(i => (i.Issue, i.Permit.Id)));
        Assert.Equal(4, (await y.Reports(Accountant).TicketsAsync(period)).Value!.TotalCount);
        Assert.Equal(0, (await y.Reports(WestSupervisor).TicketsAsync(period)).Value!.TotalCount);

        foreach (var report in new[] { "tickets", "summary", "gate" })
        {
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString((await y.Reports(Accountant).FileAsync(report, period)).Value!.Content, 0, 4));
            var xlsx = (await y.Reports(Accountant).FileAsync(report, period with { Format = "xlsx" })).Value!;
            Assert.NotEmpty(XlsxReader.Read(new MemoryStream(xlsx.Content))!);
        }
        Assert.Equal(6, y.Audit.Entries.Count(e => e.Entity == "TaxiReport"));
        Assert.False((await y.Reports(Accountant).FileAsync("payroll", period)).Succeeded);
        Assert.False((await y.Reports(Accountant).SummaryAsync(new(today, today.AddDays(-1)))).Succeeded);
        Assert.Contains("سنة", (await y.Reports(Accountant).SummaryAsync(new(today.AddDays(-400), today))).Error);
    }

    // ================= endpoints & roles =================

    private static readonly Type[] Controllers = [typeof(TaxiDeskController), typeof(TaxiGateController), typeof(TaxiPermitsController), typeof(TaxiReportsController)];

    [Fact]
    public async Task Every_endpoint_names_a_taxi_permission_and_refuses_whoever_lacks_it()
    {
        var services = new ServiceCollection().AddLogging().AddAuthorization()
            .AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>()
            .AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>().BuildServiceProvider();
        var (authz, provider) = (services.GetRequiredService<IAuthorizationService>(), services.GetRequiredService<IAuthorizationPolicyProvider>());
        static ClaimsPrincipal With(params string[] codes) => new(new ClaimsIdentity(codes.Select(c => new Claim("permission", c)), "test"));
        var taxi = PermissionCatalog.AllCodes.Where(c => c.StartsWith("Taxi")).ToArray();
        var endpoints = Controllers.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)).ToList();

        Assert.Equal(14, endpoints.Count);
        foreach (var action in endpoints)
        {
            var name = action.GetCustomAttribute<HasPermissionAttribute>()?.Policy;
            Assert.True(name is not null, $"{action.DeclaringType!.Name}.{action.Name} has no permission");
            var code = name![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, taxi);
            var verb = action.GetCustomAttributes<HttpMethodAttribute>().Single().HttpMethods.Single();
            if (verb != "GET" && code != "TaxiSensitive.View") Assert.False(code.EndsWith(".View"), $"{action.Name} writes with a View permission");
            var policy = (await provider.GetPolicyAsync(name))!;
            Assert.False((await authz.AuthorizeAsync(With([.. taxi.Where(c => c != code)]), null, policy)).Succeeded, $"{action.Name}: passed without {code}");
            Assert.True((await authz.AuthorizeAsync(With(code), null, policy)).Succeeded, $"{action.Name}: {code} refused");
        }
    }

    [Fact]
    public void Roles_keep_issuing_confirming_and_cancelling_apart()
    {
        string[] Of(string role) => [.. PermissionCatalog.Resources.Where(r => r.Resource.StartsWith("Taxi"))
            .SelectMany(r => r.Actions.Select(a => new Permission { Resource = r.Resource, Action = a }))
            .Where(PermissionCatalog.RoleDefaults.Single(r => r.Name == role).Pick).Select(p => $"{p.Resource}.{p.Action}").Order()];
        Assert.Equal(["TaxiPermits.Create"], Of("Cashier"));
        Assert.Equal(["TaxiGate.Edit"], Of("Gate Officer"));
        Assert.Equal(["TaxiPermits.Delete", "TaxiPermits.View", "TaxiReports.View", "TaxiSensitive.View"], Of("Shift Supervisor"));
        Assert.Equal(["TaxiPermits.View", "TaxiReports.View"], Of("Chief Accountant"));
        foreach (var role in new[] { "Manager", "Archive Manager", "Archive Officer", "Employee", "Supply Manager", "Warehouse Keeper" }) Assert.Empty(Of(role));
    }
}
