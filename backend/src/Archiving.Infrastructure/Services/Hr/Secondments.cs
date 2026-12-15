using Archiving.Domain.Core;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services.Hr;

/// <summary>
/// Where employees work while seconded (ندب). Read from the approved actions themselves, so a secondment begins and
/// ends on its own dates with nothing to switch on or restore: <see cref="Employee.SiteId"/> stays the home site.
/// </summary>
internal sealed class Secondments
{
    internal sealed record Stay(long EmployeeId, long SiteId, DateOnly From, DateOnly To);

    private readonly ILookup<long, Stay> _stays;

    private Secondments(IEnumerable<Stay> stays) => _stays = stays.ToLookup(s => s.EmployeeId);

    /// <summary>The secondments that touch any day of the period.</summary>
    public static async Task<Secondments> LoadAsync(AppDbContext db, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = await db.PersonnelActions.AsNoTracking()
            .Where(a => (a.Status == PersonnelActionStatus.Executed || a.Status == PersonnelActionStatus.Approved) && a.ActionType.Effect == PersonnelActionEffect.Second
                && a.EmployeeId != null && a.EffectiveDate <= to)
            .OrderBy(a => a.EffectiveDate).ThenBy(a => a.Id).ToListAsync(ct);
        return new Secondments(rows.Select(a => (Action: a, Payload: PersonnelActionService.Payload(a)))
            .Where(x => x.Payload.SiteId is not null && x.Payload.ToDate >= from)
            .Select(x => new Stay(x.Action.EmployeeId!.Value, x.Payload.SiteId!.Value, x.Action.EffectiveDate, x.Payload.ToDate!.Value)));
    }

    /// <summary>The secondment the employee is on that day; where two overlap, the later one.</summary>
    public Stay? On(long employeeId, DateOnly date) => _stays[employeeId].LastOrDefault(s => s.From <= date && date <= s.To);

    /// <summary>Where the employee works that day.</summary>
    public long? SiteOn(Employee e, DateOnly date) => On(e.Id, date)?.SiteId ?? e.SiteId;

    /// <summary>Employees seconded to the site at some time in the period loaded.</summary>
    public IReadOnlyCollection<long> To(long siteId) => _stays.Where(g => g.Any(s => s.SiteId == siteId)).Select(g => g.Key).ToList();
}
