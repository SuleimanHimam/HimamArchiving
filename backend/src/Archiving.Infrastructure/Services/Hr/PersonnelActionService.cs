using System.Text.Json;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// Personnel actions (operations sequence §8.3): drafted by HR, sent through the approval path the
/// administrator attached to the action type, and applied by <see cref="PersonnelActionEffectHandler"/> once the last
/// level has approved and the effective date has come.
/// </summary>
public sealed class PersonnelActionService(
    AppDbContext db,
    IAccessScope scope,
    IAuditWriter audit,
    IApprovalService approvals,
    ICurrentUser? currentUser = null) : IPersonnelActionService
{
    public const string RequestType = "hr.action";
    private const string NotFound = "الحركة غير موجودة";
    private const int MaxPageSize = 200;

    public async Task<PagedResult<PersonnelActionDto>> ListAsync(PersonnelActionListQuery q, CancellationToken ct = default)
    {
        var query = await ScopedAsync(ct);
        if (q.EmployeeId is { } emp) query = query.Where(a => a.EmployeeId == emp);
        if (Enum.TryParse<PersonnelActionStatus>(q.Status, ignoreCase: true, out var status))
            query = query.Where(a => a.Status == status);

        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<PersonnelActionDto>
        {
            Items = await ToDtosAsync(db, rows, ct), Page = page, PageSize = pageSize, TotalCount = total,
        };
    }

    public async Task<Result<PersonnelActionDto>> GetAsync(long id, CancellationToken ct = default)
    {
        var a = await (await ScopedAsync(ct)).FirstOrDefaultAsync(x => x.Id == id, ct);
        return a is null ? Result<PersonnelActionDto>.Fail(NotFound) : Result<PersonnelActionDto>.Ok((await ToDtosAsync(db, [a], ct))[0]);
    }

    public async Task<Result<PersonnelActionDto>> CreateAsync(SavePersonnelActionRequest r, CancellationToken ct = default)
    {
        var (type, error) = await ValidateAsync(r, ct);
        if (type is null) return Result<PersonnelActionDto>.Fail(error!);

        var a = new PersonnelAction { ActionTypeId = type.Id };
        Apply(a, r);
        db.PersonnelActions.Add(a);
        await db.SaveChangesAsync(ct);
        a.ActionType = type;
        await audit.WriteAsync("Created", "PersonnelAction", a.Id, type.Name, newValues: a.PayloadJson, ct: ct);
        return Result<PersonnelActionDto>.Ok((await ToDtosAsync(db, [a], ct))[0]);
    }

    public async Task<Result<PersonnelActionDto>> UpdateAsync(long id, SavePersonnelActionRequest r, CancellationToken ct = default)
    {
        var a = await FindTrackedAsync(id, ct);
        if (a is null) return Result<PersonnelActionDto>.Fail(NotFound);
        if (a.Status is not (PersonnelActionStatus.Draft or PersonnelActionStatus.Returned))
            return Result<PersonnelActionDto>.Fail("لا تُعدَّل الحركة بعد تقديمها");
        if (!CoreGuards.IsCurrent(a.RowVersion, r.RowVersion)) return Result<PersonnelActionDto>.Fail(CoreGuards.Stale);

        var (type, error) = await ValidateAsync(r, ct);
        if (type is null) return Result<PersonnelActionDto>.Fail(error!);

        var before = a.PayloadJson;
        a.ActionTypeId = type.Id;
        a.ActionType = type;
        Apply(a, r);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Result<PersonnelActionDto>.Fail(CoreGuards.Stale); }
        await audit.WriteAsync("Updated", "PersonnelAction", a.Id, type.Name, before, a.PayloadJson, ct);
        return Result<PersonnelActionDto>.Ok((await ToDtosAsync(db, [a], ct))[0]);
    }

    public async Task<Result<PersonnelActionDto>> SubmitAsync(long id, CancellationToken ct = default)
    {
        var a = await FindTrackedAsync(id, ct);
        if (a is null) return Result<PersonnelActionDto>.Fail(NotFound);
        if (a.Status is not (PersonnelActionStatus.Draft or PersonnelActionStatus.Returned))
            return Result<PersonnelActionDto>.Fail("الحركة مقدّمة مسبقاً أو مغلقة");
        if (!a.ActionType.IsActive) return Result<PersonnelActionDto>.Fail("نوع الحركة غير مفعّل");
        if (a.ActionType.WorkflowDefinitionId is not { } workflowId)
            return Result<PersonnelActionDto>.Fail("لم يُحدَّد مسار موافقة لهذا النوع من الحركات. يحدده مدير النظام من إعدادات الموارد البشرية");

        // Re-validate: the employee may have changed since the draft was written.
        var (_, error) = await ValidateAsync(
            new SavePersonnelActionRequest(a.ActionTypeId, a.EmployeeId, a.EffectiveDate, a.Reason, Payload(a)), ct);
        if (error is not null) return Result<PersonnelActionDto>.Fail(error);

        var title = $"{a.ActionType.Name}: {await SubjectNameAsync(a, ct)}";

        // A returned action goes back on its own request: same number, resuming where the returning
        // stage says, with the approvals already given kept (QA bug 20).
        if (a.Status == PersonnelActionStatus.Returned && a.ApprovalRequestId is { } returnedRequest)
        {
            return await db.InTransactionAsync(async () =>
            {
                var resumed = await approvals.ResubmitAsync(returnedRequest, ct);
                if (!resumed.Succeeded) return Result<PersonnelActionDto>.Fail(resumed.Error!);
                a.Status = PersonnelActionStatus.Submitted;
                a.DecisionNote = null;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("Resubmitted", "PersonnelAction", a.Id, title, ct: ct);
                return Result<PersonnelActionDto>.Ok((await ToDtosAsync(db, [a], ct))[0]);
            }, r => r.Succeeded, ct);
        }

        var result = await db.InTransactionAsync(async () =>
        {
            var submitted = await approvals.SubmitAsync(
                new SubmitApprovalRequest(RequestType, "HR", a.Id, title, workflowId), ct);
            if (!submitted.Succeeded) return Result<PersonnelActionDto>.Fail(submitted.Error!);

            a.Status = PersonnelActionStatus.Submitted;
            a.ApprovalRequestId = submitted.Value!.Id;
            a.DecisionNote = null;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Submitted", "PersonnelAction", a.Id, title, ct: ct);
            return Result<PersonnelActionDto>.Ok((await ToDtosAsync(db, [a], ct))[0]);
        }, r => r.Succeeded, ct);
        return result;
    }

    public async Task<Result<Archiving.Application.Features.Core.ApprovalProgressDto>> ProgressAsync(long id, CancellationToken ct = default)
    {
        // Scoped like GetAsync: an action the caller cannot see has no progress to show either.
        var a = await (await ScopedAsync(ct)).Where(x => x.Id == id)
            .Select(x => new { x.ApprovalRequestId, x.Status, x.UpdatedBy, x.UpdatedAt, x.DecisionNote })
            .FirstOrDefaultAsync(ct);
        if (a is null) return Result<Archiving.Application.Features.Core.ApprovalProgressDto>.Fail(NotFound);
        if (a.ApprovalRequestId is { } rid && await approvals.ProgressAsync(rid, ct) is { } progress)
        {
            // Cancelled after the path had ended: the request stays approved, so its trail does not know.
            if (a.Status == PersonnelActionStatus.Cancelled && progress.Status == nameof(ApprovalRequestStatus.Approved) && a.UpdatedAt is { } cancelledAt)
                progress = progress with { Status = "Cancelled", Steps = [.. progress.Steps, new(string.Empty, await UserNameAsync(a.UpdatedBy, ct), "Cancelled", cancelledAt, a.DecisionNote)] };
            return Result<Archiving.Application.Features.Core.ApprovalProgressDto>.Ok(progress);
        }

        // Never submitted. A cancelled draft still says who cancelled it, when, and why.
        IReadOnlyList<Archiving.Application.Features.Core.ApprovalStepDto> steps = [];
        if (a.Status == PersonnelActionStatus.Cancelled && a.UpdatedAt is { } at)
        {
            steps = [new(string.Empty, await UserNameAsync(a.UpdatedBy, ct), "Withdrawn", at, a.DecisionNote)];
        }
        return Result<Archiving.Application.Features.Core.ApprovalProgressDto>.Ok(
            new Archiving.Application.Features.Core.ApprovalProgressDto(
                a.Status == PersonnelActionStatus.Cancelled ? "Cancelled" : "NotSubmitted", null, null, null, steps));
    }

    private async Task<string?> UserNameAsync(long? id, CancellationToken ct) =>
        id is { } u ? await db.Users.Where(x => x.Id == u).Select(x => x.FullName).FirstOrDefaultAsync(ct) : null;

    public async Task<Result<PersonnelActionDto>> CancelAsync(long id, string? reason, CancellationToken ct = default)
    {
        var why = CoreGuards.Clean(reason);
        if (why.Length is 0 or > 2000) return Result<PersonnelActionDto>.Fail("سبب الإلغاء مطلوب ولا يتجاوز 2000 حرف");
        var a = await FindTrackedAsync(id, ct);
        if (a is null) return Result<PersonnelActionDto>.Fail(NotFound);
        if (a.Status is not (PersonnelActionStatus.Draft or PersonnelActionStatus.Returned or PersonnelActionStatus.Submitted
            or PersonnelActionStatus.Approved))
            return Result<PersonnelActionDto>.Fail("لا تُلغى إلا حركة لم تُنفّذ ولم تُرفض");

        // Withdrawing a request still with the approvers is for the person who sent it, or the System Admin
        // (QA bug 25), and so is cancelling one that was approved and waits for its date. Draft and returned
        // actions stay with whoever may create actions.
        var wasApproved = a.Status == PersonnelActionStatus.Approved;
        if ((wasApproved || a.Status == PersonnelActionStatus.Submitted) && a.ApprovalRequestId is { } pendingId)
        {
            var requester = await db.ApprovalRequests.Where(r => r.Id == pendingId).Select(r => r.RequesterUserId).FirstOrDefaultAsync(ct);
            if (requester != currentUser?.UserId && !await scope.IsSystemAdminAsync(ct))
                return Result<PersonnelActionDto>.Fail("سحب الطلب من حق مقدّمه أو مدير النظام");
        }

        return await db.InTransactionAsync(async () =>
        {
            // A submitted or returned action has a request on the path: withdraw it, so it leaves every inbox.
            if (a.ApprovalRequestId is { } requestId && a.Status != PersonnelActionStatus.Draft && !wasApproved)
            {
                var withdrawn = await approvals.WithdrawAsync(requestId, why, ct);
                if (!withdrawn.Succeeded) return Result<PersonnelActionDto>.Fail(withdrawn.Error!);
            }
            a.Status = PersonnelActionStatus.Cancelled;
            a.DecisionNote = why;
            a.ExecutionError = null;
            // Whoever approved it would otherwise believe it takes effect.
            if (wasApproved && a.ApprovalRequestId is { } approved)
            {
                var run = await db.ApprovalRequests.Where(r => r.Id == approved).Select(r => r.WorkflowInstanceId).FirstOrDefaultAsync(ct);
                var approvers = run is null ? [] : await db.WorkflowTasks.Where(t => t.WorkflowInstanceId == run && t.CompletedByUserId != null)
                    .Select(t => t.CompletedByUserId!.Value).Distinct().ToListAsync(ct);
                var title = await DueActions.TitleAsync(db, a, ct);
                foreach (var user in approvers.Where(u => u != currentUser?.UserId))
                    HrCommon.Notify(db, user, "أُلغيت حركة اعتمدتَها قبل نفاذها", $"{title}. السبب: {why}", ApprovalOutcomeHandler.NotificationEntityPrefix + RequestType, a.Id);
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Cancelled", "PersonnelAction", a.Id, a.ActionType.Name, newValues: why, ct: ct);
            return Result<PersonnelActionDto>.Ok((await ToDtosAsync(db, [a], ct))[0]);
        }, r => r.Succeeded, ct);
    }

    // ---- internals ----

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static PersonnelActionPayload Payload(PersonnelAction a) =>
        JsonSerializer.Deserialize<PersonnelActionPayload>(a.PayloadJson, Json) ?? new PersonnelActionPayload();

    private static void Apply(PersonnelAction a, SavePersonnelActionRequest r)
    {
        a.EmployeeId = r.EmployeeId;
        a.EffectiveDate = r.EffectiveDate;
        a.Reason = CoreGuards.Clean(r.Reason);
        a.PayloadJson = JsonSerializer.Serialize(Normalize(r.Payload), Json);
    }

    private static PersonnelActionPayload Normalize(PersonnelActionPayload p) => p with
    {
        EmployeeNumber = CoreGuards.CleanOrNull(p.EmployeeNumber),
        FullName = CoreGuards.CleanOrNull(p.FullName),
        FullNameEn = CoreGuards.CleanOrNull(p.FullNameEn),
        Category = CoreGuards.CleanOrNull(p.Category),
        JobTitle = CoreGuards.CleanOrNull(p.JobTitle),
        Notes = CoreGuards.CleanOrNull(p.Notes),
    };

    /// <summary>Shape checks per effect. The same checks run again at submit and, for a hire, at execution.</summary>
    private async Task<(PersonnelActionType?, string?)> ValidateAsync(SavePersonnelActionRequest r, CancellationToken ct)
    {
        var type = await db.PersonnelActionTypes.FirstOrDefaultAsync(t => t.Id == r.ActionTypeId && t.IsActive, ct);
        if (type is null) return (null, "نوع الحركة غير موجود أو غير مفعّل");
        var reason = CoreGuards.Clean(r.Reason);
        if (reason.Length is 0 or > 2000) return (null, "سبب الحركة مطلوب ولا يتجاوز 2000 حرف");
        if (r.EffectiveDate == default) return (null, "تاريخ النفاذ مطلوب");
        var p = Normalize(r.Payload ?? new PersonnelActionPayload());
        if (p.Notes?.Length > 2000) return (null, "الملاحظات أطول من 2000 حرف");

        if (type.Effect == PersonnelActionEffect.Hire)
        {
            if (r.EmployeeId is not null) return (null, "حركة التعيين لا ترتبط بموظف قائم");
            var hireError = await ValidateHireAsync(p, ct);
            return hireError is null ? (type, null) : (null, hireError);
        }

        if (r.EmployeeId is not { } employeeId) return (null, "الموظف مطلوب");
        var employee = await (await EmployeeService.ScopedQueryAsync(db, scope, ct)).FirstOrDefaultAsync(e => e.Id == employeeId, ct);
        if (employee is null) return (null, "الموظف غير موجود");
        if (employee.Status == EmployeeStatus.Terminated) return (null, "خدمة الموظف منتهية");

        string? error = type.Effect switch
        {
            PersonnelActionEffect.Transfer when p.OrgUnitId is not { } unit => "الوحدة التنظيمية الجديدة مطلوبة",
            // Within the unit it may still change the seat, the title or the place of work; left empty, each stays as it is.
            PersonnelActionEffect.Transfer when p.OrgUnitId == employee.OrgUnitId && (p.PositionId ?? employee.PositionId) == employee.PositionId
                    && (p.JobTitle ?? employee.JobTitle) == employee.JobTitle && (p.SiteId ?? employee.SiteId) == employee.SiteId
                => "الموظف في هذه الوحدة أصلاً",
            PersonnelActionEffect.Promote when p.GradeId is null => "الدرجة الجديدة مطلوبة",
            PersonnelActionEffect.Confirm when p.AppointmentTypeId is null => "نوع التعيين الجديد مطلوب",
            PersonnelActionEffect.Second when p.SiteId is null || p.ToDate is null => "مكان الندب وتاريخ انتهائه مطلوبان",
            PersonnelActionEffect.Second when p.ToDate < r.EffectiveDate => "تاريخ انتهاء الندب قبل تاريخ النفاذ",
            PersonnelActionEffect.Suspend when employee.Status == EmployeeStatus.Suspended => "الموظف موقوف أصلاً",
            PersonnelActionEffect.Act when p.OrgUnitId is null || p.PositionId is null => "المقعد الشاغر مطلوب",
            PersonnelActionEffect.Act when p.ToDate < r.EffectiveDate => "تاريخ انتهاء التكليف قبل تاريخ النفاذ",
            _ => null,
        };
        error ??= await ValidateReferencesAsync(p, ct);
        if (error is null && type.Effect == PersonnelActionEffect.Act) error = await CannotActAsync(db, p.PositionId!.Value, employee, ct);
        if (error is null && type.Effect == PersonnelActionEffect.Transfer && p.PositionId is { } seat && seat != employee.PositionId)
            error = await SeatTakenAsync(db, seat, employee.Id, employee.UserId, ct);
        return error is null ? (type, null) : (null, error);
    }

    internal async Task<string?> ValidateHireAsync(PersonnelActionPayload p, CancellationToken ct)
    {
        if (p.EmployeeNumber is not { Length: > 0 and <= 32 }) return "الرقم الوظيفي مطلوب ولا يتجاوز 32 حرفاً";
        if (p.FullName is not { Length: > 0 and <= 200 }) return "اسم الموظف مطلوب ولا يتجاوز 200 حرف";
        if (p.JobTitle is not { Length: > 0 and <= 150 }) return "المسمى الوظيفي مطلوب ولا يتجاوز 150 حرفاً";
        if (p.FullNameEn?.Length > 200) return "الاسم بالإنجليزية أطول من 200 حرف";
        if (!Enum.TryParse<EmployeeCategory>(p.Category, ignoreCase: true, out var cat) || !Enum.IsDefined(cat))
            return "فئة الموظف غير صالحة";
        if (p.OrgUnitId is null) return "الوحدة التنظيمية مطلوبة";
        if (p.SiteId is null) return "مكان العمل مطلوب";
        if (await db.Employees.IgnoreQueryFilters().AnyAsync(e => e.EmployeeNumber == p.EmployeeNumber, ct))
            return "الرقم الوظيفي مستخدم";
        return await ValidateReferencesAsync(p, ct)
            ?? (p.PositionId is { } seat ? await SeatTakenAsync(db, seat, null, null, ct) : null);
    }

    /// <summary>
    /// A seat has one holder (QA bug 26: a hire onto a held seat went through and the choice was dropped).
    /// Held = a login occupies it, or another employee still in service is on it. Checked on save, on
    /// submit, and again when the action is executed.
    /// </summary>
    internal static Task<string?> SeatTakenAsync(AppDbContext db, long positionId, long? employeeId,
        long? employeeUserId, CancellationToken ct) => Core.SeatOccupancy.TakenAsync(db, positionId, employeeId, employeeUserId, ct);

    /// <summary>
    /// Why this employee cannot act on the seat, or null. Only a vacant seat is acted on, by somebody who can receive
    /// its requests. Checked on save, on submit, and again when the action is executed.
    /// </summary>
    internal static async Task<string?> CannotActAsync(AppDbContext db, long positionId, Employee employee, CancellationToken ct)
    {
        if (employee.Status != EmployeeStatus.Active) return "الموظف ليس على رأس عمله";
        if (employee.UserId is null) return "الموظف بلا حساب دخول، فلا تصله طلبات المقعد. اربط حسابه من ملفه أولاً";
        // Their own seat included: it is held too, by them.
        if (await SeatTakenAsync(db, positionId, null, null, ct) is { } taken) return taken;
        return await db.Positions.AnyAsync(x => x.Id == positionId && x.IsActive, ct) ? null : "المقعد الوظيفي غير مفعّل";
    }

    private async Task<string?> ValidateReferencesAsync(PersonnelActionPayload p, CancellationToken ct)
    {
        if (p.OrgUnitId is { } u && !await db.OrgUnits.AnyAsync(x => x.Id == u, ct)) return "الوحدة التنظيمية غير موجودة";
        if (p.PositionId is { } pos)
        {
            var seatUnit = await db.Positions.Where(x => x.Id == pos).Select(x => (long?)x.OrgUnitId).FirstOrDefaultAsync(ct);
            if (seatUnit is null) return "المقعد الوظيفي غير موجود";
            // A seat belongs to one unit: placing someone on it in another unit splits where they report.
            if (p.OrgUnitId is { } unit && seatUnit != unit) return "المقعد الوظيفي ليس من الوحدة المختارة";
        }
        if (p.SiteId is { } s && !await db.Sites.AnyAsync(x => x.Id == s, ct)) return "مكان العمل غير موجود";
        if (p.JobTitle?.Length > 150) return "المسمى الوظيفي أطول من 150 حرفاً";
        if (p.GradeId is { } g && !await LookupService.IsValidAsync(db, g, LookupCategories.Grade, ct)) return "الدرجة غير صالحة";
        if (p.AppointmentTypeId is { } at && !await LookupService.IsValidAsync(db, at, LookupCategories.AppointmentType, ct))
            return "نوع التعيين غير صالح";
        return null;
    }

    /// <summary>Actions on employees in the caller's scope, plus hires (no employee yet) for those who may
    /// create actions at all — the permission on the endpoint is the gate for those.</summary>
    private async Task<IQueryable<PersonnelAction>> ScopedAsync(CancellationToken ct)
    {
        var q = db.PersonnelActions.AsNoTracking().Include(a => a.ActionType);
        if (await scope.IsSystemAdminAsync(ct)) return q;
        var employees = (await EmployeeService.ScopedQueryAsync(db, scope, ct)).Select(e => e.Id);
        return q.Where(a => a.EmployeeId == null || employees.Contains(a.EmployeeId.Value));
    }

    private async Task<PersonnelAction?> FindTrackedAsync(long id, CancellationToken ct)
    {
        if (await (await ScopedAsync(ct)).AnyAsync(a => a.Id == id, ct) is false) return null;
        return await db.PersonnelActions.Include(a => a.ActionType).FirstOrDefaultAsync(a => a.Id == id, ct);
    }

    private async Task<string> SubjectNameAsync(PersonnelAction a, CancellationToken ct) => a.EmployeeId is { } id
        ? await db.Employees.Where(e => e.Id == id).Select(e => e.FullName).FirstOrDefaultAsync(ct) ?? string.Empty
        : Payload(a).FullName ?? string.Empty;

    internal static async Task<IReadOnlyList<PersonnelActionDto>> ToDtosAsync(AppDbContext db,
        IReadOnlyList<PersonnelAction> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.EmployeeId is not null).Select(r => r.EmployeeId!.Value).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var details = await ActionDetails.LoadAsync(db, rows, ct);
        return rows.Select(a =>
        {
            var payload = Payload(a);
            return new PersonnelActionDto(a.Id, a.Number, a.ActionTypeId, a.ActionType?.Name ?? string.Empty,
                a.ActionType?.Effect.ToString() ?? string.Empty, a.EmployeeId,
                a.EmployeeId is { } e ? names.GetValueOrDefault(e) : payload.FullName,
                a.Status.ToString(), a.EffectiveDate, a.Reason, payload, a.BeforeJson, a.AfterJson,
                a.ApprovalRequestId, a.ExecutedAt, a.DecisionNote, a.CreatedAt, Convert.ToBase64String(a.RowVersion), details[a.Id], a.ExecutionError);
        }).ToList();
    }
}
