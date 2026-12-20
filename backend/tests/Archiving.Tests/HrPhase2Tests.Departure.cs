using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>A punch of its own for going out during work: by phone or device, in one record, with the time really taken.</summary>
public partial class HrPhase2Tests
{
    private static LeaveType DepartureType(AppDbContext db)
    {
        var t = new LeaveType { Code = "DEPART", Name = "مغادرة تجريبية", Kind = LeaveKind.Departure, Unit = LeaveUnit.Hours, DeductsBalance = false, MonthlyLimitHours = 7, WorkflowDefinitionId = Workflow };
        db.LeaveTypes.Add(t);
        db.SaveChanges();
        return t;
    }

    private static LeaveRequest Asked(AppDbContext db, Employee e, LeaveType type, DateOnly day, TimeOnly from, TimeOnly to, LeaveRequestStatus status = LeaveRequestStatus.Approved)
    {
        var l = new LeaveRequest { EmployeeId = e.Id, LeaveTypeId = type.Id, FromDate = day, ToDate = day, FromTime = from, ToTime = to, Quantity = WorkCalendar.Hours(from, to), Reason = "سبب", Status = status };
        db.LeaveRequests.Add(l);
        db.SaveChanges();
        return l;
    }

    private static LocationPunchRequest Here(string? kind, string? note = null) => new(SiteLat, SiteLng, 10, Kind: kind, Note: note);

    [Fact]
    public async Task The_phone_offers_what_follows_and_refuses_what_cannot_be()
    {
        var (db, me, svc) = PunchRig();
        // Time passes between the punches: what was taken is moved back.
        void Wait(int minutes) { foreach (var p in db.AttendancePunches) p.PunchedAt = p.PunchedAt.AddMinutes(-minutes); db.SaveChanges(); }
        async Task<string> State() => (await svc.MyPunchStatusAsync()).Value!.State;
        if (DateTime.UtcNow.AddMinutes(-30) is var early && HrCommon.ToLocal(early).Date != HrCommon.ToLocal(DateTime.UtcNow).Date) return;   // minutes after midnight the day is too short

        Assert.Equal("None", await State());
        Assert.Contains("لا توجد مغادرة مفتوحة", (await svc.PunchAsync(Here("Return"))).Error);
        Assert.Equal("نوع البصمة غير صالح", (await svc.PunchAsync(Here("Lunch"))).Error);
        Assert.True((await svc.PunchAsync(Here("In"))).Succeeded);
        Wait(6);
        Assert.Equal("In", await State());
        Assert.Contains("مسجّل حاضراً", (await svc.PunchAsync(Here("In"))).Error);
        Assert.Contains("اكتب سبب المغادرة", (await svc.PunchAsync(Here("Departure"))).Error);
        Assert.Empty(db.RefusedPunches);   // a slip of the finger is not a try from afar
        Assert.Equal("Departure", (await svc.PunchAsync(Here("Departure", "مراجعة بنك"))).Value!.Kind);
        Wait(6);
        var away = (await svc.MyPunchStatusAsync()).Value!;
        Assert.Equal("Away", away.State);
        Assert.NotNull(away.AwaySince);
        Assert.Contains("سجّل عودتك", (await svc.PunchAsync(Here("Departure", "x"))).Error);
        Assert.Contains("أنت في مغادرة", (await svc.PunchAsync(Here("In"))).Error);
        Assert.True((await svc.PunchAsync(Here("Return"))).Succeeded);
        Wait(6);
        Assert.True((await svc.PunchAsync(Here("Out"))).Succeeded);
        Assert.Equal("Left", await State());
        Assert.Equal("مراجعة بنك", (await db.AttendancePunches.SingleAsync(p => p.Kind == PunchKind.Departure)).Note);

        // Without a kind, as a page opened before this change sends it: still taken.
        Wait(6);
        Assert.True((await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Succeeded);
    }

    [Fact]
    public async Task A_second_punch_at_the_device_is_not_yet_a_farewell()
    {
        var (db, me, svc) = PunchRig();
        var now = DateTime.UtcNow;
        if (HrCommon.ToLocal(now.AddMinutes(-40)).Date != HrCommon.ToLocal(now).Date) return;   // the day has hardly begun
        foreach (var m in new[] { 40, 20 }) db.AttendancePunches.Add(new AttendancePunch { EmployeeId = me.Id, Source = PunchSource.Device, Kind = PunchKind.In, PunchedAt = now.AddMinutes(-m) });
        db.SaveChanges();
        Assert.Equal("In", (await svc.MyPunchStatusAsync()).Value!.State);
        Assert.True((await svc.PunchAsync(Here("Departure", "سبب"))).Succeeded);
        Assert.Equal("Away", (await svc.MyPunchStatusAsync()).Value!.State);
    }

    [Fact]
    public async Task Leaving_before_the_device_punch_has_reached_us_is_taken_and_the_manager_is_told_when_nothing_was_asked()
    {
        var (db, me, svc) = PunchRig();
        var boss = AddEmployee(db, "B-1", userId: 77);
        var seat = new Position { Title = "مقعد المدير", OrgUnitId = me.OrgUnitId };
        db.Positions.Add(seat);
        db.SaveChanges();
        boss.PositionId = seat.Id;
        (await db.OrgUnits.SingleAsync(u => u.Id == me.OrgUnitId)).ManagerPositionId = seat.Id;
        db.SaveChanges();

        Assert.True((await svc.PunchAsync(Here("Departure", "ظرف طارئ"))).Succeeded);
        Assert.Equal(0, await DepartureReminder.NotifyAsync(db, DateTime.UtcNow.AddMinutes(5), default));   // the request may be on its way
        Assert.Equal(1, await DepartureReminder.NotifyAsync(db, DateTime.UtcNow.AddMinutes(11), default));
        Assert.Equal(0, await DepartureReminder.NotifyAsync(db, DateTime.UtcNow.AddMinutes(20), default));
        Assert.Contains("ظرف طارئ", Assert.Single(await db.Notifications.Where(n => n.RecipientUserId == 77).ToListAsync()).Body);

        // Asked for already, approved or not: the request says it all.
        var (db2, me2, svc2) = PunchRig();
        var now = TimeOnly.FromDateTime(HrCommon.ToLocal(DateTime.UtcNow));
        if (now > new TimeOnly(22, 0)) return;
        Asked(db2, me2, DepartureType(db2), HrCommon.TodayLocal(), now, now.AddHours(1), LeaveRequestStatus.Submitted);
        Assert.True((await svc2.PunchAsync(Here("Departure"))).Succeeded);
        Assert.Equal(0, await DepartureReminder.NotifyAsync(db2, DateTime.UtcNow.AddMinutes(11), default));
        Assert.Equal("Submitted", Assert.Single((await svc2.MyPunchStatusAsync()).Value!.Departures!).Status);
    }

    [Fact]
    public async Task An_hour_already_out_is_counted_once_while_its_request_waits()
    {
        var (db, me, day) = ShiftRig();
        var type = DepartureType(db);
        var employee = await db.Employees.SingleAsync(e => e.Id == me.Id);
        foreach (var (time, kind) in new (TimeOnly, PunchKind)[] { (new(8, 0), PunchKind.In), (new(10, 0), PunchKind.Departure), (new(11, 0), PunchKind.Return), (new(15, 0), PunchKind.Out) })
            db.AttendancePunches.Add(new AttendancePunch { EmployeeId = me.Id, Source = PunchSource.Device, Kind = kind, PunchedAt = HrCommon.ToUtc(day.ToDateTime(time)) });
        db.SaveChanges();
        async Task<DepartureUsageDto> Month() => Assert.Single(await AttendanceService.DepartureUsageAsync(db, employee, day.Year, day.Month, default));
        Assert.Equal((0m, 0m, 1m), ((await Month()).Used, (await Month()).Pending, (await Month()).Unasked));

        // While it is being written, and once it is sent.
        var check = await LeaveService.EvaluateAsync(db, employee, type, new SaveLeaveRequest(me.Id, type.Id, day, day, "10:00", "11:00", null, "سبب"), null, default);
        Assert.Equal((1m, 0m), (check.Month!.Pending, check.Month.Unasked));
        var asked = Asked(db, me, type, day, new(10, 0), new(11, 0), LeaveRequestStatus.Submitted);
        Assert.Equal((1m, 0m), ((await Month()).Pending, (await Month()).Unasked));
        // Half of it asked for: the other half is still out with no request.
        (asked.ToTime, asked.Quantity) = (new TimeOnly(10, 30), 0.5m);
        db.SaveChanges();
        Assert.Equal((0.5m, 0.5m), ((await Month()).Pending, (await Month()).Unasked));
    }

    [Fact]
    public async Task A_punch_between_coming_and_leaving_with_nothing_said_of_it_is_put_before_hr()
    {
        var (db, me, day) = ShiftRig();
        PunchImportLine L(DateOnly d, string time) => new("T-1", $"{d:yyyy-MM-dd}T{time}", null, null);
        await HrDesk(db).ImportAsync(new ImportPunchesRequest("Import", [L(day, "08:00"), L(day, "10:00"), L(day, "15:00"), L(day.AddDays(-1), "08:00"), L(day.AddDays(-1), "15:00")]));
        var only = Assert.Single((await HrDesk(db).DoubtfulAsync(day.AddDays(-1), day)).Value!.Punches);
        Assert.Equal((new TimeOnly(10, 0), "OutOfOrder"), (TimeOnly.FromDateTime(HrCommon.ToLocal(only.At)), only.Doubts.Single()));
    }

    [Fact]
    public async Task Device_punches_come_with_or_without_a_kind_and_none_is_turned_away()
    {
        var (db, me, day) = ShiftRig();
        PunchImportLine L(string time, string? kind) => new("T-1", $"{day:yyyy-MM-dd}T{time}", "Z1", kind);
        var r = (await HrDesk(db).ImportAsync(new ImportPunchesRequest("Device", [L("08:00", "0"), L("10:00", "2"), L("11:00", "عودة"), L("15:00", "بصمة")]))).Value!;
        Assert.Equal(4, r.Imported);
        Assert.Contains("غير معروف", Assert.Single(r.Errors));
        Assert.Equal([PunchKind.In, PunchKind.Departure, PunchKind.Return, null], db.AttendancePunches.OrderBy(p => p.PunchedAt).Select(p => p.Kind).ToArray());

        await HrDesk(db).ProcessAsync(new ProcessAttendanceRequest(day, day));
        Assert.Equal((AttendanceExceptionKind.Departure, 60), (await db.AttendanceExceptions.Select(x => new { x.Kind, x.Minutes }).SingleAsync()) is var x ? (x.Kind, x.Minutes) : default);
        var d = (await HrDesk(db).DayAsync(day, null)).Single();
        Assert.Equal(("08:00", "15:00", "Exception"), (d.FirstIn, d.LastOut, d.State));
        Assert.Equal(("10:00", "11:00", 60, 60), (d.Departures!.Single().From, d.Departures!.Single().To, d.Departures!.Single().Minutes, d.Departures!.Single().Over));
    }

    [Fact]
    public async Task The_month_counts_the_time_really_taken_and_a_late_approval_settles_the_day()
    {
        var (db, me, day) = ShiftRig();
        var type = DepartureType(db);
        foreach (var (h, m, k) in new[] { (8, 0, PunchKind.In), (10, 0, PunchKind.Departure), (11, 30, PunchKind.Return), (15, 0, PunchKind.Out) }) PunchAt(db, me, day, h, m).Kind = k;
        db.SaveChanges();
        var hr = HrDesk(db);
        await hr.ProcessAsync(new ProcessAttendanceRequest(day, day));
        Assert.Equal(90, (await db.AttendanceExceptions.SingleAsync()).Minutes);
        async Task<DepartureUsageDto> Month() => Assert.Single(await AttendanceService.DepartureUsageAsync(db, me, day.Year, day.Month, default));
        Assert.Equal((0m, 1.5m, 5.5m), ((await Month()).Used, (await Month()).Unasked, (await Month()).Remaining));

        // Asked for afterwards, two hours; an hour and a half were taken.
        var request = Asked(db, me, type, day, new(10, 0), new(12, 0), LeaveRequestStatus.Submitted);
        Assert.Equal(2m, (await Month()).Pending);
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = LeaveEffectHandler.Numbering, Pattern = "HR-LV-{YYYY}-{SEQ:5}", IsActive = true });
        db.SaveChanges();
        await new LeaveEffectHandler(db, new Archiving.Infrastructure.Services.NumberingService(db, new NoopAuditWriter()), new NoopAuditWriter())
            .OnApprovedAsync(new ApprovalRequest { SourceId = request.Id, RequestType = LeaveService.RequestType }, default);
        await db.SaveChangesAsync();
        Assert.Empty(db.AttendanceExceptions);
        Assert.Equal((1.5m, 0m, 0m), ((await Month()).Used, (await Month()).Pending, (await Month()).Unasked));

        // Nobody saw them leave: what was asked for is what counts.
        var other = day.AddDays(-1).Month == day.Month ? day.AddDays(-1) : day.AddDays(1);
        Asked(db, me, type, other, new(9, 0), new(10, 0));
        Assert.Equal(2.5m, (await Month()).Used);
    }

    [Theory]
    [InlineData(0)]   // asked for on the date the shift began
    [InlineData(1)]   // or on the date the hour really is
    public async Task In_a_night_shift_a_departure_after_midnight_is_covered_by_its_request(int shift)
    {
        var (db, me, day) = ShiftRig();
        (await db.ShiftTypes.SingleAsync()) .StartTime = new(23, 0);
        (await db.ShiftTypes.SingleAsync()).EndTime = new(7, 0);
        db.SaveChanges();
        PunchAt(db, me, day, 22, 58);
        PunchAt(db, me, day.AddDays(1), 2).Kind = PunchKind.Departure;
        PunchAt(db, me, day.AddDays(1), 3, 10).Kind = PunchKind.Return;
        PunchAt(db, me, day.AddDays(1), 7);
        Asked(db, me, DepartureType(db), day.AddDays(shift), new(2, 0), new(3, 0));
        var d = (await HrDesk(db).DayAsync(day, null)).Single().Departures!.Single();
        Assert.Equal(("02:00", "03:10", 70, 10), (d.From, d.To, d.Minutes, d.Over));
    }

    [Fact]
    public async Task What_is_out_of_order_is_listed_for_review()
    {
        var (db, me, day) = ShiftRig();
        PunchAt(db, me, day, 8).Kind = PunchKind.In;
        var odd = PunchAt(db, me, day, 10);
        odd.Kind = PunchKind.Return;
        PunchAt(db, me, day, 15).Kind = PunchKind.Out;
        db.SaveChanges();
        var only = Assert.Single((await HrDesk(db).DoubtfulAsync(day, day)).Value!.Punches);
        Assert.Equal((odd.Id, "OutOfOrder"), (only.Id, Assert.Single(only.Doubts)));
    }

    [Fact]
    public async Task Who_is_past_their_time_is_reminded_once()
    {
        var (db, me, day) = ShiftRig();
        var type = DepartureType(db);
        Asked(db, me, type, day, new(10, 0), new(11, 0));
        PunchAt(db, me, day, 8).Kind = PunchKind.In;
        PunchAt(db, me, day, 10, 5).Kind = PunchKind.Departure;
        db.SaveChanges();
        DateTime At(int h, int m) => HrCommon.ToUtc(day.ToDateTime(new TimeOnly(h, m)));
        Assert.Equal(0, await DepartureReminder.NotifyAsync(db, At(11, 5), default));
        Assert.Equal(1, await DepartureReminder.NotifyAsync(db, At(11, 12), default));
        Assert.Equal(0, await DepartureReminder.NotifyAsync(db, At(11, 20), default));
        Assert.Equal(5, (await db.Notifications.SingleAsync()).RecipientUserId);
        PunchAt(db, me, day, 11, 30).Kind = PunchKind.Return;
        db.SaveChanges();
        Assert.Equal(0, await DepartureReminder.NotifyAsync(db, At(12, 0), default));
    }

    [Fact]
    public async Task A_forgotten_return_is_asked_for_as_a_return()
    {
        var (db, me, day) = ShiftRig();
        foreach (var (h, k) in new[] { (8, PunchKind.In), (10, PunchKind.Departure) }) PunchAt(db, me, day, h).Kind = k;
        PunchAt(db, me, day, 15).Kind = PunchKind.Out;
        db.SaveChanges();
        await HrDesk(db).ProcessAsync(new ProcessAttendanceRequest(day, day));
        Assert.Equal(300, (await db.AttendanceExceptions.SingleAsync()).Minutes);   // out until they punched again

        Assert.Equal("نوع البصمة غير صالح", (await Corrections(db).CreateAsync(new CreatePunchCorrectionRequest(day, "10:40", "نسيت", "Lunch"))).Error);
        var sent = (await Corrections(db).CreateAsync(new CreatePunchCorrectionRequest(day, "10:40", "نسيت", "Return"))).Value!;
        Assert.Equal("Return", sent.Kind);
        var request = new ApprovalRequest { SourceId = sent.Id, RequestType = PunchCorrectionService.RequestType };
        Assert.Contains("عودة", (await CorrectionEffect(db).DescribeAsync(request, default)).Fields.Single(f => f.Key == "punchAt").Value);
        await CorrectionEffect(db).OnApprovedAsync(request, default);
        Assert.Equal(40, (await db.AttendanceExceptions.SingleAsync()).Minutes);
    }
}
