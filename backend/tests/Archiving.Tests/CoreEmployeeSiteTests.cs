using System.Reflection;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers.Core;
using Archiving.Application.Common.Interfaces;
using Archiving.Application.Features.Core;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Persistence.Configurations;
using Archiving.Infrastructure.Persistence.Interceptors;
using Archiving.Infrastructure.Services.Core;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>The shared core: the employee register and work sites. All data here is generated.</summary>
public class CoreEmployeeSiteTests
{
    private const long UnitA = 10, UnitB = 20;
    private const long UserOne = 100, UserTwo = 200;
    private const long SeatA = 1000, SeatB = 2000, Hq = 900;

    private sealed class FakeScope(bool admin, params long[] units) : IAccessScope
    {
        public Task<bool> IsSystemAdminAsync(CancellationToken ct = default) => Task.FromResult(admin);
        public Task<bool> HasPermissionAsync(string code, CancellationToken ct = default) => Task.FromResult(admin);
        public Task<long?> OrgUnitIdAsync(CancellationToken ct = default) => Task.FromResult(units.Length > 0 ? units[0] : (long?)null);
        public Task<IReadOnlyList<long>> OrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>(units);
        public Task<IReadOnlyList<long>> ManagedOrgUnitIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<long>>([]);
        public Task<bool> SeesAllDocumentsAsync(CancellationToken ct = default) => Task.FromResult(admin);
    }

    private static AppDbContext NewDb()
    {
        // The interceptor is what turns Remove() into a soft delete, so it is part of the behaviour under test.
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(new TestCurrentUser()))
            .Options);

        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.Add(new OrgUnit { Id = UnitA, InstitutionId = 1, Name = "دائرة أ" });
        db.OrgUnits.Add(new OrgUnit { Id = UnitB, InstitutionId = 1, Name = "دائرة ب" });
        db.Sites.Add(new Site { Id = Hq, Code = "HQ", Name = "المقر التجريبي" });
        db.Users.Add(new User { Id = UserOne, FullName = "مستخدم تجريبي ١", Email = "one@test.invalid" });
        db.Users.Add(new User { Id = UserTwo, FullName = "مستخدم تجريبي ٢", Email = "two@test.invalid" });
        db.Positions.Add(new Position { Id = SeatA, Title = "مقعد تجريبي أ", OrgUnitId = UnitA });
        db.Positions.Add(new Position { Id = SeatB, Title = "مقعد تجريبي ب", OrgUnitId = UnitB });
        db.SaveChanges();
        return db;
    }

    private static EmployeeService Employees(AppDbContext db, bool admin = true, params long[] units) =>
        new(db, new NoopAuditWriter(), new FakeScope(admin, units));

    private static SiteService Sites(AppDbContext db) => new(db, new NoopAuditWriter());

    private static SaveEmployeeRequest Request(string number = "T-0001", long unit = UnitA, long? user = null,
        long? site = null, string category = "Civil", string? rowVersion = null, long? seat = null) =>
        new(number, "موظف تجريبي", null, category, unit, seat, "محاسب", site ?? Hq, new DateOnly(2020, 1, 15), user, rowVersion);

    // ---- Employees ----

    [Fact]
    public async Task Create_stores_an_active_employee()
    {
        using var db = NewDb();
        var r = await Employees(db).CreateAsync(Request());

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("T-0001", r.Value!.EmployeeNumber);
        Assert.Equal("Active", r.Value.Status);
        Assert.Equal("دائرة أ", r.Value.OrgUnitName);
    }

    [Fact]
    public async Task Create_rejects_a_duplicate_employee_number()
    {
        using var db = NewDb();
        var svc = Employees(db);
        await svc.CreateAsync(Request());

        var r = await svc.CreateAsync(Request());

        Assert.False(r.Succeeded);
        Assert.Equal(1, await db.Employees.CountAsync());
    }

    [Theory]
    [InlineData("", "موظف", "محاسب", "Civil")]          // number required
    [InlineData("T-1", "", "محاسب", "Civil")]            // name required
    [InlineData("T-1", "موظف", "", "Civil")]             // job title required
    [InlineData("T-1", "موظف", "محاسب", "Volunteer")]    // unknown category
    [InlineData("T-1", "موظف", "محاسب", "7")]            // numeric value outside the enum
    public async Task Create_rejects_invalid_input(string number, string name, string title, string category)
    {
        using var db = NewDb();
        var r = await Employees(db).CreateAsync(
            new SaveEmployeeRequest(number, name, null, category, UnitA, null, title, null, null, null));

        Assert.False(r.Succeeded);
        Assert.Equal(0, await db.Employees.CountAsync());
    }

    [Fact]
    public async Task Create_rejects_references_that_do_not_exist()
    {
        using var db = NewDb();
        var svc = Employees(db);

        Assert.False((await svc.CreateAsync(Request(unit: 999))).Succeeded);
        Assert.False((await svc.CreateAsync(Request(site: 999))).Succeeded);
        Assert.False((await svc.CreateAsync(Request(user: 999))).Succeeded);
    }

    [Fact]
    public async Task A_new_employee_needs_a_place_of_work_and_a_recorded_one_is_not_cleared()
    {
        using var db = NewDb();
        var svc = Employees(db);
        Assert.Equal("مكان العمل مطلوب", (await svc.CreateAsync(Request() with { SiteId = null })).Error);

        var created = (await svc.CreateAsync(Request())).Value!;
        Assert.Equal("مكان العمل مطلوب", (await svc.UpdateAsync(created.Id, Request(rowVersion: created.RowVersion) with { SiteId = null })).Error);
    }

    // Authority meeting 28/12: HR corrects a category filed wrongly, with the reason; no military category.
    [Fact]
    public async Task Hr_corrects_a_category_with_a_reason_within_its_scope()
    {
        using var db = NewDb();
        var e = new Employee { EmployeeNumber = "T-0010", FullName = "موظف عقد", OrgUnitId = UnitA, JobTitle = "محاسب", Category = EmployeeCategory.Contract };
        db.Employees.Add(e);
        await db.SaveChangesAsync();
        var version = Convert.ToBase64String(e.RowVersion);
        SetEmployeeCategoryRequest To(string category, string? reason = "خطأ في ملف الهيئة") => new(category, reason, version);

        Assert.False((await Employees(db, admin: false, UnitB).SetCategoryAsync(e.Id, To("Civil"))).Succeeded);
        Assert.Contains("سبب", (await Employees(db).SetCategoryAsync(e.Id, To("Civil", " "))).Error);
        Assert.Contains("غير صالحة", (await Employees(db).SetCategoryAsync(e.Id, To("Military"))).Error);
        Assert.Contains("نفسها", (await Employees(db).SetCategoryAsync(e.Id, To("Contract"))).Error);

        var set = await Employees(db).SetCategoryAsync(e.Id, To("DailyWage"));
        Assert.True(set.Succeeded, set.Error);
        Assert.Equal(EmployeeCategory.DailyWage, (await db.Employees.AsNoTracking().SingleAsync()).Category);
    }

    [Fact]
    public async Task A_missing_place_of_work_is_filled_in_once()
    {
        using var db = NewDb();
        db.Sites.Add(new Site { Id = 901, Code = "OFF", Name = "موقع موقوف", IsActive = false });
        db.Sites.Add(new Site { Id = 902, Code = "X", Name = "معبر تجريبي" });
        var e = new Employee { EmployeeNumber = "T-0009", FullName = "موظف قديم", OrgUnitId = UnitA, JobTitle = "محاسب" };
        db.Employees.Add(e);
        await db.SaveChangesAsync();
        var version = Convert.ToBase64String(e.RowVersion);

        Assert.False((await Employees(db, admin: false, UnitB).SetSiteAsync(e.Id, new SetEmployeeSiteRequest(Hq, version))).Succeeded);
        Assert.Contains("غير نشط", (await Employees(db).SetSiteAsync(e.Id, new SetEmployeeSiteRequest(901, version))).Error);

        var set = await Employees(db).SetSiteAsync(e.Id, new SetEmployeeSiteRequest(Hq, version));
        Assert.True(set.Succeeded, set.Error);
        Assert.Equal("المقر التجريبي", set.Value!.SiteName);

        var again = await Employees(db).SetSiteAsync(e.Id, new SetEmployeeSiteRequest(902, set.Value.RowVersion));
        Assert.Contains("حركة نقل", again.Error);
        Assert.Equal(Hq, (await db.Employees.AsNoTracking().SingleAsync()).SiteId);
    }

    [Fact]
    public async Task The_place_of_work_is_filled_in_for_a_group_and_those_who_have_one_keep_it()
    {
        using var db = NewDb();
        db.Sites.Add(new Site { Id = 902, Code = "X", Name = "معبر تجريبي" });
        Employee Old(string number, long unit, long? site = null) => new() { EmployeeNumber = number, FullName = $"موظف {number}", OrgUnitId = unit, JobTitle = "محاسب", SiteId = site };
        Employee[] rows = [Old("T-1", UnitA), Old("T-2", UnitA), Old("T-3", UnitA, Hq), Old("T-4", UnitB)];
        db.Employees.AddRange(rows);
        await db.SaveChangesAsync();
        Assert.Equal(3, (await Employees(db).ListAsync(new EmployeeListQuery(WithoutSite: true))).TotalCount);

        // Out of the caller's reach counts as skipped, as one who has a site does.
        var r = await Employees(db, admin: false, UnitA).FillSitesAsync(new FillEmployeeSitesRequest(902, rows.Select(e => e.Id).ToList()));
        Assert.Equal((2, 2), (r.Value!.Filled, r.Value.Skipped));
        Assert.Equal([902, 902, Hq, null], await db.Employees.AsNoTracking().OrderBy(e => e.Id).Select(e => e.SiteId).ToListAsync());
        Assert.False((await Employees(db).FillSitesAsync(new FillEmployeeSitesRequest(999, [rows[3].Id]))).Succeeded);
        Assert.False((await Employees(db).FillSitesAsync(new FillEmployeeSitesRequest(902, []))).Succeeded);
    }

    [Fact]
    public async Task A_user_account_links_to_one_employee_only()
    {
        using var db = NewDb();
        var svc = Employees(db);
        Assert.True((await svc.CreateAsync(Request("T-0001", user: UserOne))).Succeeded);

        var second = await svc.CreateAsync(Request("T-0002", user: UserOne));

        Assert.False(second.Succeeded);
        Assert.True((await svc.CreateAsync(Request("T-0002", user: UserTwo))).Succeeded);
    }

    [Fact]
    public async Task Update_with_a_stale_or_missing_row_version_is_refused()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var created = (await svc.CreateAsync(Request())).Value!;

        // Someone else saves in between: the stored token moves on.
        var row = await db.Employees.FirstAsync(e => e.Id == created.Id);
        row.RowVersion = [1, 2, 3, 4, 5, 6, 7, 8];
        await db.SaveChangesAsync();

        var stale = await svc.UpdateAsync(created.Id, Request(rowVersion: created.RowVersion) with { JobTitle = "مدقق" });
        var missing = await svc.UpdateAsync(created.Id, Request(rowVersion: null) with { JobTitle = "مدقق" });
        var garbage = await svc.UpdateAsync(created.Id, Request(rowVersion: "not base64!") with { JobTitle = "مدقق" });

        Assert.False(stale.Succeeded);
        Assert.False(missing.Succeeded);
        Assert.False(garbage.Succeeded);
        Assert.Equal("محاسب", (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == created.Id)).JobTitle);

        var current = await svc.UpdateAsync(created.Id,
            Request(rowVersion: Convert.ToBase64String(row.RowVersion)) with { JobTitle = "مدقق" });
        Assert.True(current.Succeeded, current.Error);
        Assert.Equal("مدقق", current.Value!.JobTitle);
    }

    [Fact]
    public async Task Update_does_not_change_status()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var created = (await svc.CreateAsync(Request())).Value!;
        var row = await db.Employees.FirstAsync(e => e.Id == created.Id);
        row.Status = EmployeeStatus.Suspended;   // as an approved personnel action would
        await db.SaveChangesAsync();

        var r = await svc.UpdateAsync(created.Id, Request(rowVersion: created.RowVersion) with { JobTitle = "مدقق" });

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal("Suspended", r.Value!.Status);
    }

    [Fact]
    public async Task Delete_is_soft_and_the_number_is_never_reused()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var created = (await svc.CreateAsync(Request())).Value!;

        Assert.True((await svc.DeleteAsync(created.Id)).Succeeded);

        Assert.Equal(0, await db.Employees.CountAsync());                       // hidden from normal reads
        var kept = await db.Employees.IgnoreQueryFilters().SingleAsync();        // still on record
        Assert.True(kept.IsDeleted);
        Assert.NotNull(kept.DeletedAt);
        Assert.Equal(5, kept.DeletedBy);
        Assert.False((await svc.CreateAsync(Request())).Succeeded);              // same number refused
    }

    [Fact]
    public async Task A_non_admin_sees_only_their_own_units()
    {
        using var db = NewDb();
        var admin = Employees(db);
        var inA = (await admin.CreateAsync(Request("T-0001", UnitA))).Value!;
        var inB = (await admin.CreateAsync(Request("T-0002", UnitB))).Value!;

        var scoped = Employees(db, admin: false, UnitA);
        var list = await scoped.ListAsync(new EmployeeListQuery());

        Assert.Equal(["T-0001"], list.Items.Select(e => e.EmployeeNumber));
        Assert.True((await scoped.GetAsync(inA.Id)).Succeeded);
        Assert.False((await scoped.GetAsync(inB.Id)).Succeeded);   // out of scope reads as "not found"
        Assert.Equal(2, (await admin.ListAsync(new EmployeeListQuery())).TotalCount);
    }

    [Fact]
    public async Task List_filters_and_pages()
    {
        using var db = NewDb();
        var svc = Employees(db);
        for (var i = 1; i <= 5; i++)
            await svc.CreateAsync(Request($"T-000{i}", i % 2 == 0 ? UnitB : UnitA, category: i == 5 ? "Contract" : "Civil"));

        Assert.Equal(2, (await svc.ListAsync(new EmployeeListQuery(OrgUnitId: UnitB))).TotalCount);
        Assert.Equal(1, (await svc.ListAsync(new EmployeeListQuery(Category: "contract"))).TotalCount);
        Assert.Equal(1, (await svc.ListAsync(new EmployeeListQuery(Search: "T-0003"))).TotalCount);

        var page2 = await svc.ListAsync(new EmployeeListQuery(Page: 2, PageSize: 2));
        Assert.Equal(5, page2.TotalCount);
        Assert.Equal(["T-0003", "T-0004"], page2.Items.Select(e => e.EmployeeNumber));
    }

    // ---- Sites ----

    [Fact]
    public async Task Site_codes_are_unique_and_locations_are_unique_within_a_site()
    {
        using var db = NewDb();
        var svc = Sites(db);
        var a = (await svc.CreateAsync(new SaveSiteRequest("موقع تجريبي أ", null, "SA"))).Value!;
        var b = (await svc.CreateAsync(new SaveSiteRequest("موقع تجريبي ب", null, "SB"))).Value!;

        Assert.False((await svc.CreateAsync(new SaveSiteRequest("مكرر", null, "SA"))).Succeeded);
        Assert.True((await svc.CreateLocationAsync(a.Id, new SaveSiteLocationRequest("بوابة ١", null, "G1", "Gate"))).Succeeded);
        Assert.False((await svc.CreateLocationAsync(a.Id, new SaveSiteLocationRequest("بوابة مكررة", null, "G1", "Gate"))).Succeeded);
        Assert.True((await svc.CreateLocationAsync(b.Id, new SaveSiteLocationRequest("بوابة ١", null, "G1", "Gate"))).Succeeded);
        Assert.False((await svc.CreateLocationAsync(a.Id, new SaveSiteLocationRequest("غير صالح", null, "X1", "Spaceport"))).Succeeded);
        Assert.False((await svc.CreateLocationAsync(999, new SaveSiteLocationRequest("بلا موقع", null, "X2", "Gate"))).Succeeded);
    }

    [Fact]
    public async Task A_site_in_use_cannot_be_deleted()
    {
        using var db = NewDb();
        var sites = Sites(db);
        var staffed = (await sites.CreateAsync(new SaveSiteRequest("موقع فيه موظفون", null, "S1"))).Value!;
        var withLocation = (await sites.CreateAsync(new SaveSiteRequest("موقع فيه مواقع فرعية", null, "S2"))).Value!;
        var empty = (await sites.CreateAsync(new SaveSiteRequest("موقع فارغ", null, "S3"))).Value!;
        await Employees(db).CreateAsync(Request(site: staffed.Id));
        await sites.CreateLocationAsync(withLocation.Id, new SaveSiteLocationRequest("مستودع", null, "W1", "Warehouse"));

        Assert.False((await sites.DeleteAsync(staffed.Id)).Succeeded);
        Assert.False((await sites.DeleteAsync(withLocation.Id)).Succeeded);
        Assert.True((await sites.DeleteAsync(empty.Id)).Succeeded);
        Assert.True((await db.Sites.IgnoreQueryFilters().SingleAsync(s => s.Id == empty.Id)).IsDeleted);
    }

    [Fact]
    public async Task Site_update_needs_the_current_row_version()
    {
        using var db = NewDb();
        var svc = Sites(db);
        var site = (await svc.CreateAsync(new SaveSiteRequest("موقع تجريبي", null, "S1"))).Value!;

        Assert.False((await svc.UpdateAsync(site.Id, new SaveSiteRequest("اسم جديد", null, "S1"))).Succeeded);

        var ok = await svc.UpdateAsync(site.Id, new SaveSiteRequest("اسم جديد", null, "S1", RowVersion: site.RowVersion));
        Assert.True(ok.Succeeded, ok.Error);
        Assert.Equal("اسم جديد", ok.Value!.Name);
    }

    // ---- Conventions the platform standard requires ----

    [Theory]
    [InlineData("EmployeeNumber", "employee_number")]
    [InlineData("OrgUnitId", "org_unit_id")]
    [InlineData("Id", "id")]
    [InlineData("IsDeleted", "is_deleted")]
    [InlineData("RowVersion", "row_version")]
    public void Column_names_are_snake_case(string property, string column) =>
        Assert.Equal(column, PlatformTable.ToSnakeCase(property));

    [Theory]
    [InlineData(typeof(Employee), "employees")]
    [InlineData(typeof(Site), "sites")]
    [InlineData(typeof(SiteLocation), "site_locations")]
    public void Core_tables_carry_the_mandatory_columns(Type entity, string table)
    {
        using var db = NewDb();
        var type = db.Model.FindEntityType(entity)!;

        Assert.Equal(table, type.GetTableName());
        Assert.Equal("core", type.GetSchema());

        var columns = type.GetProperties().Select(p => p.GetColumnName()).ToHashSet();
        string[] mandatory = ["id", "created_at", "created_by", "updated_at", "updated_by", "deleted_at", "deleted_by", "row_version"];
        Assert.All(mandatory, c => Assert.Contains(c, columns));
        Assert.All(columns, c => Assert.Equal(c.ToLowerInvariant(), c));   // nothing left in PascalCase
        Assert.True(type.FindProperty(nameof(CoreEntity.RowVersion))!.IsConcurrencyToken);
    }

    // ---- Every endpoint declares its permission, and the permission exists ----

    [Theory]
    [InlineData(typeof(EmployeesController))]
    [InlineData(typeof(SitesController))]
    public void Every_action_requires_a_catalogued_permission(Type controller)
    {
        var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();
        Assert.NotEmpty(actions);

        foreach (var action in actions)
        {
            var permission = action.GetCustomAttribute<HasPermissionAttribute>();
            Assert.True(permission is not null, $"{controller.Name}.{action.Name} has no [HasPermission]");

            var code = permission!.Policy![HasPermissionAttribute.PolicyPrefix.Length..];
            Assert.Contains(code, PermissionCatalog.AllCodes);
        }
    }

    // ---- Linking a login account ----

    [Fact]
    public async Task An_account_is_linked_unlinked_and_shown_by_name()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var created = (await svc.CreateAsync(Request())).Value!;

        var linked = await svc.LinkAccountAsync(created.Id, new(UserOne, created.RowVersion));
        Assert.True(linked.Succeeded, linked.Error);
        Assert.Equal((UserOne, "مستخدم تجريبي ١"), (linked.Value!.UserId, linked.Value.UserName));

        var unlinked = await svc.LinkAccountAsync(created.Id, new(null, linked.Value.RowVersion));
        Assert.True(unlinked.Succeeded, unlinked.Error);
        Assert.Null((await db.Employees.SingleAsync()).UserId);
    }

    [Fact]
    public async Task An_account_already_linked_to_another_employee_is_refused()
    {
        using var db = NewDb();
        var svc = Employees(db);
        await svc.CreateAsync(Request("T-0001", user: UserOne));
        var second = (await svc.CreateAsync(Request("T-0002"))).Value!;

        var r = await svc.LinkAccountAsync(second.Id, new(UserOne, second.RowVersion));

        Assert.False(r.Succeeded);
        Assert.Contains("مرتبط بموظف آخر", r.Error);
        Assert.Null((await db.Employees.SingleAsync(e => e.Id == second.Id)).UserId);
    }

    [Fact]
    public async Task A_disabled_or_missing_account_is_refused()
    {
        using var db = NewDb();
        (await db.Users.SingleAsync(u => u.Id == UserTwo)).IsActive = false;
        await db.SaveChangesAsync();
        var svc = Employees(db);
        var e = (await svc.CreateAsync(Request())).Value!;

        Assert.Equal("حساب المستخدم معطّل", (await svc.LinkAccountAsync(e.Id, new(UserTwo, e.RowVersion))).Error);
        Assert.Equal("المستخدم غير موجود", (await svc.LinkAccountAsync(e.Id, new(999, e.RowVersion))).Error);
        Assert.Equal("حساب المستخدم معطّل", (await svc.CreateAsync(Request("T-0009", user: UserTwo))).Error);
    }

    [Fact]
    public async Task An_editor_outside_the_employees_unit_cannot_link_an_account()
    {
        using var db = NewDb();
        var e = (await Employees(db).CreateAsync(Request(unit: UnitB))).Value!;

        var r = await Employees(db, admin: false, UnitA).LinkAccountAsync(e.Id, new(UserOne, e.RowVersion));

        Assert.False(r.Succeeded);
        Assert.Null((await db.Employees.SingleAsync()).UserId);
    }

    [Fact]
    public async Task A_stale_row_version_is_refused()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var e = (await svc.CreateAsync(Request())).Value!;
        await svc.LinkAccountAsync(e.Id, new(UserOne, e.RowVersion));

        var r = await svc.LinkAccountAsync(e.Id, new(UserTwo, Convert.ToBase64String(new byte[8])));

        Assert.False(r.Succeeded);
    }

    // ---- The seat follows the employee ----

    private static async Task<long?> OccupantAsync(AppDbContext db, long seat) =>
        (await db.Positions.SingleAsync(p => p.Id == seat)).CurrentOccupantUserId;

    [Fact]
    public async Task An_employee_added_on_a_seat_with_an_account_holds_the_seat()
    {
        using var db = NewDb();
        var r = await Employees(db).CreateAsync(Request(seat: SeatA, user: UserOne));

        Assert.True(r.Succeeded, r.Error);
        Assert.Equal(UserOne, await OccupantAsync(db, SeatA));
    }

    [Fact]
    public async Task Linking_and_unlinking_the_account_moves_the_seat_with_it()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var e = (await svc.CreateAsync(Request(seat: SeatA))).Value!;
        Assert.Null(await OccupantAsync(db, SeatA));

        var linked = (await svc.LinkAccountAsync(e.Id, new(UserOne, e.RowVersion))).Value!;
        Assert.Equal(UserOne, await OccupantAsync(db, SeatA));

        var swapped = (await svc.LinkAccountAsync(e.Id, new(UserTwo, linked.RowVersion))).Value!;
        Assert.Equal(UserTwo, await OccupantAsync(db, SeatA));

        await svc.LinkAccountAsync(e.Id, new(null, swapped.RowVersion));
        Assert.Null(await OccupantAsync(db, SeatA));
    }

    [Fact]
    public async Task Deleting_an_employee_releases_the_seat()
    {
        using var db = NewDb();
        var svc = Employees(db);
        var e = (await svc.CreateAsync(Request(seat: SeatA, user: UserOne))).Value!;

        await svc.DeleteAsync(e.Id);

        Assert.Null(await OccupantAsync(db, SeatA));
    }

    [Fact]
    public async Task A_seat_from_another_unit_or_a_held_seat_is_refused()
    {
        using var db = NewDb();
        var svc = Employees(db);

        Assert.Equal("المقعد الوظيفي ليس من الوحدة المختارة", (await svc.CreateAsync(Request(seat: SeatB))).Error);
        await svc.CreateAsync(Request("T-0001", seat: SeatA, user: UserOne));
        Assert.Contains("مشغول", (await svc.CreateAsync(Request("T-0002", seat: SeatA))).Error);
    }

    [Fact]
    public async Task An_employees_account_cannot_be_put_on_a_seat_by_hand()
    {
        using var db = NewDb();
        await Employees(db).CreateAsync(Request(user: UserOne));
        var org = new Archiving.Infrastructure.Services.OrganizationService(db, new NoopAuditWriter(), new TestCurrentUser());

        var r = await org.AssignOccupantAsync(SeatB, new Archiving.Application.Features.Organization.AssignOccupantRequest(UserOne));

        Assert.False(r.Succeeded);
        Assert.Null(await OccupantAsync(db, SeatB));
    }

    [Fact]
    public async Task Startup_fills_seats_left_empty_by_earlier_hires_but_never_overrides_a_holder()
    {
        using var db = NewDb();
        db.Employees.Add(new Employee { EmployeeNumber = "T-1", FullName = "موظف أ", OrgUnitId = UnitA, JobTitle = "ت", PositionId = SeatA, UserId = UserOne });
        db.Employees.Add(new Employee { EmployeeNumber = "T-2", FullName = "موظف ب", OrgUnitId = UnitB, JobTitle = "ت", PositionId = SeatB, UserId = UserTwo });
        (await db.Positions.SingleAsync(p => p.Id == SeatB)).CurrentOccupantUserId = UserOne; // set by hand earlier
        await db.SaveChangesAsync();

        await DbSeeder.ReconcileSeatOccupantsAsync(db, CancellationToken.None);
        await DbSeeder.ReconcileSeatOccupantsAsync(db, CancellationToken.None);

        Assert.Equal(UserOne, await OccupantAsync(db, SeatA));
        Assert.Equal(UserOne, await OccupantAsync(db, SeatB));
        Assert.Equal(1, await db.PositionAssignments.CountAsync(a => a.PositionId == SeatA && a.IsCurrent));
    }

    [Fact]
    public void Linking_an_account_needs_the_employee_edit_permission()
    {
        var policy = typeof(EmployeesController).GetMethod(nameof(EmployeesController.LinkAccount))!
            .GetCustomAttribute<HasPermissionAttribute>()!.Policy;
        Assert.Equal($"{HasPermissionAttribute.PolicyPrefix}Employees.Edit", policy);
    }

    [Fact]
    public void Write_actions_need_a_write_permission()
    {
        foreach (var controller in new[] { typeof(EmployeesController), typeof(SitesController) })
        foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            var verb = action.GetCustomAttributes<HttpMethodAttribute>().FirstOrDefault()?.HttpMethods.Single();
            if (verb is null or "GET") continue;

            var code = action.GetCustomAttribute<HasPermissionAttribute>()!.Policy!;
            Assert.False(code.EndsWith(".View"), $"{controller.Name}.{action.Name} ({verb}) is guarded only by a View permission");
        }
    }
}
