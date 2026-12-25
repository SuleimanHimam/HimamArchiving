using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Parking;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Parking;
using Archiving.Domain.Parking;
using Archiving.Infrastructure.Services.Hr;
using Archiving.Infrastructure.Services.Parking;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Archiving.Tests;

/// <summary>المبيت: the website's bookings and the reports. Every name, plate and number is illustrative test data.</summary>
public sealed partial class ParkingTests
{
    private static DateOnly Today => HrCommon.TodayLocal();

    private static NewBookingRequest Booking(Lots y, Func<NewBookingRequest, NewBookingRequest>? change = null)
    {
        var r = new NewBookingRequest("WEB-1", "مسافر تجريبي", "+970590000002", "900000002", "7-7777", y.Type, y.Lot, null, Today, Today.AddDays(3));
        return change?.Invoke(r) ?? r;
    }

    private static async Task<long> BookAsync(Lots y, Func<NewBookingRequest, NewBookingRequest>? change = null)
    {
        var r = await y.Website().BookAsync(Booking(y, change));
        Assert.True(r.Succeeded, r.Error);
        return (await y.Db.ParkingBookings.SingleAsync(b => b.Number == r.Value!.Number)).Id;
    }

    private static Task<Result<ParkingRequestDto>> ReceiveBookedAsync(Lots y, long booking, long user = Attendant, Func<CarDetails, CarDetails>? change = null) =>
        y.Intake(user).ReceiveAsync(new ReceiveCarRequest(Guid.NewGuid(),
            y.Car(c => { c = c with { DocumentNumber = null, Mobile = null, DriverName = "مسافر تجريبي", PlateNumber = "7-7777" }; return change?.Invoke(c) ?? c; }), booking));

    // ================= the website =================

    [Fact]
    public async Task A_booking_is_recorded_once_and_its_numbers_are_not_readable()
    {
        var y = new Lots();
        var first = (await y.Website().BookAsync(Booking(y))).Value!;
        Assert.StartsWith("BKG-", first.Number);
        Assert.Equal(first, (await y.Website().BookAsync(Booking(y))).Value);   // sent again
        Assert.Contains("لحجز آخر", (await y.Website().BookAsync(Booking(y, b => b with { PlateNumber = "1-1111" }))).Error);

        var row = await y.Db.ParkingBookings.SingleAsync();
        Assert.Equal((East, DriverDocument.NationalId, BookingStatus.Waiting), (row.SiteId, row.DocumentKind, row.Status));
        Assert.DoesNotContain("900000002", Encoding.UTF8.GetString(row.DocumentNumberEnc));
        Assert.DoesNotContain(y.Audit.Entries, e => e.New?.Contains("900000002") == true || e.New?.Contains("590000002") == true);
    }

    [Fact]
    public async Task What_the_website_sends_is_checked()
    {
        var y = new Lots();
        async Task Refused(string why, Func<NewBookingRequest, NewBookingRequest> change) => Assert.Contains(why, (await y.Website().BookAsync(Booking(y, change))).Error);
        await Refused("رقم الحجز", b => b with { Reference = " " });
        await Refused("اسم السائق", b => b with { DriverName = null });
        await Refused("رقم السيارة", b => b with { PlateNumber = "-" });
        await Refused("الجوال", b => b with { Mobile = "12" });
        await Refused("الهوية أو جواز", b => b with { DocumentNumber = "420" });
        await Refused("في الماضي", b => b with { DepartureDate = Today.AddDays(-1) });
        await Refused("قبل تاريخ المغادرة", b => b with { ReturnDate = Today.AddDays(-1), DepartureDate = Today });
        await Refused("الموقف", b => b with { LotId = 999 });
        await Refused("نوع السيارة", b => b with { VehicleTypeId = 999 });
        Assert.Empty(y.Db.ParkingBookings);

        await BookAsync(y, b => b with { DocumentNumber = Passport });
        Assert.Equal(DriverDocument.Passport, (await y.Db.ParkingBookings.SingleAsync()).DocumentKind);
    }

    [Fact]
    public async Task A_booking_holds_no_place_and_the_free_places_are_counted_from_the_cars()
    {
        var y = new Lots();
        await BookAsync(y);
        BookingLotDto Lot(BookingOptionsDto o) => o.Sites.Single(s => s.Id == East).Lots.Single();
        var before = Lot(await y.Website().OptionsAsync());
        Assert.Equal((1, 0, 1, 1), (before.Capacity, before.Present, before.Booked, before.Available));
        await y.ReceiveAsync();
        var full = Lot(await y.Website().OptionsAsync());
        Assert.Equal((1, 0), (full.Present, full.Available));
        await BookAsync(y, b => b with { Reference = "WEB-2" });   // full: still taken, the crossing decides
    }

    [Theory]
    [InlineData(null, "key", 404)]
    [InlineData("not-a-hash", "key", 404)]
    [InlineData("key", null, 401)]
    [InlineData("key", "other", 401)]
    [InlineData("key", "key", null)]
    public void The_website_enters_with_its_key_only(string? configured, string? sent, int? status)
    {
        var setting = configured == "key" ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("key"))) : configured;
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection([new(BookingServiceKeyAttribute.Setting, setting)]).Build()).BuildServiceProvider(),
        };
        if (sent is not null) http.Request.Headers[BookingServiceKeyAttribute.Header] = sent;
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
        typeof(BookingGatewayController).GetCustomAttribute<BookingServiceKeyAttribute>()!.OnAuthorization(context);
        Assert.Equal(status, (context.Result as StatusCodeResult)?.StatusCode);
    }

    // ================= the crossing =================

    [Fact]
    public async Task A_booked_car_is_taken_in_with_the_numbers_it_was_booked_with_and_only_once()
    {
        var y = new Lots();
        var id = await BookAsync(y);
        var shown = (await y.Bookings(Attendant).GetAsync(id)).Value!;
        Assert.DoesNotContain("900000002", shown.DocumentMasked);
        Assert.False(shown.CanCancel);

        var taken = await ReceiveBookedAsync(y, id);
        Assert.True(taken.Succeeded, taken.Error);
        Assert.Equal("900000002", (await y.Requests(Supervisor).RevealAsync(taken.Value!.Id, "document")).Value!.Value);
        var after = (await y.Bookings(Supervisor).GetAsync(id)).Value!;
        Assert.Equal(("Received", taken.Value.Number, false), (after.Status, after.RequestNumber, after.CanCancel));

        Assert.Contains("مسبقاً", (await ReceiveBookedAsync(y, id)).Error);
        Assert.Contains("مسبقاً", (await y.Bookings(Supervisor).CancelAsync(id, "مكرر")).Error);
        Assert.Equal(1, await y.Db.ParkingRequests.CountAsync());
    }

    [Fact]
    public async Task What_the_attendant_types_wins_over_the_booking_and_another_paper_needs_its_number()
    {
        var y = new Lots();
        var id = await BookAsync(y);
        Assert.Contains("الجواز", (await ReceiveBookedAsync(y, id, change: c => c with { DocumentKind = "Passport" })).Error);
        Assert.Equal(BookingStatus.Waiting, (await y.Db.ParkingBookings.AsNoTracking().SingleAsync()).Status);
        var taken = (await ReceiveBookedAsync(y, id, change: c => c with { DocumentKind = "Passport", DocumentNumber = Passport })).Value!;
        Assert.Equal(Passport, (await y.Requests(Supervisor).RevealAsync(taken.Id, "document")).Value!.Value);
    }

    [Fact]
    public async Task Bookings_are_the_crossings_own_and_the_supervisor_cancels_with_a_reason()
    {
        var y = new Lots();
        var id = await BookAsync(y);
        await BookAsync(y, b => b with { Reference = "WEB-2", LotId = y.WestLot });
        Assert.Equal(1, (await y.Bookings(Attendant).ListAsync(new())).Page.TotalCount);
        Assert.Equal(2, (await y.Bookings(Accountant).ListAsync(new())).Page.TotalCount);
        Assert.Equal(id, (await y.Bookings(Supervisor).ListAsync(new(Search: "900000002"))).Page.Items.Single().Id);
        Assert.Contains("غير موجود", (await y.Bookings(WestSupervisor).CancelAsync(id, "سبب")).Error);
        Assert.Contains("غير موجود", (await ReceiveBookedAsync(y, (await y.Db.ParkingBookings.SingleAsync(b => b.SiteId == West)).Id)).Error);
        Assert.Contains("مدير النظام", (await y.Bookings(Admin).CancelAsync(id, "سبب")).Error);
        Assert.Contains("سبب", (await y.Bookings(Supervisor).CancelAsync(id, " ")).Error);

        Assert.Equal("Cancelled", (await y.Bookings(Supervisor).CancelAsync(id, "لم يحضر")).Value!.Status);
        Assert.Contains("ملغى", (await ReceiveBookedAsync(y, id)).Error);
        Assert.Equal(new BookingCountsDto(0, 0, 1), (await y.Bookings(Supervisor).ListAsync(new(Folder: "cancelled"))).Counts);
    }

    // ================= reports =================

    [Fact]
    public async Task Reports_count_the_crossings_cars_without_the_cancelled_ones()
    {
        var y = new Lots();
        var kept = await y.ReceiveAsync();
        var wrong = await y.ReceiveAsync(c => c with { PlateNumber = "2-2222" });
        await y.AgeAsync(kept.Id, 40);
        await y.Requests(Supervisor).CancelAsync(wrong.Id, "تسجيل خاطئ");
        var q = new ParkingReportQuery(Today.AddDays(-1), Today);

        var sum = (await y.Reports(Supervisor).SummaryAsync(q)).Value!;
        Assert.Equal(1, sum.Count);
        Assert.Equal([new("Waiting", 1), new("Cancelled", 1)], sum.ByStatus);
        Assert.Equal([new("موقف أ", 1)], sum.ByLot);
        Assert.Equal(2, (await y.Reports(Supervisor).RequestsAsync(q)).Value!.TotalCount);
        Assert.Equal(wrong.Id, (await y.Reports(Supervisor).RequestsAsync(q with { Status = "Cancelled" })).Value!.Items.Single().Id);
        Assert.Equal(kept.Id, (await y.Reports(Supervisor).PresentAsync(new())).Items.Single().Id);

        var moves = (await y.Reports(Supervisor).MovementsAsync(q)).Value!;
        Assert.Equal(["Cancelled", "Received", "Received"], moves.Items.Select(m => m.Kind));
        Assert.Equal(("تسجيل خاطئ", "مشرف أ"), (moves.Items[0].Reason, moves.Items[0].ByName));

        Assert.Equal(0, (await y.Reports(WestSupervisor).SummaryAsync(q)).Value!.Count);
        Assert.Empty((await y.Reports(WestSupervisor).MovementsAsync(q)).Value!.Items);
        Assert.Equal(1, (await y.Reports(Accountant).SummaryAsync(q)).Value!.Count);
        Assert.Contains("الفترة", (await y.Reports(Supervisor).SummaryAsync(q with { From = Today, To = Today.AddDays(-1) })).Error);
    }

    [Theory]
    [InlineData("requests")]
    [InlineData("summary")]
    [InlineData("movements")]
    [InlineData("present")]
    public async Task Every_report_prints_and_exports_and_that_is_recorded(string report)
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        var y = new Lots();
        await y.ReceiveAsync();
        var pdf = (await y.Reports(Supervisor).FileAsync(report, new(Format: "pdf"))).Value!;
        Assert.Equal("%PDF"u8.ToArray(), pdf.Content[..4]);
        var xlsx = (await y.Reports(Supervisor).FileAsync(report, new(Format: "xlsx"))).Value!;
        Assert.Equal("PK"u8.ToArray(), xlsx.Content[..2]);
        Assert.Equal(["Printed", "Exported"], y.Audit.Entries.TakeLast(2).Select(e => e.Action));
        Assert.Contains("غير موجود", (await y.Reports(Supervisor).FileAsync("other", new())).Error);
    }
}
