using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>
/// Who may change a document, as opposed to read it (<see cref="ScopeFilters.ReadableAsync"/>). Until it is sent to the archive
/// it is its owner's: whoever filed it, their unit, and whoever was given it to edit; the archive only looks (QA 90).
/// From then on it is the archive's, until it is returned. The buttons and the commands both ask here.
/// </summary>
internal sealed class DocumentRights
{
    /// <summary>What the rules turn on, for one document.</summary>
    internal sealed record Facts(long Id, long? CreatedBy, long OwningOrgUnitId, bool IsRestricted, DocumentStatus Status, DateTime? LockedAtUtc,
        bool IsTombstone, string? ArchiveReturnReason, long? BoxId, bool RequiresPhysicalArchiving, bool SharedToEdit);

    private readonly long? _me;
    private readonly bool _admin, _archive, _edit, _delete, _send, _dispose;
    private readonly IReadOnlyList<long> _units, _managed;

    private DocumentRights(long? me, bool admin, bool archive, bool edit, bool delete, bool send, bool dispose, IReadOnlyList<long> units, IReadOnlyList<long> managed) =>
        (_me, _admin, _archive, _edit, _delete, _send, _dispose, _units, _managed) = (me, admin, archive, edit, delete, send, dispose, units, managed);

    public static async Task<DocumentRights> LoadAsync(IAccessScope scope, ICurrentUser user, CancellationToken ct) => new(user.UserId,
        await scope.IsSystemAdminAsync(ct), await scope.HasPermissionAsync("Archive.Archive", ct), await scope.HasPermissionAsync("Documents.Edit", ct),
        await scope.HasPermissionAsync("Documents.Delete", ct), await scope.HasPermissionAsync("Documents.Archive", ct),
        await scope.HasPermissionAsync("Disposition.Create", ct), await scope.OrgUnitIdsAsync(ct), await scope.ManagedOrgUnitIdsAsync(ct));

    public static async Task<Dictionary<long, Facts>> FactsAsync(AppDbContext db, long? me, IReadOnlyCollection<long> ids, CancellationToken ct) =>
        await db.Documents.IgnoreQueryFilters().Where(d => ids.Contains(d.Id))
            .Select(d => new Facts(d.Id, d.CreatedBy, d.OwningOrgUnitId, d.IsRestricted, d.Status, d.LockedAtUtc, d.IsTombstone, d.ArchiveReturnReason, d.BoxId,
                d.DocumentType.RequiresPhysicalArchiving, db.DocumentShares.Any(s => s.DocumentId == d.Id && s.SharedWithUserId == me && s.CanEdit)))
            .ToDictionaryAsync(d => d.Id, ct);

    public static async Task<Facts> FactsAsync(AppDbContext db, long? me, long id, CancellationToken ct) => (await FactsAsync(db, me, [id], ct))[id];

    /// <summary>Theirs: they filed it, or it is their unit's. A copy of a letter is not its whole unit's.</summary>
    private bool Owns(Facts d) => (_me != null && d.CreatedBy == _me) || _managed.Contains(d.OwningOrgUnitId) || (!d.IsRestricted && _units.Contains(d.OwningOrgUnitId));

    private static bool Gone(Facts d) => d.IsTombstone || d.Status is DocumentStatus.Disposed;

    /// <summary>In the archive's hands: on its way in, or filed.</summary>
    private static bool WithArchive(Facts d) => d.Status is DocumentStatus.PendingArchive or DocumentStatus.Archived;

    /// <summary>Sent back by the archive with a reason: its owner puts it right, even a copy of a letter, which is locked otherwise.</summary>
    private static bool Returned(Facts d) => d.Status == DocumentStatus.Active && d.ArchiveReturnReason is not null;

    private bool Keeps(Facts d) => WithArchive(d) ? _archive || _admin : (_admin || Owns(d) || d.SharedToEdit) && (d.LockedAtUtc is null || Returned(d));

    /// <summary>By the right to edit documents; or, on one they filed and the archive sent back to be put right, by that alone:
    /// an ordinary employee could only send it again as it was.</summary>
    public bool CanEdit(Facts d) => !Gone(d) && d.Status != DocumentStatus.PendingDisposal && Keeps(d) && (_edit || (Returned(d) && _me != null && d.CreatedBy == _me));

    public bool CanRemoveAttachments(Facts d) => CanEdit(d) && d.LockedAtUtc is null && !WithArchive(d);

    public bool CanDelete(Facts d) => _delete && !Gone(d) && d.LockedAtUtc is null && d.Status is DocumentStatus.Draft or DocumentStatus.Active && (_admin || Owns(d));

    public bool CanSend(Facts d) => _send && !Gone(d) && d.RequiresPhysicalArchiving && d.Status is DocumentStatus.Draft or DocumentStatus.Active && (_admin || Owns(d));

    /// <summary>Not somebody it was only shared with, and the archive once it has it.</summary>
    public bool CanShare(Facts d) => !Gone(d) && (_admin || Owns(d) || (_archive && WithArchive(d)));

    public bool CanRequestDisposal(Facts d) => _dispose && !Gone(d) && d.Status != DocumentStatus.PendingDisposal && (_admin || Owns(d) || (_archive && WithArchive(d)));

    /// <summary>A document enters a box when the archive files it, and moves between boxes after that (QA 90).</summary>
    public bool CanMoveBox(Facts d) => (_archive || _admin) && d.Status == DocumentStatus.Archived && !Gone(d);
}
