using Archiving.Domain.Core;

namespace Archiving.Domain.Hr;

// Phase 2: leave, holidays, shifts and attendance. Every number the Authority has not fixed in writing
// (entitlements, carry-over caps, grace minutes, weekend days, coverage minimums) is a column or a
// setting row, never a constant in code.

/// <summary>Keyed HR setting (weekend days, default shift, …). Keys are listed in <see cref="HrSettingKeys"/>.</summary>
public class HrSetting : CoreEntity
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public static class HrSettingKeys
{
    /// <summary>Comma-separated <see cref="DayOfWeek"/> names that are not working days, e.g. "Friday".</summary>
    public const string WeekendDays = "weekend_days";
    /// <summary>The same for one category of employee, over the general one.</summary>
    public static string WeekendOf(Core.EmployeeCategory category) => $"{WeekendDays}.{category}";
    /// <summary>Shift type id used for employees with no roster entry on a working day.</summary>
    public const string DefaultShiftTypeId = "default_shift_type_id";
    /// <summary>Leave type id an attendance exception is deducted from when resolved as "deduct from leave".</summary>
    public const string AbsenceLeaveTypeId = "absence_leave_type_id";
    /// <summary>Where an approval task goes when its approver is on approved leave: a <see cref="ApproverAbsenceMode"/> name.</summary>
    public const string ApproverAbsence = "approver_absence";
    /// <summary>Whether a leave request also goes through المراسلات, with its form attached: "true" (default) or "false".</summary>
    public const string LeaveInMail = "leave_in_mail";
    /// <summary>Whether employees may punch from their own phone or laptop at the site: "true" or "false" (default).</summary>
    public const string LocationPunch = "location_punch";
    /// <summary>How near the site a punch must be, in metres, where the site sets none.</summary>
    public const string PunchRadiusMeters = "punch_radius_meters";
    /// <summary>The worst location accuracy accepted, in metres: a rough fix could put somebody far away inside the range.</summary>
    public const string PunchMaxAccuracyMeters = "punch_max_accuracy_meters";
    /// <summary>How many minutes must pass between two punches of one employee from their own device.</summary>
    public const string PunchMinMinutes = "punch_min_minutes";
    /// <summary>The approval path of «تصحيح بصمة» requests.</summary>
    public const string PunchCorrectionWorkflow = "punch_correction_workflow_id";
    /// <summary>Whether leave of military and shift staff counts every day while the month's roster is not published: "true" (default) or "false".</summary>
    public const string LeaveAllDaysBeforeRoster = "leave_all_days_before_roster";
    /// <summary>How many days before a month HR is told that a roster is incomplete. 0 = never.</summary>
    public const string RosterWarningDays = "roster_warning_days";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        WeekendDays, DefaultShiftTypeId, AbsenceLeaveTypeId, ApproverAbsence, LeaveInMail, LocationPunch, PunchRadiusMeters, PunchMaxAccuracyMeters,
        PunchMinMinutes, PunchCorrectionWorkflow, LeaveAllDaysBeforeRoster, RosterWarningDays,
    };
}

/// <summary>
/// What happens to an approval task whose approver is on approved leave on the day it is opened.
/// Interim setting until the Authority decides; <see cref="SubstituteThenUp"/> is the default.
/// </summary>
public enum ApproverAbsenceMode
{
    Off = 0,               // the task waits for the approver (escalation still moves it once overdue)
    Up = 1,                // the manager above the approver
    SubstituteThenUp = 2,  // the substitute named on the approver's leave, else the manager above
}

/// <summary>An official holiday: not a working day for leave counting and attendance.</summary>
public class PublicHoliday : CoreEntity
{
    public DateOnly Date { get; set; }
    public string Name { get; set; } = string.Empty;
}

public enum LeaveKind
{
    Leave = 0,      // إجازة: whole days
    Departure = 1,  // مغادرة: hours within one day
    Mission = 2,    // مهمة رسمية: justifies absence, never deducts
}

public enum LeaveUnit { Days = 0, Hours = 1 }

/// <summary>A leave type the HR administrator defines. All quantities are data.</summary>
public class LeaveType : CoreEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public LeaveKind Kind { get; set; }
    public LeaveUnit Unit { get; set; }
    /// <summary>When false, the request is recorded and approved but no balance is checked or deducted.</summary>
    public bool DeductsBalance { get; set; } = true;
    /// <summary>Days only: count working days (skip weekend days and holidays) rather than calendar days.</summary>
    public bool CountWorkingDaysOnly { get; set; } = true;
    public bool RequiresSubstitute { get; set; }
    /// <summary>Granted once per year by the "grant entitlement" process. 0 = no automatic grant.</summary>
    public decimal AnnualEntitlement { get; set; }
    /// <summary>Most that moves to next year; null = everything carries, 0 = nothing carries.</summary>
    public decimal? MaxCarryOver { get; set; }
    /// <summary>Departures only: hours allowed in a calendar month; null = no monthly limit. Going over it is reported,
    /// not refused and not yet deducted: the Authority has still to say how the excess is taken.</summary>
    public decimal? MonthlyLimitHours { get; set; }
    /// <summary>Departures only: the longest one departure may be; null = no limit. Refused above it (authority meeting
    /// 28/12: three hours at most).</summary>
    public decimal? MaxHoursPerRequest { get; set; }
    /// <summary>How many days before its first day the request must be made; null = any time. Refused when later
    /// (authority meeting 28/12: an external leave three days before).</summary>
    public int? MinNoticeDays { get; set; }
    public bool AppliesToMilitary { get; set; } = true;
    public bool AppliesToCivil { get; set; } = true;
    public bool AppliesToContract { get; set; } = true;
    public bool AppliesToDailyWage { get; set; }
    public long? WorkflowDefinitionId { get; set; }
    public bool IsActive { get; set; } = true;

    public bool AppliesTo(EmployeeCategory c) => c switch
    {
        EmployeeCategory.Military => AppliesToMilitary,
        EmployeeCategory.Civil => AppliesToCivil,
        EmployeeCategory.Contract => AppliesToContract,
        EmployeeCategory.DailyWage => AppliesToDailyWage,
        _ => false,
    };
}

public enum LeaveRequestStatus { Draft = 0, Submitted = 1, Approved = 2, Rejected = 3, Returned = 4, Cancelled = 5 }

public class LeaveRequest : CoreEntity
{
    public string? Number { get; set; }               // HR-LV-YYYY-NNNNN, issued on approval
    public long EmployeeId { get; set; }
    public long LeaveTypeId { get; set; }
    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }
    public TimeOnly? FromTime { get; set; }           // departures only
    public TimeOnly? ToTime { get; set; }
    /// <summary>Days or hours (the type's unit), computed by the server.</summary>
    public decimal Quantity { get; set; }
    public long? SubstituteEmployeeId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public LeaveRequestStatus Status { get; set; } = LeaveRequestStatus.Draft;
    public long? ApprovalRequestId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }

    public LeaveType LeaveType { get; set; } = null!;
}

public enum LeaveMovementKind
{
    Entitlement = 0,   // annual grant
    Opening = 1,       // launch balance
    Taken = 2,         // approved request (negative)
    Adjustment = 3,    // HR correction with a reason
    CarryOver = 4,     // moved in from last year
    Expiry = 5,        // dropped at year end (negative)
    Attendance = 6,    // attendance exception deducted from leave (negative)
    Reversal = 7,      // cancels an earlier movement
}

/// <summary>The only way a leave balance changes. Balance = sum of movements (standards §8.1).</summary>
public class LeaveBalanceMovement : CoreEntity
{
    public long EmployeeId { get; set; }
    public long LeaveTypeId { get; set; }
    public int Year { get; set; }
    public decimal Quantity { get; set; }             // signed
    public LeaveMovementKind Kind { get; set; }
    public string SourceType { get; set; } = string.Empty;   // "LeaveRequest", "AttendanceException", "Manual", …
    public long? SourceId { get; set; }
    public string? Note { get; set; }
}

// ---- Shifts ----

public class ShiftType : CoreEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public TimeOnly StartTime { get; set; }           // Asia/Hebron wall clock
    public TimeOnly EndTime { get; set; }             // earlier than StartTime = ends next day
    public int GraceMinutes { get; set; }
    /// <summary>Counted for the night-shift allowance in payroll.</summary>
    public bool IsNight { get; set; }
    public bool IsActive { get; set; } = true;

    public bool CrossesMidnight => EndTime <= StartTime;
}

public enum RosterCellKind { Shift = 0, Rest = 1, Leave = 2 }

/// <summary>One employee on one day of a roster. Leave cells are written only by an approved leave.</summary>
public class ShiftAssignment : CoreEntity
{
    public long EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public RosterCellKind Kind { get; set; }
    public long? ShiftTypeId { get; set; }
    public long? SiteId { get; set; }
    public long? LeaveRequestId { get; set; }
}

public enum RosterStatus { Draft = 0, Published = 1 }

public class ShiftRoster : CoreEntity
{
    public long SiteId { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public RosterStatus Status { get; set; } = RosterStatus.Draft;
    public DateTime? PublishedAt { get; set; }
    /// <summary>The last day HR was told that the month is incomplete.</summary>
    public DateOnly? GapNotifiedOn { get; set; }
}

/// <summary>Minimum staff on one shift at one site; the coverage row turns red below it.</summary>
public class CoverageRule : CoreEntity
{
    public long SiteId { get; set; }
    public long ShiftTypeId { get; set; }
    public int MinCount { get; set; }
}

// ---- Attendance ----

public enum PunchSource { Device = 0, Mobile = 1, Import = 2, Correction = 3 }

public enum PunchDecision { Accepted = 0, Rejected = 1 }

/// <summary>A raw punch. Never edited or deleted: a correction is a new punch with its reason, and one HR does not accept
/// stays, marked, and counts for nothing.</summary>
public class AttendancePunch : CoreEntity
{
    public long EmployeeId { get; set; }
    public DateTime PunchedAt { get; set; }           // UTC
    public PunchSource Source { get; set; }
    /// <summary>What the employee, or the device, said it was for; null = nothing, and the order of the day says it.</summary>
    public PunchKind? Kind { get; set; }
    public string? DeviceCode { get; set; }
    public string? Note { get; set; }
    /// <summary>A punch from the employee's own phone or laptop: where it was taken, how sure the device was, and how
    /// far from the site it was accepted at.</summary>
    public long? SiteId { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public int? AccuracyMeters { get; set; }
    public int? DistanceMeters { get; set; }
    /// <summary>A random id kept in the browser it was taken from: tells one phone from another, and names nobody.</summary>
    public string? DeviceId { get; set; }
    /// <summary>The device as it describes itself, in short: «Android · Chrome».</summary>
    public string? DeviceInfo { get; set; }
    public string? IpAddress { get; set; }
    /// <summary>HR's word on a punch that deserved a second look. Null = nobody has decided, and it counts.</summary>
    public PunchDecision? Decision { get; set; }
    public string? DecisionNote { get; set; }
    public long? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
}

public enum PunchRefusal { TooFar = 0, PoorAccuracy = 1, NoSiteLocation = 2, TooSoon = 3 }

/// <summary>A punch from the employee's own device that was not taken, and why. How far from the site is kept, and not where:
/// away from work that is nobody's business here.</summary>
public class RefusedPunch : CoreEntity
{
    public long EmployeeId { get; set; }
    public DateTime AttemptedAt { get; set; }         // UTC
    public PunchRefusal Reason { get; set; }
    public long? SiteId { get; set; }
    public int? DistanceMeters { get; set; }
    public int? AccuracyMeters { get; set; }
    public string? DeviceId { get; set; }
    public string? DeviceInfo { get; set; }
    public string? IpAddress { get; set; }
}

/// <summary>«تصحيح بصمة»: an employee who forgot to punch says when, and why; approved, it becomes a correction punch.</summary>
public class PunchCorrection : CoreEntity
{
    public long EmployeeId { get; set; }
    public DateTime PunchAt { get; set; }             // UTC
    public PunchKind? Kind { get; set; }
    public string Reason { get; set; } = string.Empty;
    public LeaveRequestStatus Status { get; set; } = LeaveRequestStatus.Submitted;
    public long? ApprovalRequestId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    public long? PunchId { get; set; }                // the punch it became
}

public enum AttendanceExceptionKind
{
    Late = 0, EarlyLeave = 1, MissingPunch = 2, Absent = 3,
    /// <summary>Out during the shift without a request, or longer than it. Minutes: what no request covers.</summary>
    Departure = 4,
}
public enum AttendanceExceptionStatus { Pending = 0, Resolved = 1 }

public enum AttendanceResolution
{
    Justified = 0,       // mission or approved departure: no deduction
    DeductLeave = 1,     // from the leave type set in HrSettingKeys.AbsenceLeaveTypeId
    DeductSalary = 2,    // minutes go to payroll
    PunchCorrected = 3,  // a correction punch was recorded
}

public class AttendanceException : CoreEntity
{
    public long EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public AttendanceExceptionKind Kind { get; set; }
    public int Minutes { get; set; }
    public long? ShiftTypeId { get; set; }
    public AttendanceExceptionStatus Status { get; set; } = AttendanceExceptionStatus.Pending;
    public AttendanceResolution? Resolution { get; set; }
    public string? ResolutionNote { get; set; }
    public long? ResolvedBy { get; set; }
    public DateTime? ResolvedAt { get; set; }
}

/// <summary>A closed attendance month: no exception in it can be resolved or reprocessed.</summary>
public class AttendancePeriod : CoreEntity
{
    public int Year { get; set; }
    public int Month { get; set; }
    public DateTime ClosedAt { get; set; }
    public long? ClosedBy { get; set; }
}
