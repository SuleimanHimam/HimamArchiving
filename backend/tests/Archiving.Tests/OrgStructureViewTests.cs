using System.Reflection;
using Archiving.Api.Authorization;
using Archiving.Api.Controllers;
using Archiving.Application.Features.Organization;
using Archiving.Domain.Core;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// The structure views: the tree the table and chart draw, and the export that writes the structure
/// back as an import file, so it can be corrected as a file and imported again.
/// </summary>
public sealed class OrgStructureViewTests
{
    private static OrgImportRequest Sample() => new(new OrgImportNode("رئاسة تجريبية", "presidency", Children:
    [
        new("وحدة تجريبية", "unit", Children: [new("دائرة تجريبية", "department", Children: [new("قسم تجريبي", "section")])]),
        new("إدارة عامة تجريبية", "directorate", HasDeputyDirector: true, Children: [new("دائرة ثانية", "department")]),
        new("مكتب تجريبي", "office"),
    ]));

    private static async Task<AppDbContext> ImportedAsync()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        await db.SaveChangesAsync();
        var r = await new OrgStructureImportService(db, new NoopAuditWriter()).ImportAsync(Sample(), dryRun: false);
        Assert.True(r.Succeeded, r.Error);
        return db;
    }

    private static void AssertSame(OrgImportNode expected, OrgImportNode actual)
    {
        Assert.Equal((expected.Name, expected.Level, expected.HasDeputyDirector), (actual.Name, actual.Level, actual.HasDeputyDirector));
        var e = expected.Children ?? [];
        var a = actual.Children ?? [];
        Assert.Equal(e.Count, a.Count);
        for (var i = 0; i < e.Count; i++) AssertSame(e[i], a[i]);
    }

    [Fact]
    public async Task Exporting_an_imported_structure_gives_back_the_same_file()
    {
        await using var db = await ImportedAsync();

        var r = await new OrgStructureService(db, new NoopAuditWriter()).ExportAsync(null);

        Assert.True(r.Succeeded, r.Error);
        AssertSame(Sample().Root, r.Value!.Root);
    }

    [Fact]
    public async Task The_export_takes_the_largest_tree_when_demo_units_sit_beside_it()
    {
        await using var db = await ImportedAsync();
        db.OrgUnits.Add(new OrgUnit { InstitutionId = 1, Name = "وحدة تجريبية مزروعة", Type = OrgUnitType.Department });
        await db.SaveChangesAsync();

        var r = await new OrgStructureService(db, new NoopAuditWriter()).ExportAsync(null);

        Assert.Equal("رئاسة تجريبية", r.Value!.Root.Name);
    }

    [Fact]
    public async Task An_inactive_unit_is_left_out_of_the_export()
    {
        await using var db = await ImportedAsync();
        (await db.OrgUnits.SingleAsync(u => u.Name == "مكتب تجريبي")).IsActive = false;
        await db.SaveChangesAsync();

        var r = await new OrgStructureService(db, new NoopAuditWriter()).ExportAsync(null);

        Assert.DoesNotContain(r.Value!.Root.Children!, c => c.Name == "مكتب تجريبي");
    }

    [Fact]
    public async Task The_tree_shows_each_head_seat_its_occupant_and_the_counts()
    {
        await using var db = await ImportedAsync();
        var section = await db.OrgUnits.SingleAsync(u => u.Name == "قسم تجريبي");
        db.Users.Add(new User { Id = 50, FullName = "مستخدم تجريبي", Email = "u50@test.invalid" });
        (await db.Positions.SingleAsync(p => p.Id == section.ManagerPositionId)).CurrentOccupantUserId = 50;
        db.Positions.Add(new Position { Title = "فني", OrgUnitId = section.Id });
        db.Employees.AddRange(
            new Employee { EmployeeNumber = "T-1", FullName = "موظف أ", OrgUnitId = section.Id },
            new Employee { EmployeeNumber = "T-2", FullName = "موظف ب", OrgUnitId = section.Id },
            new Employee { EmployeeNumber = "T-3", FullName = "موظف ج", OrgUnitId = section.Id, Status = EmployeeStatus.Suspended });
        await db.SaveChangesAsync();

        var tree = await new OrgStructureService(db, new NoopAuditWriter()).TreeAsync(null);

        Assert.Equal(7, tree.Count);
        var node = tree.Single(n => n.Id == section.Id);
        Assert.Equal(("رئيس قسم تجريبي", "مستخدم تجريبي"), (node.ManagerSeatTitle, node.ManagerName));
        Assert.Equal((2, 1, 2), (node.Seats, node.VacantSeats, node.Employees));
        Assert.Equal(2, tree.Single(n => n.Name == "إدارة عامة تجريبية").Seats); // head + deputy
    }

    [Fact]
    public async Task A_seat_is_shown_under_its_holders_name_not_their_accounts()
    {
        await using var db = await ImportedAsync();
        var section = await db.OrgUnits.SingleAsync(u => u.Name == "قسم تجريبي");
        db.Users.Add(new User { Id = 50, FullName = "Test Account", Email = "u50@test.invalid" });
        (await db.Positions.SingleAsync(p => p.Id == section.ManagerPositionId)).CurrentOccupantUserId = 50;
        db.Employees.Add(new Employee { EmployeeNumber = "T-1", FullName = "موظف أ", OrgUnitId = section.Id, UserId = 50 });
        await db.SaveChangesAsync();

        var tree = await new OrgStructureService(db, new NoopAuditWriter()).TreeAsync(null);
        Assert.Equal("موظف أ", tree.Single(n => n.Id == section.Id).ManagerName);
        var seats = await new OrganizationService(db, new NoopAuditWriter(), new TestCurrentUser()).ListPositionsAsync(section.Id);
        Assert.Equal("موظف أ", seats.Single(s => s.CurrentOccupantUserId == 50).CurrentOccupantName);
    }

    [Fact]
    public async Task A_seat_is_emptied_before_it_is_switched_off()
    {
        await using var db = await ImportedAsync();
        var seat = await db.Positions.FirstAsync();
        db.Users.Add(new User { Id = 50, FullName = "مستخدم", Email = "u50@test.invalid" });
        seat.CurrentOccupantUserId = 50;
        await db.SaveChangesAsync();
        var org = new OrganizationService(db, new NoopAuditWriter(), new TestCurrentUser());
        var off = new UpdatePositionRequest("اسم جديد", null, seat.OrgUnitId, seat.Rank, IsActive: false);

        Assert.Contains("المقعد مشغول", (await org.UpdatePositionAsync(seat.Id, off)).Error);
        Assert.True((await org.UpdatePositionAsync(seat.Id, off with { IsActive = true })).Succeeded);   // the rest of it may change
        seat.CurrentOccupantUserId = null;
        await db.SaveChangesAsync();
        Assert.True((await org.UpdatePositionAsync(seat.Id, off)).Succeeded);
    }

    [Theory]
    [InlineData(nameof(OrganizationController.Tree), "Organization.View")]
    [InlineData(nameof(OrganizationController.ExportStructure), "Organization.Edit")]
    public void Each_structure_endpoint_declares_its_permission(string action, string permission)
    {
        var policies = typeof(OrganizationController).GetMethod(action)!
            .GetCustomAttributes<HasPermissionAttribute>().Select(a => a.Policy);
        Assert.Contains($"{HasPermissionAttribute.PolicyPrefix}{permission}", policies);
    }
}
