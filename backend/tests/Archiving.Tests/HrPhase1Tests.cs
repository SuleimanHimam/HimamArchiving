using System.Reflection;
using System.Security.Cryptography;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Core;
using Archiving.Api.Controllers.Hr;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Core;
using Archiving.Application.Features.Hr;
using Archiving.Application.Features.Workflow;
using Archiving.Domain.Common;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Security.Crypto;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>HR phase 1: personnel file, personnel actions and their effects, clearance. All data is generated.</summary>
public class HrPhase1Tests
{
    private const long UnitA = 10, UnitB = 20, UserOne = 100, Workflow = 7, Hq = 900;

    // ---- fakes ----

    private sealed class FakeScope(bool admin, params long[] units) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(admin);
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult(units.Length > 0 ? units[0] : (long?)null);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>(units);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    /// <summary>Wraps data keys with a fixed test KEK (XOR), enough to exercise the envelope format.</summary>
    private sealed class FakeKms : IKeyManagementService
    {
        private static readonly byte[] Kek = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        public string ActiveKekId => "test-kek-1";

        public Task<DataKey> GenerateDataKeyAsync(CancellationToken ct = default)
        {
            var dek = RandomNumberGenerator.GetBytes(32);
            return Task.FromResult(new DataKey(dek, Xor(dek), ActiveKekId));
        }

        public Task<byte[]> UnwrapAsync(string kekId, byte[] wrapped, CancellationToken ct = default) =>
            kekId == ActiveKekId ? Task.FromResult(Xor(wrapped)) : throw new CryptographicException("unknown kek");

        public Task<(byte[] Wrapped, string KekId)> RewrapAsync(string kekId, byte[] wrapped, CancellationToken ct = default) =>
            Task.FromResult((wrapped, kekId));
        public Task<string> CreateKekVersionAsync(CancellationToken ct = default) => Task.FromResult(ActiveKekId);
        public Task<KmsHealth> CheckHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new KmsHealth(true, "fake", ActiveKekId, 1, null));

        private static byte[] Xor(byte[] b) => b.Select((x, i) => (byte)(x ^ Kek[i % Kek.Length])).ToArray();
    }

    private sealed class RecordingAudit : IAuditWriter
    {
        public List<(string Action, string Entity, long Id, string? New)> Entries { get; } = [];
        public Task WriteAsync(string action, string entityType, long entityId, string? entityTitle = null,
            string? oldValues = null, string? newValues = null, CancellationToken ct = default)
        {
            Entries.Add((action, entityType, entityId, newValues));
            return Task.CompletedTask;
        }
    }

    private sealed class StubApprovals : IApprovalService
    {
        public List<SubmitApprovalRequest> Submitted { get; } = [];
        public Task<Result<ApprovalRequestDto>> SubmitAsync(SubmitApprovalRequest r, CancellationToken ct = default)
        {
            Submitted.Add(r);
            return Task.FromResult(Result<ApprovalRequestDto>.Ok(new ApprovalRequestDto(
                900, "REQ-TEST", r.RequestType, r.SourceModule, r.SourceId, r.Title, "Pending", 1, DateTime.UtcNow, null, null)));
        }
        public Task<IReadOnlyList<ApprovalRequestDto>> ListMineAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ApprovalRequestDto>>([]);
        public Task<IReadOnlyList<ApprovalInboxItem>> InboxAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ApprovalInboxItem>>([]);
        public Task<ApprovalProgressDto?> ProgressAsync(long approvalRequestId, CancellationToken ct = default) =>
            Task.FromResult<ApprovalProgressDto?>(null);
        public Task<Result<ApprovalRequestDto>> ResubmitAsync(long approvalRequestId, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<Result<bool>> WithdrawAsync(long approvalRequestId, string reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Workflow engine stand-in that answers only the worklist; any other call is a test bug.</summary>
    public class WorklistOnlyWorkflow : DispatchProxy
    {
        public IReadOnlyList<WorklistItem> Items { get; set; } = [];
        public static IWorkflowService Create(params WorklistItem[] items)
        {
            var proxy = Create<IWorkflowService, WorklistOnlyWorkflow>();
            ((WorklistOnlyWorkflow)(object)proxy).Items = items;
            return proxy;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(IWorkflowService.MyWorklistAsync)
                ? Task.FromResult(Items)
                : throw new NotSupportedException(method?.Name);
    }

    // ---- fixture ----

    private sealed record Ctx(AppDbContext Db, Dictionary<PersonnelActionEffect, long> Types, long Grade1, long Grade2,
        long Contract, long Married, long Child, long Degree);

    private static Ctx NewCtx()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(new TestCurrentUser()))
            .Options);

        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.Add(new OrgUnit { Id = UnitA, InstitutionId = 1, Name = "دائرة أ" });
        db.OrgUnits.Add(new OrgUnit { Id = UnitB, InstitutionId = 1, Name = "دائرة ب" });
        db.Sites.Add(new Site { Id = Hq, Code = "HQ", Name = "المقر التجريبي" });
        db.Users.Add(new User { Id = UserOne, FullName = "مستخدم تجريبي", Email = "one@test.invalid", OrgUnitId = UnitA });
        db.WorkflowDefinitions.Add(new WorkflowDefinition { Id = Workflow, Name = "مسار تجريبي", IsActive = true });
        foreach (var (entity, pattern) in new[]
                 {
                     (PersonnelActionEffectHandler.ActionNumbering, "HR-MV-{YYYY}-{SEQ:5}"),
                     (PersonnelActionEffectHandler.ClearanceNumbering, "CLR-{YYYY}-{SEQ:3}"),
                 })
            db.NumberingTemplates.Add(new NumberingTemplate { EntityType = entity, Pattern = pattern });

        var types = new Dictionary<PersonnelActionEffect, long>();
        foreach (var effect in Enum.GetValues<PersonnelActionEffect>())
        {
            var t = new PersonnelActionType { Code = effect.ToString().ToUpperInvariant(), Name = $"نوع {effect}", Effect = effect, WorkflowDefinitionId = Workflow };
            db.PersonnelActionTypes.Add(t);
            db.SaveChanges();
            types[effect] = t.Id;
        }

        long Add(string category, string code)
        {
            var l = new Lookup { Category = category, Code = code, Name = $"قيمة {code}" };
            db.Lookups.Add(l);
            db.SaveChanges();
            return l.Id;
        }

        var ctx = new Ctx(db, types,
            Add(LookupCategories.Grade, "G1"), Add(LookupCategories.Grade, "G2"),
            Add(LookupCategories.AppointmentType, "CONTRACT"), Add(LookupCategories.MaritalStatus, "M"),
            Add(LookupCategories.Relationship, "CHILD"), Add(LookupCategories.QualificationType, "BSC"));
        foreach (var party in new[] { "P1", "P2", "P3", "P4" }) Add(LookupCategories.ClearanceParty, party);
        return ctx;
    }

    private static Employee AddEmployee(AppDbContext db, string number = "T-0001", long unit = UnitA, long? user = UserOne)
    {
        var e = new Employee
        {
            EmployeeNumber = number, FullName = "موظف تجريبي", Category = EmployeeCategory.Civil,
            OrgUnitId = unit, JobTitle = "محاسب", UserId = user,
        };
        db.Employees.Add(e);
        db.SaveChanges();
        return e;
    }

    private static PersonnelActionService Actions(Ctx c, IApprovalService? approvals = null, bool admin = true, params long[] units) =>
        new(c.Db, new FakeScope(admin, units), new NoopAuditWriter(), approvals ?? new StubApprovals());

    private static EmployeeFileService Files(Ctx c, IAuditWriter? audit = null, bool admin = true, params long[] units) =>
        new(c.Db, new FakeScope(admin, units), audit ?? new NoopAuditWriter(), new SensitiveDataProtector(new FakeKms()),
            new MutableCurrentUser { UserId = UserOne });

    /// <summary>Simulates the workflow engine finishing the request's path, then saving (as ActOnTaskAsync does).</summary>
    private static async Task DecideAsync(Ctx c, long actionId, WorkflowStatus status, string? note = null)
    {
        var action = await c.Db.PersonnelActions.FirstAsync(a => a.Id == actionId);
        var request = new ApprovalRequest
        {
            Number = $"REQ-{actionId}", RequestType = PersonnelActionService.RequestType, SourceModule = "HR",
            SourceId = actionId, Title = "t",
        };
        c.Db.ApprovalRequests.Add(request);
        action.Status = PersonnelActionStatus.Submitted;
        action.ApprovalRequestId = null;
        await c.Db.SaveChangesAsync();

        var effect = new PersonnelActionEffectHandler(c.Db, new NumberingService(c.Db, new NoopAuditWriter()), new NoopAuditWriter());
        await new ApprovalOutcomeHandler(c.Db, [effect]).HandleAsync(request.Id, status, note, CancellationToken.None);
        await c.Db.SaveChangesAsync();
    }

    private static async Task<long> DraftAsync(Ctx c, PersonnelActionEffect effect, long? employeeId, PersonnelActionPayload payload)
    {
        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[effect], employeeId, new DateOnly(2026, 11, 1), "سبب تجريبي", payload));
        Assert.True(r.Succeeded, r.Error);
        return r.Value!.Id;
    }

    // ---- sensitive data ----

    [Fact]
    public async Task Protector_round_trips_and_never_stores_clear_text()
    {
        var p = new SensitiveDataProtector(new FakeKms());
        var blob = await p.ProtectAsync("401234567");

        Assert.Equal("401234567", await p.UnprotectAsync(blob));
        Assert.DoesNotContain("401234567", System.Text.Encoding.UTF8.GetString(blob));
        Assert.NotEqual(blob, await p.ProtectAsync("401234567"));   // fresh key and nonce every time
    }

    [Fact]
    public async Task Protector_rejects_a_tampered_value()
    {
        var p = new SensitiveDataProtector(new FakeKms());
        var blob = await p.ProtectAsync("401234567");
        blob[^1] ^= 0xFF;

        await Assert.ThrowsAnyAsync<CryptographicException>(() => p.UnprotectAsync(blob));
    }

    [Theory]
    [InlineData("401235431", "••••5431")]
    [InlineData("12", "••")]
    public void Mask_shows_only_the_last_four(string plain, string expected) =>
        Assert.Equal(expected, ISensitiveDataProtector.Mask(plain));

    // ---- employee file ----

    [Fact]
    public async Task Profile_returns_masked_values_and_reveal_is_audited_without_the_value()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var audit = new RecordingAudit();
        var files = Files(c, audit);

        var saved = await files.SaveProfileAsync(e.Id, new SaveProfileRequest(null, c.Married, "عنوان", null, null, "401235431", "0599000111"));
        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal("••••5431", saved.Value!.NationalIdMasked);

        var revealed = await files.RevealAsync(e.Id, new RevealRequest(SensitiveFields.NationalId));
        Assert.Equal("401235431", revealed.Value!.Value);

        var entry = Assert.Single(audit.Entries, x => x.Action == "SensitiveRevealed");
        Assert.Equal(e.Id, entry.Id);
        Assert.DoesNotContain(audit.Entries, x => x.New?.Contains("401235431") == true);
    }

    // ---- «بياناتي»: the employee's own file ----

    [Fact]
    public async Task An_employee_sees_their_own_file_whatever_their_scope_with_everything_named()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db, unit: UnitB);
        var files = Files(c, admin: false, units: UnitA);
        Assert.False((await files.GetAsync(e.Id)).Succeeded);   // the register stays out of reach
        Assert.False((await files.SaveProfileAsync(e.Id, new SaveProfileRequest(null, c.Married, null, null, c.Grade1, "401235431", null))).Succeeded);
        await Files(c).SaveProfileAsync(e.Id, new SaveProfileRequest(null, c.Married, null, null, c.Grade1, "401235431", null));

        var mine = await files.MineAsync();

        Assert.True(mine.Succeeded, mine.Error);
        var m = mine.Value!;
        Assert.Equal((e.Id, "دائرة ب"), (m.File.Employee.Id, m.File.Employee.OrgUnitName));
        Assert.Equal("••••5431", m.File.Profile.NationalIdMasked);
        Assert.Equal("قيمة G1", m.LookupNames[c.Grade1]);
        Assert.Equal("قيمة M", m.LookupNames[c.Married]);
    }

    // Authority meeting 28/12: the employee updates their own mobile and address, never the bank account.
    [Fact]
    public async Task An_employee_updates_their_own_mobile_and_address_and_the_number_is_not_audited()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db, unit: UnitB);
        var audit = new RecordingAudit();
        var files = Files(c, audit, admin: false, units: UnitA);   // no reach into the register

        var saved = await files.SaveMyContactAsync(new SaveMyContactRequest("0599005431", "  رام الله  "));
        var kept = await files.SaveMyContactAsync(new SaveMyContactRequest(null, "أريحا", saved.Value!.RowVersion));

        Assert.True(saved.Succeeded, saved.Error);
        Assert.Equal(("••••5431", "أريحا"), (kept.Value!.MobileMasked, kept.Value.Address));
        Assert.All(audit.Entries, x => Assert.DoesNotContain("0599005431", x.New ?? string.Empty));
        Assert.Contains(audit.Entries, x => x.Action == "SelfUpdated" && x.Id == e.Id);
        Assert.False((await files.SaveMyContactAsync(new SaveMyContactRequest("059-abc", null, kept.Value.RowVersion))).Succeeded);
    }

    [Fact]
    public async Task An_employee_sees_only_their_decided_actions()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var done = await DraftAsync(c, PersonnelActionEffect.Promote, e.Id, new PersonnelActionPayload(GradeId: c.Grade2));
        await DecideAsync(c, done, WorkflowStatus.Completed);
        await DraftAsync(c, PersonnelActionEffect.Penalty, e.Id, new PersonnelActionPayload());

        var actions = (await Files(c).MineAsync()).Value!.File.Actions;

        Assert.Equal(done, Assert.Single(actions).Id);
    }

    [Fact]
    public async Task My_pay_today_is_the_basic_the_fixed_elements_and_those_on_the_basic()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        c.Db.EmployeeProfiles.Add(new EmployeeProfile { EmployeeId = e.Id, GradeId = c.Grade1 });
        var today = HrCommon.TodayLocal();
        static PayElement El(string code, PayElementKind kind, PayElementMethod method, int order) =>
            new() { Code = code, Name = $"عنصر {code}", Kind = kind, Method = method, SortOrder = order };
        var basic = El("BASIC", PayElementKind.Earning, PayElementMethod.Basic, 1);
        var transport = El("TRANS", PayElementKind.Earning, PayElementMethod.Fixed, 2);
        var pension = El("PENS", PayElementKind.Deduction, PayElementMethod.PercentOfBasic, 3);
        var nights = El("NIGHT", PayElementKind.Earning, PayElementMethod.PerUnit, 4);
        var militaryOnly = El("MIL", PayElementKind.Earning, PayElementMethod.Fixed, 5);
        militaryOnly.AppliesToCivil = false;
        c.Db.PayElements.AddRange(basic, transport, pension, nights, militaryOnly);
        await c.Db.SaveChangesAsync();
        c.Db.SalaryScaleRates.Add(new SalaryScaleRate { GradeId = c.Grade1, EffectiveFrom = today.AddMonths(-6), BasicAmount = 3000 });
        c.Db.SalaryScaleRates.Add(new SalaryScaleRate { GradeId = c.Grade1, EffectiveFrom = today.AddMonths(1), BasicAmount = 9999 });   // not yet
        c.Db.PayElementRates.AddRange(
            new PayElementRate { PayElementId = transport.Id, EffectiveFrom = today.AddMonths(-6), Value = 200 },
            new PayElementRate { PayElementId = pension.Id, EffectiveFrom = today.AddMonths(-6), Value = 10 },
            new PayElementRate { PayElementId = nights.Id, EffectiveFrom = today.AddMonths(-6), Value = 50 },
            new PayElementRate { PayElementId = militaryOnly.Id, EffectiveFrom = today.AddMonths(-6), Value = 500 });
        // The employee's own amount wins over the general rate.
        c.Db.EmployeePayElements.Add(new EmployeePayElement { EmployeeId = e.Id, PayElementId = transport.Id, Amount = 250, FromDate = today.AddDays(-1) });
        await c.Db.SaveChangesAsync();

        var m = (await Files(c).MineAsync()).Value!;

        Assert.Equal([new MyPayLineDto("عنصر BASIC", "Earning", 3000, null), new MyPayLineDto("عنصر TRANS", "Earning", 250, null),
            new MyPayLineDto("عنصر PENS", "Deduction", 300, 10)], m.Pay);
        Assert.Equal((3250m, 300m), (m.PayGross!.Value, m.PayDeductions!.Value));
    }

    [Fact]
    public async Task A_login_without_an_employee_record_has_no_file()
    {
        var c = NewCtx();
        Assert.Equal("حسابك غير مرتبط بسجل موظف", (await Files(c).MineAsync()).Error);
    }

    [Fact]
    public async Task Out_of_scope_file_is_indistinguishable_from_missing()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db, unit: UnitB);

        var r = await Files(c, admin: false, units: UnitA).GetAsync(e.Id);
        var reveal = await Files(c, admin: false, units: UnitA).RevealAsync(e.Id, new RevealRequest(SensitiveFields.NationalId));

        Assert.False(r.Succeeded);
        Assert.Equal("الموظف غير موجود", r.Error);
        Assert.Equal("الموظف غير موجود", reveal.Error);
    }

    [Fact]
    public async Task Grade_is_set_once_from_launch_data_then_only_by_a_promotion()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var files = Files(c);

        var first = await files.SaveProfileAsync(e.Id, new SaveProfileRequest(null, null, null, null, c.Grade1, null, null));
        Assert.True(first.Succeeded, first.Error);

        var second = await files.SaveProfileAsync(e.Id,
            new SaveProfileRequest(null, null, null, null, c.Grade2, null, null, first.Value!.RowVersion));
        Assert.False(second.Succeeded);
    }

    [Fact]
    public async Task Profile_rejects_a_value_from_the_wrong_list()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);

        var r = await Files(c).SaveProfileAsync(e.Id, new SaveProfileRequest(null, c.Grade1, null, null, null, null, null));

        Assert.False(r.Succeeded);   // a grade id passed as marital status
    }

    [Fact]
    public async Task Bank_account_is_stored_encrypted_and_returned_masked()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);

        var r = await Files(c).AddBankAccountAsync(e.Id, new SaveBankAccountRequest("بنك تجريبي", "PS00TEST000000000000012345431"));

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("••••5431", r.Value!.AccountMasked);
        var stored = await c.Db.EmployeeBankAccounts.SingleAsync();
        Assert.DoesNotContain("5431", System.Text.Encoding.UTF8.GetString(stored.AccountEnc));
    }

    [Fact]
    public async Task Family_member_needs_a_valid_relationship()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var files = Files(c);

        Assert.True((await files.AddFamilyMemberAsync(e.Id, new SaveFamilyMemberRequest("فرد تجريبي", c.Child, null, null))).Succeeded);
        Assert.False((await files.AddFamilyMemberAsync(e.Id, new SaveFamilyMemberRequest("فرد تجريبي", c.Degree, null, null))).Succeeded);
    }

    // ---- personnel actions: drafting and submitting ----

    [Fact]
    public async Task Transfer_needs_a_target_unit()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);

        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Transfer], e.Id,
            new DateOnly(2026, 11, 1), "سبب", new PersonnelActionPayload()));

        Assert.False(r.Succeeded);
    }

    [Fact]
    public async Task Hire_cannot_reuse_an_employee_number()
    {
        var c = NewCtx();
        AddEmployee(c.Db, "T-0001");

        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Hire], null,
            new DateOnly(2026, 11, 1), "سبب", new PersonnelActionPayload("T-0001", "موظف جديد", null, "Civil", UnitA, JobTitle: "مدقق", SiteId: Hq)));

        Assert.False(r.Succeeded);
    }

    // QA bug 26: a hire onto a held seat went through and the seat was silently dropped.
    private static long AddSeat(Ctx c, long? occupant = null)
    {
        var seat = new Position { Title = "مقعد تجريبي", OrgUnitId = UnitA, CurrentOccupantUserId = occupant };
        c.Db.Positions.Add(seat);
        c.Db.SaveChanges();
        return seat.Id;
    }

    [Fact]
    public async Task A_hire_names_the_place_of_work()
    {
        var c = NewCtx();
        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Hire], null,
            new DateOnly(2026, 11, 1), "سبب", new PersonnelActionPayload("T-0305", "موظف جديد", null, "Civil", UnitA, JobTitle: "مدقق")));

        Assert.Equal("مكان العمل مطلوب", r.Error);
    }

    [Fact]
    public async Task A_hire_sent_for_approval_before_the_place_of_work_was_required_still_goes_through()
    {
        var c = NewCtx();
        var id = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0306", "موظف جديد", null, "Civil", UnitA, JobTitle: "مدقق", SiteId: Hq));
        var action = await c.Db.PersonnelActions.SingleAsync(a => a.Id == id);
        action.PayloadJson = action.PayloadJson.Replace($"\"siteId\":{Hq}", "\"siteId\":null");
        Assert.Contains("\"siteId\":null", action.PayloadJson);
        await c.Db.SaveChangesAsync();

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Null((await c.Db.Employees.SingleAsync(e => e.EmployeeNumber == "T-0306")).SiteId);
    }

    [Fact]
    public async Task Hire_onto_a_seat_a_login_occupies_is_refused()
    {
        var c = NewCtx();
        var seat = AddSeat(c, occupant: UserOne);

        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Hire], null,
            new DateOnly(2026, 11, 1), "سبب", new PersonnelActionPayload("T-0300", "موظف جديد", null, "Civil", UnitA, seat, "مدقق", SiteId: Hq)));

        Assert.False(r.Succeeded);
        Assert.Contains("مشغول", r.Error);
    }

    [Fact]
    public async Task Hire_onto_a_seat_filled_while_pending_is_refused_at_execution()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        var id = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0301", "موظف جديد", null, "Civil", UnitA, seat, "مدقق", SiteId: Hq));
        var holder = AddEmployee(c.Db, "T-0302", user: null);
        holder.PositionId = seat;
        await c.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => DecideAsync(c, id, WorkflowStatus.Completed));
        Assert.Contains("مشغول", ex.Message);
    }

    [Fact]
    public async Task Hire_onto_a_vacant_seat_puts_the_employee_on_it()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        var id = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0303", "موظف جديد", null, "Civil", UnitA, seat, "مدقق", SiteId: Hq));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Equal(seat, (await c.Db.Employees.SingleAsync(x => x.EmployeeNumber == "T-0303")).PositionId);
    }

    [Fact]
    public async Task A_hire_exposes_its_form_values_to_path_conditions()
    {
        var c = NewCtx();
        var id = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0304", "موظف جديد", null, "Contract", UnitB, JobTitle: "مدقق", SiteId: Hq, GradeId: c.Grade2));
        var effect = new PersonnelActionEffectHandler(c.Db, new NumberingService(c.Db, new NoopAuditWriter()), new NoopAuditWriter());

        var fields = await ((IApprovalEffect)effect).ConditionFieldsAsync(new ApprovalRequest { SourceId = id }, CancellationToken.None);

        Assert.Equal("Hire", fields["hr.effect"]);
        Assert.Equal("HIRE", fields["hr.actionType"]);
        Assert.Equal(UnitB.ToString(), fields["hr.orgUnitId"]);
        Assert.Equal("Contract", fields["hr.category"]);
        Assert.Equal(c.Grade2.ToString(), fields["hr.gradeId"]);
    }

    [Fact]
    public async Task Cancel_needs_a_reason_and_records_it()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Penalty, e.Id, new PersonnelActionPayload(Notes: "ملاحظة"));

        Assert.False((await Actions(c).CancelAsync(id, "  ")).Succeeded);
        var r = await Actions(c).CancelAsync(id, "أُدخلت بالخطأ");

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(("Cancelled", "أُدخلت بالخطأ"), (r.Value!.Status, r.Value.DecisionNote));
    }

    [Fact]
    public async Task Submit_is_refused_until_an_approval_path_is_configured()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Penalty, e.Id, new PersonnelActionPayload(Notes: "ملاحظة"));
        var type = await c.Db.PersonnelActionTypes.FirstAsync(t => t.Id == c.Types[PersonnelActionEffect.Penalty]);
        type.WorkflowDefinitionId = null;
        await c.Db.SaveChangesAsync();
        var approvals = new StubApprovals();

        var r = await Actions(c, approvals).SubmitAsync(id);

        Assert.False(r.Succeeded);
        Assert.Empty(approvals.Submitted);
    }

    [Fact]
    public async Task Submit_sends_the_action_into_its_types_path_and_locks_it()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Penalty, e.Id, new PersonnelActionPayload(Notes: "ملاحظة"));
        var approvals = new StubApprovals();
        var svc = Actions(c, approvals);

        var r = await svc.SubmitAsync(id);

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("Submitted", r.Value!.Status);
        var sent = Assert.Single(approvals.Submitted);
        Assert.Equal(("hr.action", Workflow, id), (sent.RequestType, sent.WorkflowDefinitionId, sent.SourceId));
        var edit = await svc.UpdateAsync(id, new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Penalty], e.Id,
            new DateOnly(2026, 11, 1), "سبب آخر", new PersonnelActionPayload(), r.Value.RowVersion));
        Assert.False(edit.Succeeded);
    }

    // ---- effects on approval ----

    [Fact]
    public async Task Approved_hire_creates_the_employee_and_numbers_the_decision()
    {
        var c = NewCtx();
        var id = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0100", "موظف جديد", null, "Contract", UnitB, JobTitle: "مدقق", SiteId: Hq, GradeId: c.Grade1));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        var action = await c.Db.PersonnelActions.FirstAsync(a => a.Id == id);
        var employee = await c.Db.Employees.SingleAsync(x => x.EmployeeNumber == "T-0100");
        Assert.Equal(PersonnelActionStatus.Executed, action.Status);
        Assert.Equal(employee.Id, action.EmployeeId);
        Assert.Matches(@"^HR-MV-\d{4}-00001$", action.Number);
        Assert.Equal(new DateOnly(2026, 11, 1), employee.HireDate);
        Assert.Equal(c.Grade1, (await c.Db.EmployeeProfiles.SingleAsync(p => p.EmployeeId == employee.Id)).GradeId);
    }

    [Fact]
    public async Task Hire_whose_number_was_taken_while_pending_is_refused_at_execution()
    {
        var c = NewCtx();
        var id = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0200", "موظف جديد", null, "Civil", UnitA, JobTitle: "مدقق", SiteId: Hq));
        AddEmployee(c.Db, "T-0200", user: null);

        await Assert.ThrowsAsync<DomainException>(() => DecideAsync(c, id, WorkflowStatus.Completed));
    }

    [Fact]
    public async Task Approved_transfer_moves_the_employee_and_their_login()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Equal(UnitB, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).OrgUnitId);
        Assert.Equal(UnitB, (await c.Db.Users.FirstAsync(u => u.Id == UserOne)).OrgUnitId);
        var action = await c.Db.PersonnelActions.FirstAsync(a => a.Id == id);
        Assert.Contains($"\"orgUnitId\":{UnitA}", action.BeforeJson);
        Assert.Contains($"\"orgUnitId\":{UnitB}", action.AfterJson);
    }

    // The seat a transfer lands on is what approval routing reads, so its occupant must follow the employee.
    [Fact]
    public async Task Approved_transfer_hands_the_old_seat_back_and_the_new_seat_to_the_employees_login()
    {
        var c = NewCtx();
        var oldSeat = AddSeat(c, occupant: UserOne);
        var newSeat = new Position { Title = "مقعد الوجهة", OrgUnitId = UnitB };
        c.Db.Positions.Add(newSeat);
        var e = AddEmployee(c.Db);
        e.PositionId = oldSeat;
        await c.Db.SaveChangesAsync();
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB, PositionId: newSeat.Id));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Null((await c.Db.Positions.FirstAsync(x => x.Id == oldSeat)).CurrentOccupantUserId);
        Assert.Equal(UserOne, (await c.Db.Positions.FirstAsync(x => x.Id == newSeat.Id)).CurrentOccupantUserId);
        Assert.Equal(newSeat.Id, (await c.Db.PositionAssignments.SingleAsync(a => a.IsCurrent && a.UserId == UserOne)).PositionId);
    }

    [Fact]
    public async Task A_transfer_to_another_unit_without_a_seat_releases_the_old_one()
    {
        var c = NewCtx();
        var seat = AddSeat(c, occupant: UserOne);
        var e = AddEmployee(c.Db);
        e.PositionId = seat;
        await c.Db.SaveChangesAsync();
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Null((await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).PositionId);
        Assert.Null((await c.Db.Positions.FirstAsync(x => x.Id == seat)).CurrentOccupantUserId);
    }

    // The seat was given on the departments screen, so the file never had it (QA 42): it empties all the same.
    [Theory]
    [InlineData(PersonnelActionEffect.Transfer)]
    [InlineData(PersonnelActionEffect.EndService)]
    [InlineData(PersonnelActionEffect.Suspend)]
    public async Task Leaving_empties_a_seat_that_is_not_on_the_file(PersonnelActionEffect effect)
    {
        var c = NewCtx();
        var seat = AddSeat(c, occupant: UserOne);
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, effect, e.Id, effect == PersonnelActionEffect.Transfer ? new PersonnelActionPayload(OrgUnitId: UnitB) : new PersonnelActionPayload());

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Null((await c.Db.Positions.FirstAsync(x => x.Id == seat)).CurrentOccupantUserId);
    }

    [Fact]
    public async Task A_transfer_inside_the_unit_keeps_the_seat_and_puts_it_on_the_file()
    {
        var c = NewCtx();
        var seat = AddSeat(c, occupant: UserOne);
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitA, JobTitle: "مسمى جديد"));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Equal(seat, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).PositionId);
        Assert.Equal(UserOne, (await c.Db.Positions.FirstAsync(x => x.Id == seat)).CurrentOccupantUserId);

        // The place of work alone may change too; nothing at all may not.
        var site = new Site { Name = "معبر تجريبي", Code = "S1" };
        c.Db.Sites.Add(site);
        await c.Db.SaveChangesAsync();
        var move = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitA, SiteId: site.Id));
        await DecideAsync(c, move, WorkflowStatus.Completed);
        Assert.Equal(site.Id, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).SiteId);
        var nothing = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Transfer], e.Id,
            new DateOnly(2026, 11, 1), "سبب", new PersonnelActionPayload(OrgUnitId: UnitA, PositionId: seat, SiteId: site.Id)));
        Assert.Equal("الموظف في هذه الوحدة أصلاً", nothing.Error);
    }

    [Fact]
    public async Task An_action_reads_as_names_before_and_after_not_as_what_was_stored()
    {
        var c = NewCtx();
        var site = new Site { Name = "معبر تجريبي", Code = "S1" };
        c.Db.Sites.Add(site);
        await c.Db.SaveChangesAsync();
        var e = AddEmployee(c.Db);

        var second = await DraftAsync(c, PersonnelActionEffect.Second, e.Id, new PersonnelActionPayload(SiteId: site.Id, ToDate: new(2026, 12, 31)));
        ActionDetailDto[] expected = [new("site", null, "معبر تجريبي"), new("toDate", null, "2026-12-31")];
        Assert.Equal(expected, (await Actions(c).GetAsync(second)).Value!.Details);   // as asked for
        await DecideAsync(c, second, WorkflowStatus.Completed);
        Assert.Equal(expected, (await Actions(c).GetAsync(second)).Value!.Details);   // and as done

        var transfer = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB));
        await DecideAsync(c, transfer, WorkflowStatus.Completed);
        Assert.Equal([new ActionDetailDto("orgUnit", "دائرة أ", "دائرة ب")], (await Actions(c).GetAsync(transfer)).Value!.Details);

        var end = await DraftAsync(c, PersonnelActionEffect.EndService, e.Id, new PersonnelActionPayload());
        await DecideAsync(c, end, WorkflowStatus.Completed);
        Assert.Contains(new ActionDetailDto("status", "Active", "Terminated"), (await Actions(c).GetAsync(end)).Value!.Details!);
    }

    [Fact]
    public async Task A_seat_outside_the_target_unit_is_refused()
    {
        var c = NewCtx();
        var seat = AddSeat(c); // in UnitA
        var e = AddEmployee(c.Db);

        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Transfer], e.Id,
            new DateOnly(2026, 11, 1), "سبب تجريبي", new PersonnelActionPayload(OrgUnitId: UnitB, PositionId: seat)));

        Assert.Equal("المقعد الوظيفي ليس من الوحدة المختارة", r.Error);
    }

    [Fact]
    public async Task Approved_suspension_empties_the_seat_so_requests_climb()
    {
        var c = NewCtx();
        var seat = AddSeat(c, occupant: UserOne);
        var e = AddEmployee(c.Db);
        e.PositionId = seat;
        await c.Db.SaveChangesAsync();
        var id = await DraftAsync(c, PersonnelActionEffect.Suspend, e.Id, new PersonnelActionPayload());

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Null((await c.Db.Positions.FirstAsync(x => x.Id == seat)).CurrentOccupantUserId);
        Assert.Equal(seat, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).PositionId); // still his post on file
    }

    [Fact]
    public async Task Approved_promotion_changes_the_grade()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Promote, e.Id, new PersonnelActionPayload(GradeId: c.Grade2));

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Equal(c.Grade2, (await c.Db.EmployeeProfiles.SingleAsync(p => p.EmployeeId == e.Id)).GradeId);
    }

    [Fact]
    public async Task Approved_suspension_disables_the_login()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Suspend, e.Id, new PersonnelActionPayload());

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Equal(EmployeeStatus.Suspended, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).Status);
        Assert.False((await c.Db.Users.FirstAsync(u => u.Id == UserOne)).IsActive);
    }

    [Fact]
    public async Task Rejection_needs_a_reason_and_changes_nothing_on_the_employee()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB));

        await Assert.ThrowsAsync<DomainException>(() => DecideAsync(c, id, WorkflowStatus.Rejected, "  "));
        var c2 = NewCtx();
        var e2 = AddEmployee(c2.Db);
        var id2 = await DraftAsync(c2, PersonnelActionEffect.Transfer, e2.Id, new PersonnelActionPayload(OrgUnitId: UnitB));
        await DecideAsync(c2, id2, WorkflowStatus.Rejected, "غير مبرر");

        var action = await c2.Db.PersonnelActions.FirstAsync(a => a.Id == id2);
        Assert.Equal(PersonnelActionStatus.Rejected, action.Status);
        Assert.Null(action.Number);
        Assert.Equal(UnitA, (await c2.Db.Employees.FirstAsync(x => x.Id == e2.Id)).OrgUnitId);
    }

    [Fact]
    public async Task Returned_action_can_be_edited_again()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB));
        await DecideAsync(c, id, WorkflowStatus.ChangesRequested, "أضف المقعد");

        var action = await c.Db.PersonnelActions.AsNoTracking().FirstAsync(a => a.Id == id);
        Assert.Equal(PersonnelActionStatus.Returned, action.Status);
        var edit = await Actions(c).UpdateAsync(id, new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Transfer], e.Id,
            new DateOnly(2026, 11, 1), "سبب معدل", new PersonnelActionPayload(OrgUnitId: UnitB), Convert.ToBase64String(action.RowVersion)));
        Assert.True(edit.Succeeded, edit.Error);
    }

    [Fact]
    public async Task Intermediate_level_changes_nothing()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.Transfer, e.Id, new PersonnelActionPayload(OrgUnitId: UnitB));

        await DecideAsync(c, id, WorkflowStatus.Running);

        Assert.Equal(PersonnelActionStatus.Submitted, (await c.Db.PersonnelActions.FirstAsync(a => a.Id == id)).Status);
        Assert.Equal(UnitA, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).OrgUnitId);
    }

    // ---- end of service and clearance ----

    [Fact]
    public async Task End_of_service_opens_a_clearance_and_the_login_is_disabled_only_when_it_is_issued()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.EndService, e.Id, new PersonnelActionPayload());

        await DecideAsync(c, id, WorkflowStatus.Completed);

        Assert.Equal(EmployeeStatus.Terminated, (await c.Db.Employees.FirstAsync(x => x.Id == e.Id)).Status);
        Assert.True((await c.Db.Users.FirstAsync(u => u.Id == UserOne)).IsActive);

        var svc = new ClearanceService(c.Db, new FakeScope(true), new TestCurrentUser(), new NoopAuditWriter());
        var clearance = Assert.Single(await svc.ListAsync(null));
        Assert.Matches(@"^CLR-\d{4}-001$", clearance.Number);
        Assert.Equal(4, clearance.Items.Count);

        ClearanceDto? last = null;
        foreach (var item in clearance.Items)
        {
            Assert.Equal("Open", (await svc.GetAsync(clearance.Id)).Value!.Status);
            var r = await svc.ClearItemAsync(clearance.Id, item.Id, new ClearItemRequest("تمت التسوية"));
            Assert.True(r.Succeeded, r.Error);
            last = r.Value;
        }

        Assert.Equal("Issued", last!.Status);
        Assert.False((await c.Db.Users.FirstAsync(u => u.Id == UserOne)).IsActive);
    }

    [Fact]
    public async Task An_issued_clearance_cannot_be_cleared_again()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.EndService, e.Id, new PersonnelActionPayload());
        await DecideAsync(c, id, WorkflowStatus.Completed);
        var svc = new ClearanceService(c.Db, new FakeScope(true), new TestCurrentUser(), new NoopAuditWriter());
        var clearance = (await svc.ListAsync(null)).Single();
        Assert.Equal("لا تُطبع براءة الذمة قبل صدورها", (await svc.PrintAsync(clearance.Id)).Error);
        foreach (var item in clearance.Items) await svc.ClearItemAsync(clearance.Id, item.Id, new ClearItemRequest(null));

        var paper = (await svc.PrintAsync(clearance.Id)).Value!;
        Assert.Equal(($"{clearance.Number}.pdf", "%PDF"), (paper.FileName, System.Text.Encoding.ASCII.GetString(paper.Content, 0, 4)));
        Assert.False((await new ClearanceService(c.Db, new FakeScope(false, 999), new TestCurrentUser(), new NoopAuditWriter()).PrintAsync(clearance.Id)).Succeeded);

        var again = await svc.ClearItemAsync(clearance.Id, clearance.Items[0].Id, new ClearItemRequest(null));

        Assert.False(again.Succeeded);
    }

    [Fact]
    public async Task Terminated_employee_takes_no_further_actions()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await DraftAsync(c, PersonnelActionEffect.EndService, e.Id, new PersonnelActionPayload());
        await DecideAsync(c, id, WorkflowStatus.Completed);

        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Penalty], e.Id,
            new DateOnly(2026, 11, 2), "سبب", new PersonnelActionPayload()));

        Assert.False(r.Succeeded);
    }

    // ---- settings ----

    [Fact]
    public async Task Lookups_accept_only_known_lists_and_unique_codes()
    {
        var c = NewCtx();
        var svc = new LookupService(c.Db, new NoopAuditWriter());

        Assert.False((await svc.CreateAsync(new SaveLookupRequest("salary_rule", "X", "س", null))).Succeeded);
        Assert.False((await svc.CreateAsync(new SaveLookupRequest(LookupCategories.Grade, "G1", "مكرر", null))).Succeeded);
        Assert.True((await svc.CreateAsync(new SaveLookupRequest(LookupCategories.Grade, "G3", "الثالثة", null))).Succeeded);
    }

    [Fact]
    public async Task Action_type_effect_is_frozen_once_used()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        await DraftAsync(c, PersonnelActionEffect.Penalty, e.Id, new PersonnelActionPayload());
        var type = await c.Db.PersonnelActionTypes.AsNoTracking().FirstAsync(t => t.Id == c.Types[PersonnelActionEffect.Penalty]);

        var r = await new ActionTypeService(c.Db, new NoopAuditWriter()).UpdateAsync(type.Id,
            new SaveActionTypeRequest(type.Code, type.Name, "Transfer", type.WorkflowDefinitionId, true, Convert.ToBase64String(type.RowVersion)));

        Assert.False(r.Succeeded);
    }

    // ---- endpoints ----

    private static readonly Type[] Controllers =
    [
        typeof(LookupsController), typeof(ApprovalsController), typeof(HrActionTypesController),
        typeof(HrEmployeeFileController), typeof(HrPersonnelActionsController), typeof(HrClearancesController),
    ];

    [Fact]
    public void Every_new_endpoint_declares_a_known_permission()
    {
        foreach (var controller in Controllers)
        foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var attr = action.GetCustomAttribute<HasPermissionAttribute>();
            Assert.True(attr is not null, $"{controller.Name}.{action.Name} has no permission");
            var code = attr!.Policy![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, PermissionCatalog.AllCodes);
        }
    }

    [Fact]
    public void Write_endpoints_are_not_guarded_by_a_view_permission_except_reveal()
    {
        foreach (var controller in Controllers)
        foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var verb = action.GetCustomAttributes<HttpMethodAttribute>().FirstOrDefault()?.HttpMethods.Single();
            if (verb is null or "GET" || action.Name is "Reveal" or "Print") continue;   // reads that leave a record
            Assert.False(action.GetCustomAttribute<HasPermissionAttribute>()!.Policy!.EndsWith(".View"),
                $"{controller.Name}.{action.Name} ({verb}) is guarded only by a View permission");
        }
    }

    [Fact]
    public void Managers_do_not_get_the_reveal_permission_by_default()
    {
        var manager = PermissionCatalog.RoleDefaults.Single(r => r.Name == "Manager");
        Assert.False(manager.Pick(new Permission { Resource = "HrSensitive", Action = PermissionAction.View }));
    }

    [Fact]
    public void Action_json_columns_are_unbounded_on_sql_server()
    {
        // Regression: the 256-char string convention truncated payload_json on the first hire.
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=.;Database=model-only;Trusted_Connection=True").Options);
        var entity = db.Model.FindEntityType(typeof(PersonnelAction))!;
        foreach (var name in new[] { nameof(PersonnelAction.PayloadJson), nameof(PersonnelAction.BeforeJson), nameof(PersonnelAction.AfterJson) })
            Assert.Equal("nvarchar(max)", entity.FindProperty(name)!.GetColumnType());
    }

    // ---- acting on a vacant seat (تكليف) ----

    private static DateOnly Today => HrCommon.TodayLocal();

    private static Task<Result<PersonnelActionDto>> ActAsync(Ctx c, long? employee, long? seat, DateOnly from, DateOnly? to = null) =>
        Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[PersonnelActionEffect.Act], employee, from, "سبب تجريبي",
            new PersonnelActionPayload(OrgUnitId: UnitA, PositionId: seat, ToDate: to)));

    private static async Task ActingAsync(Ctx c, long employee, long seat, DateOnly from, DateOnly? to = null)
    {
        var r = await ActAsync(c, employee, seat, from, to);
        Assert.True(r.Succeeded, r.Error);
        await DecideAsync(c, r.Value!.Id, WorkflowStatus.Completed);
    }

    // ================= effective date =================

    private static async Task<long> ApprovedAsync(Ctx c, PersonnelActionEffect effect, long? employee, DateOnly on, PersonnelActionPayload payload)
    {
        var r = await Actions(c).CreateAsync(new SavePersonnelActionRequest(c.Types[effect], employee, on, "سبب تجريبي", payload));
        Assert.True(r.Succeeded, r.Error);
        await DecideAsync(c, r.Value!.Id, WorkflowStatus.Completed);
        return r.Value.Id;
    }

    private static Task<PersonnelAction> ActionAsync(Ctx c, long id) => c.Db.PersonnelActions.AsNoTracking().FirstAsync(a => a.Id == id);

    private static async Task<int> RunDueAsync(Ctx c, DateOnly day)
    {
        var due = await DueActions.ListAsync(c.Db, day, default);
        foreach (var id in due)
        {
            c.Db.ChangeTracker.Clear();
            await DueActions.RunAsync(c.Db, new PersonnelActionEffectHandler(c.Db, new NumberingService(c.Db, new NoopAuditWriter()), new NoopAuditWriter()),
                new NoopAuditWriter(), id, default);
        }
        c.Db.ChangeTracker.Clear();
        return due.Count;
    }

    [Fact]
    public async Task An_approved_action_waits_for_its_effective_date()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var on = Today.AddDays(10);
        var id = await ApprovedAsync(c, PersonnelActionEffect.Transfer, e.Id, on, new PersonnelActionPayload(OrgUnitId: UnitB));

        var waiting = await ActionAsync(c, id);
        Assert.Equal((PersonnelActionStatus.Approved, null, null), (waiting.Status, waiting.Number, waiting.ExecutedAt));
        Assert.Equal(UnitA, (await c.Db.Employees.AsNoTracking().SingleAsync()).OrgUnitId);
        var effect = new PersonnelActionEffectHandler(c.Db, new NumberingService(c.Db, new NoopAuditWriter()), new NoopAuditWriter());
        Assert.Contains($"{on:yyyy-MM-dd}", await effect.ResultNoteAsync(new ApprovalRequest { SourceId = id }, default));

        Assert.Equal(0, await RunDueAsync(c, on.AddDays(-1)));
        Assert.Equal(1, await RunDueAsync(c, on));
        var done = await ActionAsync(c, id);
        Assert.Equal((PersonnelActionStatus.Executed, true), (done.Status, done.Number!.StartsWith("HR-MV-")));
        Assert.Equal(UnitB, (await c.Db.Employees.AsNoTracking().SingleAsync()).OrgUnitId);
        Assert.Equal(0, await RunDueAsync(c, on.AddDays(1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    public async Task An_action_effective_today_or_before_takes_effect_on_approval(int days)
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await ApprovedAsync(c, PersonnelActionEffect.Transfer, e.Id, Today.AddDays(days), new PersonnelActionPayload(OrgUnitId: UnitB));
        Assert.Equal(PersonnelActionStatus.Executed, (await ActionAsync(c, id)).Status);
        Assert.Equal(UnitB, (await c.Db.Employees.AsNoTracking().SingleAsync()).OrgUnitId);
    }

    // Two hires for one seat: the first takes it, the second stays with the reason and goes through once the seat is free.
    [Fact]
    public async Task One_that_cannot_take_effect_keeps_waiting_with_its_reason_and_the_rest_go_on()
    {
        var c = NewCtx();
        var seat = new Position { OrgUnitId = UnitB, Title = "مقعد تجريبي", IsActive = true };
        c.Db.Positions.Add(seat);
        c.Db.SaveChanges();
        var on = Today.AddDays(5);
        PersonnelActionPayload Hire(string number) => new(number, $"موظف {number}", null, "Contract", UnitB, seat.Id, "مدقق", SiteId: Hq);
        var first = await ApprovedAsync(c, PersonnelActionEffect.Hire, null, on, Hire("T-0401"));
        var second = await ApprovedAsync(c, PersonnelActionEffect.Hire, null, on, Hire("T-0402"));
        var third = await ApprovedAsync(c, PersonnelActionEffect.Hire, null, on, Hire("T-0403") with { PositionId = null });
        var request = await c.Db.ApprovalRequests.FirstAsync(r => r.SourceId == second);
        request.RequesterUserId = UserOne;
        (await c.Db.PersonnelActions.FirstAsync(a => a.Id == second)).ApprovalRequestId = request.Id;
        c.Db.SaveChanges();

        await RunDueAsync(c, on);
        await RunDueAsync(c, on);   // tried again: HR is not told twice

        Assert.Equal(PersonnelActionStatus.Executed, (await ActionAsync(c, first)).Status);
        Assert.Equal(PersonnelActionStatus.Executed, (await ActionAsync(c, third)).Status);
        var stuck = await ActionAsync(c, second);
        Assert.Equal((PersonnelActionStatus.Approved, null), (stuck.Status, stuck.Number));
        Assert.DoesNotContain("أعد الحركة", stuck.ExecutionError);
        Assert.False(await c.Db.Employees.AnyAsync(e => e.EmployeeNumber == "T-0402"));
        Assert.Single(await c.Db.Notifications.Where(n => n.RecipientUserId == UserOne && n.Title.StartsWith("لم تُنفَّذ")).ToListAsync());

        (await c.Db.Employees.FirstAsync(e => e.EmployeeNumber == "T-0401")).PositionId = null;
        c.Db.SaveChanges();
        await RunDueAsync(c, on.AddDays(1));
        var done = await ActionAsync(c, second);
        Assert.Equal((PersonnelActionStatus.Executed, null), (done.Status, done.ExecutionError));
        Assert.Contains(await c.Db.Notifications.ToListAsync(), n => n.Title.Contains(done.Number!));
    }

    [Fact]
    public async Task Nothing_takes_effect_on_somebody_who_has_left_meanwhile()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await ApprovedAsync(c, PersonnelActionEffect.Promote, e.Id, Today.AddDays(5), new PersonnelActionPayload(GradeId: c.Grade2));
        (await c.Db.Employees.SingleAsync()).Status = EmployeeStatus.Terminated;
        c.Db.SaveChanges();
        await RunDueAsync(c, Today.AddDays(5));
        Assert.Contains("منتهية", (await ActionAsync(c, id)).ExecutionError);
    }

    [Fact]
    public async Task A_waiting_action_is_cancelled_by_its_sender_or_the_administrator_with_a_reason()
    {
        var c = NewCtx();
        var e = AddEmployee(c.Db);
        var id = await ApprovedAsync(c, PersonnelActionEffect.Transfer, e.Id, Today.AddDays(5), new PersonnelActionPayload(OrgUnitId: UnitB));
        var request = await c.Db.ApprovalRequests.FirstAsync(r => r.SourceId == id);
        request.RequesterUserId = UserOne;
        (await c.Db.PersonnelActions.FirstAsync(a => a.Id == id)).ApprovalRequestId = request.Id;
        c.Db.SaveChanges();

        PersonnelActionService As(long user) => new(c.Db, new FakeScope(false, UnitA), new NoopAuditWriter(), new StubApprovals(), new MutableCurrentUser { UserId = user });
        Assert.False((await As(UserOne + 1).CancelAsync(id, "سبب")).Succeeded);
        Assert.False((await As(UserOne).CancelAsync(id, " ")).Succeeded);
        var cancelled = await As(UserOne).CancelAsync(id, "عدل الموظف عن النقل");
        Assert.True(cancelled.Succeeded, cancelled.Error);
        Assert.Equal("Cancelled", cancelled.Value!.Status);
        Assert.Equal(0, await RunDueAsync(c, Today.AddDays(5)));
        Assert.Equal(UnitA, (await c.Db.Employees.AsNoTracking().SingleAsync()).OrgUnitId);
    }

    private static async Task<long?> ActingOnAsync(Ctx c, long seat, DateOnly? day = null)
    {
        await RunDueAsync(c, day ?? Today);   // an appointment approved ahead of its date
        await ActingAppointments.ApplyAsync(c.Db, new NoopAuditWriter(), day ?? Today, default);
        return await c.Db.Positions.Where(p => p.Id == seat).Select(p => p.ActingUserId).SingleAsync();
    }

    [Fact]
    public async Task Acting_gives_the_vacant_seat_to_the_employee_who_keeps_their_own()
    {
        var c = NewCtx();
        long own = AddSeat(c, occupant: UserOne), vacant = AddSeat(c);
        var e = AddEmployee(c.Db);
        e.PositionId = own;
        await c.Db.SaveChangesAsync();

        await ActingAsync(c, e.Id, vacant, Today);

        var seats = await c.Db.Positions.AsNoTracking().ToDictionaryAsync(p => p.Id);
        Assert.Equal((UserOne, null), (seats[own].CurrentOccupantUserId, seats[own].ActingUserId));
        Assert.Equal((null, UserOne), (seats[vacant].CurrentOccupantUserId, seats[vacant].ActingUserId));
        Assert.Equal(own, e.PositionId);
        var told = Assert.Single(await c.Db.Notifications.Where(n => n.EntityType == "ActingAppointment").ToListAsync());
        Assert.Equal(UserOne, told.RecipientUserId);
    }

    [Fact]
    public async Task Acting_begins_and_ends_on_its_own_dates()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        var e = AddEmployee(c.Db);

        await ActingAsync(c, e.Id, seat, Today.AddDays(3), Today.AddDays(5));

        Assert.Null(await ActingOnAsync(c, seat));
        Assert.Equal(UserOne, await ActingOnAsync(c, seat, Today.AddDays(3)));
        Assert.Equal(UserOne, await ActingOnAsync(c, seat, Today.AddDays(5)));   // the last day counts
        Assert.Null(await ActingOnAsync(c, seat, Today.AddDays(6)));
        Assert.Equal(["كُلِّفت بأعمال مقعد شاغر", "انتهى تكليفك"],
            await c.Db.Notifications.OrderBy(n => n.Id).Select(n => n.Title).ToListAsync());
    }

    [Fact]
    public async Task Open_ended_acting_is_ended_by_another_action_on_the_seat()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        var e = AddEmployee(c.Db);
        await ActingAsync(c, e.Id, seat, Today.AddDays(-30));
        Assert.Equal(UserOne, await ActingOnAsync(c, seat, Today.AddYears(1)));

        await ActingAsync(c, e.Id, seat, Today, Today.AddDays(1));

        Assert.Equal(UserOne, await ActingOnAsync(c, seat));
        Assert.Null(await ActingOnAsync(c, seat, Today.AddDays(2)));
    }

    [Fact]
    public async Task Appointing_somebody_ends_the_acting_for_good()
    {
        var c = NewCtx();
        c.Db.Users.Add(new User { Id = 101, FullName = "مستخدم ثان", Email = "two@test.invalid", OrgUnitId = UnitA });
        var seat = AddSeat(c);
        await ActingAsync(c, AddEmployee(c.Db).Id, seat, Today);
        var other = AddEmployee(c.Db, "T-0002", UnitB, 101);

        var transfer = await DraftAsync(c, PersonnelActionEffect.Transfer, other.Id, new PersonnelActionPayload(OrgUnitId: UnitA, PositionId: seat));
        await DecideAsync(c, transfer, WorkflowStatus.Completed);
        Assert.Null(await ActingOnAsync(c, seat));

        var away = await DraftAsync(c, PersonnelActionEffect.Transfer, other.Id, new PersonnelActionPayload(OrgUnitId: UnitB));
        await DecideAsync(c, away, WorkflowStatus.Completed);
        Assert.Null(await c.Db.Positions.Where(p => p.Id == seat).Select(p => p.CurrentOccupantUserId).SingleAsync());
        Assert.Null(await ActingOnAsync(c, seat));
    }

    [Fact]
    public async Task An_appointee_without_an_account_ends_the_acting_too()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        await ActingAsync(c, AddEmployee(c.Db).Id, seat, Today);

        var hire = await DraftAsync(c, PersonnelActionEffect.Hire, null,
            new PersonnelActionPayload("T-0300", "موظف جديد", null, "Civil", UnitA, seat, "مدقق", SiteId: Hq));
        await DecideAsync(c, hire, WorkflowStatus.Completed);

        Assert.Null(await c.Db.Positions.Where(p => p.Id == seat).Select(p => p.ActingUserId).SingleAsync());
    }

    [Fact]
    public async Task Whoever_is_suspended_stops_acting()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        var e = AddEmployee(c.Db);
        await ActingAsync(c, e.Id, seat, Today);

        await DecideAsync(c, await DraftAsync(c, PersonnelActionEffect.Suspend, e.Id, new PersonnelActionPayload()), WorkflowStatus.Completed);

        Assert.Null(await ActingOnAsync(c, seat));
    }

    [Fact]
    public async Task Acting_is_refused_where_nobody_could_do_the_seats_work()
    {
        var c = NewCtx();
        long taken = AddSeat(c, occupant: 999), off = AddSeat(c), free = AddSeat(c);
        (await c.Db.Positions.SingleAsync(p => p.Id == off)).IsActive = false;
        await c.Db.SaveChangesAsync();
        var e = AddEmployee(c.Db);
        var noAccount = AddEmployee(c.Db, "T-0002", user: null);

        Assert.Contains("مشغول", (await ActAsync(c, e.Id, taken, Today)).Error);
        Assert.Contains("غير مفعّل", (await ActAsync(c, e.Id, off, Today)).Error);
        Assert.Contains("بلا حساب", (await ActAsync(c, noAccount.Id, free, Today)).Error);
        Assert.Contains("قبل تاريخ النفاذ", (await ActAsync(c, e.Id, free, Today, Today.AddDays(-1))).Error);
        Assert.Contains("مطلوب", (await ActAsync(c, e.Id, null, Today)).Error);
    }

    [Fact]
    public async Task Acting_on_a_seat_filled_while_it_waited_for_approval_is_not_executed()
    {
        var c = NewCtx();
        var seat = AddSeat(c);
        var draft = await ActAsync(c, AddEmployee(c.Db).Id, seat, Today);
        (await c.Db.Positions.SingleAsync(p => p.Id == seat)).CurrentOccupantUserId = 999;
        await c.Db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<DomainException>(() => DecideAsync(c, draft.Value!.Id, WorkflowStatus.Completed));

        Assert.Contains("مشغول", ex.Message);
    }

    [Fact]
    public async Task Inbox_lists_only_pending_approval_tasks_with_request_details()
    {
        var c = NewCtx();
        var pending = new ApprovalRequest { Number = "REQ-T-1", RequestType = "hr.action", SourceModule = "HR", SourceId = 7, Title = "تعيين: موظف", RequesterUserId = UserOne };
        var decided = new ApprovalRequest { Number = "REQ-T-2", RequestType = "hr.action", SourceModule = "HR", SourceId = 8, Title = "نقل", Status = ApprovalRequestStatus.Approved };
        c.Db.ApprovalRequests.AddRange(pending, decided);
        await c.Db.SaveChangesAsync();

        var due = DateTime.UtcNow.AddHours(4);
        var workflow = WorklistOnlyWorkflow.Create(
            new WorklistItem(11, 1, "ApprovalRequest", pending.Id, "مسار", "اعتماد", "Pending", due, false, "131"),
            new WorklistItem(12, 2, "ApprovalRequest", decided.Id, "مسار", "اعتماد", "Pending", due, false, "131"),
            new WorklistItem(13, 3, "InternalMail", pending.Id, "بريد", "مراجعة", "Pending", due, false, "1"));
        var service = new ApprovalService(c.Db, workflow, new NumberingService(c.Db, new NoopAuditWriter()),
            new TestCurrentUser(), new NoopAuditWriter(), []);

        var inbox = await service.InboxAsync();

        var item = Assert.Single(inbox);
        Assert.Equal(11, item.TaskId);
        Assert.Equal("REQ-T-1", item.Number);
        Assert.Equal("مستخدم تجريبي", item.RequesterName);
        Assert.Equal("131", item.AllowedActions);
    }
}
