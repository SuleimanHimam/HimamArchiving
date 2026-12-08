using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Core;

/// <summary>
/// Who acts on a vacant seat (تكليف). The executed actions are the source; <see cref="Position.ActingUserId"/> is
/// what they come to today, kept on the seat for routing and access scope to read. The employee stays on their own
/// seat, and the seat acted on stays vacant: appointing somebody to it ends the acting.
/// </summary>
internal static class ActingAppointments
{
    public sealed record Change(long SeatId, string SeatTitle, long? FromUserId, long? ToUserId);

    /// <summary><see cref="RefreshAsync"/>, saved and audited. Returns how many seats changed hands.</summary>
    public static async Task<int> ApplyAsync(AppDbContext db, IAuditWriter audit, DateOnly today, CancellationToken ct)
    {
        var changes = await RefreshAsync(db, today, ct);
        await db.SaveChangesAsync(ct);
        foreach (var c in changes)
            await audit.WriteAsync("ActingChanged", "Position", c.SeatId, c.SeatTitle,
                c.FromUserId is { } from ? $"user {from}" : null, c.ToUserId is { } to ? $"user {to}" : null, ct);
        return changes.Count;
    }

    /// <summary>
    /// Starts and ends what is due. For each seat the latest action in force by <paramref name="today"/> decides, so an
    /// open-ended one is ended by another with an end date. Adds the notifications; the caller saves and audits.
    /// </summary>
    public static async Task<IReadOnlyList<Change>> RefreshAsync(AppDbContext db, DateOnly today, CancellationToken ct)
    {
        var executed = await db.PersonnelActions.AsNoTracking()
            .Where(a => a.Status == PersonnelActionStatus.Executed && a.ActionType.Effect == PersonnelActionEffect.Act
                && a.EmployeeId != null && a.EffectiveDate <= today)
            .OrderBy(a => a.EffectiveDate).ThenBy(a => a.Id).ToListAsync(ct);
        var latest = executed.Select(a => (Action: a, Payload: PersonnelActionService.Payload(a)))
            .Where(x => x.Payload.PositionId is not null)
            .GroupBy(x => x.Payload.PositionId!.Value).ToDictionary(g => g.Key, g => g.Last());

        var seatIds = latest.Keys.ToList();
        var seats = await db.Positions.Where(p => p.ActingUserId != null || seatIds.Contains(p.Id)).ToListAsync(ct);
        if (seats.Count == 0) return [];

        var employeeIds = latest.Values.Select(x => x.Action.EmployeeId!.Value).Distinct().ToList();
        var logins = await db.Employees.AsNoTracking()
            .Where(e => employeeIds.Contains(e.Id) && e.Status == EmployeeStatus.Active && e.UserId != null)
            .ToDictionaryAsync(e => e.Id, e => e.UserId!.Value, ct);
        // On the seat without a login: it has no occupant, and is still somebody's.
        var filled = (await db.Employees.AsNoTracking()
            .Where(e => e.PositionId != null && seatIds.Contains(e.PositionId.Value) && e.Status != EmployeeStatus.Terminated)
            .Select(e => e.PositionId!.Value).ToListAsync(ct)).ToHashSet();
        var appointed = (await db.PositionAssignments.AsNoTracking().Where(a => seatIds.Contains(a.PositionId))
            .Select(a => new { a.PositionId, a.StartDate }).ToListAsync(ct)).ToLookup(a => a.PositionId, a => a.StartDate);

        var changes = new List<Change>();
        foreach (var seat in seats)
        {
            long? acting = null;
            DateOnly? until = null;
            if (latest.TryGetValue(seat.Id, out var x) && seat.IsActive && seat.CurrentOccupantUserId is null && !filled.Contains(seat.Id)
                && (x.Payload.ToDate is not { } to || to >= today)
                // Somebody was appointed since: that ended it, even if they have left the seat again.
                && !appointed[seat.Id].Any(start => start > x.Action.ExecutedAt)
                && logins.TryGetValue(x.Action.EmployeeId!.Value, out var login))
                (acting, until) = (login, x.Payload.ToDate);

            if (seat.ActingUserId != acting) changes.Add(Set(db, seat, acting));
            seat.ActingUntil = until;
        }
        return changes;
    }

    /// <summary>Ends the acting on a seat at once: somebody was appointed to it, or whoever acted left the service.</summary>
    public static void End(AppDbContext db, Position seat)
    {
        if (seat.ActingUserId is not null) Set(db, seat, null);
        seat.ActingUntil = null;
    }

    private static Change Set(AppDbContext db, Position seat, long? userId)
    {
        var previous = seat.ActingUserId;
        seat.ActingUserId = userId;
        if (previous is { } was)
            HrCommon.Notify(db, was, "انتهى تكليفك", $"لم تعد مكلفاً بأعمال «{seat.Title}».", "ActingAppointment", seat.Id);
        if (userId is { } now)
            HrCommon.Notify(db, now, "كُلِّفت بأعمال مقعد شاغر", $"طلبات «{seat.Title}» تصلك الآن، إضافة إلى عملك.", "ActingAppointment", seat.Id);
        return new Change(seat.Id, seat.Title, previous, userId);
    }
}
