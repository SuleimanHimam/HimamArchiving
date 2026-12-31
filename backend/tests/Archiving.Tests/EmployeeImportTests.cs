using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Hr;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Security.Crypto;
using Archiving.Infrastructure.Services;
using Archiving.Infrastructure.Services.Core;
using Archiving.Infrastructure.Services.Hr;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Archiving.Tests;

/// <summary>Bringing the staff in from the Excel template. All data is generated.</summary>
public class EmployeeImportTests
{
    private const long Hq = 1, Works = 10, Repairs = 11, Supplies = 20, SuppliesRepairs = 21, HeadSeat = 500, Login = 100;

    private static readonly string[] Headings =
    [
        "رقم الموظف *", "الاسم الرباعي بالعربية *", "الاسم بالإنجليزية", "الجنس *", "تاريخ الميلاد", "رقم الهوية *", "رقم الجوال", "نوع التعيين *",
        "الفئة", "الدرجة", "المسمى الوظيفي *", "الوحدة التنظيمية *", "المنصب الإشرافي (إن وجد)", "مكان العمل *", "تاريخ التعيين *",
        "اسم المستخدم في Active Directory", "رصيد الإجازة السنوية الافتتاحي (أيام)", "تاريخ القطع للرصيد",
    ];

    private sealed class Scope(bool admin, params long[] units) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(admin || code != "HrLeave.Create");
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(units.FirstOrDefault());
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>(units);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    private sealed class FakeKms : IKeyManagementService
    {
        public string ActiveKekId => "k";
        public Task<DataKey> GenerateDataKeyAsync(CancellationToken ct = default)
        {
            var dek = RandomNumberGenerator.GetBytes(32);
            return Task.FromResult(new DataKey(dek, dek.ToArray(), "k"));
        }
        public Task<byte[]> UnwrapAsync(string kekId, byte[] wrapped, CancellationToken ct = default) => Task.FromResult(wrapped.ToArray());
        public Task<(byte[] Wrapped, string KekId)> RewrapAsync(string kekId, byte[] wrapped, CancellationToken ct = default) => Task.FromResult((wrapped, kekId));
        public Task<string> CreateKekVersionAsync(CancellationToken ct = default) => Task.FromResult("k");
        public Task<KmsHealth> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new KmsHealth(true, "fake", "k", 1, null));
    }

    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(new TestCurrentUser())).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Works, InstitutionId = 1, Name = "دائرة الأشغال" },
            new OrgUnit { Id = Repairs, InstitutionId = 1, ParentId = Works, Name = "قسم الصيانة" },
            new OrgUnit { Id = Supplies, InstitutionId = 1, Name = "دائرة اللوازم" },
            new OrgUnit { Id = SuppliesRepairs, InstitutionId = 1, ParentId = Supplies, Name = "قسم الصيانة" });
        db.Positions.Add(new Position { Id = HeadSeat, OrgUnitId = Works, Title = "مدير دائرة الأشغال" });
        db.Users.Add(new User { Id = Login, FullName = "حساب تجريبي", Email = "worker.one@test.invalid" });
        db.Sites.Add(new Site { Id = Hq, Code = "HQ", Name = "المقر الرئيسي" });
        db.Lookups.AddRange(
            new Lookup { Category = LookupCategories.AppointmentType, Code = "P", Name = "مثبت" },
            new Lookup { Category = LookupCategories.Grade, Code = "G3", Name = "الثالثة" });
        db.LeaveTypes.Add(new LeaveType { Id = 900, Code = "ANNUAL", Name = "سنوية", Kind = LeaveKind.Leave, Unit = LeaveUnit.Days });
        db.SaveChanges();
        return db;
    }

    private static EmployeeImportService Service(AppDbContext db, IAccessScope? scope = null)
    {
        scope ??= new Scope(true);
        var audit = new NoopAuditWriter();
        return new EmployeeImportService(db, new EmployeeService(db, audit, scope),
            new EmployeeFileService(db, scope, audit, new SensitiveDataProtector(new FakeKms()), new TestCurrentUser()),
            new LeaveService(db, scope, new TestCurrentUser(), audit, null!), scope, audit, NullLogger<EmployeeImportService>.Instance,
            new UserAdminService(db, new FakePasswordHasher(), audit, scope, new TestCurrentUser()), new TestCurrentUser());
    }

    private static async Task<EmployeeImportResult> ImportAsync(AppDbContext db, bool dryRun, object?[][] rows, IAccessScope? scope = null,
        bool accounts = false)
    {
        using var file = new MemoryStream(Workbook(rows));
        var r = await Service(db, scope).ImportAsync(file, new EmployeeImportOptions(900, null, dryRun, accounts));
        Assert.True(r.Succeeded, r.Error);
        return r.Value!;
    }

    // ---- accounts (authority meeting 28/12): the employee number signs in, with a random one-time password ----

    [Fact]
    public async Task Accounts_are_made_for_new_staff_with_one_time_passwords_on_slips()
    {
        var db = NewDb();
        db.Roles.Add(new Role { Id = 7, Name = "Employee" });
        db.SaveChanges();

        var check = await ImportAsync(db, dryRun: true, [Row("T-1", "400000001"), Row("T-2", "400000002")], accounts: true);
        Assert.Equal((2, null), (check.Accounts, check.CredentialsPdf));
        Assert.Empty(db.Users.Where(u => u.AccountNumber != null));

        var done = await ImportAsync(db, dryRun: false, [Row("T-1", "400000001"), Row("T-2", "400000002")], accounts: true);

        Assert.Equal(2, done.Accounts);
        Assert.StartsWith("JVBER", done.CredentialsPdf);   // a PDF
        var made = db.Users.Where(u => u.AccountNumber != null).OrderBy(u => u.AccountNumber).ToList();
        Assert.Equal(["T-1", "T-2"], made.Select(u => u.AccountNumber));
        Assert.All(made, u =>
        {
            Assert.True(u.MustChangePassword);
            Assert.NotNull(u.TemporaryPasswordExpiresAt);
            Assert.Equal(string.Empty, u.Email);
            Assert.Contains(db.UserRoles, ur => ur.UserId == u.Id && ur.RoleId == 7);
        });
        Assert.All(db.Employees.ToList(), e => Assert.Contains(made, u => u.Id == e.UserId));
        // Two different passwords, neither kept in clear.
        Assert.NotEqual(made[0].PasswordHash, made[1].PasswordHash);

        // Uploading again makes nobody a second account.
        var again = await ImportAsync(db, dryRun: false, [Row("T-1", "400000001"), Row("T-2", "400000002")], accounts: true);
        Assert.Equal((0, null), (again.Accounts, again.CredentialsPdf));
    }

    [Fact]
    public async Task An_existing_account_with_the_number_is_linked_not_duplicated_and_a_disabled_one_is_reported()
    {
        var db = NewDb();
        db.Roles.Add(new Role { Id = 7, Name = "Employee" });
        db.Users.Add(new User { Id = 50, FullName = "حساب سابق", AccountNumber = "T-1", IsActive = true });
        db.Users.Add(new User { Id = 51, FullName = "حساب معطل", AccountNumber = "T-2", IsActive = false });
        db.SaveChanges();

        var r = await ImportAsync(db, dryRun: false, [Row("T-1", "400000001"), Row("T-2", "400000002")], accounts: true);

        Assert.Equal(0, r.Accounts);
        Assert.Equal(50, db.Employees.Single(e => e.EmployeeNumber == "T-1").UserId);
        Assert.Contains(r.Issues, i => i.IsError && i.EmployeeNumber == "T-2" && i.Message.Contains("معطّل"));
    }

    [Fact]
    public async Task Making_accounts_needs_the_right_to_add_users_and_military_is_refused()
    {
        var db = NewDb();
        using var file = new MemoryStream(Workbook([Row("T-1", "400000001")]));
        var refused = await Service(db, new NoUsersScope()).ImportAsync(file, new EmployeeImportOptions(900, null, true, CreateAccounts: true));
        Assert.Contains("صلاحية إضافة المستخدمين", refused.Error);

        var military = await ImportAsync(db, dryRun: true, [Row("T-1", "400000001", ("نوع التعيين", "عسكري"))]);
        Assert.Contains(military.Issues, i => i.IsError && i.Message.Contains("غير معروف"));
    }

    private sealed class NoUsersScope : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(!code.StartsWith("Users."));
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult<long?>(null);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    /// <summary>A row in the order of <see cref="Headings"/>, changed where a test needs it.</summary>
    private static object?[] Row(string number, string nationalId, params (string Heading, object? Value)[] changes)
    {
        object?[] row =
        [
            number, $"موظف {number}", null, "ذكر", "01/02/1990", nationalId, "0590000000", "مثبّت", null, null, "مساعد إداري", "دائرة الاشغال", null,
            "المقر الرئيسى", "01/03/2015", null, null, null,
        ];
        foreach (var (heading, value) in changes) row[Array.FindIndex(Headings, h => h.StartsWith(heading, StringComparison.Ordinal))] = value;
        return row;
    }

    [Fact]
    public async Task A_row_brings_in_the_employee_their_file_seat_account_and_opening_balance()
    {
        var db = NewDb();
        object?[][] rows =
        [
            Row("T-1", "400000001", ("المنصب", "مدير دائرة"), ("اسم المستخدم", @"HIMAM\Worker.One"), ("الدرجة", "الثالثه"),
                ("رصيد الإجازة السنوية", 12.5m), ("تاريخ القطع", "31/12/2026"), ("تاريخ التعيين", 42064)),   // a date as Excel holds it: 1/3/2015
        ];

        var checkedOnly = await ImportAsync(db, dryRun: true, rows);
        Assert.Equal((1, 0), (checkedOnly.Added, checkedOnly.Failed));
        Assert.Empty(db.Employees);

        var r = await ImportAsync(db, dryRun: false, rows);
        Assert.Equal((1, 0), (r.Added, r.Failed));
        Assert.Empty(r.Issues);
        var e = await db.Employees.SingleAsync();
        Assert.Equal(("T-1", EmployeeCategory.Civil, Works, (long?)HeadSeat, (long?)Hq, (long?)Login),
            (e.EmployeeNumber, e.Category, e.OrgUnitId, e.PositionId, e.SiteId, e.UserId));
        Assert.Equal(new DateOnly(2015, 3, 1), e.HireDate);
        Assert.Equal(Login, (await db.Positions.SingleAsync()).CurrentOccupantUserId);
        var p = await db.EmployeeProfiles.SingleAsync();
        Assert.Equal((Gender.Male, new DateOnly(1990, 2, 1)), (p.Gender, p.BirthDate));
        Assert.NotNull(p.GradeId);
        Assert.NotNull(p.AppointmentTypeId);
        Assert.DoesNotContain("400000001", Encoding.UTF8.GetString(p.NationalIdEnc!));
        var m = await db.LeaveBalanceMovements.SingleAsync();
        Assert.Equal((LeaveMovementKind.Opening, 2026, 12.5m), (m.Kind, m.Year, m.Quantity));

        // The same file again adds nobody and nothing.
        var again = await ImportAsync(db, dryRun: false, rows);
        Assert.Equal((0, 0, 1, 0), (again.Added, again.Completed, again.Unchanged, again.Failed));
        Assert.Single(db.Employees);
        Assert.Single(db.LeaveBalanceMovements);
    }

    [Fact]
    public async Task A_bad_row_is_left_out_with_its_reasons_and_the_rest_go_in()
    {
        var db = NewDb();
        var r = await ImportAsync(db, dryRun: false,
        [
            Row("T-1", "400000001"),
            Row("T-1", "400000002"),
            Row("T-3", "400000001"),
            Row("T-4", "400000004", ("الوحدة", "دائرة لا وجود لها")),
            Row("T-5", "400000005", ("الوحدة", "قسم الصيانة")),
            Row("T-6", "400000006", ("الوحدة", "دائرة اللوازم / قسم الصيانة")),
            Row("T-7", "400000007", ("تاريخ التعيين", "2015")),
            Row("T-8", "400000008", ("الاسم الرباعي", null)),
            Row("T-9", "400000009", ("المنصب", "مدير دائرة")),
            Row("T-10", "400000010", ("المنصب", "مدير دائرة الأشغال")),
            Row("T-11", "400000011", ("المنصب", "رئيس قسم")),
        ]);

        Assert.Equal((3, 8), (r.Added, r.Failed));
        Assert.Equal(["T-1", "T-6", "T-9"], (await db.Employees.Select(e => e.EmployeeNumber).ToListAsync()).Order());
        Assert.Equal(SuppliesRepairs, (await db.Employees.SingleAsync(e => e.EmployeeNumber == "T-6")).OrgUnitId);
        string Reason(int line) => r.Issues.Single(i => i.IsError && i.Row == line).Message;
        Assert.Contains("مكرر في الصف 2", Reason(3));
        Assert.Contains("رقم الهوية مكرر", Reason(4));
        Assert.DoesNotContain("400000001", Reason(4));
        Assert.Contains("غير موجودة في الهيكل", Reason(5));
        Assert.Contains("يوجد 2 وحدات", Reason(6));
        Assert.Contains("ليس تاريخاً", Reason(8));
        Assert.Contains("مطلوب", Reason(9));
        Assert.Contains("مطلوب أيضاً في الصف 10", Reason(11));
        Assert.Contains("مقاعد الوحدة: مدير دائرة الأشغال", Reason(12));
    }

    [Fact]
    public async Task Somebody_registered_gets_what_is_missing_and_keeps_what_is_there()
    {
        var db = NewDb();
        db.Employees.Add(new Employee
        {
            EmployeeNumber = "T-1", FullName = "الاسم المسجّل", Category = EmployeeCategory.Civil, OrgUnitId = Supplies, JobTitle = "مساعد إداري",
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var r = await ImportAsync(db, dryRun: false, [Row("T-1", "400000001", ("المنصب", "مدير دائرة"), ("اسم المستخدم", "worker.one"))]);

        Assert.Equal((0, 1, 0), (r.Added, r.Completed, r.Failed));
        var e = await db.Employees.SingleAsync();
        Assert.Equal(("الاسم المسجّل", Supplies, (long?)Hq, (long?)Login), (e.FullName, e.OrgUnitId, e.SiteId, e.UserId));
        Assert.Equal(new DateOnly(2015, 3, 1), e.HireDate);
        Assert.Null(e.PositionId);   // the seat is in the unit of the file, not in theirs
        var warning = Assert.Single(r.Issues);
        Assert.False(warning.IsError);
        Assert.Contains("الاسم، الوحدة", warning.Message);
    }

    [Fact]
    public async Task A_daily_wage_employee_comes_in_and_no_leave_type_reaches_them_until_it_is_set_to()
    {
        var db = NewDb();
        var r = await ImportAsync(db, dryRun: false,
            [Row("T-1", "400000001", ("نوع التعيين", "مياومة"), ("رصيد الإجازة السنوية", "١٢"), ("تاريخ القطع", "31/12/2026"))]);

        Assert.Equal(1, r.Added);
        Assert.Equal(EmployeeCategory.DailyWage, (await db.Employees.SingleAsync()).Category);
        Assert.Empty(db.LeaveBalanceMovements);
        Assert.Contains(r.Issues, i => !i.IsError && i.Message.Contains("لا يشمل فئة الموظف"));
        Assert.Contains(r.Issues, i => !i.IsError && i.Message.Contains("«مياومة» غير موجود في القوائم المرجعية"));
    }

    [Fact]
    public async Task Units_out_of_the_callers_reach_are_refused()
    {
        var db = NewDb();
        var r = await ImportAsync(db, dryRun: false, [Row("T-1", "400000001"), Row("T-2", "400000002", ("الوحدة", "دائرة اللوازم"))],
            new Scope(false, Supplies));

        Assert.Equal((1, 1), (r.Added, r.Failed));
        Assert.Contains("خارج نطاق صلاحيتك", r.Issues.Single(i => i.IsError).Message);
    }

    [Fact]
    public async Task The_template_matches_what_is_read_and_its_example_is_not_an_employee()
    {
        var service = Service(NewDb());
        using var template = new MemoryStream(service.Template());
        var r = await service.ImportAsync(template, new EmployeeImportOptions(null, null, true));
        Assert.Equal("لا يوجد موظفون في الملف", r.Error);
    }

    [Fact]
    public async Task Another_file_is_refused_with_what_is_wrong()
    {
        var service = Service(NewDb());
        using var junk = new MemoryStream("ليس ملف Excel"u8.ToArray());
        Assert.Contains("ليس ملف Excel", (await service.ImportAsync(junk, new EmployeeImportOptions(null, null, true))).Error);

        using var other = new MemoryStream(Workbook([["1"]], ["عمود آخر"]));
        Assert.Contains("أعمدة ناقصة", (await service.ImportAsync(other, new EmployeeImportOptions(null, null, true))).Error);
    }

    /// <summary>A workbook of one sheet: text inline, numbers as numbers, an empty cell left out.</summary>
    private static byte[] Workbook(object?[][] rows, string[]? headings = null)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static string Cell(object? v, int column, int line) => v switch
        {
            null => string.Empty,
            string s => $"""<c r="{(char)('A' + column)}{line}" t="inlineStr"><is><t>{SecurityElement.Escape(s)}</t></is></c>""",
            _ => FormattableString.Invariant($"""<c r="{(char)('A' + column)}{line}"><v>{v}</v></c>"""),
        };
        var all = new List<object?[]> { (headings ?? Headings).Cast<object?>().ToArray() };
        all.AddRange(rows);
        var data = string.Concat(all.Select((r, i) => $"""<row r="{i + 1}">{string.Concat(r.Select((v, c) => Cell(v, c, i + 1)))}</row>"""));

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            Part("xl/workbook.xml", $"""<workbook xmlns="{main}" xmlns:r="{rel}"><sheets><sheet name="الموظفين" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Part("xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="t" Target="worksheets/sheet1.xml"/></Relationships>""");
            Part("xl/worksheets/sheet1.xml", $"""<worksheet xmlns="{main}"><sheetData>{data}</sheetData></worksheet>""");
        }
        return buffer.ToArray();
    }
}
