using System.Text;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Disposition;
using Archiving.Application.Features.Documents;
using Archiving.Application.Features.InternalMail;
using Archiving.Application.Features.Locations;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>QA 79–83 and management's decisions on them: whose an archived letter is and who reads it, what an archived
/// document still allows, and that nothing is destroyed before its time.</summary>
public sealed class ArchiveRulesTests
{
    private const long Dept = 10, Archive = 20;
    private const long Head = 100, Clerk = 101, Colleague = 102, Keeper = 200, ArchiveHead = 201, Admin = 300;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private sealed class Files : IFileStorage
    {
        public Dictionary<string, byte[]> All { get; } = new() { ["mail/1"] = "%PDF-1"u8.ToArray() };
        public async Task<StoredFile> SaveAsync(string folder, string fileName, Stream content, CancellationToken ct = default)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            var key = $"{folder}/{All.Count}";
            All[key] = copy.ToArray();
            return new StoredFile(key, copy.Length, "x");
        }
        public Task<Stream?> OpenAsync(string storageKey, CancellationToken ct = default) =>
            Task.FromResult<Stream?>(All.TryGetValue(storageKey, out var b) ? new MemoryStream(b) : null);
        public Task DeleteAsync(string storageKey, CancellationToken ct = default) { All.Remove(storageKey); return Task.CompletedTask; }
        public Task<string> CryptoShredAsync(string storageKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> SecureOverwriteAsync(string storageKey, int passes = 3, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static AppDbContext NewDb(ICurrentUser? writer = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString());
        if (writer is not null) options.AddInterceptors(new AuditableEntityInterceptor(writer));   // stamps who created a row
        var db = new AppDbContext(options.Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(new OrgUnit { Id = Dept, InstitutionId = 1, Name = "دائرة أ", ManagerPositionId = 1 },
            new OrgUnit { Id = Archive, InstitutionId = 1, Name = "قسم الأرشيف", ManagerPositionId = 2 });
        db.Positions.AddRange(new Position { Id = 1, Title = "رئيس الدائرة", OrgUnitId = Dept, CurrentOccupantUserId = Head },
            new Position { Id = 2, Title = "مدير الأرشيف", OrgUnitId = Archive, CurrentOccupantUserId = ArchiveHead });
        (string Role, string[] Codes)[] roles =
        [
            ("Employee", ["Documents.View", "Documents.Archive", "Documents.Edit", "Documents.Delete", "Disposition.Create"]),
            ("Archive Officer", ["Archive.Archive", "Documents.Edit", "Documents.Delete", "Documents.Archive", "Disposition.Create"]),
            ("Archive Manager", ["Archive.Archive", "Documents.Edit", "Documents.Archive"]), ("System Administrator", []),
        ];
        long permission = 1;
        for (var i = 0; i < roles.Length; i++)
        {
            db.Roles.Add(new Role { Id = i + 1, Name = roles[i].Role });
            foreach (var code in roles[i].Codes)
            {
                var known = db.Permissions.Local.FirstOrDefault(p => p.Code == code);
                if (known is null) db.Permissions.Add(known = new Permission { Id = permission++, Code = code, Resource = code.Split('.')[0], Action = PermissionAction.View });
                db.RolePermissions.Add(new RolePermission { RoleId = i + 1, PermissionId = known.Id });
            }
        }
        foreach (var (id, unit, role) in new (long, long?, long)[] { (Head, Dept, 1), (Clerk, Dept, 1), (Colleague, Dept, 1), (Keeper, Archive, 2), (ArchiveHead, Archive, 3), (Admin, null, 4) })
        {
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", Email = $"u{id}@test.invalid", OrgUnitId = unit });
            db.UserRoles.Add(new UserRole { UserId = id, RoleId = role });
        }
        db.DocumentTypes.Add(new DocumentType { Id = 1, Name = "عقد", RequiresPhysicalArchiving = true, RetentionMonths = 120 });
        db.Buildings.Add(new Building { Id = 1, NameAr = "مبنى" });
        db.Rooms.Add(new Room { Id = 1, BuildingId = 1, NameAr = "غرفة" });
        db.Cabinets.Add(new Cabinet { Id = 1, RoomId = 1, NameAr = "خزانة" });
        db.Shelves.Add(new Shelf { Id = 1, CabinetId = 1, ShelfNumber = "1" });
        db.Boxes.Add(new Box { Id = 1, ShelfId = 1, BoxCode = "BX-1", Capacity = 10 });
        db.SaveChanges();
        return db;
    }

    private static MutableCurrentUser User(long id, ConfidentialityLevel clearance = ConfidentialityLevel.HighlyConfidential) => new() { UserId = id, Clearance = clearance };
    private static DocumentService Docs(AppDbContext db, MutableCurrentUser me, Files? files = null) =>
        new(db, me, files ?? new Files(), new NoopAuditWriter(), new NoopWorkflowService(), new AccessScope(db, me));
    private static DispositionService Disposition(AppDbContext db, long user) => new(db, User(user), new NoopAuditWriter(), new AccessScope(db, User(user)));

    private static Document Seed(AppDbContext db, DocumentStatus status = DocumentStatus.Archived, DateOnly? ends = null, long by = Clerk)
    {
        var d = new Document
        {
            DocumentNumber = $"DOC-{db.Documents.Count() + 1}", Title = "وثيقة", DocumentTypeId = 1, OwningOrgUnitId = Dept, Status = status, CreatedBy = by,
            RetentionMonths = 120, DocumentDate = (ends ?? Today.AddYears(5)).AddMonths(-120), ExpiryDate = ends ?? Today.AddYears(5),
        };
        db.Documents.Add(d);
        db.SaveChanges();
        return d;
    }

    // ---- QA 79, 81 ----

    [Fact]
    public async Task An_archived_letter_keeps_its_files_its_unit_and_its_privacy()
    {
        var me = User(Clerk, ConfidentialityLevel.Public);   // cleared for «عام» only, and the letter is «داخلي»
        var db = NewDb(me);
        db.InternalMails.Add(new InternalMail
        {
            Id = 1, InstitutionId = 1, MailNumber = "INT-1", Subject = "إجازة", SenderUserId = Clerk, SenderOrgUnitId = Dept, WorkflowInstanceId = 1,
            Attachments = { new InternalAttachment { StorageKey = "mail/1", FileName = "نموذج.pdf", ContentType = "application/pdf" }, new InternalAttachment { StorageKey = "gone", FileName = "مفقود.pdf" } },
        });
        db.WorkflowInstances.Add(new WorkflowInstance { Id = 1, WorkflowDefinitionId = 1, EntityType = "ApprovalRequest", EntityId = 1 });
        db.SaveChanges();
        var files = new Files();
        var docs = Docs(db, me, files);
        var mail = new InternalMailService(db, me, files, new NoopAuditWriter(), docs, new AccessScope(db, me), new NoopWorkflowService());
        Assert.True((await mail.ArchiveAsync(1)).Succeeded);

        var doc = await db.Documents.Include(d => d.Attachments).SingleAsync();
        Assert.Equal((Dept, true, "نموذج.pdf"), (doc.OwningOrgUnitId, doc.IsRestricted, Assert.Single(doc.Attachments).FileName));
        Assert.Contains("مفقود.pdf", doc.Description);       // what could not be copied is said, not lost

        // Locked from that moment, though it has not been sent to the archive yet (management's decision on QA 86).
        Assert.Equal((DocumentStatus.Active, true), (doc.Status, doc.IsLocked));
        foreach (var who in new[] { Clerk, Keeper, Admin })
        {
            Assert.False((await Docs(db, User(who), files).RemoveAttachmentAsync(doc.Id, doc.Attachments.Single().Id)).Succeeded);
            Assert.False((await Docs(db, User(who), files).DeleteAsync(doc.Id)).Succeeded);
        }
        Assert.True((await docs.GetAsync(doc.Id)).Value!.CanSendToArchive);

        Assert.True((await docs.GetAsync(doc.Id)).Succeeded);
        Assert.Equal(1, (await docs.ListAsync(new DocumentQuery(null, null, null, null, null, null))).TotalCount);
        Assert.True((await Docs(db, User(Head)).GetAsync(doc.Id)).Succeeded);
        Assert.True((await Docs(db, User(Keeper)).GetAsync(doc.Id)).Succeeded);
        Assert.Equal(DocumentMessages.NoAccess, (await Docs(db, User(Colleague)).GetAsync(doc.Id)).Error);
        Assert.Equal(DocumentMessages.NotFound, (await Docs(db, User(Colleague)).GetAsync(999)).Error);
        Assert.False(await ScopeFilters.CanReadDocumentAsync(db, new AccessScope(db, User(Colleague)), User(Colleague), doc.Id, default));
    }

    [Fact]
    public async Task The_administrator_sends_a_document_on_its_owners_behalf_and_a_stranger_is_not_offered_to()
    {
        var db = NewDb();
        var d = Seed(db, DocumentStatus.Active);
        Assert.True((await Docs(db, User(Admin)).GetAsync(d.Id)).Value!.CanSendToArchive);
        Assert.True((await Docs(db, User(Admin)).SendToArchiveAsync(d.Id)).Succeeded);
        Assert.False((await Docs(db, User(Clerk)).GetAsync(d.Id)).Value!.CanSendToArchive);   // already there
    }

    // ---- a file taken off a document ----

    [Fact]
    public async Task A_file_taken_off_stays_in_the_store_and_can_be_brought_back_until_the_document_is_archived()
    {
        var db = NewDb();
        var d = Seed(db);
        (d.Status, d.LockedAtUtc, d.BoxId, d.CreatedBy) = (DocumentStatus.Active, null, null, Head);
        var files = new Files();
        db.DocumentAttachments.AddRange(new DocumentAttachment { Id = 50, DocumentId = d.Id, FileName = "عقد.pdf", StorageKey = "mail/1", WordsIndexedAt = DateTime.UtcNow },
            new DocumentAttachment { Id = 51, DocumentId = d.Id, FileName = "عقد_pdfa.pdf", StorageKey = "mail/1", SourceAttachmentId = 50, Kind = AttachmentKind.PreservationMaster },
            new DocumentAttachment { Id = 52, DocumentId = d.Id, FileName = "آخر.pdf", StorageKey = "gone" });
        db.SearchWords.Add(new SearchWord { Id = 1, Word = "مقاول" });
        db.DocumentWords.Add(new DocumentWord { WordId = 1, DocumentId = d.Id, AttachmentId = 50 });
        db.FixityChecks.Add(new FixityCheck { DocumentAttachmentId = 50, Result = FixityResult.Verified, Algorithm = "SHA-256" });   // what used to stop it, with the file already gone
        db.SaveChanges();
        // Each request comes with a context of its own.
        async Task<DocumentDetail?> Seen(long who) { db.ChangeTracker.Clear(); return (await Docs(db, User(who), files).GetAsync(d.Id)).Value; }
        var docs = Docs(db, User(Head), files);

        var r = await docs.RemoveAttachmentAsync(d.Id, 50);
        Assert.True(r.Succeeded, r.Error);
        var seen = (await Seen(Head))!;
        Assert.Equal(["آخر.pdf"], seen.Attachments.Select(a => a.FileName));      // its PDF/A copy went with it
        Assert.Equal("عقد.pdf", Assert.Single(seen.RemovedAttachments!).FileName);
        Assert.Empty(db.DocumentWords);                                           // and no search finds it
        Assert.Single(db.FixityChecks);
        Assert.False((await docs.DownloadAttachmentAsync(d.Id, 50)).Succeeded);
        Assert.Null((await Seen(Keeper))?.RemovedAttachments);

        Assert.True((await docs.RestoreAttachmentAsync(d.Id, 50)).Succeeded);
        seen = (await Seen(Head))!;
        Assert.Equal(3, seen.Attachments.Count);
        Assert.Empty(seen.RemovedAttachments!);
        Assert.False((await docs.RestoreAttachmentAsync(d.Id, 50)).Succeeded);    // it is there

        // One whose file had gone with an earlier failed removal can be taken off, and not brought back.
        Assert.True((await docs.RemoveAttachmentAsync(d.Id, 52)).Succeeded);
        Assert.Contains("لم يعد موجوداً", (await docs.RestoreAttachmentAsync(d.Id, 52)).Error);

        var kept = await db.Documents.SingleAsync(x => x.Id == d.Id);
        (kept.LockedAtUtc, kept.Status) = (DateTime.UtcNow, DocumentStatus.Archived);
        db.SaveChanges();
        Assert.False((await docs.RestoreAttachmentAsync(d.Id, 52)).Succeeded);
    }

    // ---- locked once archived ----

    [Fact]
    public async Task An_archived_document_is_locked_and_an_addition_is_a_new_version()
    {
        var db = NewDb();
        var d = Seed(db);
        db.DocumentAttachments.Add(new DocumentAttachment { Id = 50, DocumentId = d.Id, FileName = "أصل.pdf", StorageKey = "k" });
        db.SaveChanges();
        Stream File() => new MemoryStream(Encoding.ASCII.GetBytes("x"));

        Assert.False((await Docs(db, User(Head)).AddAttachmentAsync(d.Id, "a.pdf", "application/pdf", File())).Succeeded);
        foreach (var who in new[] { Keeper, ArchiveHead, Admin })
        {
            Assert.False((await Docs(db, User(who)).RemoveAttachmentAsync(d.Id, 50)).Succeeded);
            Assert.False((await Docs(db, User(who)).DeleteAsync(d.Id)).Succeeded);
        }
        Assert.Equal(2, (await Docs(db, User(Keeper)).AddAttachmentAsync(d.Id, "a.pdf", "application/pdf", File())).Value!.Version);
        Assert.Equal(3, (await Docs(db, User(ArchiveHead)).AddAttachmentAsync(d.Id, "b.pdf", "application/pdf", File())).Value!.Version);
        var seen = (await Docs(db, User(ArchiveHead)).GetAsync(d.Id)).Value!;
        Assert.Equal((3, true, true, false), (seen.Version, seen.CanEdit, seen.CanAttach, seen.CanRemoveAttachments));
        Assert.Equal([1, 2, 3], seen.Attachments.Select(a => a.Version));
    }

    [Fact]
    public async Task The_end_of_retention_moves_later_never_earlier_and_stays_when_only_the_box_changes()
    {
        var db = NewDb();
        var d = Seed(db);
        var docs = Docs(db, User(Keeper));
        UpdateDocumentRequest Edit(DateOnly? ends, long? box = null, string? why = "قضية منظورة") => new("وثيقة", null, null, null, ConfidentialityLevel.Internal, null, d.DocumentDate, ends, box, why);
        var by = d.ExpiryDate!.Value;
        Assert.False((await docs.UpdateAsync(d.Id, Edit(Today.AddDays(-1)))).Succeeded);
        Assert.Equal("اكتب سبب تغيير نهاية مدة الحفظ", (await docs.UpdateAsync(d.Id, Edit(by.AddYears(2), why: " "))).Error);
        Assert.Equal(by, db.Documents.AsNoTracking().Single().ExpiryDate);
        Assert.True((await docs.UpdateAsync(d.Id, Edit(by.AddYears(2)))).Succeeded);
        Assert.Equal("قضية منظورة", db.Documents.AsNoTracking().Single().DateReason);
        Assert.True((await docs.UpdateAsync(d.Id, Edit(null, 1, null))).Succeeded);
        Assert.Equal((by.AddYears(2), 1L), (db.Documents.Single().ExpiryDate!.Value, db.Documents.Single().BoxId!.Value));
    }

    // ---- QA 86 ----

    [Fact]
    public async Task The_date_of_an_archived_document_is_fixed_and_so_is_the_end_of_its_retention()
    {
        var db = NewDb();
        var d = Seed(db);
        var docs = Docs(db, User(Keeper));
        UpdateDocumentRequest Edit(DateOnly? date, DateOnly? ends) => new("عنوان جديد", null, null, null, ConfidentialityLevel.Internal, null, date, ends, null);

        Assert.Contains("لا يتغيّر تاريخها", (await docs.UpdateAsync(d.Id, Edit(Today.AddYears(-11), null))).Error);
        Assert.Contains("لا يتغيّر تاريخها", (await docs.UpdateAsync(d.Id, Edit(null, null))).Error);
        Assert.True((await docs.UpdateAsync(d.Id, Edit(d.DocumentDate, d.ExpiryDate))).Succeeded);
        Assert.Equal("عنوان جديد", db.Documents.Single().Title);

        // One without a date counts from its registration, not from whatever is typed.
        var undated = Seed(db);
        (undated.DocumentDate, undated.ExpiryDate, undated.CreatedAt) = (null, null, DateTime.UtcNow);
        db.SaveChanges();
        Assert.False((await docs.UpdateAsync(undated.Id, Edit(null, Today.AddDays(-1)))).Succeeded);

        // A renewal leaves it in the archive, and locked; the end a renewal gave is not taken back by an edit.
        d.LockedAtUtc = DateTime.UtcNow;
        db.SaveChanges();
        var renewal = (await Disposition(db, Keeper).CreateAsync(new(d.Id, (int)DispositionAction.Renew, "سبب"))).Value!;
        var ends = d.ExpiryDate!.Value;
        Assert.False((await Disposition(db, ArchiveHead).FinalApproveAsync(renewal.Id, new("Approve", "موافق", ends.AddYears(-1)))).Succeeded);
        Assert.True((await Disposition(db, ArchiveHead).FinalApproveAsync(renewal.Id, new("Approve", "موافق", ends.AddYears(3)))).Succeeded);
        Assert.Equal((DocumentStatus.Archived, true), (d.Status, d.IsLocked));
        Assert.False((await docs.UpdateAsync(d.Id, Edit(d.DocumentDate, ends))).Succeeded);
        Assert.False((await docs.DeleteAsync(d.Id)).Succeeded);
    }

    [Fact]
    public async Task The_certificate_says_who_asked_why_and_what_became_of_the_paper()
    {
        var db = NewDb();
        var d = Seed(db, ends: Today.AddDays(-1));
        d.BoxId = 1;
        db.SaveChanges();
        var request = (await Disposition(db, Keeper).CreateAsync(new(d.Id, (int)DispositionAction.Destroy, "انتهت الحاجة"))).Value!;
        Assert.Equal(d.DocumentDate, request.DocumentDate);
        Task<Archiving.Application.Common.Models.Result<DispositionRequestDto>> Approve(string? paper, string? note = null) =>
            Disposition(db, ArchiveHead).FinalApproveAsync(request.Id, new("Approve", "موافق", PaperOutcome: paper, PaperNote: note));

        Assert.Contains("النسخة الورقية", (await Approve(null)).Error);
        Assert.Contains("نسخة ورقية في صندوق", (await Approve("None")).Error);
        Assert.Contains("أين بقيت", (await Approve("Kept")).Error);
        Assert.True((await Approve("Kept", "خزنة القسم")).Succeeded);

        var c = (await Disposition(db, ArchiveHead).GetCertificateAsync(request.Id)).Value!;
        Assert.Equal(("انتهت الحاجة", $"مستخدم {Keeper}", $"مستخدم {ArchiveHead}"), (c.Reason, c.RequestedByName, c.FinalApprovedByName));
        Assert.Equal(("Kept", "خزنة القسم", "BX-1"), (c.PaperOutcome, c.PaperNote, c.PaperBoxCode));
    }

    // ---- QA 90 ----

    private static CreateDocumentRequest New(DateOnly? date, string? reason = null, long? box = null) =>
        new("وثيقة", null, 1, null, Dept, null, ConfidentialityLevel.Internal, null, date, BoxId: box, DateReason: reason);

    private static UpdateDocumentRequest Same(Document d, DateOnly? date = null, string? reason = null, long? box = null) =>
        new("عنوان جديد", null, null, null, ConfidentialityLevel.Internal, null, date ?? d.DocumentDate, null, box ?? d.BoxId, reason);

    [Fact]
    public async Task A_date_that_ends_the_retention_at_once_is_explained_and_the_approver_sees_it()
    {
        var me = User(Clerk);
        var db = NewDb(me);
        Assert.Contains("مدة الحفظ قد انتهت", (await Docs(db, me).CreateAsync(New(Today.AddYears(-11)))).Error);
        Assert.True((await Docs(db, me).CreateAsync(New(Today.AddYears(-9)))).Succeeded);   // an old paper still to be kept needs no word
        var old = await Docs(db, me).CreateAsync(New(Today.AddYears(-11), "عقد قديم وُجد في خزنة القسم"));
        Assert.True(old.Succeeded, old.Error);

        var d = await db.Documents.FindAsync(old.Value!.Id);
        Assert.Contains("سبب تغيير تاريخ", (await Docs(db, me).UpdateAsync(d!.Id, Same(d, Today.AddYears(-12)))).Error);
        Assert.True((await Docs(db, me).UpdateAsync(d.Id, Same(d, Today.AddYears(-12), "خطأ في الإدخال"))).Succeeded);

        var request = (await Disposition(db, Clerk).CreateAsync(new(d.Id, (int)DispositionAction.Destroy, "سبب"))).Value!;
        Assert.Equal((true, "خطأ في الإدخال", $"مستخدم {Clerk}"), (request.NeverArchived, request.DateReason, request.RegisteredByName));
        Assert.Equal(Today, DateOnly.FromDateTime(request.RegisteredAt!.Value));
    }

    [Fact]
    public async Task The_archive_only_reads_a_document_that_was_not_sent_to_it()
    {
        var db = NewDb();
        var d = Seed(db, DocumentStatus.Active, ends: Today.AddDays(-1));
        foreach (var who in new[] { Keeper, ArchiveHead })
        {
            var seen = (await Docs(db, User(who)).GetAsync(d.Id)).Value!;
            Assert.Equal((false, false, false, false, false, false, false),
                (seen.CanEdit, seen.CanAttach, seen.CanDelete, seen.CanShare, seen.CanSendToArchive, seen.CanMoveBox, seen.CanRequestDisposal));
            Assert.False((await Docs(db, User(who)).UpdateAsync(d.Id, Same(d))).Succeeded);
            Assert.False((await Docs(db, User(who)).DeleteAsync(d.Id)).Succeeded);
            Assert.False((await Docs(db, User(who)).SendToArchiveAsync(d.Id)).Succeeded);
            Assert.False((await Docs(db, User(who)).AddAttachmentAsync(d.Id, "a.pdf", "application/pdf", new MemoryStream([1]))).Succeeded);
        }
        Assert.Contains("لقسمها", (await Disposition(db, Keeper).CreateAsync(new(d.Id, (int)DispositionAction.Destroy, "سبب"))).Error);
        var item = Assert.Single((await Docs(db, User(Keeper)).ListAsync(new DocumentQuery(null, null, null, null, null, null))).Items);
        Assert.Equal((false, false, false, false), (item.CanEdit, item.CanDelete, item.CanShare, item.CanRequestDisposal));

        var mine = (await Docs(db, User(Clerk)).GetAsync(d.Id)).Value!;
        Assert.Equal((true, true, true, true), (mine.CanEdit, mine.CanDelete, mine.CanShare, mine.CanRequestDisposal));
    }

    [Fact]
    public async Task Only_filing_puts_a_document_in_a_box_and_what_is_returned_leaves_it()
    {
        var me = User(Keeper);
        var db = NewDb(me);
        Assert.Contains("وارد الأرشفة", (await Docs(db, me).CreateAsync(New(Today, box: 1))).Error);
        var waiting = Seed(db, DocumentStatus.PendingArchive);
        Assert.Contains("وارد الأرشفة", (await Docs(db, me).UpdateAsync(waiting.Id, Same(waiting, box: 1))).Error);

        // One put in a box before the rule.
        waiting.BoxId = 1;
        waiting.LockedAtUtc = DateTime.UtcNow;      // a letter's copy: locked from the start
        db.Boxes.Find(1L)!.CurrentCount = 1;
        waiting.CreatedBy = Clerk;
        db.SaveChanges();
        Assert.True((await Docs(db, me).ReturnFromArchiveAsync(waiting.Id, new ReturnFromArchiveRequest("ينقصها توقيع"))).Succeeded);
        Assert.Equal(((long?)null, 0), (waiting.BoxId, db.Boxes.Find(1L)!.CurrentCount));

        // Its owner puts it right and sends it again; the files it came with stay.
        var back = (await Docs(db, User(Clerk)).GetAsync(waiting.Id)).Value!;
        Assert.Equal((true, true, false, false, true), (back.CanEdit, back.CanAttach, back.CanRemoveAttachments, back.CanDelete, back.CanSendToArchive));
        Assert.True((await Docs(db, User(Clerk)).AddAttachmentAsync(waiting.Id, "موقّع.pdf", "application/pdf", new MemoryStream([1]))).Succeeded);
        Assert.False((await Docs(db, User(Keeper)).GetAsync(waiting.Id)).Value!.CanEdit);

        // Filed, it moves between boxes and is not taken out of them.
        var filed = Seed(db);
        Assert.True((await Docs(db, me).UpdateAsync(filed.Id, Same(filed, box: 1))).Succeeded);
        Assert.Contains("تبقى في صندوق", (await Docs(db, me).UpdateAsync(filed.Id, new("x", null, null, null, ConfidentialityLevel.Internal, null, filed.DocumentDate))).Error);
    }

    [Fact]
    public async Task A_document_waits_in_its_own_status_while_its_destruction_is_decided()
    {
        var db = NewDb();
        var d = Seed(db, ends: Today.AddDays(-1));
        async Task<long> Ask() => (await Disposition(db, Keeper).CreateAsync(new(d.Id, (int)DispositionAction.Destroy, "سبب"))).Value!.Id;
        var first = await Ask();
        Assert.Equal((DocumentStatus.PendingDisposal, false), (d.Status, (await Docs(db, User(Keeper)).GetAsync(d.Id)).Value!.CanEdit));
        Assert.Contains("طلب إتلاف قائم", (await Docs(db, User(Keeper)).UpdateAsync(d.Id, Same(d))).Error);
        Assert.Contains("قائم", (await Disposition(db, Keeper).CreateAsync(new(d.Id, (int)DispositionAction.Destroy, "سبب"))).Error);
        Assert.True((await Disposition(db, ArchiveHead).FinalApproveAsync(first, new("Reject", "مطلوبة"))).Succeeded);
        Assert.Equal((DocumentStatus.Archived, (DocumentStatus?)null), (d.Status, d.StatusBeforeDisposal));

        var second = await Ask();
        Assert.True((await Disposition(db, ArchiveHead).FinalApproveAsync(second, new("Approve", "موافق", PaperOutcome: "Destroyed"))).Succeeded);
        var gone = (await Docs(db, User(Admin)).GetAsync(d.Id)).Value!;
        Assert.Equal((false, false, false, false), (gone.CanEdit, gone.CanDelete, gone.CanShare, gone.CanRequestDisposal));
    }

    // It vanished from everybody's list but the owner of the folder it was filed in, and from «مشاركة معي» too.
    [Fact]
    public async Task A_document_in_a_private_folder_stays_in_the_list_of_those_who_cannot_see_the_folder()
    {
        var db = NewDb();
        var d = Seed(db, DocumentStatus.Active);
        db.Folders.Add(new Folder { Id = 5, UserId = Head, Name = "خاص" });
        db.DocumentShares.Add(new DocumentShare { DocumentId = d.Id, SharedWithUserId = Keeper, SharedByUserId = Head });
        d.FolderId = 5;
        db.SaveChanges();
        async Task<int> Root(long who, bool shared = false) =>
            (await Docs(db, User(who)).ListAsync(new DocumentQuery(null, null, null, null, null, null, SharedWithMe: shared, UnfiledOnly: true))).TotalCount;
        Assert.Equal((0, 1, 1, 1), (await Root(Head), await Root(Colleague), await Root(Keeper), await Root(Keeper, shared: true)));
    }

    [Fact]
    public async Task A_message_is_announced_to_whoever_receives_it_and_only_its_sender_puts_files_on_it()
    {
        var me = User(Clerk);
        var db = NewDb(me);
        InternalMailService Mail(long who) => new(db, User(who), new Files(), new NoopAuditWriter(), Docs(db, User(who)), new AccessScope(db, User(who)), new NoopWorkflowService());
        var sent = (await Mail(Clerk).ComposeAsync(new("موضوع", null, ConfidentialityLevel.Internal, Priority.Normal, null, null, null, false, null, null, null, "نص",
            null, null, [new RecipientInput(CorrespondenceAddressing.To, RecipientKind.Employee, Head, null)]))).Value!;
        var notice = await db.Notifications.SingleAsync();
        Assert.Equal((Head, "InternalMail", sent.Id), (notice.RecipientUserId, notice.EntityType, notice.EntityId!.Value));

        Assert.True(sent.CanAttach);
        Assert.False((await Mail(Head).GetByIdAsync(sent.Id)).Value!.CanAttach);
        Assert.Contains("مرسلها وحده", (await Mail(Head).AddAttachmentAsync(sent.Id, "a.csv", null, [1])).Error);
        (await db.InternalMails.SingleAsync()).RegistrationDate = DateTime.UtcNow.AddHours(-1);
        db.SaveChanges();
        Assert.False((await Mail(Clerk).AddAttachmentAsync(sent.Id, "a.csv", null, [1])).Succeeded);
    }

    [Fact]
    public async Task Text_files_are_searched_whatever_they_were_saved_in()
    {
        var extract = new TextExtractionService(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TextExtractionService>.Instance);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.True(extract.CanExtract(".csv"));
        foreach (var bytes in new[] { Encoding.UTF8.GetBytes("LT-012,لابتوب"), [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("LT-012,لابتوب")], Encoding.GetEncoding(1256).GetBytes("LT-012,لابتوب") })
            Assert.Equal("LT-012,لابتوب", (await extract.ExtractAsync(bytes, "csv")).Text);
    }

    // ---- QA 87 ----

    [Fact]
    public async Task Whoever_writes_a_message_opens_it_and_adds_files_whatever_their_clearance()
    {
        var me = User(Clerk, ConfidentialityLevel.Public);
        var db = NewDb(me);
        var mail = new InternalMailService(db, me, new Files(), new NoopAuditWriter(), Docs(db, me), new AccessScope(db, me), new NoopWorkflowService());
        ComposeInternalRequest To(long user, ConfidentialityLevel level) => new("موضوع", null, level, Priority.Normal, null, null, null, false, null, null, null, "نص",
            null, null, [new RecipientInput(CorrespondenceAddressing.To, RecipientKind.Employee, user, null)]);

        var sent = await mail.ComposeAsync(To(Head, ConfidentialityLevel.Internal));
        Assert.True(sent.Succeeded, sent.Error);
        Assert.True((await mail.AddAttachmentAsync(sent.Value!.Id, "a.pdf", "application/pdf", "%PDF"u8.ToArray())).Succeeded);
        Assert.Single((await mail.GetByIdAsync(sent.Value.Id)).Value!.Attachments);
        Assert.Equal(1, (await mail.ListAsync(new InternalListFilter("sent", null, null, null, null))).TotalCount);

        // It is not sent to somebody who could never open it.
        db.Users.Find(Colleague)!.Clearance = ConfidentialityLevel.Public;
        db.SaveChanges();
        var refused = await mail.ComposeAsync(To(Colleague, ConfidentialityLevel.Internal));
        Assert.Contains($"مستخدم {Colleague}", refused.Error);
        Assert.True((await mail.ComposeAsync(To(Colleague, ConfidentialityLevel.Public))).Succeeded);
    }

    // ---- QA 82 ----

    [Fact]
    public async Task Nothing_is_destroyed_before_its_retention_ends()
    {
        var db = NewDb();
        var early = Seed(db);
        CreateDispositionRequest Destroy(long id) => new(id, (int)DispositionAction.Destroy, "سبب");
        Assert.Contains("قبل انتهاء مدة حفظها", (await Disposition(db, Keeper).CreateAsync(Destroy(early.Id))).Error);
        Assert.True((await Disposition(db, Keeper).CreateAsync(new(early.Id, (int)DispositionAction.Renew, "سبب"))).Succeeded);

        // Put later while the request waited: the approval refuses it too.
        var due = Seed(db, ends: Today.AddDays(-1));
        var request = (await Disposition(db, Keeper).CreateAsync(Destroy(due.Id))).Value!;
        due.ExpiryDate = Today.AddYears(1);
        db.SaveChanges();
        Assert.False((await Disposition(db, ArchiveHead).FinalApproveAsync(request.Id, new("Approve", "موافق", PaperOutcome: "Destroyed"))).Succeeded);
        due.ExpiryDate = Today.AddDays(-1);
        db.SaveChanges();
        Assert.True((await Disposition(db, ArchiveHead).FinalApproveAsync(request.Id, new("Approve", "موافق", PaperOutcome: "Destroyed"))).Succeeded);

        var paper = (await Disposition(db, ArchiveHead).GetCertificateAsync(request.Id)).Value!;
        Assert.Equal((true, (string?)null), (paper.RetentionWasOver, paper.VerifiedByName));
        due.ExpiryDate = Today.AddYears(9);   // as COD-2026-00001, destroyed ten years too soon
        db.SaveChanges();
        Assert.False((await Disposition(db, ArchiveHead).GetCertificateAsync(request.Id)).Value!.RetentionWasOver);
    }

    [Fact]
    public async Task A_request_the_system_raises_reaches_the_head_of_the_owning_unit_then_the_archive_manager()
    {
        var db = NewDb();
        var d = Seed(db, ends: Today.AddDays(-1));
        Seed(db, ends: Today.AddDays(5));
        var (raised, warned) = await RetentionDispositionBackgroundService.SweepAsync(db, new NoopAuditWriter(), Today, default);
        Assert.Equal((1, 1), (raised, warned));
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.RecipientUserId == ArchiveHead && n.Title.Contains("خلال 5")));   // once, not at every checkpoint
        Assert.Equal((0, 0), await RetentionDispositionBackgroundService.SweepAsync(db, new NoopAuditWriter(), Today, default));

        var r = await db.DispositionRequests.SingleAsync(x => x.DocumentId == d.Id);
        Assert.Equal(1, (await Disposition(db, Head).ListAsync("verification", 1, 50)).TotalCount);
        Assert.False((await Disposition(db, Colleague).VerifyAsync(r.Id, new("Verify", "x"))).Succeeded);
        Assert.True((await Disposition(db, Head).VerifyAsync(r.Id, new("Verify", "موافق"))).Succeeded);
        Assert.True((await Disposition(db, ArchiveHead).FinalApproveAsync(r.Id, new("Approve", "موافق", PaperOutcome: "None"))).Succeeded);
    }

    // ---- QA 83 ----

    [Fact]
    public async Task Nothing_new_goes_into_a_disabled_place_and_what_is_there_stays_visible()
    {
        var db = NewDb();
        var d = Seed(db, DocumentStatus.PendingArchive);
        var places = new LocationService(db, new NoopAuditWriter());
        var shelf = db.Shelves.Single();
        shelf.IsActive = false;
        db.SaveChanges();
        Assert.Contains("معطّل", (await Docs(db, User(Keeper)).FileToArchiveAsync(d.Id, new FileToArchiveRequest(1, null))).Error);
        shelf.IsActive = true;
        db.SaveChanges();
        Assert.True((await Docs(db, User(Keeper)).FileToArchiveAsync(d.Id, new FileToArchiveRequest(1, null))).Succeeded);

        Assert.True((await places.UpdateBoxAsync(1, new BoxRequest(1, null, "BX-1", null, 10, null, IsActive: false))).Succeeded);
        Assert.False((await places.GetTreeAsync())[0].Children[0].Children[0].Children[0].Children[0].IsActive);
        Assert.Equal("BX-1", (await Docs(db, User(Keeper)).GetAsync(d.Id)).Value!.BoxCode);
        var other = Seed(db, DocumentStatus.PendingArchive);
        Assert.Contains("معطّل", (await Docs(db, User(Keeper)).FileToArchiveAsync(other.Id, new FileToArchiveRequest(1, null))).Error);
    }

    [Fact]
    public void The_archive_manager_edits_and_files_but_does_not_ask_for_destruction()
    {
        var pick = PermissionCatalog.RoleDefaults.Single(r => r.Name == "Archive Manager").Pick;
        bool Has(string resource, PermissionAction action) => pick(new Permission { Resource = resource, Action = action });
        Assert.True(Has("Documents", PermissionAction.Edit) && Has("Archive", PermissionAction.Archive) && Has("Disposition", PermissionAction.Approve));
        Assert.False(Has("Disposition", PermissionAction.Create) || Has("Documents", PermissionAction.Delete) || Has("HrSensitive", PermissionAction.View));
    }
}
