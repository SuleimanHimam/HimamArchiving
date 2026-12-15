using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// The visibility predicates, in one place.
///
/// A register and the dashboard that counts it have to agree: a chart that totals letters the
/// caller cannot open is not a summary of their work, it is a leak with a nicer presentation —
/// it tells a department head how much correspondence another department handled this month, and
/// an employee how much their colleagues did. The two had drifted exactly that way, because the
/// register filtered by department while the dashboard filtered by clearance alone.
///
/// Keeping the rule as one expression is what stops them drifting again.
/// </summary>
public static class ScopeFilters
{
    /// <summary>
    /// Register entries the caller has to do with: the ones they registered, the ones they were
    /// let in on, and — for a department head — everything addressed to a department they head or
    /// registered by their own staff. Mirrors <c>DiwanService.ScopedAsync</c>.
    ///
    /// Routing addresses a letter to a department, not to its whole staff. Membership alone used to
    /// open it, which handed every employee the department's external correspondence wholesale —
    /// its complaints, its claims, its letters about them. The head sees what arrives and names who
    /// handles it (<see cref="DiwanAccess"/>); an employee otherwise sees only their own.
    /// </summary>
    public static IQueryable<DiwanMail> VisibleDiwan(
        this IQueryable<DiwanMail> q, AppDbContext db, long? me, IReadOnlyList<long> managed) =>
        q.Where(x => x.CreatedBy == me
            || db.DiwanAccess.Any(a => a.DiwanMailId == x.Id && a.UserId == me)
            || db.DiwanBureaus.Any(bu => bu.DiwanMailId == x.Id && managed.Contains(bu.OrgUnitId))
            || db.Users.Any(u => u.Id == x.CreatedBy && u.OrgUnitId != null && managed.Contains(u.OrgUnitId.Value)));

    /// <summary>Documents the caller may list: their own, their departments' (a restricted one only as the head of its
    /// unit), and anything shared with them personally.</summary>
    public static IQueryable<Document> VisibleDocuments(
        this IQueryable<Document> q, AppDbContext db, long? me, IReadOnlyList<long> depts, IReadOnlyList<long> managed) =>
        q.Where(d => (me != null && d.CreatedBy == me)
            || (!d.IsRestricted && depts.Contains(d.OwningOrgUnitId))
            || managed.Contains(d.OwningOrgUnitId)
            || db.DocumentShares.Any(sh => sh.DocumentId == d.Id && sh.SharedWithUserId == me));

    /// <summary>
    /// The documents this person may open: the one rule for the register, the archive tree, every read by id and every
    /// export. Whoever filed a document reads it whatever their clearance (QA 81: an employee archived their own leave
    /// and lost sight of it), and so does whoever it was shared with; everyone else needs the clearance and the scope.
    /// </summary>
    public static async Task<IQueryable<Document>> ReadableAsync(
        this IQueryable<Document> q, AppDbContext db, IAccessScope scope, ICurrentUser user, CancellationToken ct)
    {
        var me = user.UserId;
        var clearance = (int)user.Clearance;
        if (await scope.SeesAllDocumentsAsync(ct))
            return q.Where(d => (int)d.Confidentiality <= clearance || (me != null && d.CreatedBy == me)
                || db.DocumentShares.Any(sh => sh.DocumentId == d.Id && sh.SharedWithUserId == me));
        var depts = await scope.OrgUnitIdsAsync(ct);
        var managed = await scope.ManagedOrgUnitIdsAsync(ct);
        return q.Where(d => (me != null && d.CreatedBy == me)
            || db.DocumentShares.Any(sh => sh.DocumentId == d.Id && sh.SharedWithUserId == me)
            || ((int)d.Confidentiality <= clearance
                && ((!d.IsRestricted && depts.Contains(d.OwningOrgUnitId)) || managed.Contains(d.OwningOrgUnitId))));
    }

    /// <summary>Whether this person may open this document, deleted or not. Every read by id asks here.</summary>
    public static async Task<bool> CanReadDocumentAsync(
        AppDbContext db, IAccessScope scope, ICurrentUser user, long documentId, CancellationToken ct) =>
        await (await db.Documents.IgnoreQueryFilters().ReadableAsync(db, scope, user, ct)).AnyAsync(d => d.Id == documentId, ct);

    /// <summary>Whether this person may share this document, or take a share of it back.</summary>
    public static async Task<bool> CanShareDocumentAsync(AppDbContext db, IAccessScope scope, ICurrentUser user, long documentId, CancellationToken ct) =>
        (await DocumentRights.LoadAsync(scope, user, ct)).CanShare(await DocumentRights.FactsAsync(db, user.UserId, documentId, ct));

    /// <summary>
    /// Disposal requests the caller may see. مدير قسم الأرشيف ratifies every destruction in the
    /// institution and the archive custodians carry them out, so both see all of them; a
    /// department head sees what their own departments raised, because that is what they approve;
    /// everyone else sees only their own requests.
    ///
    /// Shared with the dashboard tile that counts them. The tile used to gate on the permission
    /// alone, so a head holding Disposition.Approve was told there were 139 requests waiting while
    /// the screen the tile links to showed them none — the count was the institution's and the
    /// list was theirs.
    /// </summary>
    public static async Task<IQueryable<DispositionRequest>> VisibleDispositionsAsync(
        this IQueryable<DispositionRequest> q, AppDbContext db, IAccessScope scope, long? me,
        CancellationToken ct)
    {
        if (await scope.IsSystemAdminAsync(ct)
            || await scope.HasPermissionAsync("Archive.Archive", ct)
            || await DispositionRoute.ArchiveManagerAsync(db, ct) == me) return q;

        // A head answers for their unit by the seat they hold, whatever their role; a deputy by the approval right.
        var depts = (await scope.ManagedOrgUnitIdsAsync(ct)).ToList();
        if (await scope.HasPermissionAsync("Disposition.Approve", ct)) depts = depts.Union(await scope.OrgUnitIdsAsync(ct)).ToList();
        if (depts.Count > 0)
            return q.Where(r => r.RequestedByUserId == me
                || db.Users.Any(u => u.Id == r.RequestedByUserId
                    && u.OrgUnitId != null && depts.Contains(u.OrgUnitId.Value))
                // Raised by the system when the retention ended: the owning unit's to decide.
                || (r.RequestedByUserId == 0 && db.Documents.Any(d => d.Id == r.DocumentId && depts.Contains(d.OwningOrgUnitId))));

        return q.Where(r => r.RequestedByUserId == me);
    }

    /// <summary>Workflow tasks the caller is answerable for: assigned to them personally, or to a
    /// seat in a department they act in. Without the second half a head sees nothing of their own
    /// department's queue; without the first, holding Workflow.View meant seeing the institution's.</summary>
    public static IQueryable<WorkflowTask> VisibleTasks(
        this IQueryable<WorkflowTask> q, AppDbContext db, long? me, IReadOnlyList<long> depts) =>
        q.Where(t => t.AssignedToUserId == me
            || (t.AssignedToPositionId != null
                && db.Positions.Any(p => p.Id == t.AssignedToPositionId && depts.Contains(p.OrgUnitId))));

    /// <summary>Resolves the three lists every predicate above needs, in one pass.</summary>
    public static async Task<(bool IsAdmin, IReadOnlyList<long> Depts, IReadOnlyList<long> Managed)>
        ResolveAsync(this IAccessScope scope, CancellationToken ct) =>
        (await scope.IsSystemAdminAsync(ct),
         await scope.OrgUnitIdsAsync(ct),
         await scope.ManagedOrgUnitIdsAsync(ct));
}
