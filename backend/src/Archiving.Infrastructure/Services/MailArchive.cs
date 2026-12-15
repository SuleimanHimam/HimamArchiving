using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Documents;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Archiving.Infrastructure.Services;

/// <summary>A letter as its archived copy starts from. <paramref name="OwnerUserId"/> and <paramref name="OwnerUnitId"/> are
/// whose letter it is (decision on QA 81: the document stays with their unit, the archive keeps it for them).</summary>
internal sealed record ArchivedLetter(string Subject, string Number, string? Body, string? Description, string? Keywords,
    ConfidentialityLevel Classification, DateTime Date, long? OwnerUserId, long? OwnerUnitId, IReadOnlyList<ArchivedLetterFile> Files);

internal sealed record ArchivedLetterFile(string StorageKey, string Name, string? ContentType);

/// <summary>Shared filing step used when a Diwan letter or an internal message is archived: writes its
/// official copy with its attachments into the Documents table (typed "مراسلة مؤرشفة") and notifies the
/// archive department's staff plus every Archive Officer. Best-effort — archiving never fails because the
/// document copy or notification could not be written; a file that could not be copied is named in the document.</summary>
internal static class MailArchive
{
    private const string TypeName = "مراسلة مؤرشفة";
    private const string ArchiveUnitName = "قسم الأرشيف";

    public static async Task<long?> FileAndNotifyAsync(
        AppDbContext db, IDocumentService documents, IFileStorage storage, long actorUserId, ArchivedLetter letter, CancellationToken ct)
    {
        long? docId = null;
        try
        {
            /* A letter's paper original ends up on a shelf like any other record, so this type is
               marked as needing physical archiving: that flag is what lets the archived copy be sent
               on to قسم الأرشيف (DocumentService.SendToArchiveAsync refuses types without it), which
               is what makes mail → document → box one continuous path instead of stopping here.
               Reconciled on an existing type too, because the type is created once and this flag was
               false in every institution set up before it. */
            var type = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Name == TypeName, ct);
            if (type is null)
            {
                type = new DocumentType
                {
                    Name = TypeName, NameEn = "Archived Correspondence",
                    RetentionMonths = 120, IsActive = true, RequiresPhysicalArchiving = true,
                    DefaultConfidentiality = ConfidentialityLevel.Internal, CreatedBy = actorUserId,
                };
                db.DocumentTypes.Add(type);
                await db.SaveChangesAsync(ct);
            }
            else if (!type.RequiresPhysicalArchiving)
            {
                type.RequiresPhysicalArchiving = true;
                await db.SaveChangesAsync(ct);
            }

            // Someone in no unit (the system administrator) leaves it with the archive itself.
            var owningUnit = letter.OwnerUnitId
                ?? await db.Users.Where(u => u.Id == letter.OwnerUserId).Select(u => u.OrgUnitId).FirstOrDefaultAsync(ct)
                ?? await db.Users.Where(u => u.Id == actorUserId).Select(u => u.OrgUnitId).FirstOrDefaultAsync(ct)
                ?? await db.OrgUnits.Where(u => u.Name == ArchiveUnitName).Select(u => (long?)u.Id).FirstOrDefaultAsync(ct)
                ?? await db.OrgUnits.OrderBy(u => u.Id).Select(u => (long?)u.Id).FirstOrDefaultAsync(ct);
            if (owningUnit is null) return null;

            var plain = string.IsNullOrWhiteSpace(letter.Body) ? letter.Description : Regex.Replace(letter.Body, "<[^>]+>", " ").Trim();
            var descr = $"مؤرشف من المراسلة {letter.Number}." + (string.IsNullOrWhiteSpace(plain) ? "" : $"\n\n{plain}");

            var created = await documents.CreateAsync(new CreateDocumentRequest(
                Title: letter.Subject,
                Description: descr,
                DocumentTypeId: type.Id,
                CategoryId: null,
                OwningOrgUnitId: owningUnit.Value,
                OwnerPositionId: null,
                Confidentiality: letter.Classification,
                Keywords: letter.Keywords,
                DocumentDate: DateOnly.FromDateTime(letter.Date),
                ArchiveMode: ArchiveMode.Manual,
                DateReason: $"تاريخ المراسلة {letter.Number}"), ct);
            docId = created.Succeeded ? created.Value!.Id : null;
            if (docId is { } id) await CompleteAsync(db, documents, storage, id, actorUserId, letter, ct);
        }
        catch { /* filing is best-effort */ }

        try { await NotifyAsync(db, actorUserId, letter.Subject, letter.Number, docId, ct); } catch { /* ignore */ }
        return docId;
    }

    /// <summary>The letter's readers and files, put on its document.</summary>
    private static async Task CompleteAsync(AppDbContext db, IDocumentService documents, IFileStorage storage, long docId, long actorUserId,
        ArchivedLetter letter, CancellationToken ct)
    {
        var doc = await db.Documents.FirstAsync(d => d.Id == docId, ct);
        // Correspondence is between its parties: its copy does not open to their whole department.
        doc.IsRestricted = true;
        if (letter.OwnerUserId is { } owner && owner != actorUserId)
            db.DocumentShares.Add(new DocumentShare { DocumentId = docId, SharedWithUserId = owner, SharedByUserId = actorUserId, CanEdit = false });
        await db.SaveChangesAsync(ct);

        var lost = new List<string>();
        foreach (var f in letter.Files)
        {
            try
            {
                // The bytes are copied, not the key shared: deleting one never takes the other's file.
                await using var content = await storage.OpenAsync(f.StorageKey, ct);
                if (content is null || !(await documents.AddAttachmentAsync(docId, f.Name, f.ContentType ?? string.Empty, content, isScanned: false, ct)).Succeeded)
                    lost.Add(f.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { lost.Add(f.Name); }
        }
        if (lost.Count > 0)
            doc.Description += $"\n\nتعذّر نقل مرفقات من المراسلة: {string.Join("، ", lost)}. يضيفها موظف الأرشيف من المراسلة الأصلية.";
        // Archived from this moment, whether or not it has reached the archive yet: nobody takes it or its files away.
        doc.LockedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private static async Task NotifyAsync(AppDbContext db, long actorUserId, string subject, string number, long? docId, CancellationToken ct)
    {
        var archiveUnitId = await db.OrgUnits.Where(u => u.Name == ArchiveUnitName).Select(u => (long?)u.Id).FirstOrDefaultAsync(ct);

        var recipients = await db.Users
            .Where(u => u.IsActive && u.Id != actorUserId && (
                (archiveUnitId != null && u.OrgUnitId == archiveUnitId) ||
                db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == "Archive Officer"))))
            .Select(u => u.Id).Distinct().ToListAsync(ct);
        if (recipients.Count == 0) return;

        foreach (var uid in recipients)
            db.Notifications.Add(new Notification
            {
                RecipientUserId = uid,
                Title = $"أرشفة مراسلة: {subject}",
                Body = $"تمت أرشفة المراسلة رقم {number} وحفظها في الوثائق.",
                Type = NotificationType.Info,
                Channels = NotificationChannel.InApp,
                EntityType = docId != null ? "Document" : "Correspondence",
                EntityId = docId ?? 0,
                CreatedBy = actorUserId,
            });
        await db.SaveChangesAsync(ct);
    }
}
