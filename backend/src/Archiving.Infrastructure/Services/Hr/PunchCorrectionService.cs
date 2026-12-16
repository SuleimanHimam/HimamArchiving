using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// «تصحيح بصمة»: an employee who forgot to punch asks for the punch, with the reason; their direct manager decides (the path is
/// a setting). Approved, it is a correction punch like the one HR records when it settles an exception.
/// </summary>
public sealed class PunchCorrectionService(AppDbContext db, IAccessScope scope, ICurrentUser user, IAuditWriter audit, IApprovalService approvals)
    : IPunchCorrectionService
{
    public const string RequestType = "hr.punch";
    private const string NotFound = "الطلب غير موجود";
    private const string NoRecord = "حسابك غير مرتبط بسجل موظف";

    public async Task<IReadOnlyList<PunchCorrectionDto>> MineAsync(CancellationToken ct = default)
    {
        var me = (await HrCommon.CurrentEmployeeAsync(db, user, ct))?.Id ?? 0;
        return await DtosAsync(await db.PunchCorrections.AsNoTracking().Where(c => c.EmployeeId == me).OrderByDescending(c => c.Id).Take(50).ToListAsync(ct), ct);
    }

    public Task<Result<PunchCorrectionDto>> CreateAsync(CreatePunchCorrectionRequest r, CancellationToken ct = default) =>
        // Together or not at all: one saved but not sent would wait for nobody.
        db.InTransactionAsync(async () =>
        {
            var me = await HrCommon.CurrentEmployeeAsync(db, user, ct);
            if (me is null) return Result<PunchCorrectionDto>.Fail(NoRecord);
            if (me.Status != EmployeeStatus.Active) return Result<PunchCorrectionDto>.Fail("لا تُسجَّل بصمة لموظف ليس على رأس عمله");
            if (r.Date == default) return Result<PunchCorrectionDto>.Fail("التاريخ مطلوب");
            if (!HrCommon.TryTime(r.Time, out var time)) return Result<PunchCorrectionDto>.Fail("وقت البصمة مطلوب");
            var reason = CoreGuards.Clean(r.Reason);
            if (reason.Length is 0 or > 1000) return Result<PunchCorrectionDto>.Fail("السبب مطلوب ولا يتجاوز 1000 حرف");
            if (!string.IsNullOrWhiteSpace(r.Kind) && AttendanceService.PunchKindOf(r.Kind) is null) return Result<PunchCorrectionDto>.Fail("نوع البصمة غير صالح");
            var kind = AttendanceService.PunchKindOf(r.Kind);
            var at = HrCommon.ToUtc(r.Date.ToDateTime(time));
            if (at > DateTime.UtcNow) return Result<PunchCorrectionDto>.Fail("لا تُطلب بصمة لوقت لم يأتِ بعد");
            if ((await AttendanceService.ClosedMonthsAsync(db, ct)).Contains((r.Date.Year, r.Date.Month))) return Result<PunchCorrectionDto>.Fail("الشهر مقفل");
            await db.LockAsync($"hr.punch-correction:{me.Id}", ct);   // pressed twice, it is one request
            if (await db.AttendancePunches.AnyAsync(p => p.EmployeeId == me.Id && p.PunchedAt >= at && p.PunchedAt < at.AddMinutes(1) && p.Decision != PunchDecision.Rejected, ct))
                return Result<PunchCorrectionDto>.Fail("لديك بصمة مسجّلة في هذا الوقت");
            if (await db.PunchCorrections.AnyAsync(c => c.EmployeeId == me.Id && c.PunchAt == at && c.Status == LeaveRequestStatus.Submitted, ct))
                return Result<PunchCorrectionDto>.Fail("لديك طلب لهذا الوقت بانتظار الاعتماد");
            if ((await HrCommon.SettingsAsync(db, ct)).PunchCorrectionWorkflowId is not { } path)
                return Result<PunchCorrectionDto>.Fail("لم يُحدَّد مسار اعتماد تصحيح البصمة. تحدده الموارد البشرية من إعدادات الأسبوع والعطل");

            var c = new PunchCorrection { EmployeeId = me.Id, PunchAt = at, Kind = kind, Reason = reason };
            db.PunchCorrections.Add(c);
            await db.SaveChangesAsync(ct);
            var title = $"تصحيح بصمة{Word(kind)}: {me.FullName} ({r.Date:yyyy-MM-dd} {time:HH:mm})";
            var sent = await approvals.SubmitAsync(new SubmitApprovalRequest(RequestType, "HR", c.Id, title, path), ct);
            if (!sent.Succeeded) return Result<PunchCorrectionDto>.Fail(sent.Error!);
            c.ApprovalRequestId = sent.Value!.Id;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Submitted", "PunchCorrection", c.Id, title, newValues: reason, ct: ct);
            return Result<PunchCorrectionDto>.Ok((await DtosAsync([c], ct))[0]);
        }, x => x.Succeeded, ct);

    public Task<Result<PunchCorrectionDto>> WithdrawAsync(long id, string reason, CancellationToken ct = default) =>
        db.InTransactionAsync(async () =>
        {
            var c = await MineTrackedAsync(id, ct);
            if (c is null) return Result<PunchCorrectionDto>.Fail(NotFound);
            if (c.Status != LeaveRequestStatus.Submitted || c.ApprovalRequestId is not { } requestId)
                return Result<PunchCorrectionDto>.Fail("لا يُسحب إلا طلب بانتظار الاعتماد");
            if (await ApprovalService.WithdrawErrorAsync(db, scope, user, requestId, ct) is { } notYours) return Result<PunchCorrectionDto>.Fail(notYours);
            var withdrawn = await approvals.WithdrawAsync(requestId, reason, ct);
            if (!withdrawn.Succeeded) return Result<PunchCorrectionDto>.Fail(withdrawn.Error!);
            c.Status = LeaveRequestStatus.Cancelled;
            c.DecisionNote = CoreGuards.Clean(reason);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Withdrawn", "PunchCorrection", c.Id, newValues: c.DecisionNote, ct: ct);
            return Result<PunchCorrectionDto>.Ok((await DtosAsync([c], ct))[0]);
        }, x => x.Succeeded, ct);

    public async Task<Result<ApprovalProgressDto>> ProgressAsync(long id, CancellationToken ct = default)
    {
        var c = await MineTrackedAsync(id, ct);
        if (c is null) return Result<ApprovalProgressDto>.Fail(NotFound);
        return Result<ApprovalProgressDto>.Ok((c.ApprovalRequestId is { } rid ? await approvals.ProgressAsync(rid, ct) : null)
            ?? new ApprovalProgressDto("NotSubmitted", null, null, null, []));
    }

    internal static string Word(PunchKind? kind) => kind switch
    {
        PunchKind.In => " دخول", PunchKind.Departure => " خروج لمغادرة", PunchKind.Return => " عودة من مغادرة", PunchKind.Out => " انصراف", _ => string.Empty,
    };

    private async Task<PunchCorrection?> MineTrackedAsync(long id, CancellationToken ct) =>
        await HrCommon.CurrentEmployeeAsync(db, user, ct) is { } me ? await db.PunchCorrections.FirstOrDefaultAsync(c => c.Id == id && c.EmployeeId == me.Id, ct) : null;

    private async Task<IReadOnlyList<PunchCorrectionDto>> DtosAsync(IReadOnlyList<PunchCorrection> rows, CancellationToken ct)
    {
        var ids = rows.Select(c => c.ApprovalRequestId).OfType<long>().ToList();
        var requests = await db.ApprovalRequests.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => new { a.Number, a.RequesterUserId }, ct);
        return rows.Select(c =>
        {
            var local = HrCommon.ToLocal(c.PunchAt);
            var request = c.ApprovalRequestId is { } id ? requests.GetValueOrDefault(id) : null;
            return new PunchCorrectionDto(c.Id, request?.Number, DateOnly.FromDateTime(local), local.ToString("HH:mm"), c.Reason, c.Status.ToString(),
                c.DecisionNote, c.DecidedAt, c.CreatedAt, c.ApprovalRequestId, request?.RequesterUserId, c.Kind?.ToString());
        }).ToList();
    }
}

/// <summary>Approved → a correction punch, and the day is matched again. Rejected → the reason stays on the request.</summary>
public sealed class PunchCorrectionEffectHandler(AppDbContext db, IAuditWriter audit) : IApprovalEffect
{
    public string RequestType => PunchCorrectionService.RequestType;

    public async Task OnApprovedAsync(ApprovalRequest request, CancellationToken ct)
    {
        var c = await LoadAsync(request, ct);
        if (c.Status != LeaveRequestStatus.Submitted) throw new DomainException("الطلب ليس بانتظار الاعتماد");
        var local = HrCommon.ToLocal(c.PunchAt);
        if ((await AttendanceService.ClosedMonthsAsync(db, ct)).Contains((local.Year, local.Month)))
            throw new DomainException("أُقفل الشهر بعد تقديم الطلب، فلا تُضاف إليه بصمة. ارفض الطلب");
        var punch = new AttendancePunch { EmployeeId = c.EmployeeId, PunchedAt = c.PunchAt, Kind = c.Kind, Source = PunchSource.Correction, Note = c.Reason };
        db.AttendancePunches.Add(punch);
        c.Status = LeaveRequestStatus.Approved;
        c.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        c.PunchId = punch.Id;
        await AttendanceService.RematchAsync(db, c.EmployeeId, c.PunchAt, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Approved", "PunchCorrection", c.Id, $"{local:yyyy-MM-dd HH:mm}", ct: ct);
    }

    public async Task<ApprovalDescription> DescribeAsync(ApprovalRequest request, CancellationToken ct)
    {
        var c = await LoadAsync(request, ct);
        var e = await db.Employees.AsNoTracking().FirstAsync(x => x.Id == c.EmployeeId, ct);
        var unit = await db.OrgUnits.Where(u => u.Id == e.OrgUnitId).Select(u => u.Name).FirstOrDefaultAsync(ct);
        var local = HrCommon.ToLocal(c.PunchAt);
        var (start, end) = (HrCommon.ToUtc(local.Date), HrCommon.ToUtc(local.Date.AddDays(1)));
        // What the day holds already, so that it can be seen what is missing from it.
        var punches = await db.AttendancePunches.AsNoTracking()
            .Where(p => p.EmployeeId == c.EmployeeId && p.PunchedAt >= start && p.PunchedAt < end && p.Decision != PunchDecision.Rejected && p.Id != c.PunchId)
            .OrderBy(p => p.PunchedAt).Select(p => p.PunchedAt).ToListAsync(ct);
        return new ApprovalDescription(ApprovalDescription.Facts(("employee", e.FullName), ("orgUnit", unit), ("punchAt", $"{local:yyyy-MM-dd HH:mm}{PunchCorrectionService.Word(c.Kind)}"),
            ("dayPunches", punches.Count == 0 ? "—" : string.Join("، ", punches.Select(p => $"{HrCommon.ToLocal(p):HH:mm}"))), ("reason", c.Reason)), [], []);
    }

    public Task OnRejectedAsync(ApprovalRequest request, string reason, CancellationToken ct) => CloseAsync(request, LeaveRequestStatus.Rejected, reason, ct);

    /// <summary>The path set in place does not send it back; one that does ends it, and the employee writes another.</summary>
    public Task OnReturnedAsync(ApprovalRequest request, string reason, CancellationToken ct) => CloseAsync(request, LeaveRequestStatus.Returned, reason, ct);

    private async Task CloseAsync(ApprovalRequest request, LeaveRequestStatus status, string reason, CancellationToken ct)
    {
        var c = await LoadAsync(request, ct);
        c.Status = status;
        c.DecisionNote = reason;
        c.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(status.ToString(), "PunchCorrection", c.Id, newValues: reason, ct: ct);
    }

    private async Task<PunchCorrection> LoadAsync(ApprovalRequest request, CancellationToken ct) =>
        await db.PunchCorrections.FirstOrDefaultAsync(c => c.Id == request.SourceId, ct) ?? throw new DomainException("طلب تصحيح البصمة غير موجود");
}
