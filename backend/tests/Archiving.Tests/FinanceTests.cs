using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Finance;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Finance;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Finance;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Finance;
using Archiving.Infrastructure.Services.Hr;
using Archiving.Infrastructure.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Archiving.Tests;

/// <summary>الصندوق المشترك. Every price, name and figure is illustrative test data.</summary>
public sealed class FinanceTests
{
    private const long East = 1, West = 2, Unit = 10;
    /// <summary>Logins. The two cashiers work at the east site, the supervisor too; the second supervisor at the west one.</summary>
    private const long Cashier = 21, OtherCashier = 22, Supervisor = 23, WestSupervisor = 24, Accountant = 25, SecondAccountant = 26, Admin = 27, NoEmployee = 28;

    private static readonly string[] CashierRights = ["FinShifts.Create", "FinDeposits.View", "FinDeposits.Create"];
    private static readonly string[] SupervisorRights = ["FinReceipts.View", "FinReceipts.Delete"];
    private static readonly string[] AccountantRights = ["FinShifts.View", "FinShifts.Approve", "FinDeposits.View", "FinDeposits.Approve", "FinReceipts.View", "FinTariffs.View", "FinTariffs.Edit"];

    private sealed class Scope(bool admin, string[] rights) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(admin || rights.Contains(code));
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(Unit);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([Unit]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    /// <summary>One database, entered as different people.</summary>
    private sealed class Desk
    {
        public MutableCurrentUser User { get; } = new();
        public AppDbContext Db { get; }
        private long _source = 1000;

        public Desk()
        {
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableEntityInterceptor(User)).Options);
            Db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
            Db.OrgUnits.Add(new OrgUnit { Id = Unit, InstitutionId = 1, Name = "دائرة أ", Code = "U-A" });
            Db.Sites.AddRange(new Site { Id = East, Name = "موقع أ", Code = "E" }, new Site { Id = West, Name = "موقع ب", Code = "W" });
            foreach (var (id, name, site) in new[]
                { (Cashier, "أمين أ", East), (OtherCashier, "أمين ب", East), (Supervisor, "مشرف أ", East), (WestSupervisor, "مشرف ب", West),
                  (Accountant, "محاسب أ", East), (SecondAccountant, "محاسب ب", East), (Admin, "مدير", East) })
            {
                Db.Users.Add(new User { Id = id, FullName = name, Email = $"u{id}@test.invalid" });
                Db.Employees.Add(new Employee { EmployeeNumber = $"T-{id}", FullName = name, OrgUnitId = Unit, JobTitle = "تجريبي", UserId = id, SiteId = site });
            }
            Db.Users.Add(new User { Id = NoEmployee, FullName = "حساب بلا موظف", Email = "n@test.invalid" });
            Db.NumberingTemplates.AddRange(
                new NumberingTemplate { EntityType = FinanceCommon.ShiftNumbering, Pattern = "SH-{YYYY}-{SEQ:4}" },
                new NumberingTemplate { EntityType = FinanceCommon.ReceiptNumbering, Pattern = "RCT-{YYYY}-{SEQ:6}" },
                new NumberingTemplate { EntityType = FinanceCommon.DepositNumbering, Pattern = "DEP-{YYYY}-{SEQ:5}" });
            var approves = new Permission { Resource = "FinShifts", Action = PermissionAction.Approve, Code = FinanceCommon.ApprovesShifts };
            Db.Roles.Add(new Role { Id = 50, Name = "Chief Accountant", RolePermissions = { new RolePermission { Permission = approves } } });
            Db.UserRoles.AddRange(new UserRole { UserId = Accountant, RoleId = 50 }, new UserRole { UserId = SecondAccountant, RoleId = 50 });
            foreach (var (kind, amount) in new[]
                { (FeeKind.ParkingDay, 20m), (FeeKind.ParkingViolationDay, 30m), (FeeKind.TaxiSevenSeat, 70m), (FeeKind.TaxiFourSeatOutside, 41m),
                  (FeeKind.TaxiFourSeatInside, 40m), (FeeKind.Bus, 90m), (FeeKind.PassengerReception, 12m) })
                Db.Tariffs.Add(new Tariff { Kind = kind, Amount = amount, FromDate = new DateOnly(2026, 1, 1) });
            Db.SaveChanges();
        }

        private static string[] RightsOf(long user) => user switch
        {
            Cashier or OtherCashier => CashierRights,
            Supervisor or WestSupervisor => SupervisorRights,
            Accountant or SecondAccountant => AccountantRights,
            _ => [],
        };

        private (IAccessScope Scope, NoopAuditWriter Audit, NumberingService Numbers) As(long user, string[]? rights)
        {
            User.UserId = user;
            return (new Scope(user == Admin, rights ?? RightsOf(user)), new NoopAuditWriter(), new NumberingService(Db, new NoopAuditWriter()));
        }

        public CashShiftService Shifts(long user, string[]? rights = null) { var (s, a, n) = As(user, rights); return new(Db, s, User, a, n); }
        public CashDesk Till(long user) { var (_, a, n) = As(user, null); return new(Db, User, a, n); }
        public ReceiptService Receipts(long user, string[]? rights = null) { var (s, a, n) = As(user, rights); return new(Db, s, User, a, n, []); }
        public BankDepositService Deposits(long user, string[]? rights = null) { var (s, a, n) = As(user, rights); return new(Db, s, User, a, n, new NoopFileStorage()); }
        public TariffService Tariffs() => new(Db, new NoopAuditWriter());

        public async Task<MyShiftDto> OpenAsync(long user = Cashier, RevenueStream stream = RevenueStream.Parking, long site = East)
        {
            var r = await Shifts(user).OpenAsync(new OpenShiftRequest(stream.ToString(), site));
            Assert.True(r.Succeeded, r.Error);
            return r.Value!;
        }

        public Task<Result<CollectedDto>> CollectAsync(long user = Cashier, FeeKind kind = FeeKind.ParkingDay, int quantity = 1,
            PaymentMethod method = PaymentMethod.Cash, long? source = null, string? card = null) =>
            Till(user).CollectAsync(new CollectRequest(kind.ToString(), quantity, HrCommon.TodayLocal(), method.ToString(), "test.request",
                source ?? ++_source, $"{source ?? _source}", card));

        public async Task<MyShiftDto> CountedAsync(decimal counted, long user = Cashier, params int[] days)
        {
            var shift = await OpenAsync(user);
            foreach (var d in days) Assert.True((await CollectAsync(user, quantity: d)).Succeeded);
            Assert.True((await Shifts(user).CloseAsync(shift.Id)).Succeeded);
            var r = await Shifts(user).CountAsync(shift.Id, new CountCashRequest(counted, null));
            Assert.True(r.Succeeded, r.Error);
            return r.Value!;
        }

        public async Task<long> ReconciledAsync(decimal counted, long user = Cashier, params int[] days)
        {
            var shift = await CountedAsync(counted, user, days);
            var r = await Shifts(Accountant).ApproveAsync(shift.Id, new ApproveShiftRequest("تفسير تجريبي"));
            Assert.True(r.Succeeded, r.Error);
            return shift.Id;
        }
    }

    private static readonly byte[] Pdf = "%PDF-1.7 test"u8.ToArray();

    // ================= pure rules =================

    [Fact]
    public void The_price_in_force_is_the_latest_that_had_started()
    {
        Tariff T(decimal amount, int month, FeeKind kind = FeeKind.ParkingDay) => new() { Kind = kind, Amount = amount, FromDate = new DateOnly(2026, month, 1) };
        Tariff[] all = [T(15, 1), T(20, 6), T(25, 12), T(10, 3, FeeKind.Bus)];
        Assert.Equal(15, Fees.InForce(all, FeeKind.ParkingDay, new DateOnly(2026, 5, 31))!.Amount);
        Assert.Equal(20, Fees.InForce(all, FeeKind.ParkingDay, new DateOnly(2026, 6, 1))!.Amount);
        Assert.Equal(20, Fees.InForce(all, FeeKind.ParkingDay, new DateOnly(2026, 11, 30))!.Amount);
        Assert.Null(Fees.InForce(all, FeeKind.ParkingDay, new DateOnly(2025, 12, 31)));
        Assert.Null(Fees.InForce(all, FeeKind.PassengerReception, new DateOnly(2026, 6, 1)));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(12.5, true)]
    [InlineData(12.55, true)]
    [InlineData(12.555, false)]
    [InlineData(-1, false)]
    [InlineData(10_000_001, false)]
    public void An_entered_amount_is_not_negative_and_has_two_decimals_at_most(double amount, bool valid) =>
        Assert.Equal(valid, Cash.IsValid((decimal)amount));

    [Fact]
    public void Every_fee_belongs_to_one_system()
    {
        FeeKind[] parking = [FeeKind.ParkingDay, FeeKind.ParkingViolationDay];
        Assert.All(Enum.GetValues<FeeKind>(), k => Assert.Equal(parking.Contains(k) ? RevenueStream.Parking : RevenueStream.Taxi, Fees.StreamOf(k)));
    }

    [Fact]
    public void Only_the_four_departure_tickets_stand_in_for_one_another()
    {
        FeeKind[] departures = [FeeKind.TaxiSevenSeat, FeeKind.TaxiFourSeatOutside, FeeKind.TaxiFourSeatInside, FeeKind.Bus];
        Assert.All(Enum.GetValues<FeeKind>(), k => Assert.Equal(departures.Contains(k) ? departures : [k], Fees.AlternativesOf(k)));
    }

    [Fact]
    public void A_file_is_what_its_first_bytes_say()
    {
        Assert.Equal("application/pdf", FileSignature.PdfOrImage(Pdf));
        Assert.Equal("image/png", FileSignature.PdfOrImage([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1]));
        Assert.Equal("image/jpeg", FileSignature.PdfOrImage([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Null(FileSignature.PdfOrImage("<html><script>"u8));
        Assert.Null(FileSignature.PdfOrImage([]));
    }

    // ================= collecting =================

    [Fact]
    public async Task Nothing_is_collected_without_an_open_shift_of_the_same_system()
    {
        var d = new Desk();
        Assert.Contains("افتح وردية", (await d.CollectAsync()).Error);
        await d.OpenAsync(stream: RevenueStream.Taxi);
        Assert.Contains("افتح وردية", (await d.CollectAsync(kind: FeeKind.ParkingDay)).Error);   // a taxi shift takes no parking money
        Assert.True((await d.CollectAsync(kind: FeeKind.TaxiFourSeatInside)).Succeeded);
        Assert.Contains("افتح وردية", (await d.CollectAsync(OtherCashier, FeeKind.TaxiFourSeatInside)).Error);   // nor does a colleague's
    }

    [Fact]
    public async Task The_server_prices_the_receipt_and_numbers_it()
    {
        var d = new Desk();
        await d.OpenAsync();
        var r = (await d.CollectAsync(quantity: 3)).Value!;
        Assert.Equal((20m, 60m), (r.UnitAmount, r.Amount));
        Assert.Equal($"RCT-{DateTime.UtcNow.Year}-000001", r.Number);
        Assert.Equal($"RCT-{DateTime.UtcNow.Year}-000002", (await d.CollectAsync()).Value!.Number);
    }

    [Fact]
    public async Task The_same_request_is_paid_once_until_its_receipt_is_voided()
    {
        var d = new Desk();
        await d.OpenAsync();
        var first = (await d.CollectAsync(source: 7)).Value!;
        Assert.Contains("مسبقاً", (await d.CollectAsync(source: 7)).Error);
        Assert.True((await d.Receipts(Supervisor).VoidAsync(first.ReceiptId, "خطأ في الأيام")).Succeeded);
        Assert.True((await d.CollectAsync(source: 7, quantity: 2)).Succeeded);
    }

    [Fact]
    public async Task Each_public_vehicle_pays_its_own_price_and_a_permit_is_charged_as_one_of_them_only()
    {
        var d = new Desk();
        await d.OpenAsync(stream: RevenueStream.Taxi);
        foreach (var (kind, price) in new[]
            { (FeeKind.TaxiSevenSeat, 70m), (FeeKind.TaxiFourSeatOutside, 41m), (FeeKind.TaxiFourSeatInside, 40m), (FeeKind.Bus, 90m) })
            Assert.Equal(price, (await d.CollectAsync(kind: kind)).Value!.Amount);

        var wrong = (await d.CollectAsync(kind: FeeKind.TaxiFourSeatInside, source: 7)).Value!;
        foreach (var other in new[] { FeeKind.TaxiFourSeatInside, FeeKind.TaxiFourSeatOutside, FeeKind.TaxiSevenSeat, FeeKind.Bus })
            Assert.Contains("مسبقاً", (await d.CollectAsync(kind: other, source: 7)).Error);
        // Charged as the wrong kind: voided, then charged as the right one.
        Assert.True((await d.Receipts(Supervisor).VoidAsync(wrong.ReceiptId, "الوجهة خارجية")).Succeeded);
        Assert.Equal(41, (await d.CollectAsync(kind: FeeKind.TaxiFourSeatOutside, source: 7)).Value!.Amount);
    }

    [Fact]
    public async Task A_parked_car_may_owe_both_its_days_and_a_violation()
    {
        var d = new Desk();
        await d.OpenAsync();
        Assert.True((await d.CollectAsync(kind: FeeKind.ParkingDay, source: 8)).Succeeded);
        Assert.True((await d.CollectAsync(kind: FeeKind.ParkingViolationDay, source: 8)).Succeeded);
    }

    [Fact]
    public async Task A_fee_without_a_price_or_with_a_bad_request_is_refused()
    {
        var d = new Desk();
        await d.OpenAsync();
        d.Db.Tariffs.RemoveRange(d.Db.Tariffs.Where(t => t.Kind == FeeKind.ParkingViolationDay));
        await d.Db.SaveChangesAsync();
        Assert.Contains("لا توجد تعرفة", (await d.CollectAsync(kind: FeeKind.ParkingViolationDay)).Error);
        Assert.False((await d.CollectAsync(quantity: 0)).Succeeded);
        // A card number is never stored, wherever somebody types it.
        Assert.Contains("رقم البطاقة", (await d.CollectAsync(method: PaymentMethod.Card, card: "4111 1111 1111 1111")).Error);
        Assert.True((await d.CollectAsync(method: PaymentMethod.Card, card: "A-58213")).Succeeded);
    }

    // ================= the shift =================

    [Fact]
    public async Task One_open_shift_per_system_and_an_uncounted_till_is_not_left_behind()
    {
        var d = new Desk();
        var s = await d.OpenAsync();
        Assert.Equal($"SH-{DateTime.UtcNow.Year}-0001", s.Number);
        Assert.Contains("ما زالت مفتوحة", (await d.Shifts(Cashier).OpenAsync(new OpenShiftRequest("Parking", East))).Error);
        await d.OpenAsync(stream: RevenueStream.Taxi);   // the other system has a till of its own
        Assert.True((await d.Shifts(Cashier).CloseAsync(s.Id)).Succeeded);
        Assert.Contains("أدخل جرد", (await d.Shifts(Cashier).OpenAsync(new OpenShiftRequest("Parking", East))).Error);
        Assert.True((await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(0, null))).Succeeded);
        await d.OpenAsync();
    }

    [Fact]
    public async Task A_login_without_an_employee_in_service_opens_no_shift()
    {
        var d = new Desk();
        Assert.False((await d.Shifts(NoEmployee).MineAsync()).IsEmployee);
        Assert.Equal(FinanceCommon.NoEmployee, (await d.Shifts(NoEmployee).OpenAsync(new OpenShiftRequest("Parking", East))).Error);
        var e = await d.Db.Employees.SingleAsync(x => x.UserId == Cashier);
        e.Status = EmployeeStatus.Terminated;
        await d.Db.SaveChangesAsync();
        Assert.Equal(FinanceCommon.NoEmployee, (await d.Shifts(Cashier).OpenAsync(new OpenShiftRequest("Parking", East))).Error);
    }

    [Fact]
    public async Task A_closed_shift_takes_no_more_money_and_nobody_else_touches_it()
    {
        var d = new Desk();
        var s = await d.OpenAsync();
        Assert.False((await d.Shifts(OtherCashier).CloseAsync(s.Id)).Succeeded);
        Assert.False((await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(10, null))).Succeeded);   // still open
        Assert.True((await d.Shifts(Cashier).CloseAsync(s.Id)).Succeeded);
        Assert.False((await d.CollectAsync()).Succeeded);
        Assert.False((await d.Shifts(OtherCashier).CountAsync(s.Id, new CountCashRequest(10, null))).Succeeded);
        Assert.False((await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(10.005m, null))).Succeeded);
    }

    /// <summary>Golden rule 3. Every answer the cashier gets is searched, as it travels, for what the till should hold.</summary>
    [Fact]
    public async Task The_cashier_is_never_told_what_the_till_should_hold()
    {
        var d = new Desk();
        var s = await d.OpenAsync();
        await d.CollectAsync(quantity: 37);                                  // 740, the only cash
        await d.CollectAsync(quantity: 2, method: PaymentMethod.Card);       // 40
        var answers = new List<object?>
        {
            await d.Shifts(Cashier).MineAsync(),
            (await d.Shifts(Cashier).MyReceiptsAsync(s.Id)).Value,
            (await d.Shifts(Cashier).CloseAsync(s.Id)).Value,
            (await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(700, "عدّ تجريبي"))).Value,
            await d.Shifts(Cashier).MineAsync(),
        };
        Assert.True((await d.Shifts(Accountant).ReturnAsync(s.Id, "أعد العدّ")).Succeeded);
        answers.Add(await d.Shifts(Cashier).MineAsync());
        foreach (var json in answers.Select(a => JsonSerializer.Serialize(a)))
        {
            Assert.DoesNotContain("740", json);
            Assert.DoesNotContain("-40", json);
            foreach (var word in new[] { "xpected", "ifference", "otal", "\"Amount\"" }) Assert.DoesNotContain(word, json);
        }
        // The same person holding the accountant's rights as well: their own till stays blind.
        string[] both = [.. CashierRights, .. AccountantRights];
        var item = Assert.Single((await d.Shifts(Cashier, both).ListAsync(new ShiftQuery())).Items);
        Assert.True(item.IsMine);
        Assert.Null(item.ExpectedCash);
        Assert.Null(item.Difference);
        Assert.False((await d.Shifts(Cashier, both).ReviewAsync(s.Id)).Succeeded);
        Assert.Empty((await d.Receipts(Cashier, both).ListAsync(new ReceiptQuery())).Items);
    }

    [Fact]
    public async Task The_accountant_sees_the_figures_only_once_the_count_is_in()
    {
        var d = new Desk();
        var s = await d.OpenAsync();
        await d.CollectAsync(quantity: 5);
        var before = (await d.Shifts(Accountant).ReviewAsync(s.Id)).Value!;
        Assert.Null(before.Shift.ExpectedCash);
        Assert.Empty(before.Receipts);
        Assert.Empty(before.Totals);

        await d.Shifts(Cashier).CloseAsync(s.Id);
        await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(80, null));
        var after = (await d.Shifts(Accountant).ReviewAsync(s.Id)).Value!;
        Assert.Equal((100m, 80m, -20m), (after.Shift.ExpectedCash!.Value, after.Shift.CountedCash!.Value, after.Shift.Difference!.Value));
        // Whoever approves shifts is told it waits, and the notice says nothing of the money.
        var notices = await d.Db.Notifications.Where(n => n.EntityType == FinanceCommon.ShiftEntity && n.EntityId == s.Id).ToListAsync();
        Assert.Equal([Accountant, SecondAccountant], notices.Select(n => n.RecipientUserId).Order());
        Assert.All(notices, n => Assert.DoesNotContain("80", n.Body!.Replace(s.Number, "")));
    }

    [Fact]
    public async Task A_difference_is_approved_only_with_an_explanation()
    {
        var d = new Desk();
        var s = await d.CountedAsync(90, Cashier, 5);   // 100 expected
        Assert.Contains("تفسير", (await d.Shifts(Accountant).ApproveAsync(s.Id, new ApproveShiftRequest("  "))).Error);
        var r = (await d.Shifts(Accountant).ApproveAsync(s.Id, new ApproveShiftRequest("فكّة ناقصة"))).Value!;
        Assert.Equal("Reconciled", r.Shift.Status);
        Assert.Equal("فكّة ناقصة", r.DifferenceReason);
        Assert.False((await d.Shifts(Accountant).ApproveAsync(s.Id, new ApproveShiftRequest("ثانية"))).Succeeded);
        Assert.False((await d.Shifts(Accountant).ReturnAsync(s.Id, "متأخر")).Succeeded);

        var exact = await d.CountedAsync(40, OtherCashier, 2);
        Assert.Null((await d.Shifts(Accountant).ApproveAsync(exact.Id, new ApproveShiftRequest(null))).Value!.DifferenceReason);
    }

    [Fact]
    public async Task A_shift_sent_back_is_counted_again_and_every_count_is_kept()
    {
        var d = new Desk();
        var s = await d.CountedAsync(50, Cashier, 3);   // 60 expected
        Assert.Contains("مطلوب", (await d.Shifts(Accountant).ReturnAsync(s.Id, " ")).Error);
        Assert.True((await d.Shifts(Accountant).ReturnAsync(s.Id, "تأكد من العدّ")).Succeeded);
        var mine = (await d.Shifts(Cashier).MineAsync()).Shifts.Single();
        Assert.Equal(("Closed", "تأكد من العدّ"), (mine.Status, mine.ReturnReason));
        Assert.False((await d.CollectAsync()).Succeeded);   // sent back to count, not to collect
        await d.OpenAsync();                                // and today's work goes on
        Assert.True((await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(60, "بعد المراجعة"))).Succeeded);
        var review = (await d.Shifts(Accountant).ReviewAsync(s.Id)).Value!;
        Assert.Equal([50m, 60m], review.Counts.Select(c => c.Amount));
        Assert.Equal(0, review.Shift.Difference);
    }

    [Fact]
    public async Task Nobody_approves_their_own_shift_and_the_administrator_approves_none()
    {
        var d = new Desk();
        var s = await d.CountedAsync(20, Cashier, 1);
        Assert.Contains("من قبضها", (await d.Shifts(Cashier, AccountantRights).ApproveAsync(s.Id, new ApproveShiftRequest(null))).Error);
        Assert.Equal(FinanceCommon.AdminRefusal, (await d.Shifts(Admin).ApproveAsync(s.Id, new ApproveShiftRequest(null))).Error);
        Assert.Equal(FinanceCommon.AdminRefusal, (await d.Shifts(Admin).ReturnAsync(s.Id, "سبب")).Error);
        Assert.True((await d.Shifts(Accountant).ApproveAsync(s.Id, new ApproveShiftRequest(null))).Succeeded);
    }

    // ================= voiding =================

    [Fact]
    public async Task A_void_is_an_opposite_movement_and_the_till_is_the_sum_of_both()
    {
        var d = new Desk();
        var s = await d.OpenAsync();
        var wrong = (await d.CollectAsync(quantity: 4)).Value!;
        await d.CollectAsync(quantity: 1);
        Assert.Contains("مطلوب", (await d.Receipts(Supervisor).VoidAsync(wrong.ReceiptId, "")).Error);
        Assert.True((await d.Receipts(Supervisor).VoidAsync(wrong.ReceiptId, "أيام خاطئة")).Succeeded);
        Assert.Contains("مسبقاً", (await d.Receipts(Supervisor).VoidAsync(wrong.ReceiptId, "مرة ثانية")).Error);

        var rows = await d.Db.Receipts.AsNoTracking().OrderBy(r => r.Id).ToListAsync();
        Assert.Equal([80m, 20m, -80m], rows.Select(r => r.Amount));   // the first one is still there, unchanged
        Assert.Contains("لا تُلغى", (await d.Receipts(Supervisor).VoidAsync(rows[2].Id, "إلغاء الإلغاء")).Error);

        await d.Shifts(Cashier).CloseAsync(s.Id);
        await d.Shifts(Cashier).CountAsync(s.Id, new CountCashRequest(20, null));
        Assert.Equal(0, (await d.Shifts(Accountant).ReviewAsync(s.Id)).Value!.Shift.Difference);
    }

    [Fact]
    public async Task Only_a_supervisor_of_that_site_voids_and_only_while_the_shift_collects()
    {
        var d = new Desk();
        var s = await d.OpenAsync();
        var r = (await d.CollectAsync()).Value!;
        Assert.False((await d.Receipts(WestSupervisor).VoidAsync(r.ReceiptId, "سبب")).Succeeded);
        Assert.False((await d.Receipts(Cashier, SupervisorRights).VoidAsync(r.ReceiptId, "سبب")).Succeeded);   // their own
        Assert.Equal(FinanceCommon.AdminRefusal, (await d.Receipts(Admin).VoidAsync(r.ReceiptId, "سبب")).Error);
        Assert.Empty((await d.Receipts(WestSupervisor).ListAsync(new ReceiptQuery())).Items);
        Assert.True(Assert.Single((await d.Receipts(Supervisor).ListAsync(new ReceiptQuery())).Items).CanVoid);
        await d.Shifts(Cashier).CloseAsync(s.Id);
        Assert.Contains("أُغلقت وردية", (await d.Receipts(Supervisor).VoidAsync(r.ReceiptId, "سبب")).Error);
    }

    // ================= the bank =================

    [Fact]
    public async Task A_deposit_takes_the_counted_cash_of_approved_shifts_once()
    {
        var d = new Desk();
        var a = await d.ReconciledAsync(95, Cashier, 5);
        var b = await d.ReconciledAsync(40, Cashier, 2);
        var waiting = (await d.CountedAsync(20, OtherCashier, 1)).Id;
        var today = HrCommon.TodayLocal();

        Assert.Equal([a, b], (await d.Deposits(Cashier).PendingShiftsAsync("Parking", East)).Value!.Select(x => x.Id));
        Assert.Empty((await d.Deposits(OtherCashier).PendingShiftsAsync("Parking", East)).Value!);   // not approved yet
        Assert.False((await d.Deposits(Cashier).CreateAsync(new CreateDepositRequest("Parking", East, today, [a, waiting], null))).Succeeded);
        Assert.False((await d.Deposits(OtherCashier).CreateAsync(new CreateDepositRequest("Parking", East, today, [a], null))).Succeeded);   // somebody else's
        Assert.False((await d.Deposits(Cashier).CreateAsync(new CreateDepositRequest("Parking", East, today.AddDays(1), [a], null))).Succeeded);

        var deposit = (await d.Deposits(Cashier).CreateAsync(new CreateDepositRequest("Parking", East, today, [a, b], null))).Value!;
        Assert.Equal((135m, "AwaitingSlip"), (deposit.Amount, deposit.Status));
        Assert.False((await d.Deposits(Cashier).CreateAsync(new CreateDepositRequest("Parking", East, today, [a], null))).Succeeded);

        // Cancelled with a reason, its shifts wait for another deposit.
        Assert.False((await d.Deposits(Cashier).CancelAsync(deposit.Id, "")).Succeeded);
        Assert.Equal("Cancelled", (await d.Deposits(Cashier).CancelAsync(deposit.Id, "تاريخ خاطئ")).Value?.Status);
        Assert.Equal(2, (await d.Deposits(Cashier).PendingShiftsAsync("Parking", East)).Value!.Count);
    }

    [Fact]
    public async Task A_deposit_is_matched_with_its_slip_by_somebody_who_had_no_hand_in_it()
    {
        var d = new Desk();
        var shift = await d.ReconciledAsync(100, Cashier, 5);
        var id = (await d.Deposits(Cashier).CreateAsync(new CreateDepositRequest("Parking", East, HrCommon.TodayLocal(), [shift], null))).Value!.Id;
        Assert.Contains("أرفق", (await d.Deposits(Accountant).MatchAsync(id, null)).Error);
        Assert.Contains("PDF", (await d.Deposits(Cashier).AttachSlipAsync(id, "BP-1", 100, "<html>"u8.ToArray())).Error);
        var attached = (await d.Deposits(Cashier).AttachSlipAsync(id, "BP-1", 90, Pdf)).Value!;
        Assert.Equal(("AwaitingMatch", -10m), (attached.Status, attached.Difference!.Value));

        Assert.Contains("من سجّله", (await d.Deposits(Cashier, AccountantRights).MatchAsync(id, "سبب")).Error);
        Assert.Equal(FinanceCommon.AdminRefusal, (await d.Deposits(Admin).MatchAsync(id, "سبب")).Error);
        Assert.Contains("تفسير", (await d.Deposits(Accountant).MatchAsync(id, null)).Error);
        Assert.Equal("Matched", (await d.Deposits(Accountant).MatchAsync(id, "عمولة")).Value!.Status);
        Assert.False((await d.Deposits(Cashier).AttachSlipAsync(id, "BP-2", 100, Pdf)).Succeeded);
        Assert.False((await d.Deposits(Cashier).CancelAsync(id, "متأخر")).Succeeded);
    }

    // ================= tariffs =================

    [Fact]
    public async Task A_price_is_changed_by_a_new_row_and_one_already_charged_is_frozen()
    {
        var d = new Desk();
        var today = HrCommon.TodayLocal();
        var svc = d.Tariffs();
        SaveTariffRequest T(decimal amount, DateOnly from, string? version = null) => new("ParkingDay", amount, from, "ق-1", null, null, version);

        Assert.Contains("الماضي", (await svc.SaveAsync(null, T(25, today.AddDays(-1)))).Error);
        Assert.False((await svc.SaveAsync(null, T(0, today))).Succeeded);
        var next = (await svc.SaveAsync(null, T(25, today.AddDays(5)))).Value!;
        Assert.False(next.InForce);
        Assert.Contains("نفس", (await svc.SaveAsync(null, T(30, today.AddDays(5)))).Error);
        Assert.Equal(26, (await svc.SaveAsync(next.Id, T(26, today.AddDays(6), next.RowVersion))).Value!.Amount);

        await d.OpenAsync();
        await d.CollectAsync();
        var used = (await svc.ListAsync()).Single(t => t.Kind == "ParkingDay" && t.InForce);
        Assert.True(used.IsUsed);
        Assert.Contains("تعرفة جديدة", (await svc.SaveAsync(used.Id, T(99, today, used.RowVersion))).Error);
        Assert.False((await svc.DeleteAsync(used.Id)).Succeeded);
        Assert.True((await svc.DeleteAsync(next.Id)).Succeeded);
    }

    // ================= endpoints & roles =================

    private static readonly Type[] Controllers =
    [
        typeof(FinanceTariffsController), typeof(FinanceMyShiftsController), typeof(FinanceShiftsController),
        typeof(FinanceReceiptsController), typeof(FinanceDepositsController),
    ];

    private static IEnumerable<MethodInfo> Endpoints => Controllers.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly));

    [Fact]
    public async Task Every_endpoint_names_a_known_permission_and_refuses_whoever_lacks_it()
    {
        var services = new ServiceCollection().AddLogging().AddAuthorization()
            .AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>()
            .AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>().BuildServiceProvider();
        var (authz, provider) = (services.GetRequiredService<IAuthorizationService>(), services.GetRequiredService<IAuthorizationPolicyProvider>());
        static ClaimsPrincipal With(params string[] codes) => new(new ClaimsIdentity(codes.Select(c => new Claim("permission", c)), "test"));
        var finance = PermissionCatalog.AllCodes.Where(c => c.StartsWith("Fin")).ToArray();

        Assert.Equal(22, Endpoints.Count());
        foreach (var action in Endpoints)
        {
            var name = action.GetCustomAttribute<HasPermissionAttribute>()?.Policy;
            Assert.True(name is not null, $"{action.DeclaringType!.Name}.{action.Name} has no permission");
            var code = name![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, finance);
            var verb = action.GetCustomAttributes<HttpMethodAttribute>().Single().HttpMethods.Single();
            if (verb != "GET") Assert.False(code.EndsWith(".View"), $"{action.Name} writes with a View permission");
            var policy = (await provider.GetPolicyAsync(name))!;
            Assert.False((await authz.AuthorizeAsync(With([.. finance.Where(c => c != code)]), null, policy)).Succeeded, $"{action.Name}: passed without {code}");
            Assert.True((await authz.AuthorizeAsync(With(code), null, policy)).Succeeded, $"{action.Name}: {code} refused");
        }
    }

    [Fact]
    public void Roles_keep_collecting_voiding_and_approving_apart()
    {
        string[] Of(string role) => [.. PermissionCatalog.Resources.Where(r => r.Resource.StartsWith("Fin"))
            .SelectMany(r => r.Actions.Select(a => new Permission { Resource = r.Resource, Action = a }))
            .Where(PermissionCatalog.RoleDefaults.Single(r => r.Name == role).Pick).Select(p => $"{p.Resource}.{p.Action}").Order()];
        Assert.Equal(CashierRights.Order(), Of("Cashier"));
        Assert.Equal(SupervisorRights.Order(), Of("Shift Supervisor"));
        Assert.Equal(AccountantRights.Order(), Of("Chief Accountant"));
        foreach (var role in new[] { "Manager", "Archive Manager", "Archive Officer", "Employee", "Supply Manager", "Warehouse Keeper" }) Assert.Empty(Of(role));
    }
}
