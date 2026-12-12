using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Core;

/// <summary>
/// Keeps a seat's occupant (<see cref="Position.CurrentOccupantUserId"/>, what approval routing, delegation
/// and access scope read) in step with the employee on it (<see cref="Employee.PositionId"/>, what HR
/// actions write). Before this, a hire or transfer moved the employee but the seat still showed whoever
/// was set by hand on the departments screen, so requests went to the wrong person or to nobody.
///
/// <para>The employee is the source: the seat is held by the employee's login while the employee is in
/// service (active). A suspended or terminated employee, or one without a login, leaves the seat with no
/// occupant, so routing climbs to the unit above instead of waiting on someone who cannot act.</para>
/// </summary>
internal static class SeatOccupancy
{
    /// <summary>
    /// Brings the seats touched by a change to <paramref name="employee"/> in line with it. Call after the
    /// employee's seat, login or status changed, in the same unit of work; the caller saves.
    /// </summary>
    /// <param name="previousSeatId">The seat the employee was on before the change, if different.</param>
    /// <param name="previousUserId">The login linked before the change, if different.</param>
    public static async Task SyncAsync(AppDbContext db, Employee employee, long? previousSeatId, long? previousUserId,
        CancellationToken ct)
    {
        var holder = employee.Status == EmployeeStatus.Active ? employee.UserId : null;
        var seatId = employee.PositionId;

        // Release what this employee held before: the old seat, or the current seat under the old login.
        // Only when the occupant is this employee's login, so a seat someone else holds is never cleared.
        var stale = new[] { previousSeatId, seatId }.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var logins = new[] { previousUserId, employee.UserId }.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        // Out of service leaves every seat, those given on the departments screen and never put on the file included.
        var gone = employee.Status != EmployeeStatus.Active;
        if ((stale.Count > 0 || gone) && logins.Count > 0)
        {
            var held = await db.Positions.Where(p => (gone || stale.Contains(p.Id)) && p.CurrentOccupantUserId != null
                && logins.Contains(p.CurrentOccupantUserId!.Value)).ToListAsync(ct);
            foreach (var p in held.Where(p => p.Id != seatId || p.CurrentOccupantUserId != holder))
                await SetAsync(db, p, null, ct);
            if (gone)
                foreach (var p in await db.Positions.Where(p => p.ActingUserId != null && logins.Contains(p.ActingUserId!.Value)).ToListAsync(ct))
                    ActingAppointments.End(db, p);
        }

        if (seatId is { } sid && holder is { } h)
        {
            var seat = await db.Positions.FirstOrDefaultAsync(p => p.Id == sid, ct);
            if (seat is not null && seat.CurrentOccupantUserId != h) await SetAsync(db, seat, h, ct);
        }
    }

    /// <summary>
    /// A seat has one holder (QA bug 26). Held = a login occupies it, or another employee still in service
    /// is on it. <paramref name="employeeId"/> and <paramref name="employeeUserId"/> are the employee being
    /// placed, who does not block their own seat.
    /// </summary>
    public static async Task<string?> TakenAsync(AppDbContext db, long positionId, long? employeeId, long? employeeUserId,
        CancellationToken ct)
    {
        var seat = await db.Positions.Where(x => x.Id == positionId)
            .Select(x => new { x.Title, x.CurrentOccupantUserId }).FirstOrDefaultAsync(ct);
        if (seat is null) return "المقعد الوظيفي غير موجود";
        var taken = (seat.CurrentOccupantUserId is { } occupant && occupant != employeeUserId)
            || await db.Employees.AnyAsync(e => e.PositionId == positionId && e.Id != employeeId
                && e.Status != EmployeeStatus.Terminated, ct);
        return taken ? $"المقعد «{seat.Title}» مشغول. اختر مقعداً شاغراً، أو انقل شاغله أولاً" : null;
    }

    /// <summary>The employees behind these logins, by login. A seat is shown under its holder's name, not their account's.</summary>
    public static async Task<Dictionary<long, string>> EmployeeNamesAsync(AppDbContext db, IEnumerable<long?> userIds, CancellationToken ct)
    {
        var ids = userIds.OfType<long>().Distinct().ToList();
        return await db.Employees.AsNoTracking().Where(e => e.UserId != null && ids.Contains(e.UserId.Value))
            .ToDictionaryAsync(e => e.UserId!.Value, e => e.FullName, ct);
    }

    /// <summary>Changes the occupant and keeps the assignment history (one current row per seat).</summary>
    private static async Task SetAsync(AppDbContext db, Position seat, long? userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var a in await db.PositionAssignments.Where(a => a.PositionId == seat.Id && a.IsCurrent).ToListAsync(ct))
        {
            a.IsCurrent = false;
            a.EndDate = now;
        }
        if (userId is { } uid) db.PositionAssignments.Add(new PositionAssignment { PositionId = seat.Id, UserId = uid, IsCurrent = true });
        var previous = seat.CurrentOccupantUserId;
        seat.CurrentOccupantUserId = userId;
        if (userId is not null) ActingAppointments.End(db, seat);
        seat.AddDomainEvent(new Archiving.Domain.Events.PositionOccupantChangedEvent(seat.Id, previous, userId));
    }
}
