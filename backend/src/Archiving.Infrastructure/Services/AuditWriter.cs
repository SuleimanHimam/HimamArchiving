using Archiving.Application.Common.Interfaces;
using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>Appends hash-chained audit entries: each row's hash covers its content plus the prior row's hash,
/// so any tampering breaks the chain.</summary>
public sealed class AuditWriter(AppDbContext db, ICurrentUser currentUser) : IAuditWriter
{
    /// <summary>The project standards (§5.3) want every act on record: additions, edits, deletions, approvals and
    /// refusals, prints, exports, and looking at sensitive data. So everything is journaled except what is not an act:
    /// walking through ordinary records, the system's own reminders, and somebody tidying their private files. Audit-on-audit is
    /// never recorded either. A classified record that was opened arrives as "Viewed", not "View".</summary>
    private static readonly HashSet<string> NotJournaled = new(StringComparer.Ordinal)
    {
        "View", "NoReplyReminder", "EmailTested",
        "FileUploaded", "FileUpdated", "FileDeleted", "FileRestored", "FilePurged",
    };

    private static bool IsJournaled(string action, string entityType) =>
        !NotJournaled.Contains(action) && !string.Equals(entityType, "Audit", StringComparison.OrdinalIgnoreCase);

    public int Written { get; private set; }

    public async Task WriteAsync(
        string action, string entityType, long entityId,
        string? entityTitle = null, string? oldValues = null, string? newValues = null,
        CancellationToken ct = default)
    {
        if (!IsJournaled(action, entityType)) return;

        var entry = new AuditLog
        {
            UserId = currentUser.UserId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            EntityTitle = entityTitle,
            OldValues = oldValues,
            NewValues = newValues,
            IpAddress = currentUser.IpAddress,
            UserAgent = currentUser.UserAgent,
            MachineName = Environment.MachineName,
            CreatedAt = AuditHash.Truncate(DateTime.UtcNow), // microsecond precision: hash stays stable on round-trip
        };
        Written++;

        // What the caller changed is saved here, as callers rely on; the entry itself joins the chain when the work commits.
        if (db.HoldsAuditUntilCommit)
        {
            await db.SaveChangesAsync(ct);
            db.PendingAudit.Add(entry);
            return;
        }
        await db.InTransactionAsync(async () => { await AppendAsync(db, [entry], ct); return true; }, _ => true, ct);
    }

    /// <summary>
    /// Links entries to the end of the chain, one writer at a time across the servers: two requests that read the same
    /// last hash would each follow it, and the chain would read as tampered with. Called last in a transaction, so the
    /// lock is held for a moment and never waited on by somebody who holds a lock this one needs.
    /// </summary>
    internal static async Task AppendAsync(AppDbContext db, IReadOnlyList<AuditLog> entries, CancellationToken ct)
    {
        await db.LockAsync("audit.chain", ct);
        var previousHash = await db.AuditLogs.OrderByDescending(a => a.Id).Select(a => a.Hash).FirstOrDefaultAsync(ct);
        foreach (var entry in entries)
        {
            entry.Id = 0;   // a retried transaction starts the insert again
            entry.PreviousHash = previousHash;
            entry.Hash = previousHash = AuditHash.Compute(entry, previousHash);
            db.AuditLogs.Add(entry);
            await db.SaveChangesAsync(ct);   // one by one: the chain is read in the order of the ids
        }
    }
}
