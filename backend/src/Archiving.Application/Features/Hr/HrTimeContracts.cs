using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;

namespace Archiving.Application.Features.Hr;

// HR phase 2: settings, holidays, leave, shifts, attendance. Enum values travel as their names.

// ---- Settings & calendar ----

public sealed record HrSettingsDto(string WeekendDays, long? DefaultShiftTypeId, long? AbsenceLeaveTypeId, string ApproverAbsence = "SubstituteThenUp",
    bool LeaveInMail = true,
    /// <summary>The weekend of each category of employee, by its name.</summary>
    IReadOnlyDictionary<string, string>? Weekends = null,
    /// <summary>Punching from the employee's own device at the site: on or off, how near, and the worst accuracy taken.</summary>
    bool LocationPunch = false, int PunchRadiusMeters = 150, int PunchMaxAccuracyMeters = 100,
    int PunchMinMinutes = 5, long? PunchCorrectionWorkflowId = null, IReadOnlyList<HrApprovalPathDto>? Paths = null,
    /// <summary>Leave of military and shift staff counts every day until the roster is published.</summary>
    bool LeaveAllDaysBeforeRoster = true,
    /// <summary>Days before a month that HR is told its roster is incomplete. 0 = never.</summary>
    int RosterWarningDays = 5);
/// <summary>An approval path a request may take. Not active: still linked, but nothing can be submitted on it.</summary>
public sealed record HrApprovalPathDto(long Id, string Name, bool IsActive);
public sealed record SaveHrSettingsRequest(string WeekendDays, long? DefaultShiftTypeId, long? AbsenceLeaveTypeId, string? ApproverAbsence = null,
    bool? LeaveInMail = null, IReadOnlyDictionary<string, string>? Weekends = null,
    bool? LocationPunch = null, int? PunchRadiusMeters = null, int? PunchMaxAccuracyMeters = null,
    int? PunchMinMinutes = null, long? PunchCorrectionWorkflowId = null,
    bool? LeaveAllDaysBeforeRoster = null, int? RosterWarningDays = null);

public sealed record HolidayDto(long Id, DateOnly Date, string Name, string RowVersion);
public sealed record SaveHolidayRequest(DateOnly Date, string Name, string? RowVersion = null);

public interface IHrCalendarService
{
    Task<HrSettingsDto> GetSettingsAsync(CancellationToken ct = default);
    Task<Result<HrSettingsDto>> SaveSettingsAsync(SaveHrSettingsRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<HolidayDto>> HolidaysAsync(int year, CancellationToken ct = default);
    Task<Result<HolidayDto>> AddHolidayAsync(SaveHolidayRequest request, CancellationToken ct = default);
    Task<Result<bool>> DeleteHolidayAsync(long id, CancellationToken ct = default);
    /// <summary>The direct manager of an employee, from the org structure (unit manager seat, walking up).</summary>
    Task<Result<EmployeeDto?>> DirectManagerAsync(long employeeId, CancellationToken ct = default);
}

// ---- Leave ----

public sealed record LeaveTypeDto(long Id, string Code, string Name, string Kind, string Unit, bool DeductsBalance,
    bool CountWorkingDaysOnly, bool RequiresSubstitute, decimal AnnualEntitlement, decimal? MaxCarryOver,
    bool AppliesToMilitary, bool AppliesToCivil, bool AppliesToContract, long? WorkflowDefinitionId,
    string? WorkflowDefinitionName, bool IsActive, string RowVersion, decimal? MonthlyLimitHours = null, bool AppliesToDailyWage = false,
    decimal? MaxHoursPerRequest = null, int? MinNoticeDays = null);

public sealed record SaveLeaveTypeRequest(string Code, string Name, string Kind, string Unit, bool DeductsBalance,
    bool CountWorkingDaysOnly, bool RequiresSubstitute, decimal AnnualEntitlement, decimal? MaxCarryOver,
    bool AppliesToMilitary, bool AppliesToCivil, bool AppliesToContract, long? WorkflowDefinitionId,
    bool IsActive = true, string? RowVersion = null, decimal? MonthlyLimitHours = null, bool AppliesToDailyWage = false,
    decimal? MaxHoursPerRequest = null, int? MinNoticeDays = null);

public sealed record LeaveRequestDto(long Id, string? Number, long EmployeeId, string? EmployeeName, long LeaveTypeId,
    string LeaveTypeName, string Kind, string Unit, DateOnly FromDate, DateOnly ToDate, string? FromTime, string? ToTime,
    decimal Quantity, long? SubstituteEmployeeId, string? SubstituteName, string Reason, string Status,
    long? ApprovalRequestId, DateTime? DecidedAt, string? DecisionNote, DateTime CreatedAt, string RowVersion,
    string? RequestNumber = null, long? RequesterUserId = null);

/// <summary>The paper form of a leave request, as a PDF.</summary>
public sealed record LeaveFormFile(byte[] Content, string FileName);

/// <summary>EmployeeId null = the caller's own employee record (self-service).</summary>
public sealed record SaveLeaveRequest(long? EmployeeId, long LeaveTypeId, DateOnly FromDate, DateOnly ToDate,
    string? FromTime, string? ToTime, long? SubstituteEmployeeId, string Reason, string? RowVersion = null);

/// <summary>The instant check (فحص فوري): what the request would take and what is left.</summary>
public sealed record LeaveCheckDto(decimal Quantity, decimal? Balance, decimal? BalanceAfter, bool Sufficient,
    IReadOnlyList<string> Problems,
    /// <summary>The departures of the month with this request, when the type has a monthly limit.</summary>
    DepartureUsageDto? Month = null,
    /// <summary>Weekly days off and holidays were counted too: the employee works by a roster that is not out yet.</summary>
    bool AllDaysCounted = false,
    /// <summary>How many days ago it began; 0 when it has not. Said to whoever asks and whoever decides, and refused to nobody:
    /// the Authority has still to say until when a past day may be asked for.</summary>
    int DaysLate = 0);

/// <summary>A month's departures of one type against its limit. Used are approved: the time really taken where the punches show
/// it, otherwise what was asked for. Pending are still with the approvers. Unasked: hours out that no request covers.</summary>
public sealed record DepartureUsageDto(long LeaveTypeId, string LeaveTypeName, int Year, int Month, decimal LimitHours,
    decimal Used, decimal Pending, decimal Unasked = 0)
{
    public decimal Remaining => Math.Max(0, LimitHours - Used - Pending - Unasked);
    public decimal Over => Math.Max(0, Used + Pending + Unasked - LimitHours);
}

public sealed record LeaveBalanceDto(long LeaveTypeId, string LeaveTypeName, string Unit, int Year,
    decimal Entitled, decimal Taken, decimal Pending, decimal Balance,
    /// <summary>HR corrections, up and down: Balance = Entitled + Adjusted − Taken.</summary>
    decimal Adjusted = 0);

public sealed record LeaveMovementDto(long Id, long LeaveTypeId, string LeaveTypeName, int Year, decimal Quantity,
    string Kind, string SourceType, long? SourceId, string? Note, DateTime CreatedAt);

public sealed record LeaveAdjustmentRequest(long EmployeeId, long LeaveTypeId, int Year, decimal Quantity, string Kind, string Note);

public sealed record LeaveGrantResult(int Granted, int CarriedOver, int Skipped);

/// <summary>Leaves that held days off and were counted again: how many changed, the days given back, and those left
/// alone because the employee works by a roster.</summary>
public sealed record LeaveRecountResult(int Corrected, decimal DaysReturned, int Skipped);

/// <summary>Someone who may stand in during a leave: enough to pick them by, and nothing of their file.</summary>
public sealed record SubstituteDto(long Id, string EmployeeNumber, string FullName);

public sealed record LeaveListQuery(long? EmployeeId = null, string? Status = null, int Page = 1, int PageSize = 20);

public interface ILeaveTypeService
{
    Task<IReadOnlyList<LeaveTypeDto>> ListAsync(bool activeOnly, CancellationToken ct = default);
    Task<Result<LeaveTypeDto>> CreateAsync(SaveLeaveTypeRequest request, CancellationToken ct = default);
    Task<Result<LeaveTypeDto>> UpdateAsync(long id, SaveLeaveTypeRequest request, CancellationToken ct = default);
}

public interface ILeaveService
{
    Task<PagedResult<LeaveRequestDto>> ListAsync(LeaveListQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<LeaveRequestDto>> MineAsync(CancellationToken ct = default);
    Task<Result<LeaveCheckDto>> CheckAsync(SaveLeaveRequest request, long? excludeId, CancellationToken ct = default);
    Task<Result<LeaveRequestDto>> CreateAsync(SaveLeaveRequest request, CancellationToken ct = default);
    Task<Result<LeaveRequestDto>> UpdateAsync(long id, SaveLeaveRequest request, CancellationToken ct = default);
    Task<Result<LeaveRequestDto>> SubmitAsync(long id, CancellationToken ct = default);
    Task<Result<LeaveRequestDto>> CancelAsync(long id, CancellationToken ct = default);
    /// <summary>Takes back a request still with its approvers: for whoever submitted it, or the system administrator.</summary>
    Task<Result<LeaveRequestDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default);
    /// <summary>Who holds the request now and who decided each level. <paramref name="mineOnly"/> limits
    /// it to the caller's own requests (self-service); otherwise the HR scope applies.</summary>
    Task<Result<ApprovalProgressDto>> ProgressAsync(long id, bool mineOnly, CancellationToken ct = default);
    /// <summary>The paper form. Printing is audited, so this is not a plain read.</summary>
    Task<Result<LeaveFormFile>> PrintAsync(long id, bool mineOnly, CancellationToken ct = default);

    /// <summary>Whom the caller may name as their substitute: those in service in their unit, the units under it, and the
    /// unit just above. Open to every employee, who may not read the register itself.</summary>
    Task<Result<IReadOnlyList<SubstituteDto>>> SubstitutesAsync(CancellationToken ct = default);

    /// <summary>EmployeeId null = the caller's own balances.</summary>
    Task<Result<IReadOnlyList<LeaveBalanceDto>>> BalancesAsync(long? employeeId, int year, CancellationToken ct = default);
    Task<Result<IReadOnlyList<LeaveMovementDto>>> MovementsAsync(long employeeId, int year, CancellationToken ct = default);
    /// <summary>Opening balance or a correction. Never edits a movement; adds one, with a mandatory note.</summary>
    Task<Result<LeaveMovementDto>> AdjustAsync(LeaveAdjustmentRequest request, CancellationToken ct = default);
    /// <summary>Grants every active type's annual entitlement for the year and moves last year's balance
    /// within the carry-over cap. Idempotent per employee, type and year.</summary>
    Task<Result<LeaveGrantResult>> GrantYearAsync(int year, CancellationToken ct = default);
    /// <summary>Counts the year's approved leaves again by the working days of today's settings and gives back the days
    /// off they had taken from the balance. Never takes more than was taken; a second run finds nothing to do.</summary>
    Task<Result<LeaveRecountResult>> RecountYearAsync(int year, CancellationToken ct = default);
    /// <summary>The month's departures against the limit of each type that has one. EmployeeId null = the caller's own.</summary>
    Task<Result<IReadOnlyList<DepartureUsageDto>>> DeparturesAsync(long? employeeId, int year, int month, CancellationToken ct = default);
}

// ---- Shifts ----

public sealed record ShiftTypeDto(long Id, string Code, string Name, string StartTime, string EndTime, int GraceMinutes,
    bool IsNight, bool IsActive, string RowVersion);
public sealed record SaveShiftTypeRequest(string Code, string Name, string StartTime, string EndTime, int GraceMinutes,
    bool IsNight, bool IsActive = true, string? RowVersion = null);

public sealed record CoverageRuleDto(long Id, long SiteId, long ShiftTypeId, int MinCount);
public sealed record SaveCoverageRuleRequest(long SiteId, long ShiftTypeId, int MinCount);

/// <summary>Kind: Shift (with ShiftTypeId), Rest or Leave (read-only, from an approved leave).</summary>
public sealed record RosterCellDto(long EmployeeId, DateOnly Date, string Kind, long? ShiftTypeId);
/// <param name="AwayDates">Days of the month the employee works at another site, by secondment.</param>
public sealed record RosterEmployeeDto(long Id, string EmployeeNumber, string FullName, IReadOnlyList<DateOnly>? AwayDates = null);
public sealed record CoverageCellDto(DateOnly Date, long ShiftTypeId, int Count, int MinCount);
public sealed record RosterDto(long SiteId, int Year, int Month, string Status, DateTime? PublishedAt,
    IReadOnlyList<RosterEmployeeDto> Employees, IReadOnlyList<RosterCellDto> Cells, IReadOnlyList<CoverageCellDto> Coverage,
    /// <summary>What the month still lacks from today on. Null where nothing does, or where the site does not work by a roster.</summary>
    RosterGapsDto? Gaps = null);

/// <summary>Employees who work by the roster and have days with nothing set, and how many shifts are below their minimum.</summary>
public sealed record RosterGapsDto(IReadOnlyList<RosterEmptyDaysDto> Employees, int ShortShifts);
public sealed record RosterEmptyDaysDto(long EmployeeId, string FullName, int Days);

/// <summary>Kind "Clear" removes the cell. Leave cells cannot be overwritten.</summary>
public sealed record RosterCellChange(long EmployeeId, DateOnly Date, string Kind, long? ShiftTypeId);
public sealed record SaveRosterCellsRequest(IReadOnlyList<RosterCellChange> Cells);

public interface IShiftService
{
    Task<IReadOnlyList<ShiftTypeDto>> TypesAsync(bool activeOnly, CancellationToken ct = default);
    Task<Result<ShiftTypeDto>> CreateTypeAsync(SaveShiftTypeRequest request, CancellationToken ct = default);
    Task<Result<ShiftTypeDto>> UpdateTypeAsync(long id, SaveShiftTypeRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<CoverageRuleDto>> CoverageRulesAsync(long siteId, CancellationToken ct = default);
    Task<Result<CoverageRuleDto>> SaveCoverageRuleAsync(SaveCoverageRuleRequest request, CancellationToken ct = default);
    Task<Result<RosterDto>> RosterAsync(long siteId, int year, int month, CancellationToken ct = default);
    Task<Result<RosterDto>> SaveCellsAsync(long siteId, int year, int month, SaveRosterCellsRequest request, CancellationToken ct = default);
    /// <summary>Publishes the month and notifies every employee on it.</summary>
    Task<Result<RosterDto>> PublishAsync(long siteId, int year, int month, CancellationToken ct = default);
}

// ---- Attendance ----

/// <summary>PunchedAt is ISO 8601; without an offset it is read as Asia/Hebron wall-clock time.</summary>
/// <param name="Kind">In, Out, Departure or Return, or the state a ZKTeco device gives (0 in, 1 out, 2 break out, 3 break in); may be left out.</param>
public sealed record PunchImportLine(string EmployeeNumber, string PunchedAt, string? DeviceCode, string? Kind = null);
public sealed record ImportPunchesRequest(string Source, IReadOnlyList<PunchImportLine> Lines);
public sealed record ImportPunchesResult(int Imported, int Duplicates, IReadOnlyList<string> Errors);

public sealed record ProcessAttendanceRequest(DateOnly From, DateOnly To);

/// <summary>Where the employee's device says it is, and how sure it is (metres).</summary>
/// <param name="DeviceId">A random id the browser keeps for itself, to tell one device from another.</param>
/// <param name="Kind">What it is for (<see cref="Archiving.Domain.Hr.PunchKind"/> by name).</param>
/// <param name="Note">Why the employee leaves, when no request says it.</param>
public sealed record LocationPunchRequest(decimal Latitude, decimal Longitude, decimal Accuracy, string? DeviceId = null, string? Kind = null, string? Note = null);

/// <summary>A punch that deserves a second look, and why (<see cref="Archiving.Domain.Hr.PunchDoubt"/> by name).</summary>
public sealed record DoubtfulPunchDto(long Id, long EmployeeId, string EmployeeNumber, string EmployeeName, DateTime At, string? SiteName,
    int? DistanceMeters, int? AccuracyMeters, decimal? Latitude, decimal? Longitude, string? DeviceInfo, IReadOnlyList<string> Doubts,
    /// <summary>Who else punched from the same device that day.</summary>
    IReadOnlyList<string> SharedWith, string Source,
    /// <summary>"Accepted" or "Rejected" with who said so; null while nobody has.</summary>
    string? Decision, string? DecisionNote, string? DecidedByName, DateTime? DecidedAt,
    /// <summary>The caller may decide it: not their own, and its month is open.</summary>
    bool CanDecide);
/// <param name="Decision">"Accepted" or "Rejected". A rejection takes a reason; so does changing a decision.</param>
public sealed record DecidePunchRequest(string Decision, string? Note);
/// <summary>A punch that was not taken, and why (<see cref="Archiving.Domain.Hr.PunchRefusal"/> by name).</summary>
public sealed record RefusedPunchDto(long Id, long EmployeeId, string EmployeeNumber, string EmployeeName, DateTime At, string Reason,
    string? SiteName, int? DistanceMeters, int? AccuracyMeters, string? DeviceInfo);
public sealed record PunchReviewDto(int Checked, IReadOnlyList<DoubtfulPunchDto> Punches);
/// <summary>A site the employee may punch at today; without a location set it takes no location punch.</summary>
public sealed record PunchSiteDto(long Id, string Name, bool HasLocation, int RadiusMeters);
public sealed record MyPunchDto(DateTime At, string Source, string? SiteName, int? DistanceMeters,
    /// <summary>HR did not accept it: it counts for nothing, and this is why.</summary>
    bool Rejected = false, string? DecisionNote = null,
    /// <summary>In, Departure, Return or Out; Inferred when nobody said so. Counted: not a repeated or an impossible one.</summary>
    string? Kind = null, bool Inferred = false, bool Counted = true);

/// <summary>Time out of work during the shift. Over: the minutes no request covers. Open: not back yet.</summary>
public sealed record DepartureSpanDto(string From, string? To, int Minutes, int Approved, int Over, string? RequestNumber, string? TypeName, bool Inferred, bool Open);
/// <summary>A departure asked for today, approved or not yet.</summary>
public sealed record TodayDepartureDto(long LeaveRequestId, string TypeName, string FromTime, string ToTime, string Status);

/// <summary>Time is HH:mm on the Asia/Hebron clock.</summary>
public sealed record PunchCorrectionDto(long Id, string? RequestNumber, DateOnly Date, string Time, string Reason, string Status,
    string? DecisionNote, DateTime? DecidedAt, DateTime CreatedAt, long? ApprovalRequestId, long? RequesterUserId, string? Kind = null);
public sealed record CreatePunchCorrectionRequest(DateOnly Date, string Time, string Reason, string? Kind = null);

public interface IPunchCorrectionService
{
    /// <summary>The caller's own, newest first.</summary>
    Task<IReadOnlyList<PunchCorrectionDto>> MineAsync(CancellationToken ct = default);
    /// <summary>Written and sent at once: there is nothing to keep as a draft.</summary>
    Task<Result<PunchCorrectionDto>> CreateAsync(CreatePunchCorrectionRequest request, CancellationToken ct = default);
    Task<Result<PunchCorrectionDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default);
    Task<Result<ApprovalProgressDto>> ProgressAsync(long id, CancellationToken ct = default);
}
/// <param name="State">None (no punch yet), In, Away (on a departure) or Left.</param>
/// <param name="ShiftStart">HH:mm, like <paramref name="ShiftEnd"/>; null when no shift is set for today.</param>
public sealed record MyPunchStatusDto(bool Enabled, int MaxAccuracyMeters, IReadOnlyList<PunchSiteDto> Sites, IReadOnlyList<MyPunchDto> Today,
    string State = "None", DateTime? AwaySince = null, string? ShiftStart = null, string? ShiftEnd = null,
    IReadOnlyList<TodayDepartureDto>? Departures = null, IReadOnlyList<DepartureUsageDto>? Month = null);
/// <param name="NoShift">Employee-days with neither a roster nor a default shift: there was nothing to compare their punches with.</param>
public sealed record ProcessAttendanceResult(int Days, int Exceptions, int NoShift = 0);

public sealed record AttendanceDayDto(long EmployeeId, string EmployeeNumber, string EmployeeName, DateOnly Date,
    string? ShiftName, string? FirstIn, string? LastOut, IReadOnlyList<string> Sources, string State,
    IReadOnlyList<AttendanceExceptionDto> Exceptions,
    /// <summary>Every punch of the day with where it was taken, in order. Filled for the employee's own days only.</summary>
    IReadOnlyList<MyPunchDto>? Punches = null,
    /// <summary>Times out of work during the shift, by the punches.</summary>
    IReadOnlyList<DepartureSpanDto>? Departures = null,
    /// <summary>HH:mm: out on a departure since then, and not back.</summary>
    string? AwaySince = null);

public sealed record AttendanceExceptionDto(long Id, long EmployeeId, string EmployeeName, DateOnly Date, string Kind,
    int Minutes, string Status, string? Resolution, string? ResolutionNote, DateTime? ResolvedAt);

/// <summary>CorrectionTime (HH:mm, Asia/Hebron) is required for PunchCorrected; Note always.</summary>
public sealed record ResolveExceptionRequest(string Resolution, string Note, string? CorrectionTime = null);

public sealed record AttendancePeriodDto(int Year, int Month, bool IsClosed, DateTime? ClosedAt, int PendingExceptions);

public interface IAttendanceService
{
    Task<Result<ImportPunchesResult>> ImportAsync(ImportPunchesRequest request, CancellationToken ct = default);
    Task<Result<ProcessAttendanceResult>> ProcessAsync(ProcessAttendanceRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<AttendanceDayDto>> DayAsync(DateOnly date, long? siteId, CancellationToken ct = default);
    Task<IReadOnlyList<AttendanceExceptionDto>> ExceptionsAsync(string? status, DateOnly? from, DateOnly? to, CancellationToken ct = default);
    Task<Result<AttendanceExceptionDto>> ResolveAsync(long id, ResolveExceptionRequest request, CancellationToken ct = default);
    Task<AttendancePeriodDto> PeriodAsync(int year, int month, CancellationToken ct = default);
    /// <summary>Refused while any exception in the month is pending.</summary>
    Task<Result<AttendancePeriodDto>> CloseAsync(int year, int month, CancellationToken ct = default);
    /// <summary>The caller's own days in a month (self-service «دوامي»).</summary>
    Task<Result<IReadOnlyList<AttendanceDayDto>>> MineAsync(int year, int month, CancellationToken ct = default);
    /// <summary>Whether the caller may punch from their device today, at which sites, and their punches so far today.</summary>
    Task<Result<MyPunchStatusDto>> MyPunchStatusAsync(CancellationToken ct = default);
    /// <summary>Records the caller's punch when their device is near enough one of today's sites.</summary>
    Task<Result<MyPunchDto>> PunchAsync(LocationPunchRequest request, CancellationToken ct = default);
    /// <summary>Punches of the caller's employees that deserve a second look, newest first.</summary>
    Task<Result<PunchReviewDto>> DoubtfulAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    /// <summary>HR accepts a punch or not. One that is not accepted counts for nothing, and the employee is told why.</summary>
    Task<Result<bool>> DecideAsync(long punchId, DecidePunchRequest request, CancellationToken ct = default);
    /// <summary>Punches of the caller's employees that were not taken, newest first.</summary>
    Task<Result<IReadOnlyList<RefusedPunchDto>>> RefusedAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
}
