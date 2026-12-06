using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// An approver is away when an approved whole-day leave or mission of theirs covers today (Hebron
/// clock). Hourly departures do not count: the approver is back the same day. What covers for them
/// follows the HR setting <see cref="HrSettingKeys.ApproverAbsence"/>.
/// </summary>
public sealed class ApproverAbsenceService(AppDbContext db) : IApproverAbsence
{
    public async Task<ApproverStandIn?> StandInAsync(long userId, CancellationToken ct = default)
    {
        var mode = (await HrCommon.SettingsAsync(db, ct)).ApproverAbsence;
        if (mode == ApproverAbsenceMode.Off) return null;

        var today = HrCommon.TodayLocal();
        var leave = await (from l in db.LeaveRequests.AsNoTracking()
                           join e in db.Employees.AsNoTracking() on l.EmployeeId equals e.Id
                           where e.UserId == userId && l.Status == LeaveRequestStatus.Approved
                                 && l.LeaveType.Kind != LeaveKind.Departure
                                 && l.FromDate <= today && l.ToDate >= today
                           orderby l.Id descending
                           select new { l.SubstituteEmployeeId }).FirstOrDefaultAsync(ct);
        if (leave is null) return null;

        long? substitute = null;
        if (mode == ApproverAbsenceMode.SubstituteThenUp && leave.SubstituteEmployeeId is { } sub)
            substitute = await db.Employees.AsNoTracking().Where(e => e.Id == sub).Select(e => e.UserId).FirstOrDefaultAsync(ct);
        return new ApproverStandIn(substitute, GoUp: true);
    }
}
