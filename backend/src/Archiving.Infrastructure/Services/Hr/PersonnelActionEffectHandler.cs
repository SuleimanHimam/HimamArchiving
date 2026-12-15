using System.Text.Json;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// Applies an approved personnel action (operations sequence §8.3) on its effective date: at once, inside the approval
/// transaction, when that day has come, where throwing <see cref="DomainException"/> rolls the approval back; otherwise
/// the action waits and <see cref="DueActions"/> applies it. The decision number is issued here, on execution, so one
/// that was rolled back or cancelled while it waited leaves no gap.
/// </summary>
public sealed class PersonnelActionEffectHandler(
    AppDbContext db,
    INumberingService numbering,
    IAuditWriter audit) : IApprovalEffect
{
    public const string ActionNumbering = "PersonnelAction";
    public const string ClearanceNumbering = "Clearance";
    /// <summary>What an approver can do about it. No help with a waiting action, so <see cref="DueActions"/> drops it.</summary>
    internal const string ReturnIt = ". أعد الحركة لتصحيحها";

    public string RequestType => PersonnelActionService.RequestType;

    public async Task<ApprovalDescription> DescribeAsync(ApprovalRequest request, CancellationToken ct)
    {
        var a = await LoadAsync(request, ct);
        var p = PersonnelActionService.Payload(a);
        var employee = a.EmployeeId is { } e ? await db.Employees.Where(x => x.Id == e).Select(x => x.FullName).FirstOrDefaultAsync(ct) : p.FullName;
        var unit = p.OrgUnitId is { } u ? await db.OrgUnits.Where(x => x.Id == u).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        var seat = p.PositionId is { } s ? await db.Positions.Where(x => x.Id == s).Select(x => x.Title).FirstOrDefaultAsync(ct) : null;
        var site = p.SiteId is { } st ? await db.Sites.Where(x => x.Id == st).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        return new ApprovalDescription(ApprovalDescription.Facts(("action", a.ActionType.Name), ("employee", employee),
            ("effectiveDate", $"{a.EffectiveDate:yyyy-MM-dd}"), ("orgUnit", unit), ("position", seat), ("jobTitle", p.JobTitle), ("site", site),
            ("to", p.ToDate is { } to ? $"{to:yyyy-MM-dd}" : null), ("reason", a.Reason)), [], []);
    }

    public async Task<string?> ResultNumberAsync(ApprovalRequest request, CancellationToken ct) =>
        (await db.PersonnelActions.FindAsync([request.SourceId], ct))?.Number;

    public async Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var a = await LoadAsync(request, ct);
        if (a.Status != PersonnelActionStatus.Submitted) throw new DomainException("الحركة ليست بانتظار الاعتماد");
        if (a.EffectiveDate > HrCommon.TodayLocal())
        {
            a.Status = PersonnelActionStatus.Approved;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Approved", "PersonnelAction", a.Id, a.ActionType.Name, newValues: $"effective {a.EffectiveDate:yyyy-MM-dd}", ct: ct);
            return;
        }
        await ExecuteAsync(a, ct);
    }

    public async Task<string?> ResultNoteAsync(ApprovalRequest request, CancellationToken ct) =>
        await db.PersonnelActions.FindAsync([request.SourceId], ct) is { Status: PersonnelActionStatus.Approved } a
            ? $"تُنفَّذ الحركة في تاريخ نفاذها {a.EffectiveDate:yyyy-MM-dd}." : null;

    /// <summary>Makes the change. The caller owns the transaction; <paramref name="a"/> is tracked, with its type.</summary>
    internal async Task ExecuteAsync(PersonnelAction a, CancellationToken ct)
    {
        var p = PersonnelActionService.Payload(a);
        // Weeks may have passed since it was submitted.
        if (a.EmployeeId is { } id && await db.Employees.AnyAsync(e => e.Id == id && e.Status == EmployeeStatus.Terminated, ct))
            throw new DomainException("خدمة الموظف منتهية");
        if (a.ActionType.Effect is PersonnelActionEffect.Hire or PersonnelActionEffect.Transfer
            && p.OrgUnitId is { } target && await db.OrgUnits.AnyAsync(u => u.Id == target && !u.IsActive, ct))
            throw new DomainException("الوحدة التنظيمية غير مفعّلة" + ReturnIt);

        object? before = null, after = null;
        switch (a.ActionType.Effect)
        {
            case PersonnelActionEffect.Hire:
                (before, after) = await HireAsync(a, p, ct);
                break;

            case PersonnelActionEffect.Confirm:
            {
                var profile = await ProfileAsync(a, ct);
                before = new { profile.AppointmentTypeId };
                profile.AppointmentTypeId = p.AppointmentTypeId;
                after = new { profile.AppointmentTypeId };
                break;
            }

            case PersonnelActionEffect.Promote:
            {
                var profile = await ProfileAsync(a, ct);
                before = new { profile.GradeId };
                profile.GradeId = p.GradeId;
                after = new { profile.GradeId };
                break;
            }

            case PersonnelActionEffect.Transfer:
            {
                var e = await EmployeeAsync(a, ct);
                // A seat given on the departments screen is the employee's without being on their file.
                var oldSeat = e.PositionId ?? (e.UserId is { } login
                    ? await db.Positions.Where(x => x.CurrentOccupantUserId == login).OrderBy(x => x.Id).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct) : null);
                if (p.PositionId is { } seat && seat != oldSeat
                    && await PersonnelActionService.SeatTakenAsync(db, seat, e.Id, e.UserId, ct) is { } taken)
                    throw new DomainException(taken + ReturnIt);
                before = new { e.OrgUnitId, PositionId = oldSeat, e.JobTitle, e.SiteId };
                // Moving to another unit without a new seat leaves the old seat behind: it belongs to the old unit.
                e.PositionId = p.PositionId ?? (p.OrgUnitId == e.OrgUnitId ? oldSeat : null);
                e.OrgUnitId = p.OrgUnitId!.Value;
                e.JobTitle = p.JobTitle ?? e.JobTitle;
                e.SiteId = p.SiteId ?? e.SiteId;
                // The login's department is what the access scope reads, so it moves with the employee.
                if (e.UserId is { } uid && await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is { } user)
                    user.OrgUnitId = e.OrgUnitId;
                // The old seat is released and the new one held by the employee's login, so requests follow.
                await Core.SeatOccupancy.SyncAsync(db, e, oldSeat, null, ct);
                after = new { e.OrgUnitId, e.PositionId, e.JobTitle, e.SiteId };
                break;
            }

            case PersonnelActionEffect.Suspend:
            {
                var e = await EmployeeAsync(a, ct);
                before = new { Status = e.Status.ToString() };
                e.Status = EmployeeStatus.Suspended;
                await SetLoginActiveAsync(e, false, ct);
                // A suspended holder cannot act: the seat empties and requests climb to the unit above.
                await Core.SeatOccupancy.SyncAsync(db, e, null, null, ct);
                after = new { Status = e.Status.ToString(), LoginDisabled = e.UserId is not null };
                break;
            }

            case PersonnelActionEffect.EndService:
            {
                var e = await EmployeeAsync(a, ct);
                before = new { Status = e.Status.ToString() };
                e.Status = EmployeeStatus.Terminated;
                await Core.SeatOccupancy.SyncAsync(db, e, null, null, ct);
                var clearance = await OpenClearanceAsync(e, a, ct);
                // The login stays until the clearance is issued (§8.1: clearance, settlement, then disable).
                after = new { Status = e.Status.ToString(), ClearanceNumber = clearance };
                break;
            }

            case PersonnelActionEffect.Act:
            {
                // Re-checked at execution: the seat may have been filled while the request was in the path.
                if (await PersonnelActionService.CannotActAsync(db, p.PositionId!.Value, await EmployeeAsync(a, ct), ct) is { } why)
                    throw new DomainException(why + ReturnIt);
                after = p;
                break;
            }

            // The executed action itself moves the place of work, between its dates (Secondments).
            case PersonnelActionEffect.Second:
            // Recorded on the file; the payroll consequences are built with that module.
            case PersonnelActionEffect.Allowance:
            case PersonnelActionEffect.Penalty:
                after = p;
                break;

            default:
                throw new DomainException("أثر الحركة غير معرّف");
        }

        a.Number = await numbering.GenerateNumberAsync(ActionNumbering, ct: ct)
            ?? throw new DomainException("قالب ترقيم الحركات الإدارية غير معرّف");
        a.Status = PersonnelActionStatus.Executed;
        a.ExecutionError = null;
        a.ExecutedAt = DateTime.UtcNow;
        a.BeforeJson = before is null ? null : JsonSerializer.Serialize(before, PersonnelActionService.Json);
        a.AfterJson = after is null ? null : JsonSerializer.Serialize(after, PersonnelActionService.Json);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Executed", "PersonnelAction", a.Id, a.Number, a.BeforeJson, a.AfterJson, ct);

        // An acting appointment in force today starts now; any action may have filled the seat somebody was acting on.
        await Core.ActingAppointments.ApplyAsync(db, audit, HrCommon.TodayLocal(), ct);
    }

    public async Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct)
    {
        var a = await LoadAsync(request, ct);
        a.Status = PersonnelActionStatus.Rejected;
        a.DecisionNote = reason;
        await audit.WriteAsync("Rejected", "PersonnelAction", a.Id, a.ActionType.Name, newValues: reason, ct: ct);
    }

    public async Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct)
    {
        var a = await LoadAsync(request, ct);
        a.Status = PersonnelActionStatus.Returned;
        a.DecisionNote = reason;
        await audit.WriteAsync("Returned", "PersonnelAction", a.Id, a.ActionType.Name, newValues: reason, ct: ct);
    }

    /// <summary>
    /// What a conditional stage on a personnel action's path can test. For a hire, the values on the
    /// form; for an action on an existing employee, the new value where the action sets one (transfer,
    /// promotion), else the employee's current one.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string?>> ConditionFieldsAsync(ApprovalRequest request, CancellationToken ct)
    {
        var a = await db.PersonnelActions.AsNoTracking().Include(x => x.ActionType)
            .FirstOrDefaultAsync(x => x.Id == request.SourceId, ct);
        if (a is null) return new Dictionary<string, string?>();
        var p = PersonnelActionService.Payload(a);
        var e = a.EmployeeId is { } id ? await db.Employees.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        var profile = e is null ? null : await db.EmployeeProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.EmployeeId == e.Id, ct);

        static string? Str(long? v) => v?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [ConditionFields.ActionType] = a.ActionType.Code,
            [ConditionFields.Effect] = a.ActionType.Effect.ToString(),
            [ConditionFields.OrgUnit] = Str(p.OrgUnitId ?? e?.OrgUnitId),
            [ConditionFields.Category] = p.Category ?? e?.Category.ToString(),
            [ConditionFields.Grade] = Str(p.GradeId ?? profile?.GradeId),
            [ConditionFields.AppointmentType] = Str(p.AppointmentTypeId ?? profile?.AppointmentTypeId),
            [ConditionFields.Site] = Str(p.SiteId ?? e?.SiteId),
        };
    }

    /// <summary>Condition keys for personnel actions. The workflow designer lists the same keys.</summary>
    public static class ConditionFields
    {
        public const string ActionType = "hr.actionType";
        public const string Effect = "hr.effect";
        public const string OrgUnit = "hr.orgUnitId";
        public const string Category = "hr.category";
        public const string Grade = "hr.gradeId";
        public const string AppointmentType = "hr.appointmentTypeId";
        public const string Site = "hr.siteId";
    }

    // ---- effects ----

    private async Task<(object, object)> HireAsync(PersonnelAction a, PersonnelActionPayload p, CancellationToken ct)
    {
        // Re-checked at execution: the number may have been taken while the request was in the path.
        if (await db.Employees.IgnoreQueryFilters().AnyAsync(e => e.EmployeeNumber == p.EmployeeNumber, ct))
            throw new DomainException("الرقم الوظيفي مستخدم" + ReturnIt);
        if (p.OrgUnitId is not { } unitId || !await db.OrgUnits.AnyAsync(u => u.Id == unitId, ct))
            throw new DomainException("الوحدة التنظيمية غير موجودة");
        // Re-checked at execution: the seat may have been filled while the request was in the path.
        if (p.PositionId is { } seat && await PersonnelActionService.SeatTakenAsync(db, seat, null, null, ct) is { } taken)
            throw new DomainException(taken + ReturnIt);

        var employee = new Employee
        {
            EmployeeNumber = p.EmployeeNumber!,
            FullName = p.FullName!,
            FullNameEn = p.FullNameEn,
            Category = Enum.Parse<EmployeeCategory>(p.Category!, ignoreCase: true),
            Status = EmployeeStatus.Active,
            OrgUnitId = unitId,
            PositionId = p.PositionId,
            JobTitle = p.JobTitle!,
            SiteId = p.SiteId,
            HireDate = a.EffectiveDate,
        };
        db.Employees.Add(employee);
        await db.SaveChangesAsync(ct);

        db.EmployeeProfiles.Add(new EmployeeProfile
        {
            EmployeeId = employee.Id, GradeId = p.GradeId, AppointmentTypeId = p.AppointmentTypeId,
        });
        a.EmployeeId = employee.Id;
        await audit.WriteAsync("Created", "Employee", employee.Id, employee.FullName, ct: ct);
        return (new { }, new { EmployeeId = employee.Id, employee.EmployeeNumber });
    }

    private async Task<string> OpenClearanceAsync(Employee e, PersonnelAction a, CancellationToken ct)
    {
        var parties = await db.Lookups.Where(l => l.Category == LookupCategories.ClearanceParty && l.IsActive)
            .OrderBy(l => l.SortOrder).Select(l => l.Id).ToListAsync(ct);
        if (parties.Count == 0) throw new DomainException("لا توجد جهات براءة ذمة معرّفة في الإعدادات");

        var number = await numbering.GenerateNumberAsync(ClearanceNumbering, ct: ct)
            ?? throw new DomainException("قالب ترقيم براءة الذمة غير معرّف");
        var clearance = new Clearance { Number = number, EmployeeId = e.Id, PersonnelActionId = a.Id };
        foreach (var party in parties) clearance.Items.Add(new ClearanceItem { PartyId = party });
        db.Clearances.Add(clearance);
        await audit.WriteAsync("Opened", "Clearance", e.Id, number, ct: ct);
        return number;
    }

    internal static async Task SetLoginActiveAsync(AppDbContext db, Employee e, bool active, CancellationToken ct)
    {
        if (e.UserId is { } uid && await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is { } user)
            user.IsActive = active;
    }

    private Task SetLoginActiveAsync(Employee e, bool active, CancellationToken ct) => SetLoginActiveAsync(db, e, active, ct);

    private async Task<PersonnelAction> LoadAsync(ApprovalRequest request, CancellationToken ct) =>
        await db.PersonnelActions.Include(x => x.ActionType).FirstOrDefaultAsync(x => x.Id == request.SourceId, ct)
        ?? throw new DomainException("الحركة الإدارية غير موجودة");

    private async Task<Employee> EmployeeAsync(PersonnelAction a, CancellationToken ct) =>
        await db.Employees.FirstOrDefaultAsync(e => e.Id == a.EmployeeId, ct)
        ?? throw new DomainException("الموظف غير موجود");

    private async Task<EmployeeProfile> ProfileAsync(PersonnelAction a, CancellationToken ct)
    {
        var employee = await EmployeeAsync(a, ct);
        var profile = await db.EmployeeProfiles.FirstOrDefaultAsync(x => x.EmployeeId == employee.Id, ct);
        if (profile is not null) return profile;
        profile = new EmployeeProfile { EmployeeId = employee.Id };
        db.EmployeeProfiles.Add(profile);
        return profile;
    }
}
