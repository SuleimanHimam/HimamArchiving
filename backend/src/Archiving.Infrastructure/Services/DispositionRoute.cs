using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>Whose desk a disposition request sits on: shared by the service that decides it and the daily sweep that
/// raises requests by itself, so a request nobody raised is not one nobody can act on.</summary>
internal static class DispositionRoute
{
    /// <summary>The name the archive department is seeded under (<see cref="DbSeeder"/>). Renaming the unit in the org
    /// chart breaks nothing else, so the lookup falls back to the department of whoever holds the archive custody right.</summary>
    private const string ArchiveUnitName = "قسم الأرشيف";

    public static async Task<long?> ArchiveUnitIdAsync(AppDbContext db, CancellationToken ct) =>
        await db.OrgUnits.Where(o => o.Name == ArchiveUnitName).Select(o => (long?)o.Id).FirstOrDefaultAsync(ct)
        ?? await db.Users
            .Where(u => u.IsActive && u.OrgUnitId != null && db.UserRoles.Any(ur => ur.UserId == u.Id
                && db.RolePermissions.Any(rp => rp.RoleId == ur.RoleId
                    && db.Permissions.Any(p => p.Id == rp.PermissionId && p.Code == "Archive.Archive"))))
            .Select(u => u.OrgUnitId).FirstOrDefaultAsync(ct);

    /// <summary>Whoever occupies a department's manager seat, or acts on it.</summary>
    public static async Task<long?> ManagerOfAsync(AppDbContext db, long? orgUnitId, CancellationToken ct) =>
        orgUnitId is not { } unit ? null
            : await db.OrgUnits.Where(o => o.Id == unit)
                .Select(o => db.Positions.Where(p => p.Id == o.ManagerPositionId).Select(p => p.CurrentOccupantUserId ?? p.ActingUserId).FirstOrDefault())
                .FirstOrDefaultAsync(ct);

    /// <summary>مدير قسم الأرشيف — the seat that ratifies every destruction, whichever department asked for it.</summary>
    public static async Task<long?> ArchiveManagerAsync(AppDbContext db, CancellationToken ct) =>
        await ManagerOfAsync(db, await ArchiveUnitIdAsync(db, ct), ct);

    /// <summary>
    /// Who owes the first approval: the head of the requester's department, or of the unit that owns the document when
    /// the system raised the request. Null when that is the archive itself (its manager decides alone, at the final
    /// step) or the department has nobody to give it.
    /// </summary>
    public static async Task<long?> FirstApproverAsync(AppDbContext db, long requesterId, long documentId, CancellationToken ct)
    {
        var dept = requesterId > 0
            ? await db.Users.Where(u => u.Id == requesterId).Select(u => u.OrgUnitId).FirstOrDefaultAsync(ct)
            : await db.Documents.IgnoreQueryFilters().Where(d => d.Id == documentId).Select(d => (long?)d.OwningOrgUnitId).FirstOrDefaultAsync(ct);
        if (dept is null || dept == await ArchiveUnitIdAsync(db, ct)) return null;
        if (await ManagerOfAsync(db, dept, ct) is { } seated) return seated;

        // Most org charts fill departments long before they fill the manager *seat*: an active member of the
        // department who holds Disposition.Approve is its head by role.
        return await db.Users
            .Where(u => u.IsActive && u.OrgUnitId == dept && u.Id != requesterId
                && db.UserRoles.Any(ur => ur.UserId == u.Id
                    && db.RolePermissions.Any(rp => rp.RoleId == ur.RoleId
                        && db.Permissions.Any(p => p.Id == rp.PermissionId && p.Code == "Disposition.Approve"))))
            .Select(u => (long?)u.Id).FirstOrDefaultAsync(ct);
    }
}
