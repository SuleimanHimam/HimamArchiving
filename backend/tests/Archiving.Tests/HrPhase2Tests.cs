using System.Reflection;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Application.Features.Organization;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>HR phases 2–3: calendar, leave, shifts, attendance, payroll. Every figure is illustrative test data.</summary>
public partial class HrPhase2Tests
{
    private const long Unit = 10, Workflow = 7;
    private static readonly HashSet<DayOfWeek> FriSat = [DayOfWeek.Friday, DayOfWeek.Saturday];

    private sealed class Scope(bool allowed = true) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(allowed);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(allowed);
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(Unit);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([Unit]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(allowed);
    }

    private sealed class StubApprovals : IApprovalService
    {
        public Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest r, CancellationToken ct = default) =>
            Task.FromResult(Result<ApprovalRequestDto>.Ok(new ApprovalRequestDto(0, "REQ", r.RequestType, r.SourceModule, r.SourceId, r.Title,
                "Pending", null, DateTime.UtcNow, null, null)));
        public Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ApprovalRequestDto>>([]);
        public Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ApprovalInboxItem>>([]);
        public Task<ApprovalProgressDto?> ProgressAsync(long approvalRequestId, CancellationToken ct = default) => Task.FromResult<ApprovalProgressDto?>(null);
        public Task<Result<ApprovalRequestDto>> ResubmitAsync(long approvalRequestId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result<bool>> WithdrawAsync(long approvalRequestId, string reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(new TestCurrentUser())).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.Add(new OrgUnit { Id = Unit, InstitutionId = 1, Name = "دائرة أ" });
        db.Users.Add(new User { Id = 5, FullName = "محاسب تجريبي", Email = "a@test.invalid" });
        db.Users.Add(new User { Id = 6, FullName = "مدقق تجريبي", Email = "b@test.invalid" });
        db.WorkflowDefinitions.Add(new WorkflowDefinition { Id = Workflow, Name = "مسار تجريبي", IsActive = true });
        db.NumberingTemplates.Add(new NumberingTemplate { EntityType = LeaveEffectHandler.Numbering, Pattern = "HR-LV-{YYYY}-{SEQ:5}" });
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.WeekendDays, Value = "Friday,Saturday" });
        db.SaveChanges();
        return db;
    }

    private static Employee AddEmployee(AppDbContext db, string number, long? userId = null, EmployeeCategory cat = EmployeeCategory.Civil)
    {
        var e = new Employee { EmployeeNumber = number, FullName = $"موظف {number}", Category = cat, OrgUnitId = Unit, JobTitle = "وظيفة", UserId = userId };
        db.Employees.Add(e);
        db.SaveChanges();
        return e;
    }

    [Fact]
    public async Task My_month_shows_the_days_to_come_as_planned_but_not_a_draft_roster()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1", userId: 5);
        db.Sites.Add(new Site { Id = 40, Code = "S-1", Name = "معبر تجريبي" });
        e.SiteId = 40;
        var normal = new ShiftType { Code = "DAY", Name = "دوام", StartTime = new(8, 0), EndTime = new(15, 0) };
        var night = new ShiftType { Code = "NIGHT", Name = "ليلي", StartTime = new(22, 0), EndTime = new(6, 0) };
        var annual = new LeaveType { Code = "ANNUAL", Name = "سنوية", Kind = LeaveKind.Leave, Unit = LeaveUnit.Days };
        db.AddRange(normal, night, annual);
        db.SaveChanges();
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.DefaultShiftTypeId, Value = normal.Id.ToString() });
        var next = HrCommon.TodayLocal().AddMonths(1);
        var first = new DateOnly(next.Year, next.Month, 1);
        var workdays = Enumerable.Range(0, 10).Select(first.AddDays).Where(d => !FriSat.Contains(d.DayOfWeek)).ToList();
        var (rostered, off) = (workdays[0], workdays[1]);
        db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = e.Id, Date = rostered, Kind = RosterCellKind.Shift, ShiftTypeId = night.Id, SiteId = 40 });
        var roster = new ShiftRoster { SiteId = 40, Year = first.Year, Month = first.Month };
        db.ShiftRosters.Add(roster);
        db.LeaveRequests.Add(new LeaveRequest { EmployeeId = e.Id, LeaveTypeId = annual.Id, FromDate = off, ToDate = off, Quantity = 1, Reason = "سبب", Status = LeaveRequestStatus.Approved });
        db.SaveChanges();
        var svc = new AttendanceService(db, new Scope(), new TestCurrentUser(), new NoopAuditWriter());

        var days = (await svc.MineAsync(first.Year, first.Month)).Value!;
        Assert.Equal(DateTime.DaysInMonth(first.Year, first.Month), days.Count);
        Assert.Equal(("Planned", "دوام"), days.Where(d => d.Date == rostered).Select(d => (d.State, d.ShiftName!)).Single());
        Assert.Equal("Leave", days.Single(d => d.Date == off).State);
        Assert.All(days.Where(d => FriSat.Contains(d.Date.DayOfWeek)), d => Assert.Equal("Rest", d.State));

        roster.Status = RosterStatus.Published;
        db.SaveChanges();
        Assert.Equal("ليلي", (await svc.MineAsync(first.Year, first.Month)).Value!.Single(d => d.Date == rostered).ShiftName);
    }

    // ================= pure rules =================

    [Fact]
    public void Working_days_skip_weekend_and_holidays()
    {
        // Tue 1 Dec 2026 → Sun 6 Dec; Thursday 3rd is a holiday; Fri/Sat weekend → Tue, Wed, Sun.
        var holidays = new HashSet<DateOnly> { new(2026, 12, 3) };
        Assert.Equal(3, WorkCalendar.CountDays(new(2026, 12, 1), new(2026, 12, 6), true, FriSat, holidays));
        Assert.Equal(6, WorkCalendar.CountDays(new(2026, 12, 1), new(2026, 12, 6), false, FriSat, holidays));
        Assert.Equal(0, WorkCalendar.CountDays(new(2026, 12, 6), new(2026, 12, 1), true, FriSat, holidays));
        Assert.Equal(1.5m, WorkCalendar.Hours(new(9, 0), new(10, 30)));
        Assert.Equal(0m, WorkCalendar.Hours(new(10, 0), new(9, 0)));
        Assert.Equal(FriSat, WorkCalendar.ParseWeekend(" friday, Saturday ,nonsense"));
    }

    [Fact]
    public void Attendance_classifier_finds_absent_missing_late_and_early()
    {
        var d = new DateOnly(2026, 10, 5);
        var w = AttendanceClassifier.Window(d, new(8, 0), new(15, 0), 10);
        DateTime At(int h, int m) => d.ToDateTime(new TimeOnly(h, m));

        Assert.Equal(AttendanceExceptionKind.Absent, Assert.Single(AttendanceClassifier.Classify(w, [])).Kind);
        Assert.Equal(AttendanceExceptionKind.MissingPunch, Assert.Single(AttendanceClassifier.Classify(w, [At(8, 0)])).Kind);
        Assert.Empty(AttendanceClassifier.Classify(w, [At(8, 10), At(14, 55)]));        // inside grace both ends
        var late = Assert.Single(AttendanceClassifier.Classify(w, [At(8, 30), At(15, 0)]));
        Assert.Equal((AttendanceExceptionKind.Late, 30), (late.Kind, late.Minutes));
        var early = Assert.Single(AttendanceClassifier.Classify(w, [At(7, 55), At(14, 0)]));
        Assert.Equal((AttendanceExceptionKind.EarlyLeave, 60), (early.Kind, early.Minutes));
    }

    [Fact]
    public void Night_shift_crosses_midnight()
    {
        var d = new DateOnly(2026, 10, 5);
        var w = AttendanceClassifier.Window(d, new(23, 0), new(7, 0), 0);
        Assert.Equal(d.AddDays(1).ToDateTime(new TimeOnly(7, 0)), w.EndLocal);
        Assert.Empty(AttendanceClassifier.Classify(w, [d.ToDateTime(new TimeOnly(22, 55)), d.AddDays(1).ToDateTime(new TimeOnly(7, 2))]));
    }

    [Fact]
    public void Dated_rate_prefers_the_category_row_then_the_latest_date()
    {
        var rows = new[]
        {
            (From: new DateOnly(2026, 1, 1), Cat: (EmployeeCategory?)null, V: 100m),
            (From: new DateOnly(2026, 6, 1), Cat: (EmployeeCategory?)null, V: 110m),
            (From: new DateOnly(2026, 3, 1), Cat: (EmployeeCategory?)EmployeeCategory.Military, V: 200m),
            (From: new DateOnly(2027, 1, 1), Cat: (EmployeeCategory?)EmployeeCategory.Military, V: 999m),
        }.Select(r => new Tuple<DateOnly, EmployeeCategory?, decimal>(r.From, r.Cat, r.V)).ToList();
        var on = new DateOnly(2026, 10, 31);
        Assert.Equal(200m, DatedRate.Pick(rows, on, EmployeeCategory.Military, r => r.Item1, r => r.Item2)!.Item3);
        Assert.Equal(110m, DatedRate.Pick(rows, on, EmployeeCategory.Civil, r => r.Item1, r => r.Item2)!.Item3);
        Assert.Null(DatedRate.Pick(rows, new DateOnly(2025, 1, 1), EmployeeCategory.Civil, r => r.Item1, r => r.Item2));
    }

    [Fact]
    public void Tax_is_progressive_per_bracket()
    {
        (decimal, decimal?, decimal)[] brackets = [(0, 3000, 0), (3000, 5000, 10), (5000, null, 20)];
        Assert.Equal(0m, TaxCalculator.Monthly(2500, brackets));
        Assert.Equal(90m, TaxCalculator.Monthly(3900, brackets));
        Assert.Equal(400m, TaxCalculator.Monthly(6000, brackets));   // 2000×10% + 1000×20%
        Assert.Equal(0m, TaxCalculator.Monthly(-5, brackets));
    }

    [Fact]
    public void Payroll_calculator_builds_lines_and_taxes_after_pre_tax_deductions()
    {
        PayLineInput[] elements =
        [
            new(1, "BASIC", "أساسي", PayElementKind.Earning, PayElementMethod.Basic, true, false, 4000, 1),
            new(2, "TRANS", "مواصلات", PayElementKind.Earning, PayElementMethod.Fixed, true, false, 300, 1),
            new(3, "OT", "إضافي", PayElementKind.Earning, PayElementMethod.PerUnit, false, false, 20, 5),
            new(4, "PENS", "تقاعد", PayElementKind.Deduction, PayElementMethod.PercentOfBasic, false, true, 10, 1),
            new(5, "TAX", "ضريبة", PayElementKind.Deduction, PayElementMethod.Tax, false, false, 0, 1),
        ];
        var r = PayrollCalculator.Calculate(elements, [(0m, 3000m, 0m), (3000m, null, 10m)]);
        Assert.Equal(4400m, r.Gross);                                         // 4000 + 300 + 100
        Assert.Equal(400m, r.Lines.Single(l => l.Code == "PENS").Amount);
        Assert.Equal(90m, r.Lines.Single(l => l.Code == "TAX").Amount);       // (4300 − 400 − 3000) × 10%
        Assert.Equal(490m, r.Deductions);
        Assert.Equal(3910m, r.Net);
    }

    [Fact]
    public void Disbursement_pays_the_larger_of_minimum_and_share_capped_at_owed()
    {
        Assert.Equal(2807m, DisbursementCalculator.Paid(4010, 0, 70, 2000, 5));          // 70% of net
        Assert.Equal(2000m, DisbursementCalculator.Paid(2500, 0, 70, 2000, 5));          // minimum wins
        Assert.Equal(1500m, DisbursementCalculator.Paid(1500, 0, 70, 2000, 5));          // never more than owed
        Assert.Equal(2850m, DisbursementCalculator.Paid(3000, 1000, 70, 2000, 75));      // 2100 + 750 of the arrears
    }

    // ================= leave =================

    private static (LeaveService Service, LeaveType Type) LeaveSetup(AppDbContext db, bool substitute = false, bool permission = true)
    {
        var t = new LeaveType
        {
            Code = "ANNUAL", Name = "إجازة تجريبية", Kind = LeaveKind.Leave, Unit = LeaveUnit.Days, AnnualEntitlement = 14,
            MaxCarryOver = 5, RequiresSubstitute = substitute, WorkflowDefinitionId = Workflow,
        };
        db.LeaveTypes.Add(t);
        db.PublicHolidays.Add(new PublicHoliday { Date = new DateOnly(2026, 12, 3), Name = "عطلة تجريبية" });
        db.SaveChanges();
        return (new LeaveService(db, new Scope(permission), new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals()), t);
    }

    private static async Task ApproveAsync(AppDbContext db, long leaveId, WorkflowStatus status = WorkflowStatus.Completed, string? note = null,
        long? requester = null)
    {
        var request = new ApprovalRequest { Number = $"REQ-{leaveId}", RequestType = LeaveService.RequestType, SourceModule = "HR", SourceId = leaveId, Title = "t",
            RequesterUserId = requester };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();
        var effect = new LeaveEffectHandler(db, new NumberingService(db, new NoopAuditWriter()), new NoopAuditWriter());
        await new ApprovalOutcomeHandler(db, [effect]).HandleAsync(request.Id, status, note, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    /// <summary>Someone with the named permissions only, in unit <paramref name="unit"/>.</summary>
    private sealed class StaffScope(long unit, params string[] permissions) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(permissions.Contains(code));
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(unit);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([unit]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private static LeaveService LeaveAs(AppDbContext db, IAccessScope scope) =>
        new(db, scope, new TestCurrentUser(), new NoopAuditWriter(), new StubApprovals());

    // QA 73
    [Fact]
    public async Task Hr_staff_reach_the_units_under_their_own_and_the_rest_do_not()
    {
        var db = NewDb();
        var (_, type) = LeaveSetup(db);
        db.OrgUnits.AddRange(new OrgUnit { Id = 11, InstitutionId = 1, ParentId = Unit, Name = "قسم ب" },
            new OrgUnit { Id = 12, InstitutionId = 1, ParentId = 11, Name = "شعبة ج" }, new OrgUnit { Id = 20, InstitutionId = 1, Name = "دائرة أخرى" });
        db.SaveChanges();
        foreach (var (number, unit) in new[] { ("T-1", Unit), ("T-2", 11L), ("T-3", 12L), ("T-4", 20L) })
        {
            AddEmployee(db, number).OrgUnitId = unit;
            db.SaveChanges();
            db.LeaveRequests.Add(new LeaveRequest { EmployeeId = db.Employees.Single(e => e.EmployeeNumber == number).Id, LeaveTypeId = type.Id,
                FromDate = new(2026, 12, 1), ToDate = new(2026, 12, 1), Quantity = 1, Reason = "سبب", Status = LeaveRequestStatus.Submitted });
            db.SaveChanges();
        }

        var hr = LeaveAs(db, new StaffScope(Unit, "HrLeave.View", "HrLeave.Create", "HrLeave.Edit"));
        var head = LeaveAs(db, new StaffScope(Unit, "HrLeave.View"));
        Assert.Equal(3, (await hr.ListAsync(new LeaveListQuery())).TotalCount);
        Assert.Equal(3, (await hr.GrantYearAsync(2026)).Value!.Granted);
        Assert.Equal(1, (await head.ListAsync(new LeaveListQuery())).TotalCount);

        // Reading another's balances takes the view right, filing for them the right to.
        var own = db.Employees.Single(e => e.EmployeeNumber == "T-1").Id;
        Assert.True((await head.BalancesAsync(own, 2026)).Succeeded);
        Assert.False((await head.CheckAsync(new SaveLeaveRequest(own, type.Id, new(2026, 12, 8), new(2026, 12, 8), null, null, null, "سبب"), null)).Succeeded);
        Assert.False((await LeaveAs(db, new StaffScope(Unit)).BalancesAsync(own, 2026)).Succeeded);
    }

    // Authority meeting 28/12: one departure is three hours at most, an external leave is filed three days ahead,
    // and a head files a departure for their own staff.

    private static LeaveType Departure(AppDbContext db, decimal? cap = 3)
    {
        var t = new LeaveType { Code = "DEP3", Name = "مغادرة تجريبية", Kind = LeaveKind.Departure, Unit = LeaveUnit.Hours, DeductsBalance = false,
            MaxHoursPerRequest = cap, WorkflowDefinitionId = Workflow };
        db.LeaveTypes.Add(t);
        db.SaveChanges();
        return t;
    }

    private static SaveLeaveRequest Out(long employee, long type, DateOnly day, string from, string to) =>
        new(employee, type, day, day, from, to, null, "سبب");

    [Fact]
    public async Task A_departure_longer_than_its_cap_is_refused()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, _) = LeaveSetup(db);
        var depart = Departure(db);
        var day = HrCommon.TodayLocal().AddDays(10);

        var four = (await svc.CheckAsync(Out(e.Id, depart.Id, day, "08:00", "12:00"), null)).Value!;
        var three = (await svc.CheckAsync(Out(e.Id, depart.Id, day, "08:00", "11:00"), null)).Value!;

        Assert.Contains("3 ساعات على الأكثر", Assert.Single(four.Problems));
        Assert.Empty(three.Problems);
        Assert.False((await svc.CreateAsync(Out(e.Id, depart.Id, day, "08:00", "12:00"))).Succeeded);
    }

    [Fact]
    public async Task A_request_inside_its_notice_period_is_refused()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        type.MinNoticeDays = 3;
        db.SaveChanges();
        var today = HrCommon.TodayLocal();
        SaveLeaveRequest Days(int ahead) => new(e.Id, type.Id, today.AddDays(ahead), today.AddDays(ahead), null, null, null, "سبب");

        Assert.Contains((await svc.CheckAsync(Days(2), null)).Value!.Problems, p => p.Contains("قبل 3 أيام"));
        Assert.DoesNotContain((await svc.CheckAsync(Days(3), null)).Value!.Problems, p => p.Contains("قبل 3 أيام"));
    }

    /// <summary>A head of <paramref name="unit"/> with the view right only, as the seeded Manager role has.</summary>
    private sealed class HeadScope(long unit) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(code is "HrLeave.View" or "SelfService.Create");
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(unit);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([unit]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([unit]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    [Fact]
    public async Task A_head_files_a_departure_for_their_staff_but_not_a_leave_and_not_for_another_unit()
    {
        var db = NewDb();
        var (_, leave) = LeaveSetup(db);
        var depart = Departure(db);
        db.OrgUnits.Add(new OrgUnit { Id = 20, InstitutionId = 1, Name = "دائرة أخرى" });
        db.SaveChanges();
        var mine = AddEmployee(db, "T-1");
        var other = AddEmployee(db, "T-2");
        other.OrgUnitId = 20;
        db.SaveChanges();
        var head = LeaveAs(db, new HeadScope(Unit));
        var day = HrCommon.TodayLocal().AddDays(10);

        var filed = await head.CreateAsync(Out(mine.Id, depart.Id, day, "09:00", "10:00"));
        var leaveFor = await head.CreateAsync(new SaveLeaveRequest(mine.Id, leave.Id, day, day, null, null, null, "سبب"));
        var elsewhere = await head.CreateAsync(Out(other.Id, depart.Id, day, "09:00", "10:00"));

        Assert.True(filed.Succeeded, filed.Error);
        Assert.Equal(mine.Id, filed.Value!.EmployeeId);
        Assert.Contains("موظف آخر", leaveFor.Error);
        Assert.Contains("موظف آخر", elsewhere.Error);
        Assert.True((await head.SubmitAsync(filed.Value.Id)).Succeeded);
    }

    // QA 78
    [Fact]
    public async Task Departures_count_against_the_month_and_going_over_is_told_not_refused()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, _) = LeaveSetup(db);
        var depart = new LeaveType { Code = "DEPART", Name = "مغادرة تجريبية", Kind = LeaveKind.Departure, Unit = LeaveUnit.Hours, DeductsBalance = false,
            MonthlyLimitHours = 7, WorkflowDefinitionId = Workflow };
        db.LeaveTypes.Add(depart);
        db.SaveChanges();
        void Took(DateOnly day, decimal hours, LeaveRequestStatus status) => db.LeaveRequests.Add(new LeaveRequest
            { EmployeeId = e.Id, LeaveTypeId = depart.Id, FromDate = day, ToDate = day, FromTime = new(8, 0), ToTime = new(9, 0), Quantity = hours, Reason = "سبب", Status = status });
        Took(new(2026, 12, 1), 3, LeaveRequestStatus.Approved);
        Took(new(2026, 12, 2), 2, LeaveRequestStatus.Submitted);
        Took(new(2026, 12, 3), 5, LeaveRequestStatus.Rejected);
        Took(new(2026, 11, 30), 6, LeaveRequestStatus.Approved);   // last month's
        db.SaveChanges();

        var month = Assert.Single((await svc.DeparturesAsync(e.Id, 2026, 12)).Value!);
        Assert.Equal((7m, 3m, 2m, 2m, 0m), (month.LimitHours, month.Used, month.Pending, month.Remaining, month.Over));

        var check = (await svc.CheckAsync(new SaveLeaveRequest(e.Id, depart.Id, new(2026, 12, 7), new(2026, 12, 7), "10:00", "13:30", null, "سبب"), null)).Value!;
        Assert.Empty(check.Problems);
        Assert.Equal((1.5m, 0m), (check.Month!.Over, check.Month.Remaining));
    }

    [Fact]
    public void Doubtful_punches_are_told_by_device_point_accuracy_and_speed()
    {
        var at = new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc);
        PunchFact P(long id, long who, int day, double hour, decimal lat, int accuracy, string? device) =>
            new(id, who, at.AddDays(day).AddHours(hour), DateOnly.FromDateTime(at.AddDays(day)), lat, 35m, accuracy, device);
        List<PunchFact> punches =
        [
            P(1, 1, 0, 0, 32.000001m, 12, "A"), P(2, 2, 0, 0.1, 32.000002m, 12, "A"),                                             // one phone, two people
            P(3, 3, 0, 0, 32.1m, 12, "C"), P(4, 3, 1, 0, 32.1m, 12, "C"), P(5, 3, 2, 0, 32.1m, 12, "C"),                         // the same point on three days
            P(6, 4, 0, 0, 32.2m, 1, "D"),                                                                                         // to the metre
            P(7, 5, 0, 0, 32.0m, 12, "E"), P(8, 5, 0, 0.1, 32.5m, 12, "E"),                                                       // 55 km in six minutes
            P(9, 6, 0, 0, 32.3m, 12, "F"), P(10, 6, 1, 0, 32.300005m, 12, "G"), P(11, 6, 2, 0, 32.300009m, 12, "G"),             // a new phone, once
            P(12, 7, 0, 0, 32.4m, 12, null),
        ];
        var first = punches.Where(p => p.DeviceId != null).GroupBy(p => (p.EmployeeId, p.DeviceId!)).ToDictionary(g => g.Key, g => g.Min(p => p.Id));
        var doubts = PunchReview.Check(punches, first, new Dictionary<long, string> { [1] = "A", [2] = "A", [3] = "C", [4] = "D", [5] = "E", [6] = "F" });
        Assert.Equal([1L, 2, 3, 4, 5, 6, 8, 10], doubts.Keys.Order());
        Assert.Equal([PunchDoubt.SharedDevice, PunchDoubt.SharedDevice, PunchDoubt.SamePoint, PunchDoubt.TooExact, PunchDoubt.TooFast, PunchDoubt.NewDevice],
            new long[] { 1, 2, 3, 6, 8, 10 }.Select(id => Assert.Single(doubts[id])));
    }

    [Fact]
    public async Task The_report_of_doubtful_punches_keeps_to_the_callers_units_but_sees_a_phone_shared_beyond_them()
    {
        var db = NewDb();
        db.OrgUnits.Add(new OrgUnit { Id = 20, InstitutionId = 1, Name = "دائرة أخرى" });
        var (mine, other) = (AddEmployee(db, "T-1"), AddEmployee(db, "T-2"));
        other.OrgUnitId = 20;
        foreach (var e in new[] { mine, other })
            db.AttendancePunches.Add(new AttendancePunch { EmployeeId = e.Id, Source = PunchSource.Mobile, PunchedAt = new(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc),
                Latitude = 32m + e.Id / 1000m, Longitude = 35, AccuracyMeters = 10, DeviceId = "A", DeviceInfo = DeviceName.Of("Mozilla/5.0 (Linux; Android 14) Chrome/130 Mobile Safari/537") });
        db.SaveChanges();
        var svc = new AttendanceService(db, new StaffScope(Unit, "HrAttendance.View"), new TestCurrentUser(), new NoopAuditWriter());
        var report = (await svc.DoubtfulAsync(new(2026, 12, 1), new(2026, 12, 31))).Value!;
        var only = Assert.Single(report.Punches);
        Assert.Equal((1, mine.Id, "SharedDevice", "Android · Chrome", other.FullName), (report.Checked, only.EmployeeId, Assert.Single(only.Doubts), only.DeviceInfo, Assert.Single(only.SharedWith)));
        Assert.False((await svc.DoubtfulAsync(new(2026, 1, 1), new(2026, 12, 31))).Succeeded);
    }

    [Fact]
    public async Task An_employee_picks_a_substitute_from_around_their_unit_without_the_register()
    {
        var db = NewDb();
        db.OrgUnits.AddRange(new OrgUnit { Id = 11, InstitutionId = 1, ParentId = Unit, Name = "قسم ب" }, new OrgUnit { Id = 12, InstitutionId = 1, ParentId = 11, Name = "شعبة" },
            new OrgUnit { Id = 13, InstitutionId = 1, ParentId = Unit, Name = "قسم ج" });
        foreach (var (number, unit, user) in new (string, long, long?)[] { ("ME", 11, 5), ("SAME", 11, null), ("BELOW", 12, null), ("ABOVE", Unit, null), ("BESIDE", 13, null), ("GONE", 11, null) })
        {
            var e = AddEmployee(db, number, user);
            (e.OrgUnitId, e.Status) = (unit, number == "GONE" ? EmployeeStatus.Terminated : EmployeeStatus.Active);
        }
        db.SaveChanges();
        var list = (await LeaveAs(db, new StaffScope(11)).SubstitutesAsync()).Value!;
        Assert.Equal(["ABOVE", "BELOW", "SAME"], list.Select(s => s.EmployeeNumber).Order());
    }

    // QA 9/12, note 4
    [Fact]
    public async Task Leaves_that_took_the_weekend_give_it_back_once_and_the_calendar_shows_it_as_rest()
    {
        var db = NewDb();
        var (civil, shifts) = (AddEmployee(db, "T-1", userId: 5), AddEmployee(db, "T-2"));
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        // Thursday to Sunday, as counted before the weekend was left out; its every day locked on the roster.
        foreach (var e in new[] { civil, shifts })
        {
            var l = new LeaveRequest { Number = $"HR-LV-{e.Id}", EmployeeId = e.Id, LeaveTypeId = type.Id, FromDate = new(2026, 12, 10), ToDate = new(2026, 12, 13),
                Quantity = 4, Reason = "سبب", Status = LeaveRequestStatus.Approved };
            db.LeaveRequests.Add(l);
            db.SaveChanges();
            db.LeaveBalanceMovements.Add(LeaveService.Movement(e.Id, type.Id, 2026, -4, LeaveMovementKind.Taken, "LeaveRequest", l.Id, l.Number));
            for (var d = l.FromDate; d <= l.ToDate; d = d.AddDays(1))
                db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = e.Id, Date = d, Kind = RosterCellKind.Leave, LeaveRequestId = l.Id });
        }
        db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = shifts.Id, Date = new(2026, 12, 20), Kind = RosterCellKind.Rest });   // works by a roster
        db.SaveChanges();

        var first = (await svc.RecountYearAsync(2026)).Value!;
        Assert.Equal((1, 2m, 1), (first.Corrected, first.DaysReturned, first.Skipped));
        Assert.Equal(0, (await svc.RecountYearAsync(2026)).Value!.Corrected);
        var balance = Assert.Single((await svc.BalancesAsync(civil.Id, 2026)).Value!);
        Assert.Equal((2m, 12m), (balance.Taken, balance.Balance));
        Assert.Equal(4, Assert.Single((await svc.BalancesAsync(shifts.Id, 2026)).Value!).Taken);

        var attendance = new AttendanceService(db, new Scope(), new TestCurrentUser(), new NoopAuditWriter());
        string State(IReadOnlyList<AttendanceDayDto> days, long who, int day) => days.Single(d => d.EmployeeId == who && d.Date.Day == day).State;
        var mine = (await attendance.MineAsync(2026, 12)).Value!;
        Assert.Equal(["Leave", "Rest", "Rest", "Leave"], Enumerable.Range(10, 4).Select(d => State(mine, civil.Id, d)));
        Assert.Equal("Leave", State(await attendance.DayAsync(new(2026, 12, 11), null), shifts.Id, 11));
    }

    [Fact]
    public async Task A_day_of_rest_on_the_roster_stays_one_inside_a_leave()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        db.Sites.Add(new Site { Id = 40, Code = "S-1", Name = "معبر تجريبي" });
        db.ShiftRosters.Add(new ShiftRoster { SiteId = 40, Year = 2026, Month = 12, Status = RosterStatus.Published });
        db.ShiftAssignments.AddRange(
            new ShiftAssignment { EmployeeId = e.Id, Date = new(2026, 12, 10), Kind = RosterCellKind.Rest, SiteId = 40 },
            new ShiftAssignment { EmployeeId = e.Id, Date = new(2026, 12, 11), Kind = RosterCellKind.Shift, SiteId = 40 });
        db.SaveChanges();
        var created = (await svc.CreateAsync(new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 10), new(2026, 12, 11), null, null, null, "سبب"))).Value!;
        Assert.Equal(1, created.Quantity);   // the Friday they work, not the Thursday they rest
        await svc.SubmitAsync(created.Id);
        await ApproveAsync(db, created.Id);

        Assert.Equal([RosterCellKind.Rest, RosterCellKind.Leave], db.ShiftAssignments.OrderBy(a => a.Date).Select(a => a.Kind));
        Assert.Equal(1, (await svc.RecountYearAsync(2026)).Value!.Skipped);
    }

    // QA 9/12, notes 5 and 6
    [Fact]
    public async Task A_staffed_unit_is_not_disabled_and_an_employees_seat_is_not_handed_over()
    {
        var db = NewDb();
        db.OrgUnits.Add(new OrgUnit { Id = 11, InstitutionId = 1, ParentId = Unit, Name = "قسم ب", IsActive = true });
        db.Positions.Add(new Position { Id = 60, Title = "رئيس القسم", OrgUnitId = 11 });
        db.SaveChanges();
        var org = new OrganizationService(db, new NoopAuditWriter(), new TestCurrentUser());
        UpdateOrgUnitRequest Off(long id) => new(id == 11 ? Unit : null, "وحدة", null, null, OrgUnitType.Department, 0, IsActive: false);

        // On the seat by their file alone: no login yet.
        var e = AddEmployee(db, "T-1");
        (e.OrgUnitId, e.PositionId) = (11, 60);
        db.SaveChanges();
        Assert.False((await org.UpdateOrgUnitAsync(11, Off(11))).Succeeded);
        Assert.False((await org.UpdateOrgUnitAsync(Unit, Off(Unit))).Succeeded);   // nor the unit above
        Assert.Contains("مشغول", (await org.AssignOccupantAsync(60, new AssignOccupantRequest(6))).Error);

        e.Status = EmployeeStatus.Terminated;
        db.SaveChanges();
        Assert.True((await org.AssignOccupantAsync(60, new AssignOccupantRequest(6))).Succeeded);
        Assert.False((await org.UpdateOrgUnitAsync(11, Off(11))).Succeeded);       // the seat is held again
        db.Positions.Single(p => p.Id == 60).CurrentOccupantUserId = null;
        db.SaveChanges();
        Assert.True((await org.UpdateOrgUnitAsync(11, Off(11))).Succeeded);
    }

    [Fact]
    public async Task Approved_leave_deducts_working_days_numbers_it_and_locks_roster_cells()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        Assert.Equal(1, (await svc.GrantYearAsync(2026)).Value!.Granted);
        Assert.Equal(0, (await svc.GrantYearAsync(2026)).Value!.Granted);          // idempotent

        var req = new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 1), new(2026, 12, 6), null, null, null, "سبب");
        var check = (await svc.CheckAsync(req, null)).Value!;
        Assert.Equal((3m, 14m, 11m, true), (check.Quantity, check.Balance!.Value, check.BalanceAfter!.Value, check.Sufficient));

        var created = await svc.CreateAsync(req);
        Assert.True(created.Succeeded, created.Error);
        Assert.True((await svc.SubmitAsync(created.Value!.Id)).Succeeded);
        await ApproveAsync(db, created.Value.Id);

        var l = await db.LeaveRequests.SingleAsync();
        Assert.Equal(LeaveRequestStatus.Approved, l.Status);
        Assert.Equal("HR-LV-2026-00001", l.Number);
        Assert.Equal(11m, (await svc.BalancesAsync(e.Id, 2026)).Value!.Single().Balance);
        Assert.Equal(6, await db.ShiftAssignments.CountAsync(a => a.EmployeeId == e.Id && a.Kind == RosterCellKind.Leave));

        // The same days again overlap; more days than the balance are refused.
        Assert.False((await svc.CreateAsync(req)).Succeeded);
        var tooLong = await svc.CreateAsync(req with { FromDate = new(2026, 12, 13), ToDate = new(2026, 12, 31) });
        Assert.Equal("الرصيد لا يكفي", tooLong.Error);
    }

    [Fact]
    public async Task An_employee_who_filed_their_own_leave_is_told_the_result_once()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1", userId: 5);
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        var created = await svc.CreateAsync(new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        await svc.SubmitAsync(created.Value!.Id);

        await ApproveAsync(db, created.Value.Id, requester: 5);

        var told = Assert.Single(await db.Notifications.Where(n => n.RecipientUserId == 5).ToListAsync());
        Assert.Equal("approval:hr.leave", told.EntityType);
        // Named by the leave's own number (QA leave note 6), with the request number kept in the body.
        Assert.Equal("اعتُمد طلبك HR-LV-2026-00001", told.Title);
        Assert.Contains($"REQ-{created.Value.Id}", told.Body);
    }

    [Fact]
    public async Task A_pending_leave_shows_its_request_number_and_its_trail_only_to_its_owner_in_self_service()
    {
        var db = NewDb();
        var mine = AddEmployee(db, "T-1", userId: 5);        // TestCurrentUser is user 5
        var other = AddEmployee(db, "T-2", userId: 6);
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        var a = await svc.CreateAsync(new SaveLeaveRequest(mine.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        var b = await svc.CreateAsync(new SaveLeaveRequest(other.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        var request = new ApprovalRequest { Number = "REQ-2026-00077", RequestType = LeaveService.RequestType, SourceModule = "HR", SourceId = a.Value!.Id, Title = "t" };
        db.ApprovalRequests.Add(request);
        await db.SaveChangesAsync();
        (await db.LeaveRequests.SingleAsync(l => l.Id == a.Value.Id)).ApprovalRequestId = request.Id;
        await db.SaveChangesAsync();

        Assert.Equal("REQ-2026-00077", (await svc.MineAsync()).Single().RequestNumber);
        Assert.True((await svc.ProgressAsync(a.Value.Id, mineOnly: true)).Succeeded);
        Assert.False((await svc.ProgressAsync(b.Value!.Id, mineOnly: true)).Succeeded);   // a colleague's: not through self-service
        Assert.True((await svc.ProgressAsync(b.Value.Id, mineOnly: false)).Succeeded);   // HR scope reaches it
    }

    [Fact]
    public async Task Leave_filed_by_HR_tells_both_the_filer_and_the_employee()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1", userId: 5);
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        var created = await svc.CreateAsync(new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        await svc.SubmitAsync(created.Value!.Id);

        await ApproveAsync(db, created.Value.Id, WorkflowStatus.Rejected, "سبب الرفض", requester: 6);

        Assert.Equal("approval:hr.leave", (await db.Notifications.SingleAsync(n => n.RecipientUserId == 6)).EntityType);
        Assert.Equal("LeaveRequest", (await db.Notifications.SingleAsync(n => n.RecipientUserId == 5)).EntityType);
    }

    [Fact]
    public async Task Approved_leave_is_announced_to_HR_staff_of_that_unit_and_not_to_the_administrator()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1", userId: 5);
        db.OrgUnits.Add(new OrgUnit { Id = 11, InstitutionId = 1, Name = "دائرة ب" });
        db.Permissions.Add(new Permission { Id = 1, Resource = "HrLeave", Action = PermissionAction.Edit, Code = "HrLeave.Edit" });
        db.Roles.AddRange(new Role { Id = 1, Name = "System Administrator" }, new Role { Id = 2, Name = "HR" });
        db.RolePermissions.AddRange(new RolePermission { RoleId = 1, PermissionId = 1 }, new RolePermission { RoleId = 2, PermissionId = 1 });
        db.Users.AddRange(
            new User { Id = 20, FullName = "موارد أ", Email = "h1@test.invalid", OrgUnitId = Unit },
            new User { Id = 21, FullName = "موارد ب", Email = "h2@test.invalid", OrgUnitId = 11 },          // another unit
            new User { Id = 22, FullName = "موارد ج", Email = "h3@test.invalid", OrgUnitId = 11 },          // another unit, granted this one
            new User { Id = 23, FullName = "مدير النظام", Email = "h4@test.invalid", OrgUnitId = Unit },
            new User { Id = 24, FullName = "زميل", Email = "h5@test.invalid", OrgUnitId = Unit });           // same unit, not HR
        foreach (var (user, role) in new[] { (20L, 2L), (21L, 2L), (22L, 2L), (23L, 1L) }) db.UserRoles.Add(new UserRole { UserId = user, RoleId = role });
        db.UserOrgUnitAccess.Add(new UserOrgUnitAccess { UserId = 22, OrgUnitId = Unit });
        await db.SaveChangesAsync();
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        var created = await svc.CreateAsync(new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        await svc.SubmitAsync(created.Value!.Id);

        await ApproveAsync(db, created.Value.Id, requester: 5);

        var notices = await db.Notifications.Where(n => n.EntityType == "LeaveRequestNotice").ToListAsync();
        Assert.Equal([20, 22], notices.Select(n => n.RecipientUserId).Order());
        Assert.All(notices, n => Assert.Contains(e.FullName, n.Body));
    }

    [Fact]
    public async Task A_leave_is_printed_by_its_owner_once_submitted()
    {
        var db = NewDb();
        var mine = AddEmployee(db, "T-1", userId: 5);        // TestCurrentUser is user 5
        var other = AddEmployee(db, "T-2", userId: 6);
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        var a = await svc.CreateAsync(new SaveLeaveRequest(mine.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        var b = await svc.CreateAsync(new SaveLeaveRequest(other.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));

        Assert.Equal("لا يُطبع الطلب قبل تقديمه", (await svc.PrintAsync(a.Value!.Id, mineOnly: true)).Error);
        await svc.SubmitAsync(a.Value.Id);
        await svc.SubmitAsync(b.Value!.Id);

        var form = (await svc.PrintAsync(a.Value.Id, mineOnly: true)).Value!;
        Assert.Equal("%PDF"u8.ToArray(), form.Content[..4]);
        Assert.EndsWith(".pdf", form.FileName);
        Assert.False((await svc.PrintAsync(b.Value.Id, mineOnly: true)).Succeeded);   // a colleague's: not through self-service
        Assert.True((await svc.PrintAsync(b.Value.Id, mineOnly: false)).Succeeded);   // HR scope reaches it
    }

    [Fact]
    public void A_form_names_the_direct_manager_first_and_the_authority_only_at_the_end()
    {
        ApprovalStepDto Step(string stage, string action, int hour) => new(stage, stage, action, new DateTime(2026, 12, 1, hour, 0, 0), null);
        ApprovalStepDto[] steps = [Step("المدير", "Approved", 8), Step("الموارد", "Returned", 9), Step("الموارد", "Approved", 10)];

        var pending = LeaveFormPdf.Decisions(LeaveRequestStatus.Submitted, steps);
        Assert.Equal(("المدير", null), (pending.Direct!.StageName, pending.Final?.StageName));   // two of three: not the authority yet

        var done = LeaveFormPdf.Decisions(LeaveRequestStatus.Approved, [.. steps, Step("المدير العام", "Approved", 11)]);
        Assert.Equal(("المدير", "المدير العام"), (done.Direct!.StageName, done.Final!.StageName));

        var single = LeaveFormPdf.Decisions(LeaveRequestStatus.Approved, steps[..1]);
        Assert.Equal(("المدير", null), (single.Direct!.StageName, single.Final?.StageName));
    }

    [Fact]
    public void The_personnel_units_check_signs_its_own_section_and_is_no_managers_decision()
    {
        static ApprovalStepDto At(string stage, int hour, bool audit = false) => new(stage, "موظف", "Approved", new(2026, 12, 1, hour, 0, 0), null, IsHrAudit: audit);
        ApprovalStepDto[] steps = [At("تدقيق شؤون الموظفين", 8, audit: true), At("المدير", 9), At("المدير العام", 10)];
        var (direct, final) = LeaveFormPdf.Decisions(LeaveRequestStatus.Approved, steps);
        Assert.Equal(("المدير", "المدير العام", "تدقيق شؤون الموظفين"), (direct!.StageName, final!.StageName, LeaveFormPdf.HrAudit(steps)!.StageName));
        Assert.Null(LeaveFormPdf.HrAudit(steps[1..]));
    }

    [Fact]
    public async Task A_correction_has_its_own_column_and_leaves_entitlement_and_use_as_they_were()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        db.LeaveBalanceMovements.AddRange(
            LeaveService.Movement(e.Id, type.Id, 2026, -4, LeaveMovementKind.Taken, "LeaveRequest", 1, null),
            LeaveService.Movement(e.Id, type.Id, 2026, 1, LeaveMovementKind.Reversal, "LeaveRequest", 1, null),
            LeaveService.Movement(e.Id, type.Id, 2026, 1, LeaveMovementKind.Adjustment, "Manual", null, "تصحيح"),
            LeaveService.Movement(e.Id, type.Id, 2026, -3, LeaveMovementKind.Adjustment, "Manual", null, "تصحيح"));
        await db.SaveChangesAsync();
        var b = (await svc.BalancesAsync(e.Id, 2026)).Value!.Single();
        Assert.Equal((14m, -2m, 3m, 9m), (b.Entitled, b.Adjusted, b.Taken, b.Balance));
        Assert.Equal(b.Balance, b.Entitled + b.Adjusted - b.Taken);
    }

    // Tue 1 to Mon 7 December 2026: one Friday, one Saturday; Thursday 3rd is the holiday LeaveSetup adds.
    [Fact]
    public async Task Leave_days_follow_the_weekend_of_the_category_and_the_roster_before_it()
    {
        var db = NewDb();
        LeaveSetup(db);
        var site = new Site { Name = "معبر تجريبي", Code = "S1" };
        db.Sites.Add(site);
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.WeekendOf(EmployeeCategory.Military), Value = "" });
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.WeekendOf(EmployeeCategory.Contract), Value = "Friday" });
        db.SaveChanges();
        async Task<int> Days(Employee e) => (await HrCommon.WorkingDaysAsync(db, e, new(2026, 12, 1), new(2026, 12, 7), default)).Days;
        var civil = AddEmployee(db, "T-1");
        Assert.Equal(4, await Days(civil));   // the general weekend: Friday and Saturday
        Assert.Equal(5, await Days(AddEmployee(db, "T-2", cat: EmployeeCategory.Contract)));
        Assert.Equal(5, await Days(AddEmployee(db, "T-4", cat: EmployeeCategory.DailyWage)));   // Friday alone where nothing is set
        // Military staff work by a roster, and it is not out: every day, the holiday too.
        var soldier = AddEmployee(db, "T-3", cat: EmployeeCategory.Military);
        Assert.Equal(7, await Days(soldier));

        // Rostered: works the Friday and the holiday, rests the Tuesday. Only once the roster is published.
        void Cell(int day, RosterCellKind kind) => db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = civil.Id, Date = new(2026, 12, day), Kind = kind, SiteId = site.Id });
        Cell(1, RosterCellKind.Rest); Cell(3, RosterCellKind.Shift); Cell(4, RosterCellKind.Shift);
        var roster = new ShiftRoster { SiteId = site.Id, Year = 2026, Month = 12 };
        db.ShiftRosters.Add(roster);
        (civil.SiteId, soldier.SiteId) = (site.Id, site.Id);
        db.SaveChanges();
        Assert.Equal(7, await Days(civil));   // on a roster that is not out yet
        var off = new HrSetting { Key = HrSettingKeys.LeaveAllDaysBeforeRoster, Value = "false" };
        db.HrSettings.Add(off);
        db.SaveChanges();
        Assert.Equal((4, 6), (await Days(civil), await Days(soldier)));
        db.HrSettings.Remove(off);
        roster.Status = RosterStatus.Published;
        db.SaveChanges();
        Assert.Equal((5, 6), (await Days(civil), await Days(soldier)));
    }

    [Fact]
    public async Task HR_is_told_once_before_the_month_and_once_in_it_that_a_roster_is_incomplete()
    {
        var db = NewDb();
        var (crossing, office) = (new Site { Name = "معبر تجريبي", Code = "S1" }, new Site { Name = "المقر", Code = "S2" });
        var day = new ShiftType { Code = "D", Name = "صباحي", StartTime = new(8, 0), EndTime = new(15, 0) };
        db.AddRange(crossing, office, day);
        var role = new Role { Name = "موارد بشرية تجريبي" };
        var permission = new Permission { Code = "HrShifts.Edit" };
        db.AddRange(role, permission);
        db.SaveChanges();
        var (a, b, clerk, desk) = (AddEmployee(db, "T-1"), AddEmployee(db, "T-2", cat: EmployeeCategory.Military), AddEmployee(db, "T-3"), AddEmployee(db, "T-4"));
        (a.SiteId, b.SiteId, clerk.SiteId, desk.SiteId) = (crossing.Id, crossing.Id, crossing.Id, office.Id);
        db.AddRange(new RolePermission { RoleId = role.Id, PermissionId = permission.Id },
            new User { Id = 700, FullName = "موظف موارد", Email = "hr@test.invalid", OrgUnitId = a.OrgUnitId, IsActive = true },
            new UserRole { UserId = 700, RoleId = role.Id });
        var first = new DateOnly(HrCommon.TodayLocal().Year, HrCommon.TodayLocal().Month, 1).AddMonths(1);
        var last = first.AddMonths(1).AddDays(-1);
        for (var d = first; d <= last; d = d.AddDays(1))
            db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = a.Id, Date = d, Kind = RosterCellKind.Shift, ShiftTypeId = day.Id, SiteId = crossing.Id });
        db.SaveChanges();
        // This month is done with, so that only the next one is in question.
        db.ShiftRosters.Add(new ShiftRoster { SiteId = crossing.Id, Year = first.AddMonths(-1).Year, Month = first.AddMonths(-1).Month, GapNotifiedOn = first.AddMonths(-1) });
        db.SaveChanges();
        Task<List<Notification>> Told() => db.Notifications.Where(n => n.RecipientUserId == 700).OrderBy(n => n.Id).ToListAsync();

        Assert.Equal(0, await RosterGaps.NotifyAsync(db, first.AddDays(-6), default));
        Assert.Equal(1, await RosterGaps.NotifyAsync(db, first.AddDays(-5), default));
        Assert.Equal(0, await RosterGaps.NotifyAsync(db, first.AddDays(-4), default));
        var notice = Assert.Single(await Told());
        Assert.Contains(crossing.Name, notice.Title);
        // The soldier has no days; the clerk works no shifts and is not missed; the office has no roster.
        Assert.Contains("فارغة: 1", notice.Body);
        Assert.Contains("غير منشور", notice.Body);

        Assert.Equal(1, await RosterGaps.NotifyAsync(db, first, default));
        Assert.Equal(0, await RosterGaps.NotifyAsync(db, first.AddDays(1), default));
        Assert.Equal(2, (await Told()).Count);

        var gaps = (await new ShiftService(db, new Scope(), new NoopAuditWriter()).RosterAsync(crossing.Id, first.Year, first.Month)).Value!.Gaps!;
        Assert.Equal((b.Id, last.Day, 0), (Assert.Single(gaps.Employees).EmployeeId, gaps.Employees[0].Days, gaps.ShortShifts));
    }

    [Fact]
    public async Task A_published_and_complete_roster_is_not_reported_and_a_short_shift_is()
    {
        var db = NewDb();
        var site = new Site { Name = "معبر تجريبي", Code = "S1" };
        var day = new ShiftType { Code = "D", Name = "صباحي", StartTime = new(8, 0), EndTime = new(15, 0) };
        db.AddRange(site, day);
        db.SaveChanges();
        var e = AddEmployee(db, "T-1");
        e.SiteId = site.Id;
        var first = new DateOnly(HrCommon.TodayLocal().Year, HrCommon.TodayLocal().Month, 1).AddMonths(1);
        for (var d = first; d < first.AddMonths(1); d = d.AddDays(1))
            db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = e.Id, Date = d, Kind = RosterCellKind.Shift, ShiftTypeId = day.Id, SiteId = site.Id });
        var past = first.AddMonths(-1);
        db.ShiftRosters.AddRange(new ShiftRoster { SiteId = site.Id, Year = past.Year, Month = past.Month, GapNotifiedOn = past },
            new ShiftRoster { SiteId = site.Id, Year = first.Year, Month = first.Month, Status = RosterStatus.Published });
        db.SaveChanges();
        Assert.Equal(0, await RosterGaps.NotifyAsync(db, first.AddDays(-1), default));
        db.CoverageRules.Add(new CoverageRule { SiteId = site.Id, ShiftTypeId = day.Id, MinCount = 2 });
        db.SaveChanges();
        Assert.Equal(1, await RosterGaps.NotifyAsync(db, first.AddDays(-1), default));
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.RosterWarningDays, Value = "0" });
        db.SaveChanges();
        Assert.Equal(0, await RosterGaps.NotifyAsync(db, first, default));
    }

    [Fact]
    public async Task With_no_weekend_set_friday_and_saturday_are_off_and_each_category_can_be_set()
    {
        var db = NewDb();
        db.HrSettings.RemoveRange(db.HrSettings);
        db.SaveChanges();
        Assert.Equal(FriSat, (await HrCommon.SettingsAsync(db, default)).WeekendOf(EmployeeCategory.Civil).ToHashSet());
        var svc = new HrCalendarService(db, new Scope(), new NoopAuditWriter());
        var saved = await svc.SaveSettingsAsync(new SaveHrSettingsRequest("", null, null, Weekends: new Dictionary<string, string> { ["Military"] = "", ["Civil"] = "Friday" }));
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal(("Friday", "", "Friday,Saturday"), (saved.Value!.Weekends!["Civil"], saved.Value.Weekends["Military"], saved.Value.Weekends["Contract"]));
        Assert.False((await svc.SaveSettingsAsync(new SaveHrSettingsRequest("", null, null, Weekends: new Dictionary<string, string> { ["Other"] = "Friday" }))).Succeeded);
        Assert.False((await svc.SaveSettingsAsync(new SaveHrSettingsRequest("", null, null, Weekends: new Dictionary<string, string> { ["Civil"] = "Someday" }))).Succeeded);
    }

    [Theory]
    [InlineData(LeaveKind.Leave)]
    [InlineData(LeaveKind.Departure)]
    [InlineData(LeaveKind.Mission)]
    public void A_form_prints_whatever_it_is_given(LeaveKind kind)
    {
        var words = string.Join(' ', Enumerable.Repeat("كلام", 300));
        var run = new string('ط', 200);
        ApprovalStepDto[] steps = [new(run, run, "Approved", DateTime.UtcNow, null), new(words, words, "Rejected", DateTime.UtcNow, words)];
        var form = new LeaveForm(words, run, "<svg/>"u8.ToArray(), kind, run, run, LeaveRequestStatus.Rejected, run, run, words, run,
            LeaveUnit.Days, new(2026, 12, 1), new(2026, 12, 3), new(9, 0), new(11, 30), 3, words, run, new(2026, 11, 30), new(2026, 12, 4),
            new LeaveFormBalance(2026, 30, 5, 2, 33), steps, run, DateTime.UtcNow);
        Assert.Equal("%PDF"u8.ToArray(), LeaveFormPdf.Render(form)[..4]);
    }

    [Fact]
    public async Task Rejection_keeps_the_balance_and_records_the_reason()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        await svc.GrantYearAsync(2026);
        var created = await svc.CreateAsync(new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        await svc.SubmitAsync(created.Value!.Id);
        await ApproveAsync(db, created.Value.Id, WorkflowStatus.Rejected, "سبب الرفض");
        var l = await db.LeaveRequests.SingleAsync();
        Assert.Equal((LeaveRequestStatus.Rejected, "سبب الرفض"), (l.Status, l.DecisionNote));
        Assert.Equal(14m, (await svc.BalancesAsync(e.Id, 2026)).Value!.Single().Balance);
    }

    [Fact]
    public async Task Substitute_is_required_when_the_type_says_so_and_cannot_be_on_leave()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var sub = AddEmployee(db, "T-2");
        var (svc, type) = LeaveSetup(db, substitute: true);
        await svc.GrantYearAsync(2026);
        var req = new SaveLeaveRequest(e.Id, type.Id, new(2026, 12, 1), new(2026, 12, 2), null, null, null, "سبب");
        Assert.Equal("البديل مطلوب لهذا النوع", (await svc.CreateAsync(req)).Error);
        Assert.Equal("لا يكون الموظف بديلاً عن نفسه", (await svc.CreateAsync(req with { SubstituteEmployeeId = e.Id })).Error);

        var subLeave = await svc.CreateAsync(new SaveLeaveRequest(sub.Id, type.Id, new(2026, 12, 2), new(2026, 12, 2), null, null, e.Id, "سبب"));
        await svc.SubmitAsync(subLeave.Value!.Id);
        Assert.Equal("البديل في إجازة خلال الفترة نفسها", (await svc.CreateAsync(req with { SubstituteEmployeeId = sub.Id })).Error);
    }

    [Fact]
    public async Task Self_service_cannot_file_leave_for_a_colleague()
    {
        var db = NewDb();
        var other = AddEmployee(db, "T-9");
        AddEmployee(db, "T-ME", userId: 5);                                   // the caller (TestCurrentUser = 5)
        var (svc, type) = LeaveSetup(db, permission: false);
        var r = await svc.CreateAsync(new SaveLeaveRequest(other.Id, type.Id, new(2026, 12, 1), new(2026, 12, 1), null, null, null, "سبب"));
        Assert.False(r.Succeeded);
        Assert.Contains("موظف آخر", r.Error);
    }

    [Fact]
    public async Task Year_grant_carries_over_up_to_the_cap_and_expires_the_rest()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        var year = HrCommon.TodayLocal().Year;
        await svc.GrantYearAsync(year - 1);                                     // 14 last year, none taken
        await svc.GrantYearAsync(year);
        var now = await db.LeaveBalanceMovements.Where(m => m.Year == year).ToListAsync();
        Assert.Equal(5m, now.Single(m => m.Kind == LeaveMovementKind.CarryOver).Quantity);
        Assert.Equal(-9m, (await db.LeaveBalanceMovements.SingleAsync(m => m.Kind == LeaveMovementKind.Expiry)).Quantity);
        Assert.Equal(19m, (await svc.BalancesAsync(e.Id, year)).Value!.Single().Balance);
        await svc.GrantYearAsync(year);                                         // second run changes nothing
        Assert.Equal(1, await db.LeaveBalanceMovements.CountAsync(m => m.Kind == LeaveMovementKind.Expiry));
    }

    [Fact]
    public async Task Opening_next_year_early_takes_nothing_from_this_one()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, _) = LeaveSetup(db);
        var year = HrCommon.TodayLocal().Year;
        await svc.GrantYearAsync(year);
        await svc.GrantYearAsync(year + 1);
        Assert.Equal(14m, (await svc.BalancesAsync(e.Id, year)).Value!.Single().Balance);
        Assert.Equal(14m, (await svc.BalancesAsync(e.Id, year + 1)).Value!.Single().Balance);
        Assert.DoesNotContain(db.LeaveBalanceMovements, m => m.Kind == LeaveMovementKind.Expiry || m.Kind == LeaveMovementKind.CarryOver);
    }

    [Fact]
    public async Task A_day_already_past_is_accepted_and_said_to_be_late()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        var today = HrCommon.TodayLocal();
        foreach (var y in new[] { today.Year, today.Year - 1 }.Distinct()) await svc.GrantYearAsync(y);
        async Task<LeaveCheckDto> Check(int ago) => (await svc.CheckAsync(new SaveLeaveRequest(e.Id, type.Id, today.AddDays(-ago), today.AddDays(-ago), null, null, null, "ظرف"), null)).Value!;
        Assert.Equal((9, 0), ((await Check(9)).DaysLate, (await Check(0)).DaysLate));
        Assert.DoesNotContain((await Check(9)).Problems, p => p.Contains("تاريخ"));
    }

    [Fact]
    public async Task Adjustment_needs_a_reason_and_opening_is_once_per_year()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var (svc, type) = LeaveSetup(db);
        Assert.False((await svc.AdjustAsync(new LeaveAdjustmentRequest(e.Id, type.Id, 2026, 3, "Opening", " "))).Succeeded);
        Assert.True((await svc.AdjustAsync(new LeaveAdjustmentRequest(e.Id, type.Id, 2026, 3, "Opening", "رصيد الانطلاق"))).Succeeded);
        Assert.False((await svc.AdjustAsync(new LeaveAdjustmentRequest(e.Id, type.Id, 2026, 3, "Opening", "مرة ثانية"))).Succeeded);
        Assert.False((await svc.AdjustAsync(new LeaveAdjustmentRequest(e.Id, type.Id, 2026, 3, "Taken", "ممنوع"))).Succeeded);
    }

    // ================= attendance =================

    [Fact]
    public async Task Attendance_flags_late_and_absent_resolves_with_a_reason_and_blocks_close_while_pending()
    {
        var db = NewDb();
        var e = AddEmployee(db, "T-1");
        var shift = new ShiftType { Code = "DAY", Name = "دوام", StartTime = new(8, 0), EndTime = new(15, 0), GraceMinutes = 10 };
        var annual = new LeaveType { Code = "ANNUAL", Name = "سنوية", Kind = LeaveKind.Leave, Unit = LeaveUnit.Days };
        db.ShiftTypes.Add(shift);
        db.LeaveTypes.Add(annual);
        db.SaveChanges();
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.DefaultShiftTypeId, Value = shift.Id.ToString() });
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.AbsenceLeaveTypeId, Value = annual.Id.ToString() });
        db.SaveChanges();
        var svc = new AttendanceService(db, new Scope(), new TestCurrentUser(), new NoopAuditWriter());

        var imported = await svc.ImportAsync(new ImportPunchesRequest("Device",
        [
            new("T-1", "2026-10-05T08:30:00", "GATE-1"), new("T-1", "2026-10-05T15:00:00", "GATE-1"),
            new("T-1", "2026-10-05T15:00:00", "GATE-1"), new("NOPE", "2026-10-05T08:00:00", null),
        ]));
        Assert.Equal((2, 1, 1), (imported.Value!.Imported, imported.Value.Duplicates, imported.Value.Errors.Count));

        // Mon 5 Oct late; Tue 6 Oct absent.
        Assert.True((await svc.ProcessAsync(new ProcessAttendanceRequest(new(2026, 10, 5), new(2026, 10, 6)))).Succeeded);
        var found = await db.AttendanceExceptions.OrderBy(x => x.Date).ToListAsync();
        Assert.Equal([(AttendanceExceptionKind.Late, 30), (AttendanceExceptionKind.Absent, 420)], found.Select(x => (x.Kind, x.Minutes)));

        // Reprocessing does not duplicate.
        await svc.ProcessAsync(new ProcessAttendanceRequest(new(2026, 10, 5), new(2026, 10, 6)));
        Assert.Equal(2, await db.AttendanceExceptions.CountAsync());

        var absent = found[1];
        Assert.False((await svc.ResolveAsync(absent.Id, new ResolveExceptionRequest("DeductLeave", ""))).Succeeded);
        Assert.False((await svc.ResolveAsync(found[0].Id, new ResolveExceptionRequest("DeductLeave", "خصم"))).Succeeded); // late → not whole day
        Assert.True((await svc.ResolveAsync(absent.Id, new ResolveExceptionRequest("DeductLeave", "غياب دون عذر"))).Succeeded);
        Assert.Equal(-1m, (await db.LeaveBalanceMovements.SingleAsync()).Quantity);
        Assert.Equal("عولج الاستثناء مسبقاً", (await svc.ResolveAsync(absent.Id, new ResolveExceptionRequest("Justified", "مرة ثانية"))).Error);

        Assert.False((await svc.CloseAsync(2026, 10)).Succeeded);               // late still pending
        Assert.True((await svc.ResolveAsync(found[0].Id, new ResolveExceptionRequest("DeductSalary", "تأخير"))).Succeeded);
        var closed = await svc.CloseAsync(2026, 10);
        Assert.True(closed.Succeeded, closed.Error);
        var late = await svc.ImportAsync(new ImportPunchesRequest("Import", [new("T-1", "2026-10-20T08:00:00", null)]));
        Assert.Equal("سطر 1: الشهر مقفل", Assert.Single(late.Value!.Errors));
    }

    [Fact]
    public void Punch_times_without_offset_are_hebron_wall_clock()
    {
        Assert.True(AttendanceService.TryUtc("2026-10-05T08:30:00", out var local));
        Assert.Equal(new DateTime(2026, 10, 5, 5, 30, 0), local);              // UTC+3 in October
        Assert.True(AttendanceService.TryUtc("2026-10-05T08:30:00Z", out var utc));
        Assert.Equal(new DateTime(2026, 10, 5, 8, 30, 0), utc);
        Assert.False(AttendanceService.TryUtc("not a time", out _));
    }

    // ================= shifts =================

    [Fact]
    public async Task Roster_counts_coverage_and_never_overwrites_leave_cells()
    {
        var db = NewDb();
        var site = new Site { Name = "معبر تجريبي", Code = "S1" };
        db.Sites.Add(site);
        db.SaveChanges();
        var a = AddEmployee(db, "T-1");
        var b = AddEmployee(db, "T-2");
        a.SiteId = b.SiteId = site.Id;
        var night = new ShiftType { Code = "N", Name = "ليلي", StartTime = new(23, 0), EndTime = new(7, 0), IsNight = true };
        db.ShiftTypes.Add(night);
        db.SaveChanges();
        db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = b.Id, Date = new(2026, 12, 2), Kind = RosterCellKind.Leave });
        db.SaveChanges();

        var svc = new ShiftService(db, new Scope(), new NoopAuditWriter());
        await svc.SaveCoverageRuleAsync(new SaveCoverageRuleRequest(site.Id, night.Id, 2));
        var saved = await svc.SaveCellsAsync(site.Id, 2026, 12, new SaveRosterCellsRequest([new(a.Id, new(2026, 12, 1), "Shift", night.Id)]));
        Assert.True(saved.Succeeded, saved.Error);
        var day1 = saved.Value!.Coverage.Single(c => c.Date == new DateOnly(2026, 12, 1) && c.ShiftTypeId == night.Id);
        Assert.Equal((1, 2), (day1.Count, day1.MinCount));

        var onLeave = await svc.SaveCellsAsync(site.Id, 2026, 12, new SaveRosterCellsRequest([new(b.Id, new(2026, 12, 2), "Shift", night.Id)]));
        Assert.False(onLeave.Succeeded);
        Assert.Equal("Published", (await svc.PublishAsync(site.Id, 2026, 12)).Value!.Status);
    }

    // QA 75: an approved secondment puts the employee on the crossing's roster for its dates, and off it after.
    [Fact]
    public async Task A_secondment_moves_the_place_of_work_for_its_dates_only()
    {
        var db = NewDb();
        var (home, crossing) = (new Site { Name = "المقر", Code = "S1" }, new Site { Name = "معبر تجريبي", Code = "S2" });
        db.Sites.AddRange(home, crossing);
        var second = new PersonnelActionType { Code = "SECOND", Name = "ندب", Effect = PersonnelActionEffect.Second };
        var day = new ShiftType { Code = "D", Name = "صباحي", StartTime = new(8, 0), EndTime = new(15, 0) };
        db.AddRange(second, day);
        db.SaveChanges();
        var e = AddEmployee(db, "T-1", userId: 5);
        e.SiteId = home.Id;
        var today = HrCommon.TodayLocal();
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        var (from, to) = (month.AddDays(7), month.AddDays(20));
        var action = new PersonnelAction
        {
            ActionTypeId = second.Id, EmployeeId = e.Id, EffectiveDate = from, Reason = "سبب", Status = PersonnelActionStatus.Submitted,
            PayloadJson = $"{{\"siteId\":{crossing.Id},\"toDate\":\"{to:yyyy-MM-dd}\"}}",
        };
        db.PersonnelActions.Add(action);
        db.SaveChanges();
        var svc = new ShiftService(db, new Scope(), new NoopAuditWriter());
        Task<Result<RosterDto>> Put(long site, DateOnly d) =>
            svc.SaveCellsAsync(site, month.Year, month.Month, new SaveRosterCellsRequest([new(e.Id, d, "Shift", day.Id)]));

        // Still with the approvers: nothing has moved.
        Assert.Empty((await svc.RosterAsync(crossing.Id, month.Year, month.Month)).Value!.Employees);
        // Approved, its date still to come: the roster of that month is planned before it begins.
        action.Status = PersonnelActionStatus.Approved;
        db.SaveChanges();

        var there = Assert.Single((await svc.RosterAsync(crossing.Id, month.Year, month.Month)).Value!.Employees);
        Assert.Equal((e.Id, true, false, false, true), (there.Id, there.AwayDates!.Contains(from.AddDays(-1)), there.AwayDates.Contains(from),
            there.AwayDates.Contains(to), there.AwayDates.Contains(to.AddDays(1))));
        Assert.True((await Put(crossing.Id, from)).Succeeded);
        Assert.Contains("ندب", (await Put(crossing.Id, to.AddDays(1))).Error);
        Assert.Contains("ندب", (await Put(home.Id, to)).Error);
        Assert.True((await Put(home.Id, to.AddDays(1))).Succeeded);

        // Each roster counts its own shifts only; the next month the employee is home.
        int Count(RosterDto r, DateOnly d) => r.Coverage.Where(c => c.Date == d && c.ShiftTypeId == day.Id).Sum(c => c.Count);
        Assert.Equal(1, Count((await svc.RosterAsync(crossing.Id, month.Year, month.Month)).Value!, from));
        Assert.Equal(0, Count((await svc.RosterAsync(home.Id, month.Year, month.Month)).Value!, from));
        var after = month.AddMonths(1);
        Assert.Empty((await svc.RosterAsync(crossing.Id, after.Year, after.Month)).Value!.Employees);

        // The employee sees the shift once that crossing's roster is out.
        var mine = new AttendanceService(db, new Scope(), new TestCurrentUser(), new NoopAuditWriter());
        async Task<string> State(DateOnly d) => (await mine.MineAsync(month.Year, month.Month)).Value!.Single(x => x.Date == d).State;
        var before = await State(from);
        await svc.PublishAsync(crossing.Id, month.Year, month.Month);
        Assert.Equal((true, "Planned"), (before != "Planned", await State(from)));
    }

    [Fact]
    public async Task The_file_says_where_the_employee_is_seconded_today_and_whoever_runs_the_crossing_rosters_them()
    {
        var db = NewDb();
        var crossing = new Site { Name = "معبر تجريبي", Code = "S2" };
        db.Sites.Add(crossing);
        var second = new PersonnelActionType { Code = "SECOND", Name = "ندب", Effect = PersonnelActionEffect.Second };
        db.Add(second);
        db.OrgUnits.Add(new OrgUnit { Id = 77, InstitutionId = 1, Name = "دائرة أخرى" });
        db.SaveChanges();
        var e = AddEmployee(db, "T-1");
        e.OrgUnitId = 77;   // out of the caller's scope, which is Unit
        var today = HrCommon.TodayLocal();
        db.PersonnelActions.Add(new PersonnelAction
        {
            ActionTypeId = second.Id, EmployeeId = e.Id, EffectiveDate = today, Reason = "سبب", Status = PersonnelActionStatus.Executed,
            PayloadJson = $"{{\"siteId\":{crossing.Id},\"toDate\":\"{today:yyyy-MM-dd}\"}}",
        });
        db.SaveChanges();
        var dto = Assert.Single(await HrCommon.EmployeeDtosAsync(db, [e], default));
        Assert.Equal((null, "معبر تجريبي", today), (dto.SiteName, dto.SecondedSiteName, dto.SecondedUntil));

        var svc = new ShiftService(db, new Scope(allowed: false), new NoopAuditWriter());
        Assert.Empty((await svc.RosterAsync(crossing.Id, today.Year, today.Month)).Value!.Employees);
        db.OrgUnits.Find(Unit)!.SiteId = crossing.Id;
        db.SaveChanges();
        Assert.Single((await svc.RosterAsync(crossing.Id, today.Year, today.Month)).Value!.Employees);
    }

    // ================= payroll =================

    [Fact]
    public async Task Payroll_month_runs_its_stages_with_segregation_and_books_entitlements()
    {
        var db = NewDb();
        var grade = new Lookup { Category = LookupCategories.Grade, Code = "G1", Name = "درجة تجريبية" };
        db.Lookups.Add(grade);
        db.SaveChanges();
        var e = AddEmployee(db, "T-1");
        db.EmployeeProfiles.Add(new EmployeeProfile { EmployeeId = e.Id, GradeId = grade.Id });
        var night = new ShiftType { Code = "N", Name = "ليلي", StartTime = new(23, 0), EndTime = new(7, 0), IsNight = true };
        db.ShiftTypes.Add(night);
        PayElement El(string code, PayElementKind k, PayElementMethod m, PayElementSource s = PayElementSource.Manual, bool tax = false, bool pre = false)
        {
            var x = new PayElement { Code = code, Name = code, Kind = k, Method = m, Source = s, IsTaxable = tax, IsPreTax = pre };
            db.PayElements.Add(x);
            return x;
        }
        El("BASIC", PayElementKind.Earning, PayElementMethod.Basic, tax: true);
        var trans = El("TRANS", PayElementKind.Earning, PayElementMethod.Fixed, tax: true);
        var ot = El("OT", PayElementKind.Earning, PayElementMethod.PerUnit);
        var nights = El("NIGHT", PayElementKind.Earning, PayElementMethod.PerUnit, PayElementSource.NightShifts);
        var pens = El("PENS", PayElementKind.Deduction, PayElementMethod.PercentOfBasic, pre: true);
        El("TAX", PayElementKind.Deduction, PayElementMethod.Tax);
        db.SaveChanges();
        var from = new DateOnly(2026, 1, 1);
        db.SalaryScaleRates.Add(new SalaryScaleRate { GradeId = grade.Id, EffectiveFrom = from, BasicAmount = 4000 });
        db.PayElementRates.AddRange(
            new PayElementRate { PayElementId = trans.Id, EffectiveFrom = from, Value = 300 },
            new PayElementRate { PayElementId = ot.Id, EffectiveFrom = from, Value = 20 },
            new PayElementRate { PayElementId = nights.Id, EffectiveFrom = from, Value = 50 },
            new PayElementRate { PayElementId = pens.Id, EffectiveFrom = from, Value = 10 });
        db.TaxBrackets.AddRange(new TaxBracket { EffectiveFrom = from, FromAmount = 0, ToAmount = 3000, Rate = 0 },
            new TaxBracket { EffectiveFrom = from, FromAmount = 3000, Rate = 10 });
        db.ShiftAssignments.AddRange(
            new ShiftAssignment { EmployeeId = e.Id, Date = new(2026, 10, 1), Kind = RosterCellKind.Shift, ShiftTypeId = night.Id },
            new ShiftAssignment { EmployeeId = e.Id, Date = new(2026, 10, 2), Kind = RosterCellKind.Shift, ShiftTypeId = night.Id });
        db.SaveChanges();

        var user = new MutableCurrentUser { UserId = 5 };
        var svc = new PayrollService(db, new Scope(), user, new NoopAuditWriter());
        var p = (await svc.OpenAsync(new OpenPayrollRequest(2026, 10))).Value!;
        Assert.False((await svc.OpenAsync(new OpenPayrollRequest(2026, 10))).Succeeded);
        Assert.True((await svc.AddInputAsync(p.Id, new AddPayrollInputRequest(e.Id, ot.Id, 5, null))).Succeeded);   // Open → Inputs
        Assert.Equal("Calculated", (await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Value!.Stage);

        var result = (await svc.ResultsAsync(p.Id)).Value!.Single();
        // 4000 + 300 + 5×20 + 2×50 = 4500; pension 400; tax (4300 − 400 − 3000) × 10% = 90.
        Assert.Equal((4500m, 490m, 4010m), (result.Gross, result.Deductions, result.Net));

        Assert.Equal("Reviewed", (await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Value!.Stage);
        Assert.Equal("من احتسب الرواتب لا يدققها ولا يعتمدها", (await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Error);
        user.UserId = 6;
        Assert.Equal("Audited", (await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Value!.Stage);
        Assert.Equal("Approved", (await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Value!.Stage);

        var rules = new DisbursementRequest([new("Civil", 70, 2000, 5)], 2000);
        Assert.False((await svc.SimulateAsync(p.Id, rules)).Value!.WithinLiquidity);
        Assert.False((await svc.ApplyDisbursementAsync(p.Id, rules)).Succeeded);
        var applied = await svc.ApplyDisbursementAsync(p.Id, rules with { AvailableLiquidity = 10_000 });
        Assert.Equal("Disbursed", applied.Value!.Stage);
        var slip = (await svc.PayslipAsync(p.Id, e.Id)).Value!;
        Assert.Equal((2807m, 1203m, 1203m), (slip.Paid!.Value, slip.Carried!.Value, slip.EntitlementBalance));

        Assert.Equal("Closed", (await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Value!.Stage);
        Assert.False((await svc.AddInputAsync(p.Id, new AddPayrollInputRequest(e.Id, ot.Id, 1, null))).Succeeded);
        Assert.False((await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null))).Succeeded);
    }

    [Fact]
    public async Task Payroll_reports_missing_basic_instead_of_guessing()
    {
        var db = NewDb();
        AddEmployee(db, "T-1");
        db.PayElements.Add(new PayElement { Code = "BASIC", Name = "أساسي", Kind = PayElementKind.Earning, Method = PayElementMethod.Basic });
        db.SaveChanges();
        var svc = new PayrollService(db, new Scope(), new MutableCurrentUser(), new NoopAuditWriter());
        var p = (await svc.OpenAsync(new OpenPayrollRequest(2026, 10))).Value!;
        await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null));
        await svc.AdvanceAsync(p.Id, new AdvancePayrollRequest(null));
        var calc = await svc.CalculateAsync(p.Id);
        Assert.Contains("لا راتب أساسي", Assert.Single(calc.Value!.Warnings));
        Assert.Equal(0m, (await svc.ResultsAsync(p.Id)).Value!.Single().Net);
    }

    [Fact]
    public async Task Tax_table_must_be_contiguous()
    {
        var db = NewDb();
        var svc = new PayrollSettingsService(db, new Scope(), new NoopAuditWriter());
        Assert.False((await svc.SaveTaxTableAsync(new SaveTaxTableRequest(new(2026, 1, 1), [new(0, 3000, 0), new(3500, null, 10)]))).Succeeded);
        Assert.True((await svc.SaveTaxTableAsync(new SaveTaxTableRequest(new(2026, 1, 1), [new(0, 3000, 0), new(3000, null, 10)]))).Succeeded);
        Assert.False((await svc.SaveTaxTableAsync(new SaveTaxTableRequest(new(2026, 1, 1), [new(0, null, 5)]))).Succeeded);
    }

    // ================= org structure =================

    [Fact]
    public async Task Direct_manager_walks_up_to_the_first_filled_manager_seat()
    {
        var db = NewDb();
        db.OrgUnits.Add(new OrgUnit { Id = 11, InstitutionId = 1, ParentId = Unit, Name = "قسم فرعي" });
        var seat = new Position { Title = "مدير الدائرة", OrgUnitId = Unit };
        db.Positions.Add(seat);
        db.SaveChanges();
        db.OrgUnits.Find(Unit)!.ManagerPositionId = seat.Id;
        var boss = AddEmployee(db, "T-BOSS");
        boss.PositionId = seat.Id;
        var staff = new Employee { EmployeeNumber = "T-2", FullName = "موظف فرعي", OrgUnitId = 11, JobTitle = "x" };
        db.Employees.Add(staff);
        db.SaveChanges();

        Assert.Equal(boss.Id, await HrCalendarService.ResolveDirectManagerAsync(db, staff.Id, CancellationToken.None));
        Assert.Null(await HrCalendarService.ResolveDirectManagerAsync(db, boss.Id, CancellationToken.None));   // nobody above
    }

    [Fact]
    public async Task Org_unit_cannot_move_under_its_own_child_and_manager_seat_must_be_its_own()
    {
        var db = NewDb();
        db.OrgUnits.Add(new OrgUnit { Id = 11, InstitutionId = 1, ParentId = Unit, Name = "قسم فرعي" });
        var otherSeat = new Position { Title = "مقعد فرعي", OrgUnitId = 11 };
        db.Positions.Add(otherSeat);
        db.SaveChanges();
        var org = new OrganizationService(db, new NoopAuditWriter(), new TestCurrentUser());
        var cycle = await org.UpdateOrgUnitAsync(Unit, new Archiving.Application.Features.Organization.UpdateOrgUnitRequest(
            11, "دائرة أ", null, null, OrgUnitType.Department, 0, true));
        Assert.False(cycle.Succeeded);
        var seat = await org.UpdateOrgUnitAsync(Unit, new Archiving.Application.Features.Organization.UpdateOrgUnitRequest(
            null, "دائرة أ", null, null, OrgUnitType.Department, 0, true, otherSeat.Id));
        Assert.Equal("مقعد المدير يجب أن يكون من مقاعد الوحدة نفسها", seat.Error);
    }

    // ================= endpoints =================

    private static readonly Type[] Controllers =
    [
        typeof(HrCalendarController), typeof(HrLeaveTypesController), typeof(HrLeaveController), typeof(HrShiftsController),
        typeof(HrAttendanceController), typeof(HrPunchCorrectionsController), typeof(HrPayrollSettingsController), typeof(HrPayrollController),
    ];

    [Fact]
    public void Every_phase2_endpoint_declares_a_known_permission_and_writes_are_not_view_only()
    {
        foreach (var controller in Controllers)
        foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var attr = action.GetCustomAttribute<HasPermissionAttribute>();
            Assert.True(attr is not null, $"{controller.Name}.{action.Name} has no permission");
            var code = attr!.Policy![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, PermissionCatalog.AllCodes);
            var verb = action.GetCustomAttributes<HttpMethodAttribute>().FirstOrDefault()?.HttpMethods.Single();
            // Simulate is a read that takes a body; it changes nothing. A print is a read that leaves an audit entry.
            if (verb is null or "GET" || action.Name is "Simulate" or "Print" or "PrintMine") continue;
            Assert.False(code.EndsWith(".View"), $"{controller.Name}.{action.Name} ({verb}) is guarded only by a View permission");
        }
    }

    [Fact]
    public void Managers_do_not_see_payroll_and_everyone_gets_self_service()
    {
        var manager = PermissionCatalog.RoleDefaults.Single(r => r.Name == "Manager");
        Assert.False(manager.Pick(new Permission { Resource = "HrPayroll", Action = PermissionAction.View }));
        foreach (var role in PermissionCatalog.RoleDefaults)
            Assert.True(role.Pick(new Permission { Resource = "SelfService", Action = PermissionAction.Create }), role.Name);
    }

    // ---- punching from the employee's own device at the site ----

    private const decimal SiteLat = 31.500000m, SiteLng = 34.450000m;
    /// <summary>About 111 m of latitude per 0.001°.</summary>
    private const decimal Metres100 = 0.0009m;

    private static (AppDbContext Db, Employee Me, AttendanceService Svc) PunchRig(bool on = true, bool placed = true)
    {
        var db = NewDb();
        db.Sites.Add(new Site { Id = 40, Code = "S-1", Name = "معبر تجريبي", Latitude = placed ? SiteLat : null, Longitude = placed ? SiteLng : null });
        db.Sites.Add(new Site { Id = 41, Code = "S-2", Name = "معبر بعيد", Latitude = 32.0m, Longitude = 35.2m, PunchRadiusMeters = 500 });
        var me = AddEmployee(db, "T-1", userId: 5);
        me.SiteId = 40;
        if (on) db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.LocationPunch, Value = "true" });
        // The punches are taken now, whatever day the tests run on: these employees have no weekend, so today is always a working day.
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.WeekendOf(EmployeeCategory.Civil), Value = "" });
        db.SaveChanges();
        return (db, me, new AttendanceService(db, new Scope(), new TestCurrentUser(), new NoopAuditWriter()));
    }

    [Fact]
    public void Distances_on_the_ground_are_in_metres()
    {
        Assert.InRange(Geo.DistanceMeters(31.5, 34.45, 31.501, 34.45), 110, 112);
        Assert.Equal(0, Geo.DistanceMeters(31.5, 34.45, 31.5, 34.45));
        Assert.InRange(Geo.DistanceMeters(31.7683, 35.2137, 31.5017, 34.4668), 75_000, 77_000);
        Assert.False(Geo.IsValid(91, 0));
        Assert.False(Geo.IsValid(0, -181));
    }

    [Fact]
    public async Task A_punch_near_the_site_is_recorded_with_where_and_how_near()
    {
        var (db, me, svc) = PunchRig();

        var r = await svc.PunchAsync(new LocationPunchRequest(SiteLat + Metres100, SiteLng, 20));

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("معبر تجريبي", r.Value!.SiteName);
        var p = await db.AttendancePunches.SingleAsync();
        Assert.Equal((me.Id, PunchSource.Mobile, 40L, 20), (p.EmployeeId, p.Source, p.SiteId!.Value, p.AccuracyMeters!.Value));
        Assert.InRange(p.DistanceMeters!.Value, 95, 105);
        Assert.Single((await svc.MyPunchStatusAsync()).Value!.Today);
    }

    [Fact]
    public async Task A_punch_out_of_range_says_how_far_and_is_not_recorded()
    {
        var (db, _, svc) = PunchRig();

        var r = await svc.PunchAsync(new LocationPunchRequest(SiteLat + 3 * Metres100, SiteLng, 20));

        Assert.False(r.Succeeded);
        Assert.Contains("ضمن 150 م", r.Error);
        Assert.Empty(db.AttendancePunches);
    }

    [Fact]
    public async Task The_range_is_the_sites_own_else_the_setting()
    {
        var (db, _, svc) = PunchRig();
        db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.PunchRadiusMeters, Value = "400" });
        db.SaveChanges();
        Assert.True((await svc.PunchAsync(new LocationPunchRequest(SiteLat + 3 * Metres100, SiteLng, 20))).Succeeded);

        (await db.Sites.SingleAsync(s => s.Id == 40)).PunchRadiusMeters = 50;
        db.SaveChanges();
        db.AttendancePunches.RemoveRange(db.AttendancePunches);
        db.SaveChanges();
        Assert.Contains("ضمن 50 م", (await svc.PunchAsync(new LocationPunchRequest(SiteLat + Metres100, SiteLng, 20))).Error);
    }

    [Fact]
    public async Task A_rough_fix_is_refused_even_inside_the_range()
    {
        var (_, _, svc) = PunchRig();
        Assert.Contains("دقة تحديد موقعك ضعيفة", (await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 1500))).Error);
    }

    [Fact]
    public async Task Nothing_is_taken_while_it_is_off_or_where_the_site_has_no_place()
    {
        Assert.Equal("البصمة من الموقع غير مفعّلة", (await PunchRig(on: false).Svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Error);
        var unplaced = PunchRig(placed: false);
        Assert.Contains("لم يُحدَّد موقع مكان عملك", (await unplaced.Svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Error);
        Assert.False((await unplaced.Svc.MyPunchStatusAsync()).Value!.Sites.Single().HasLocation);
    }

    [Fact]
    public async Task Only_todays_sites_count_another_sites_place_does_not()
    {
        var (_, _, svc) = PunchRig();
        // Standing at the other crossing, which is not theirs today.
        Assert.Contains("معبر تجريبي", (await svc.PunchAsync(new LocationPunchRequest(32.0m, 35.2m, 10))).Error);
    }

    [Fact]
    public async Task Todays_roster_site_counts_beside_the_home_site()
    {
        var (db, me, svc) = PunchRig();
        db.ShiftAssignments.Add(new ShiftAssignment { EmployeeId = me.Id, Date = HrCommon.TodayLocal(), Kind = RosterCellKind.Shift, SiteId = 41 });
        db.SaveChanges();

        var r = await svc.PunchAsync(new LocationPunchRequest(32.0m, 35.2m, 10));

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("معبر بعيد", r.Value!.SiteName);
    }

    [Fact]
    public async Task My_day_lists_every_punch_with_its_site_and_the_register_does_not()
    {
        var (db, me, svc) = PunchRig();
        var today = HrCommon.TodayLocal();
        DateTime At(int hour) => HrCommon.ToUtc(today.ToDateTime(new TimeOnly(hour, 0)));
        db.AttendancePunches.AddRange(
            new AttendancePunch { EmployeeId = me.Id, PunchedAt = At(15), Source = PunchSource.Device, DeviceCode = "D1" },
            new AttendancePunch { EmployeeId = me.Id, PunchedAt = At(8), Source = PunchSource.Mobile, SiteId = 40, DistanceMeters = 35 },
            new AttendancePunch { EmployeeId = me.Id, PunchedAt = At(12), Source = PunchSource.Mobile, SiteId = 41, DistanceMeters = 60 });
        db.SaveChanges();

        var day = (await svc.MineAsync(today.Year, today.Month)).Value!.Single(d => d.Date == today);

        Assert.Equal(("08:00", "15:00"), (day.FirstIn, day.LastOut));
        Assert.Equal([("Mobile", "معبر تجريبي", 35), ("Mobile", "معبر بعيد", 60), ("Device", null, null)],
            day.Punches!.Select(p => (p.Source, p.SiteName, p.DistanceMeters)));
        Assert.Null((await svc.DayAsync(today, null)).Single(d => d.EmployeeId == me.Id).Punches);
    }

    [Fact]
    public async Task A_second_tap_is_the_same_punch()
    {
        var (db, _, svc) = PunchRig();
        Assert.True((await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Succeeded);
        Assert.Contains("الفرق المسموح بين بصمتين 5 د", (await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Error);
        Assert.Single(db.AttendancePunches);
    }

    [Fact]
    public async Task A_suspended_employee_cannot_punch()
    {
        var (db, me, svc) = PunchRig();
        (await db.Employees.SingleAsync(e => e.Id == me.Id)).Status = EmployeeStatus.Suspended;
        db.SaveChanges();
        Assert.Contains("ليس على رأس عمله", (await svc.PunchAsync(new LocationPunchRequest(SiteLat, SiteLng, 10))).Error);
    }

    [Fact]
    public async Task Punch_settings_have_interim_defaults_and_bounds()
    {
        var db = NewDb();
        var s = await HrCommon.SettingsAsync(db, default);
        Assert.Equal((false, 150, 100, 5), (s.LocationPunch, s.PunchRadiusMeters, s.PunchMaxAccuracyMeters, s.PunchMinMinutes));
        var svc = new HrCalendarService(db, new Scope(), new NoopAuditWriter());
        Assert.False((await svc.SaveSettingsAsync(new SaveHrSettingsRequest("Friday", null, null, PunchRadiusMeters: 5))).Succeeded);
        Assert.False((await svc.SaveSettingsAsync(new SaveHrSettingsRequest("Friday", null, null, PunchMinMinutes: 0))).Succeeded);
        Assert.False((await svc.SaveSettingsAsync(new SaveHrSettingsRequest("Friday", null, null, PunchCorrectionWorkflowId: 999))).Succeeded);
        var saved = await svc.SaveSettingsAsync(new SaveHrSettingsRequest("Friday", null, null, LocationPunch: true, PunchRadiusMeters: 300, PunchMaxAccuracyMeters: 60));
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal((true, 300, 60), (saved.Value!.LocationPunch, saved.Value.PunchRadiusMeters, saved.Value.PunchMaxAccuracyMeters));
    }

    [Fact]
    public async Task A_site_takes_both_coordinates_or_neither()
    {
        var db = NewDb();
        var sites = new SiteService(db, new NoopAuditWriter());
        Assert.Contains("معاً", (await sites.CreateAsync(new SaveSiteRequest("موقع", null, "X-1", Latitude: 31.5m))).Error);
        Assert.Contains("غير صالحة", (await sites.CreateAsync(new SaveSiteRequest("موقع", null, "X-1", Latitude: 95m, Longitude: 34m))).Error);
        var ok = await sites.CreateAsync(new SaveSiteRequest("موقع", null, "X-1", Latitude: 31.5m, Longitude: 34.45m, PunchRadiusMeters: 200));
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal((31.5m, 34.45m, 200), (ok.Value!.Latitude!.Value, ok.Value.Longitude!.Value, ok.Value.PunchRadiusMeters!.Value));
    }
}
