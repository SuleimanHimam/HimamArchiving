using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>Management's decisions on punches, 2026-12-15 (interim): HR accepts or not, what was refused is kept, and a forgotten
/// punch is asked for.</summary>
public partial class HrPhase2Tests
{
    private const long HrUser = 6;

    private static AttendanceService HrDesk(AppDbContext db, long user = HrUser, long unit = Unit) =>
        new(db, new StaffScope(unit, "HrAttendance.View", "HrAttendance.Edit"), new MutableCurrentUser { UserId = user }, new NoopAuditWriter());

    /// <summary>An employee on an eight to three shift, with the working day four days back and more to choose from.</summary>
    private static (AppDbContext Db, Employee Me, DateOnly Day) ShiftRig()
    {
        var db = NewDb();
        var me = AddEmployee(db, "T-1", userId: 5);
        var shift = new ShiftType { Code = "DAY", Name = "دوام", StartTime = new(8, 0), EndTime = new(15, 0) };
        db.Add(shift);
        db.SaveChanges();
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.DefaultShiftTypeId, Value = shift.Id.ToString() });
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.PunchCorrectionWorkflow, Value = Workflow.ToString() });
        db.SaveChanges();
        var day = HrCommon.TodayLocal().AddDays(-4);
        while (FriSat.Contains(day.DayOfWeek)) day = day.AddDays(-1);
        return (db, me, day);
    }

    private static AttendancePunch PunchAt(AppDbContext db, Employee e, DateOnly day, int hour, int minute = 0, PunchSource source = PunchSource.Device)
    {
        var p = new AttendancePunch { EmployeeId = e.Id, Source = source, PunchedAt = HrCommon.ToUtc(day.ToDateTime(new TimeOnly(hour, minute))) };
        db.AttendancePunches.Add(p);
        db.SaveChanges();
        return p;
    }

    [Fact]
    public async Task A_punch_on_a_leave_day_is_taken_and_listed_for_review_whatever_it_came_from()
    {
        var (db, me, day) = ShiftRig();
        var annual = new LeaveType { Code = "ANNUAL", Name = "سنوية", Kind = LeaveKind.Leave, Unit = LeaveUnit.Days };
        var mission = new LeaveType { Code = "MISSION", Name = "مهمة", Kind = LeaveKind.Mission, Unit = LeaveUnit.Days };
        db.AddRange(annual, mission);
        db.SaveChanges();
        db.LeaveRequests.AddRange(
            new LeaveRequest { EmployeeId = me.Id, LeaveTypeId = annual.Id, FromDate = day, ToDate = day, Quantity = 1, Reason = "سبب", Status = LeaveRequestStatus.Approved },
            new LeaveRequest { EmployeeId = me.Id, LeaveTypeId = mission.Id, FromDate = day.AddDays(-1), ToDate = day.AddDays(-1), Quantity = 1, Reason = "سبب", Status = LeaveRequestStatus.Approved });
        db.SaveChanges();
        var onLeave = PunchAt(db, me, day, 9);
        PunchAt(db, me, day.AddDays(-1), 9);                                  // on a mission: at work
        PunchAt(db, me, day, 10, source: PunchSource.Correction);             // somebody approved it

        var only = Assert.Single((await HrDesk(db).DoubtfulAsync(day.AddDays(-2), day)).Value!.Punches);
        Assert.Equal((onLeave.Id, "OnLeave", "Device", true), (only.Id, Assert.Single(only.Doubts), only.Source, only.CanDecide));
        Assert.Null(only.Latitude);
    }

    [Fact]
    public async Task A_punch_hr_does_not_accept_stays_and_counts_for_nothing()
    {
        var (db, me, day) = ShiftRig();
        var first = PunchAt(db, me, day, 8);
        PunchAt(db, me, day, 15);
        var hr = HrDesk(db);
        await hr.ProcessAsync(new ProcessAttendanceRequest(day, day));
        Assert.Empty(db.AttendanceExceptions);

        Assert.Equal("السبب مطلوب", (await hr.DecideAsync(first.Id, new DecidePunchRequest("Rejected", " "))).Error);
        Assert.True((await hr.DecideAsync(first.Id, new DecidePunchRequest("Rejected", "من خارج الموقع"))).Succeeded);
        Assert.Equal(AttendanceExceptionKind.MissingPunch, (await db.AttendanceExceptions.SingleAsync()).Kind);   // the day is matched again at once
        Assert.Equal("15:00", (await hr.DayAsync(day, null)).Single().FirstIn);
        Assert.Contains(await db.Notifications.ToListAsync(), n => n.RecipientUserId == 5 && n.Body!.Contains("من خارج الموقع"));
        var mine = (await new AttendanceService(db, new Scope(), new TestCurrentUser(), new NoopAuditWriter()).MineAsync(day.Year, day.Month)).Value!.Single(d => d.Date == day);
        Assert.Equal([(true, "من خارج الموقع"), (false, null)], mine.Punches!.Select(p => (p.Rejected, p.DecisionNote)));

        // Changed, with a reason: it counts again.
        Assert.Equal("السبب مطلوب", (await hr.DecideAsync(first.Id, new DecidePunchRequest("Accepted", null))).Error);
        Assert.True((await hr.DecideAsync(first.Id, new DecidePunchRequest("Accepted", "تبيّن وجوده"))).Succeeded);
        Assert.Empty(db.AttendanceExceptions);
        Assert.Equal((2, HrUser), (await db.AttendancePunches.CountAsync(), (await db.AttendancePunches.FirstAsync(p => p.Id == first.Id)).DecidedBy!.Value));
    }

    [Fact]
    public async Task A_punch_is_decided_within_ones_units_by_somebody_else_and_before_the_month_closes()
    {
        var (db, me, day) = ShiftRig();
        var p = PunchAt(db, me, day, 8);
        var yes = new DecidePunchRequest("Accepted", null);
        Assert.Equal("البصمة غير موجودة", (await HrDesk(db, unit: 99).DecideAsync(p.Id, yes)).Error);
        Assert.Equal("لا تراجع بصمتك بنفسك", (await HrDesk(db, user: 5).DecideAsync(p.Id, yes)).Error);
        Assert.False((await HrDesk(db).DecideAsync(p.Id, new DecidePunchRequest("7", "x"))).Succeeded);
        db.AttendancePeriods.Add(new AttendancePeriod { Year = day.Year, Month = day.Month, ClosedAt = DateTime.UtcNow });
        db.SaveChanges();
        Assert.Equal("الشهر مقفل", (await HrDesk(db).DecideAsync(p.Id, yes)).Error);
    }

    [Fact]
    public async Task What_was_not_taken_is_kept_with_its_reason_and_without_the_place()
    {
        var (db, me, svc) = PunchRig();
        await svc.PunchAsync(new LocationPunchRequest(SiteLat + 3 * Metres100, SiteLng, 20, "dev-1"));
        await svc.PunchAsync(new LocationPunchRequest(SiteLat + 3 * Metres100, SiteLng, 20, "dev-1"));   // the same try again
        await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 900));
        Assert.True((await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Succeeded);
        await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10));

        var today = HrCommon.TodayLocal();
        var kept = (await HrDesk(db).RefusedAsync(today, today)).Value!;
        Assert.Equal(["PoorAccuracy", "TooFar", "TooSoon"], kept.Select(r => r.Reason).Order());
        Assert.InRange(kept.Single(r => r.Reason == "TooFar").DistanceMeters!.Value, 280, 320);
        Assert.DoesNotContain(typeof(RefusedPunch).GetProperties(), p => p.Name is "Latitude" or "Longitude");
        Assert.Empty((await HrDesk(db, unit: 99).RefusedAsync(today, today)).Value!);

        // Switched off, or no employee behind the login: there was no try to keep.
        var off = PunchRig(on: false);
        await off.Svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10));
        Assert.Empty(off.Db.RefusedPunches);
    }

    [Fact]
    public async Task The_minutes_between_two_punches_are_a_setting()
    {
        var (db, me, svc) = PunchRig();
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.PunchMinMinutes, Value = "2" });
        db.AttendancePunches.Add(new AttendancePunch { EmployeeId = me.Id, Source = PunchSource.Device, PunchedAt = DateTime.UtcNow.AddMinutes(-3) });
        db.SaveChanges();
        Assert.True((await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Succeeded);
        Assert.Contains("بين بصمتين 2 د", (await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Error);
    }

    // ---- «تصحيح بصمة» ----

    private static PunchCorrectionService Corrections(AppDbContext db, long user = 5) =>
        new(db, new Scope(false), new MutableCurrentUser { UserId = user }, new NoopAuditWriter(), new StubApprovals());
    private static PunchCorrectionEffectHandler CorrectionEffect(AppDbContext db) => new(db, new NoopAuditWriter());

    [Fact]
    public async Task A_forgotten_punch_is_asked_for_and_once_approved_completes_the_day()
    {
        var (db, me, day) = ShiftRig();
        PunchAt(db, me, day, 8);
        await HrDesk(db).ProcessAsync(new ProcessAttendanceRequest(day, day));
        Assert.Equal(AttendanceExceptionKind.MissingPunch, (await db.AttendanceExceptions.SingleAsync()).Kind);

        var sent = await Corrections(db).CreateAsync(new CreatePunchCorrectionRequest(day, "15:00", "نسيت الخروج"));
        Assert.True(sent.Succeeded, sent.Error);
        Assert.Equal((day, "15:00", "Submitted"), (sent.Value!.Date, sent.Value.Time, sent.Value.Status));
        Assert.Contains("بانتظار الاعتماد", (await Corrections(db).CreateAsync(new CreatePunchCorrectionRequest(day, "15:00", "ثانية"))).Error);
        Assert.Single(await db.AttendancePunches.ToListAsync());   // nothing until it is approved

        var request = new ApprovalRequest { SourceId = sent.Value.Id, RequestType = PunchCorrectionService.RequestType };
        var asked = await CorrectionEffect(db).DescribeAsync(request, default);
        Assert.Equal("08:00", asked.Fields.Single(f => f.Key == "dayPunches").Value);
        await CorrectionEffect(db).OnApprovedAsync(request, default);

        var made = await db.AttendancePunches.SingleAsync(p => p.Source == PunchSource.Correction);
        Assert.Equal(("نسيت الخروج", HrCommon.ToUtc(day.ToDateTime(new TimeOnly(15, 0)))), (made.Note, made.PunchedAt));
        Assert.Empty(db.AttendanceExceptions);
        Assert.Equal("Approved", (await Corrections(db).MineAsync()).Single().Status);
        Assert.Contains("مسجّلة في هذا الوقت", (await Corrections(db).CreateAsync(new CreatePunchCorrectionRequest(day, "15:00", "x"))).Error);
    }

    [Fact]
    public async Task A_correction_takes_a_reason_a_past_time_an_open_month_and_a_path()
    {
        var (db, _, day) = ShiftRig();
        var svc = Corrections(db);
        Assert.Contains("السبب مطلوب", (await svc.CreateAsync(new(day, "08:00", " "))).Error);
        Assert.Contains("وقت البصمة", (await svc.CreateAsync(new(day, "8 صباحاً", "x"))).Error);
        Assert.Contains("لم يأتِ بعد", (await svc.CreateAsync(new(HrCommon.TodayLocal().AddDays(1), "08:00", "x"))).Error);
        Assert.Contains("غير مرتبط", (await Corrections(db, user: 99).CreateAsync(new(day, "08:00", "x"))).Error);

        var waiting = (await svc.CreateAsync(new(day, "08:00", "x"))).Value!;
        db.AttendancePeriods.Add(new AttendancePeriod { Year = day.Year, Month = day.Month, ClosedAt = DateTime.UtcNow });
        db.SaveChanges();
        Assert.Equal("الشهر مقفل", (await svc.CreateAsync(new(day, "09:00", "x"))).Error);
        await Assert.ThrowsAsync<DomainException>(() => CorrectionEffect(db).OnApprovedAsync(new ApprovalRequest { SourceId = waiting.Id }, default));
        db.AttendancePeriods.RemoveRange(db.AttendancePeriods);
        db.HrSettings.Remove(db.HrSettings.Single(s => s.Key == HrSettingKeys.PunchCorrectionWorkflow));
        db.SaveChanges();
        Assert.Contains("لم يُحدَّد مسار", (await svc.CreateAsync(new(day, "09:00", "x"))).Error);
    }

    [Fact]
    public async Task A_refused_correction_keeps_the_reason_and_is_nobody_elses_to_read()
    {
        var (db, _, day) = ShiftRig();
        AddEmployee(db, "T-2", userId: HrUser);
        var c = (await Corrections(db).CreateAsync(new(day, "08:00", "x"))).Value!;
        await CorrectionEffect(db).OnRejectedAsync(new ApprovalRequest { SourceId = c.Id }, "كنت غائباً", default);
        Assert.Equal(("Rejected", "كنت غائباً"), ((await Corrections(db).MineAsync()).Single().Status, (await Corrections(db).MineAsync()).Single().DecisionNote));
        Assert.Empty(db.AttendancePunches);
        Assert.Empty(await Corrections(db, HrUser).MineAsync());
        Assert.False((await Corrections(db, HrUser).ProgressAsync(c.Id)).Succeeded);
        Assert.Contains("لا يُسحب", (await Corrections(db).WithdrawAsync(c.Id, "x")).Error);
    }

    [Fact]
    public async Task The_direct_managers_path_is_put_in_place_once_and_one_chosen_later_stays()
    {
        var db = NewDb();
        await DbSeeder.SeedPunchCorrectionPathAsync(db, default);
        await DbSeeder.SeedPunchCorrectionPathAsync(db, default);
        var path = await db.WorkflowDefinitions.Include(d => d.Stages).SingleAsync(d => d.Name == DbSeeder.PunchCorrectionWorkflowName);
        Assert.Equal((DynamicAssignmentType.DepartmentHead, true), (path.Stages.Single().AssignmentType, path.Stages.Single().IsFinal));
        Assert.Equal(path.Id, (await HrCommon.SettingsAsync(db, default)).PunchCorrectionWorkflowId);

        Assert.True((await new HrCalendarService(db, new Scope(), new NoopAuditWriter()).SaveSettingsAsync(new SaveHrSettingsRequest("Friday", null, null, PunchCorrectionWorkflowId: Workflow))).Succeeded);
        await DbSeeder.SeedPunchCorrectionPathAsync(db, default);
        Assert.Equal(Workflow, (await HrCommon.SettingsAsync(db, default)).PunchCorrectionWorkflowId);
    }
}
