using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>Fills in the paper form of a leave request: to print, and to attach to its messages.</summary>
public sealed class LeaveForms(AppDbContext db) : IRequestForm
{
    public string RequestType => LeaveService.RequestType;

    public async Task<RequestFormFile?> RenderAsync(long approvalRequestId, CancellationToken ct)
    {
        var l = await db.LeaveRequests.AsNoTracking().Include(r => r.LeaveType)
            .FirstOrDefaultAsync(r => r.ApprovalRequestId == approvalRequestId, ct);
        if (l is null) return null;
        var owner = await db.Employees.Where(e => e.Id == l.EmployeeId).Select(e => e.UserId).FirstOrDefaultAsync(ct);
        var file = await RenderAsync(db, l, printedBy: null, ct);
        return new RequestFormFile(file.Content, file.FileName, owner);
    }

    /// <summary>The form of <paramref name="l"/>, with its type loaded. <paramref name="printedBy"/> is null when
    /// nobody printed it: the system made it.</summary>
    internal static async Task<LeaveFormFile> RenderAsync(AppDbContext db, LeaveRequest l, string? printedBy, CancellationToken ct)
    {
        var form = await FormAsync(db, l, printedBy, ct);
        return new LeaveFormFile(LeaveFormPdf.Render(form), $"{form.Number}.pdf");
    }

    private static async Task<LeaveForm> FormAsync(AppDbContext db, LeaveRequest l, string? printedBy, CancellationToken ct)
    {
        var e = await db.Employees.AsNoTracking().FirstAsync(x => x.Id == l.EmployeeId, ct);
        var inst = await db.Institutions.AsNoTracking().OrderBy(x => x.Id).Select(x => new { x.Name, x.NameEn, x.LogoBase64 }).FirstOrDefaultAsync(ct);
        var unit = await db.OrgUnits.Where(u => u.Id == e.OrgUnitId).Select(u => u.Name).FirstOrDefaultAsync(ct);
        var substitute = l.SubstituteEmployeeId is { } sub ? await db.Employees.Where(x => x.Id == sub).Select(x => x.FullName).FirstOrDefaultAsync(ct) : null;
        var request = l.ApprovalRequestId is { } rid
            ? await db.ApprovalRequests.AsNoTracking().Where(a => a.Id == rid).Select(a => new { a.Number, a.CreatedAt }).FirstOrDefaultAsync(ct) : null;
        var trail = l.ApprovalRequestId is { } aid ? await ApprovalService.ProgressAsync(db, aid, ct) : null;

        LeaveFormBalance? balance = null;
        if (l.LeaveType.DeductsBalance)
        {
            var moves = await db.LeaveBalanceMovements.AsNoTracking()
                .Where(m => m.EmployeeId == l.EmployeeId && m.LeaveTypeId == l.LeaveTypeId && m.Year == l.FromDate.Year).ToListAsync(ct);
            var previous = moves.Where(m => m.Kind is LeaveMovementKind.CarryOver or LeaveMovementKind.Opening).Sum(m => m.Quantity);
            var used = -moves.Where(m => m.Kind is LeaveMovementKind.Taken or LeaveMovementKind.Attendance or LeaveMovementKind.Reversal).Sum(m => m.Quantity);
            var remaining = moves.Sum(m => m.Quantity);
            balance = new LeaveFormBalance(l.FromDate.Year, remaining - previous + used, previous, used, remaining);
        }

        // Back on the first working day after the leave, on the calendar its days were counted by.
        var settings = await HrCommon.SettingsAsync(db, ct);
        var holidays = await HrCommon.HolidaysAsync(db, l.ToDate, l.ToDate.AddDays(60), ct);
        var back = l.ToDate.AddDays(1);
        for (var i = 0; i < 60 && !WorkCalendar.IsWorkingDay(back, settings.Weekend, holidays); i++) back = back.AddDays(1);

        return new LeaveForm(inst?.Name ?? string.Empty, inst?.NameEn, LetterheadRenderer.DecodeLogo(inst?.LogoBase64), l.LeaveType.Kind, l.LeaveType.Name,
            l.Number ?? request?.Number ?? $"#{l.Id}", l.Status, e.EmployeeNumber, e.FullName, e.JobTitle, unit, l.LeaveType.Unit, l.FromDate, l.ToDate,
            l.FromTime, l.ToTime, l.Quantity, l.Reason, substitute,
            request is null ? null : DateOnly.FromDateTime(HrCommon.ToLocal(request.CreatedAt)), back, balance,
            trail?.Steps ?? [], printedBy, HrCommon.ToLocal(DateTime.UtcNow));
    }
}
