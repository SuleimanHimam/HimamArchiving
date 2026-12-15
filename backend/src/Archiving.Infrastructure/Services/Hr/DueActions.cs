using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Common;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// Approved personnel actions whose effective date has come (management's decision of 2026-12-15). Each is applied in a
/// transaction of its own, so one that cannot be leaves the rest alone: it stays approved with the reason on it, HR is
/// told once, and it is tried again until the cause is gone or the action is cancelled.
/// </summary>
internal static class DueActions
{
    private const string Entity = ApprovalOutcomeHandler.NotificationEntityPrefix + PersonnelActionService.RequestType;

    /// <summary>In the order they take effect: somebody leaves a seat before the next one takes it.</summary>
    public static Task<List<long>> ListAsync(AppDbContext db, DateOnly today, CancellationToken ct) =>
        db.PersonnelActions.AsNoTracking().Where(a => a.Status == PersonnelActionStatus.Approved && a.EffectiveDate <= today)
            .OrderBy(a => a.EffectiveDate).ThenBy(a => a.Id).Select(a => a.Id).ToListAsync(ct);

    /// <summary>Null when it took effect or no longer waits; otherwise what stopped it. Give each call a context of its own.</summary>
    public static async Task<Exception?> RunAsync(AppDbContext db, PersonnelActionEffectHandler effect, IAuditWriter audit, long id, CancellationToken ct)
    {
        try
        {
            await db.InTransactionAsync(async () =>
            {
                var a = await db.PersonnelActions.Include(x => x.ActionType).FirstAsync(x => x.Id == id, ct);
                if (a.Status != PersonnelActionStatus.Approved) return false;
                await effect.ExecuteAsync(a, ct);
                if (await RequesterAsync(db, a, ct) is { } requester)
                    HrCommon.Notify(db, requester, $"نُفّذت الحركة {a.Number}", $"{await TitleAsync(db, a, ct)}. تاريخ النفاذ {a.EffectiveDate:yyyy-MM-dd}.", Entity, a.Id);
                await db.SaveChangesAsync(ct);
                return true;
            }, done => done, ct);
            return null;
        }
        // Cancelled, or applied by another server, while this one was at it.
        catch (DbUpdateConcurrencyException) { return null; }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            await RecordAsync(db, audit, id, ex is DomainException
                ? ex.Message.Replace(PersonnelActionEffectHandler.ReturnIt, string.Empty) : "خطأ في النظام، راجع مدير النظام", ct);
            return ex;
        }
    }

    private static async Task RecordAsync(AppDbContext db, IAuditWriter audit, long id, string error, CancellationToken ct)
    {
        var a = await db.PersonnelActions.Include(x => x.ActionType).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is not { Status: PersonnelActionStatus.Approved }) return;
        error = error.Length > 500 ? error[..500] : error;
        if (a.ExecutionError == error) return;   // told already
        a.ExecutionError = error;

        var unit = a.EmployeeId is { } e ? await db.Employees.Where(x => x.Id == e).Select(x => (long?)x.OrgUnitId).FirstOrDefaultAsync(ct)
            : PersonnelActionService.Payload(a).OrgUnitId;
        List<long> to = unit is { } u ? await HrCommon.WatchersAsync(db, [u], "HrActions.Create", ct) : [];
        if (await RequesterAsync(db, a, ct) is { } requester) to.Add(requester);
        var title = await TitleAsync(db, a, ct);
        foreach (var user in to.Distinct())
            HrCommon.Notify(db, user, "لم تُنفَّذ حركة إدارية معتمدة", $"{title}. السبب: {error}. تُعاد المحاولة تلقائياً، أو ألغِ الحركة وقدّم غيرها.", Entity, a.Id);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("ExecutionFailed", "PersonnelAction", a.Id, title, newValues: error, ct: ct);
    }

    internal static async Task<string> TitleAsync(AppDbContext db, PersonnelAction a, CancellationToken ct)
    {
        var subject = a.EmployeeId is { } e ? await db.Employees.Where(x => x.Id == e).Select(x => x.FullName).FirstOrDefaultAsync(ct)
            : PersonnelActionService.Payload(a).FullName;
        return $"{a.ActionType.Name}: {subject}";
    }

    private static async Task<long?> RequesterAsync(AppDbContext db, PersonnelAction a, CancellationToken ct) => a.ApprovalRequestId is { } r
        ? await db.ApprovalRequests.Where(x => x.Id == r).Select(x => x.RequesterUserId).FirstOrDefaultAsync(ct) : null;
}
