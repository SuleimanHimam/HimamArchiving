using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Application.Features.InternalMail;
using Archiving.Application.Features.Workflow;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// A leave request in المراسلات: a message when it is submitted, one to each approver and one with the result, in
/// one thread, each with the form as it stood, and read only by the people on it. Tree: top ← section; the clerk
/// asks, path = section head then the head of the authority.
/// </summary>
public sealed class LeaveMailTests
{
    private const long Top = 1, Section = 2, TopSeat = 100, SectionSeat = 101;
    private const long Head = 10, SectionHead = 11, Clerk = 12, Hr = 13;

    private sealed class Storage : IFileStorage
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public bool Broken { get; set; }

        public async Task<StoredFile> SaveAsync(string folder, string fileName, Stream content, CancellationToken ct = default)
        {
            if (Broken) throw new IOException("disk");
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            var key = $"{folder}/{Files.Count}-{fileName}";
            Files[key] = copy.ToArray();
            return new StoredFile(key, copy.Length, "x");
        }

        public Task<Stream?> OpenAsync(string storageKey, CancellationToken ct = default) => Task.FromResult<Stream?>(new MemoryStream(Files[storageKey]));
        public Task DeleteAsync(string storageKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> CryptoShredAsync(string storageKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> SecureOverwriteAsync(string storageKey, int passes = 3, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Scope(bool admin, params long[] managed) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(true);
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(Section);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([Top, Section]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>(managed);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    private sealed record Rig(AppDbContext Db, MutableCurrentUser Me, Storage Files, WorkflowService Engine, LeaveService Leave, ApprovalService Approvals, LeaveType Type, Employee Employee)
    {
        public async Task<long> SubmitAsync(long asUser = Clerk)
        {
            Me.UserId = asUser;
            var created = await Leave.CreateAsync(new SaveLeaveRequest(Employee.Id, Type.Id, new(2026, 12, 15), new(2026, 12, 15), null, null, null, "سبب خاص"));
            Assert.True(created.Succeeded, created.Error);
            var submitted = await Leave.SubmitAsync(created.Value!.Id);
            Assert.True(submitted.Succeeded, submitted.Error);
            return created.Value.Id;
        }

        public async Task ActAsync(long asUser, WorkflowActionType action = WorkflowActionType.Approve, string? note = null)
        {
            Me.UserId = asUser;
            var task = await Db.WorkflowTasks.SingleAsync(t => t.CompletedAt == null && t.AssignedToUserId == asUser);
            var acted = await Engine.ActOnTaskAsync(task.Id, new WorkflowActionRequest(action, note, null));
            Assert.True(acted.Succeeded, acted.Error);
        }

        public Task<List<InternalMail>> MailsAsync() => Db.InternalMails.AsNoTracking().Include(m => m.Attachments).Include(m => m.Recipients)
            .Include(m => m.Reads).OrderBy(m => m.Id).ToListAsync();

        /// <summary>What a person sees in المراسلات, as head of the units given.</summary>
        public async Task<int> SeesAsync(long user, bool admin = false, params long[] heads)
        {
            Me.UserId = user;
            var mail = new InternalMailService(Db, Me, Files, new NoopAuditWriter(), null!, new Scope(admin, heads), Engine);
            return (await mail.ListAsync(new InternalListFilter(null, null, null, null, null))).TotalCount;
        }
    }

    private static async Task<Rig> NewAsync()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Top, InstitutionId = 1, Name = "رئاسة تجريبية", Type = OrgUnitType.Presidency, ManagerPositionId = TopSeat },
            new OrgUnit { Id = Section, InstitutionId = 1, ParentId = Top, Name = "قسم تجريبي", Type = OrgUnitType.Department, ManagerPositionId = SectionSeat });
        db.Positions.AddRange(
            new Position { Id = TopSeat, Title = "الرئيس", OrgUnitId = Top, CurrentOccupantUserId = Head },
            new Position { Id = SectionSeat, Title = "رئيس القسم", OrgUnitId = Section, CurrentOccupantUserId = SectionHead });
        foreach (var (id, unit) in new[] { (Head, Top), (SectionHead, Section), (Clerk, Section), (Hr, Section) })
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", Email = $"u{id}@test.invalid", OrgUnitId = unit });
        const WorkflowActionType decide = WorkflowActionType.Approve | WorkflowActionType.Reject | WorkflowActionType.RequestChanges;
        db.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Id = 7, Name = "مسار تجريبي", TriggerModule = "ApprovalRequest", IsActive = true,
            Stages =
            {
                new WorkflowStage { Name = "المدير المباشر", Order = 1, AssignmentType = DynamicAssignmentType.DepartmentHead, AllowedActions = decide },
                new WorkflowStage { Name = "المدير العام", Order = 2, IsFinal = true, AssignmentType = DynamicAssignmentType.GeneralDirector, AllowedActions = decide },
            },
        });
        db.NumberingTemplates.AddRange(
            new NumberingTemplate { EntityType = ApprovalService.NumberingEntity, Pattern = "REQ-{YYYY}-{SEQ:5}" },
            new NumberingTemplate { EntityType = LeaveEffectHandler.Numbering, Pattern = "HR-LV-{YYYY}-{SEQ:5}" });
        var type = new LeaveType { Code = "SPECIAL", Name = "إجازة تجريبية", Kind = LeaveKind.Leave, Unit = LeaveUnit.Days, DeductsBalance = false, WorkflowDefinitionId = 7 };
        var employee = new Employee { EmployeeNumber = "T-1", FullName = "موظف تجريبي", OrgUnitId = Section, JobTitle = "وظيفة", UserId = Clerk };
        db.AddRange(type, employee);
        await db.SaveChangesAsync();

        var me = new MutableCurrentUser { UserId = Clerk };
        var audit = new NoopAuditWriter();
        var numbering = new NumberingService(db, audit);
        var files = new Storage();
        var router = new WorkflowMailRouter(db, files, [new LeaveForms(db)], NullLogger<WorkflowMailRouter>.Instance);
        var effect = new LeaveEffectHandler(db, numbering, audit);
        var engine = new WorkflowService(db, me, audit, new DelegationService(db, me, audit), router, new ApprovalOutcomeHandler(db, [effect], me));
        var approvals = new ApprovalService(db, engine, numbering, me, audit, [effect], router);
        return new Rig(db, me, files, engine, new LeaveService(db, new Scope(true), me, audit, approvals, router), approvals, type, employee);
    }

    // QA 74: the test accounts were cleared for «عام» only, and a letter is «داخلي» unless marked otherwise.
    [Fact]
    public async Task Everyone_on_the_path_reads_it_whatever_their_clearance_and_nobody_else_does()
    {
        var r = await NewAsync();
        r.Me.Clearance = ConfidentialityLevel.Public;
        await r.SubmitAsync();
        await r.ActAsync(SectionHead);
        await r.ActAsync(Head);

        Assert.True(await r.SeesAsync(Clerk) > 0);
        Assert.True(await r.SeesAsync(SectionHead, heads: Section) > 0);
        Assert.True(await r.SeesAsync(Head, heads: Top) > 0);
        Assert.Equal(0, await r.SeesAsync(Hr));

        // Any other letter keeps to the reader's clearance, its addressee included.
        r.Db.InternalMails.Add(new InternalMail
        {
            InstitutionId = 1, Subject = "كتاب", SenderUserId = Head, Status = CorrespondenceStatus.Sent,
            Reads = { new InternalRead { UserId = Hr } },
        });
        await r.Db.SaveChangesAsync();
        Assert.Equal(0, await r.SeesAsync(Hr));
        r.Me.Clearance = ConfidentialityLevel.Internal;
        Assert.Equal(1, await r.SeesAsync(Hr));
    }

    [Fact]
    public async Task Each_step_is_a_message_in_one_thread_with_the_form_attached()
    {
        var r = await NewAsync();
        await r.SubmitAsync();

        var mails = await r.MailsAsync();
        var root = Assert.Single(mails);   // goes to the first approver as it is
        var number = (await r.Db.ApprovalRequests.SingleAsync()).Number;
        Assert.Equal((Clerk, number), (root.SenderUserId, root.ReferenceNumber));
        Assert.Contains(number, root.Subject);
        Assert.DoesNotContain("سبب خاص", root.Subject + root.Body);
        Assert.Equal((SectionHead, SectionHead), (Assert.Single(root.Recipients).TargetId!.Value, Assert.Single(root.Reads).UserId));

        await r.ActAsync(SectionHead);
        await r.ActAsync(Head);

        mails = await r.MailsAsync();
        Assert.Equal([WorkflowMailRole.Origin, WorkflowMailRole.Step, WorkflowMailRole.Result], mails.Select(m => m.WorkflowRole!.Value));
        Assert.All(mails.Skip(1), m => Assert.Equal(root.Id, m.ParentId));
        Assert.Equal(Head, Assert.Single(mails[1].Reads).UserId);
        Assert.Equal(Clerk, Assert.Single(mails[2].Reads).UserId);
        Assert.All(mails, m => Assert.Equal("%PDF"u8.ToArray(), r.Files.Files[Assert.Single(m.Attachments).StorageKey][..4]));
        Assert.Equal([$"{number}.pdf", $"{number}.pdf", $"HR-LV-{DateTime.UtcNow.Year}-00001.pdf"], mails.Select(m => m.Attachments.Single().FileName));
    }

    // QA 9/12, note 1
    [Fact]
    public async Task The_timeline_ends_with_the_result_going_to_the_requester()
    {
        var r = await NewAsync();
        (await r.Db.Positions.SingleAsync(p => p.Id == TopSeat)).CurrentOccupantUserId = SectionHead;   // both stages are one person's
        await r.Db.SaveChangesAsync();
        await r.SubmitAsync();
        await r.ActAsync(SectionHead);

        var told = (await r.Engine.ContextForInternalMailAsync((await r.MailsAsync())[0].Id))!.Timeline;
        Assert.Equal(["Submitted", "Sent", "Approved", "Approved"], told.Select(t => t.Kind).Where(k => k is not ("Completed" or "ResultSent")));
        var result = told.Single(t => t.Kind == "ResultSent");
        Assert.Equal(($"مستخدم {Clerk}", told[^1]), (result.ActorName, result));
    }

    // QA 9/12, note 2
    [Fact]
    public async Task The_timeline_of_a_withdrawn_request_says_who_withdrew_it()
    {
        var r = await NewAsync();
        var id = await r.SubmitAsync();
        Assert.True((await r.Leave.WithdrawAsync(id, "سبب السحب")).Succeeded);

        var told = (await r.Engine.ContextForInternalMailAsync((await r.MailsAsync())[0].Id))!.Timeline;
        Assert.Equal([("Submitted", $"مستخدم {Clerk}"), ("Sent", $"مستخدم {SectionHead}"), ("Withdrawn", $"مستخدم {Clerk}")], told.Select(t => (t.Kind, t.ActorName!)));
    }

    [Fact]
    public async Task Only_the_people_on_the_request_read_it()
    {
        var r = await NewAsync();
        await r.SubmitAsync();

        Assert.Equal(1, await r.SeesAsync(Clerk));                              // their own
        Assert.Equal(1, await r.SeesAsync(SectionHead, heads: Section));        // the step that reached them
        Assert.Equal(0, await r.SeesAsync(Head, heads: [Top, Section]));        // heads the unit, but it is not their turn
        Assert.Equal(0, await r.SeesAsync(Hr));
        Assert.Equal(1, await r.SeesAsync(99, admin: true));

        // Ordinary correspondence is still read by the head of the department.
        r.Db.InternalMails.Add(new InternalMail { InstitutionId = 1, MailNumber = "INT-X", SenderUserId = Clerk, Subject = "كتاب" });
        await r.Db.SaveChangesAsync();
        Assert.Equal(1, await r.SeesAsync(Head, heads: [Top, Section]));
    }

    [Fact]
    public async Task A_leave_filed_by_hr_also_reaches_the_employee()
    {
        var r = await NewAsync();
        await r.SubmitAsync(asUser: Hr);
        var root = (await r.MailsAsync())[0];
        Assert.Equal(Hr, root.SenderUserId);
        Assert.Equal([SectionHead, Clerk], root.Reads.Select(x => x.UserId).Order());

        await r.ActAsync(SectionHead, WorkflowActionType.Reject, "سبب الرفض");

        var result = (await r.MailsAsync())[^1];
        Assert.Equal(WorkflowMailRole.Result, result.WorkflowRole);
        Assert.Equal([Clerk, Hr], result.Reads.Select(x => x.UserId).Order());
    }

    [Fact]
    public async Task A_returned_leave_is_resubmitted_from_its_own_screen_on_a_new_thread()
    {
        var r = await NewAsync();
        var id = await r.SubmitAsync();
        await r.ActAsync(SectionHead, WorkflowActionType.RequestChanges, "صحّح التاريخ");

        var result = (await r.MailsAsync())[^1];
        r.Me.UserId = Clerk;
        var strip = (await r.Engine.ContextForInternalMailAsync(result.Id))!;
        Assert.False(strip.CanResubmit);
        Assert.Contains("من شاشته", result.Body);

        Assert.True((await r.Leave.SubmitAsync(id)).Succeeded);
        var roots = (await r.MailsAsync()).Where(m => m.WorkflowRole == WorkflowMailRole.Origin).ToList();
        Assert.Equal(2, roots.Select(m => m.ReferenceNumber).Distinct().Count());
    }

    [Fact]
    public async Task A_form_that_cannot_be_stored_never_stops_the_request()
    {
        var r = await NewAsync();
        r.Files.Broken = true;
        var id = await r.SubmitAsync();
        await r.ActAsync(SectionHead);
        await r.ActAsync(Head);
        Assert.Equal(LeaveRequestStatus.Approved, (await r.Db.LeaveRequests.FindAsync(id))!.Status);
        Assert.All(await r.MailsAsync(), m => Assert.Empty(m.Attachments));
    }

    [Fact]
    public async Task A_request_is_taken_back_by_whoever_sent_it_while_it_waits()
    {
        var r = await NewAsync();
        var id = await r.SubmitAsync();

        r.Me.UserId = Hr;   // somebody else, and no administrator
        var other = new LeaveService(r.Db, new Scope(false, Section), r.Me, new NoopAuditWriter(), r.Approvals);
        Assert.Equal("سحب الطلب من حق مقدّمه أو مدير النظام", (await other.WithdrawAsync(id, "سبب")).Error);
        r.Me.UserId = Clerk;
        var mine = new LeaveService(r.Db, new Scope(false), r.Me, new NoopAuditWriter(), r.Approvals);
        Assert.False((await mine.WithdrawAsync(id, " ")).Succeeded);          // a reason is required
        r.Db.ChangeTracker.Clear();
        var withdrawn = await mine.WithdrawAsync(id, "تغيّر الموعد");
        Assert.True(withdrawn.Succeeded, withdrawn.Error);
        Assert.Equal(("Cancelled", "تغيّر الموعد"), (withdrawn.Value!.Status, withdrawn.Value.DecisionNote));
        Assert.False(await r.Db.WorkflowTasks.AnyAsync(t => t.CompletedAt == null));   // off every desk
        Assert.Contains("تغيّر الموعد", (await r.Db.Notifications.SingleAsync(n => n.RecipientUserId == SectionHead && n.Title.StartsWith("سُحب"))).Body);
        Assert.False((await mine.WithdrawAsync(id, "مرة ثانية")).Succeeded);

        var decided = await r.SubmitAsync();
        await r.ActAsync(SectionHead);
        await r.ActAsync(Head);
        r.Me.UserId = Clerk;
        Assert.False((await mine.WithdrawAsync(decided, "متأخر")).Succeeded);
    }

    [Fact]
    public async Task The_people_on_a_request_read_what_it_asks_for_and_nobody_else_does()
    {
        var r = await NewAsync();
        await r.SubmitAsync();
        var request = (await r.Db.ApprovalRequests.SingleAsync()).Id;

        r.Me.UserId = SectionHead;
        var d = (await r.Approvals.DetailsAsync(request)).Value!;
        Assert.Contains(new ApprovalFieldDto("reason", "سبب خاص"), d.Fields);
        Assert.Contains(new ApprovalFieldDto("days", "1"), d.Fields);
        Assert.DoesNotContain(d.Fields, f => f.Key is "substitute" or "balance");   // none given, none deducted
        Assert.Equal("المدير المباشر", d.Progress!.WaitingStage);

        r.Me.UserId = Head;                                                          // next, but not yet
        Assert.False((await r.Approvals.DetailsAsync(request)).Succeeded);
        r.Me.UserId = Hr;
        Assert.False((await r.Approvals.DetailsAsync(request)).Succeeded);
        r.Me.UserId = Clerk;
        Assert.True((await r.Approvals.DetailsAsync(request)).Succeeded);

        await r.ActAsync(SectionHead);
        Assert.True((await r.Approvals.DetailsAsync(request)).Succeeded);            // decided it: still may
        r.Me.UserId = Head;
        Assert.True((await r.Approvals.DetailsAsync(request)).Succeeded);
    }

    [Fact]
    public async Task Switched_off_no_message_is_written()
    {
        var r = await NewAsync();
        r.Db.HrSettings.Add(new HrSetting { Key = HrSettingKeys.LeaveInMail, Value = "false" });
        await r.Db.SaveChangesAsync();
        await r.SubmitAsync();
        await r.ActAsync(SectionHead);
        Assert.Empty(await r.MailsAsync());
    }

    [Fact]
    public async Task A_request_that_finds_its_approver_later_reaches_them_by_mail()
    {
        var r = await NewAsync();
        foreach (var seat in await r.Db.Positions.ToListAsync()) seat.CurrentOccupantUserId = null;
        await r.Db.SaveChangesAsync();
        await r.SubmitAsync();
        Assert.Empty(Assert.Single(await r.MailsAsync()).Reads);   // nobody to send it to

        (await r.Db.Positions.FindAsync(SectionSeat))!.CurrentOccupantUserId = SectionHead;
        await r.Db.SaveChangesAsync();
        Assert.Equal(1, await r.Engine.RerouteStrandedAsync(CancellationToken.None));
        Assert.Equal(SectionHead, Assert.Single(Assert.Single(await r.MailsAsync()).Reads).UserId);
    }
}
