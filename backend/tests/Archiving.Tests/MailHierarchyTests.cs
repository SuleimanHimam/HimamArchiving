using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.InternalMail;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// Internal correspondence by the structure (authority meeting 28/12). An employee writes to their own unit and their direct
/// manager, never past them; heads write down their tree and to heads of the same level; anything else takes an exception the
/// direct manager approved. Replies to the thread and the registry's referrals are not held to it.
/// </summary>
public class MailHierarchyTests
{
    // رئاسة (10) ← دائرتان: 20 و30 ← قسم تحت كل منهما: 21 و31. الموظفون: 22 و23 في قسم 21، و32 في قسم 31.
    private const long Top = 1, DirA = 2, DirB = 3, DeptA = 4, DeptB = 5;
    private const long President = 10, HeadA = 20, HeadB = 30, ChiefA = 21, ChiefB = 31, Staff = 22, Colleague = 23, Other = 32;

    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        void Unit(long id, long? parent, OrgUnitType type, long head)
        {
            db.OrgUnits.Add(new OrgUnit { Id = id, InstitutionId = 1, ParentId = parent, Type = type, Name = $"وحدة {id}", ManagerPositionId = id });
            db.Positions.Add(new Position { Id = id, OrgUnitId = id, Title = $"مدير {id}", CurrentOccupantUserId = head });
        }
        Unit(Top, null, OrgUnitType.Presidency, President);
        Unit(DirA, Top, OrgUnitType.Directorate, HeadA);
        Unit(DirB, Top, OrgUnitType.Directorate, HeadB);
        Unit(DeptA, DirA, OrgUnitType.Department, ChiefA);
        Unit(DeptB, DirB, OrgUnitType.Department, ChiefB);
        foreach (var (id, unit) in new[] { (President, Top), (HeadA, DirA), (HeadB, DirB), (ChiefA, DeptA), (ChiefB, DeptB), (Staff, DeptA), (Colleague, DeptA), (Other, DeptB) })
            db.Users.Add(new User { Id = id, FullName = $"مستخدم {id}", OrgUnitId = unit, IsActive = true, Clearance = ConfidentialityLevel.HighlyConfidential });
        db.SaveChanges();
        return db;
    }

    [Theory]
    [InlineData(Staff, Colleague, true)]     // the same unit
    [InlineData(Staff, ChiefA, true)]        // the direct manager
    [InlineData(Staff, HeadA, false)]        // the manager's manager: never past the direct one
    [InlineData(Staff, ChiefB, false)]       // another unit's head
    [InlineData(Staff, Other, false)]        // somebody in another unit
    [InlineData(ChiefA, HeadA, true)]        // a head's own manager
    [InlineData(ChiefA, ChiefB, true)]       // heads of the same level
    [InlineData(HeadA, HeadB, true)]
    [InlineData(ChiefA, HeadB, false)]       // a head of another level elsewhere
    [InlineData(HeadA, Staff, true)]         // a head reaches anyone under them
    [InlineData(President, Other, true)]
    [InlineData(HeadA, Other, false)]
    public async Task Who_writes_to_whom(long sender, long recipient, bool allowed)
    {
        var s = await MailStructure.LoadAsync(NewDb(), CancellationToken.None);
        Assert.Equal(allowed, s.MayWrite(sender, recipient));
    }

    [Fact]
    public async Task A_whole_unit_is_addressed_from_inside_it_or_by_its_head_above()
    {
        var s = await MailStructure.LoadAsync(NewDb(), CancellationToken.None);
        Assert.True(s.MayAddress(Staff, DeptA));
        Assert.False(s.MayAddress(Staff, DeptB));
        Assert.True(s.MayAddress(HeadA, DeptA));
        Assert.False(s.MayAddress(HeadA, DeptB));
    }

    // ---- through the message itself ----

    private static ComposeInternalRequest To(long user) => new("موضوع", null, ConfidentialityLevel.Internal, Priority.Normal, null, null, null, false,
        null, null, null, "نص", null, null, [new RecipientInput(CorrespondenceAddressing.To, RecipientKind.Employee, user, $"مستخدم {user}")]);

    private static InternalMailService Mail(AppDbContext db, long as_)
    {
        var me = new MutableCurrentUser { UserId = as_, Clearance = ConfidentialityLevel.HighlyConfidential };
        return new InternalMailService(db, me, new NoopFileStorage(), new NoopAuditWriter(), null!, new AccessScope(db, me), new NoopWorkflowService());
    }

    [Fact]
    public async Task Writing_past_the_direct_manager_is_refused_but_the_answer_to_their_message_is_not()
    {
        var db = NewDb();

        var skipped = await Mail(db, Staff).ComposeAsync(To(HeadA));
        var down = await Mail(db, HeadA).ComposeAsync(To(Staff));
        var answer = await Mail(db, Staff).ReplyAsync(down.Value!.Id, new ReplyInternalRequest("رد", "نص", ConfidentialityLevel.Internal, Priority.Normal, false, null));
        var bringsIn = await Mail(db, Staff).ReplyAsync(down.Value.Id,
            new ReplyInternalRequest("رد", "نص", ConfidentialityLevel.Internal, Priority.Normal, false,
                [new RecipientInput(CorrespondenceAddressing.Cc, RecipientKind.Employee, Other, "مستخدم 32")]));

        Assert.Contains("مديرك المباشر", skipped.Error);
        Assert.True(down.Succeeded, down.Error);
        Assert.True(answer.Succeeded, answer.Error);
        Assert.Contains("مستخدم 32", bringsIn.Error);
    }

    [Fact]
    public async Task The_registry_refers_anywhere_and_switching_the_rule_off_opens_everything()
    {
        var db = NewDb();
        Assert.True((await Mail(db, Staff).ComposeAsync(To(HeadB), fromRegister: true)).Succeeded);

        db.MailSettings.Add(new MailSetting { Key = MailSettingKeys.EnforceHierarchy, Value = "false" });
        db.SaveChanges();
        Assert.True((await Mail(db, Staff).ComposeAsync(To(HeadB))).Succeeded);
    }

    // ---- exceptions ----

    private static MailHierarchyService Hierarchy(AppDbContext db, long as_, IApprovalService? approvals = null)
    {
        var me = new MutableCurrentUser { UserId = as_ };
        return new MailHierarchyService(db, me, new AccessScope(db, me), new NoopAuditWriter(), approvals ?? new Approvals(db));
    }

    /// <summary>Records the request like the engine does, without running a path.</summary>
    private sealed class Approvals(AppDbContext db) : IApprovalService
    {
        public async Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest r, CancellationToken ct = default)
        {
            var a = new ApprovalRequest { Number = $"REQ-{db.ApprovalRequests.Count() + 1}", RequestType = r.RequestType, SourceModule = r.SourceModule,
                SourceId = r.SourceId, Title = r.Title };
            db.ApprovalRequests.Add(a);
            await db.SaveChangesAsync(ct);
            return Result<ApprovalRequestDto>.Ok(new ApprovalRequestDto(a.Id, a.Number, r.RequestType, r.SourceModule, r.SourceId, r.Title, "Pending", null,
                DateTime.UtcNow, null, null));
        }
        public Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ApprovalProgressDto?> ProgressAsync(long approvalRequestId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<ApprovalRequestDto>> ResubmitAsync(long approvalRequestId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Result<bool>> WithdrawAsync(long approvalRequestId, string reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static long Path(AppDbContext db)
    {
        db.WorkflowDefinitions.Add(new WorkflowDefinition { Id = 70, Name = "استثناء المراسلة", IsActive = true });
        db.MailSettings.Add(new MailSetting { Key = MailSettingKeys.ExceptionWorkflow, Value = "70" });
        db.SaveChanges();
        return 70;
    }

    [Fact]
    public async Task An_approved_exception_opens_one_person_until_its_date_and_a_revoked_one_closes_it()
    {
        var db = NewDb();
        Path(db);
        var until = HrCommon.TodayLocal().AddDays(10);

        Assert.Contains("لا حاجة", (await Hierarchy(db, Staff).RequestAsync(new(ChiefA, "سبب", until))).Error);
        Assert.Contains("السبب مطلوب", (await Hierarchy(db, Staff).RequestAsync(new(HeadA, " ", until))).Error);
        var asked = await Hierarchy(db, Staff).RequestAsync(new(HeadA, "متابعة ملف عاجل", until));
        Assert.True(asked.Succeeded, asked.Error);
        Assert.Contains("قائم", (await Hierarchy(db, Staff).RequestAsync(new(HeadA, "مرة ثانية", until))).Error);
        Assert.False((await Mail(db, Staff).ComposeAsync(To(HeadA))).Succeeded);   // pending is not yet leave

        var request = db.ApprovalRequests.Single();
        await new MailExceptionEffectHandler(db, new NoopAuditWriter()).OnApprovedAsync(request, CancellationToken.None);

        Assert.True((await Mail(db, Staff).ComposeAsync(To(HeadA))).Succeeded);
        Assert.False((await Mail(db, Staff).ComposeAsync(To(HeadB))).Succeeded);   // that one person only
        Assert.Contains(HeadA, (await Hierarchy(db, Staff).ReachAsync()).UserIds);

        var revoked = await Hierarchy(db, President).RevokeAsync(asked.Value!.Id, new RevokeMailExceptionRequest("انتهت الحاجة"));
        Assert.True(revoked.Succeeded, revoked.Error);
        Assert.False((await Mail(db, Staff).ComposeAsync(To(HeadA))).Succeeded);
    }

    [Fact]
    public async Task An_exception_needs_its_approval_path_and_an_end_date_ahead()
    {
        var db = NewDb();
        var until = HrCommon.TodayLocal().AddDays(5);
        Assert.Contains("مسار اعتماد", (await Hierarchy(db, Staff).RequestAsync(new(HeadA, "سبب", until))).Error);
        Path(db);
        Assert.Contains("مضى", (await Hierarchy(db, Staff).RequestAsync(new(HeadA, "سبب", HrCommon.TodayLocal().AddDays(-1)))).Error);
        Assert.Contains("365", (await Hierarchy(db, Staff).RequestAsync(new(HeadA, "سبب", HrCommon.TodayLocal().AddDays(400)))).Error);
    }
}
