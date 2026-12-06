using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Hr;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>The trial HR/payroll pack: everything tagged, nothing duplicated, nothing of the admin's overwritten.</summary>
public sealed class TrialHrPackTests
{
    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        var root = new OrgUnit { Id = 1, InstitutionId = 1, Name = "جذر تجريبي" };
        db.OrgUnits.Add(root);
        foreach (var (id, code) in new[] { (2L, "HR"), (3L, "IT"), (4L, "FIN"), (5L, "ADM"), (6L, "ARC") })
        {
            db.Positions.Add(new Position { Id = 100 + id, Title = $"مدير {code}", OrgUnitId = id });
            db.OrgUnits.Add(new OrgUnit { Id = id, InstitutionId = 1, ParentId = 1, Name = $"دائرة {code}", Code = code, ManagerPositionId = 100 + id });
        }
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task The_pack_seeds_a_complete_tagged_setup_once()
    {
        await using var db = NewDb();

        await TrialHrPack.SeedAsync(db);
        await TrialHrPack.SeedAsync(db);

        Assert.Equal(5, await db.Employees.CountAsync(e => e.EmployeeNumber.StartsWith("TR-")));
        Assert.Equal(12, await db.PayElements.CountAsync(e => e.Code.StartsWith("TRIAL_")));
        Assert.Equal(9, await db.LeaveTypes.CountAsync(t => t.Code.StartsWith("TRIAL_")));
        Assert.Equal(4, await db.TaxBrackets.CountAsync());
        Assert.Equal(5, await db.SalaryScaleRates.CountAsync());
        Assert.All(await db.PayElements.ToListAsync(), e => Assert.EndsWith(TrialHrPack.Tag, e.Name));
        Assert.All(await db.LeaveTypes.ToListAsync(), t => Assert.EndsWith(TrialHrPack.Tag, t.Name));
        Assert.Equal(10, await db.LeaveBalanceMovements.CountAsync()); // annual + casual for five people
    }

    private static async Task<List<WorkflowStage>> LeavePathAsync(AppDbContext db)
    {
        var path = await db.WorkflowDefinitions.Include(d => d.Stages).SingleAsync(d => d.Name == TrialHrPack.LeaveWorkflowName);
        return path.Stages.OrderBy(s => s.Order).ToList();
    }

    [Fact]
    public async Task Leave_types_go_through_the_direct_manager_then_the_general_director_in_order()
    {
        await using var db = NewDb();
        await TrialHrPack.SeedAsync(db);

        var stages = await LeavePathAsync(db);
        Assert.Equal((DynamicAssignmentType.DepartmentHead, DynamicAssignmentType.GeneralDirector),
            (stages[0].AssignmentType, stages[1].AssignmentType));
        Assert.Equal((false, true), (stages[0].IsFinal, stages[1].IsFinal));
        Assert.All(stages, s => Assert.Null(s.ParallelGroupId));
        Assert.True(await db.LeaveTypes.AllAsync(t => t.WorkflowDefinitionId == stages[0].WorkflowDefinitionId));
    }

    /// <summary>The path seeded before the Authority answered: a static "direct manager" with no seat, then HR.</summary>
    private static async Task SeedFirstVersionPathAsync(AppDbContext db, string secondName = "الموارد البشرية")
    {
        db.WorkflowDefinitions.Add(new WorkflowDefinition
        {
            Name = TrialHrPack.LeaveWorkflowName, TriggerModule = "HR",
            Stages =
            {
                new WorkflowStage { Name = "المدير المباشر", Order = 1, AssigneeType = StageAssigneeType.DirectManager },
                new WorkflowStage { Name = secondName, Order = 2, IsFinal = true, AssigneeType = StageAssigneeType.Position, AssigneePositionId = 102 },
            },
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_path_seeded_before_the_answer_is_brought_to_the_new_shape_in_place()
    {
        await using var db = NewDb();
        await SeedFirstVersionPathAsync(db);
        var before = (await LeavePathAsync(db)).Select(s => s.Id).ToList();

        await TrialHrPack.SeedAsync(db);

        var stages = await LeavePathAsync(db);
        Assert.Equal(before, stages.Select(s => s.Id).ToList());   // same rows: runs in flight keep their stages
        Assert.Equal((DynamicAssignmentType.DepartmentHead, DynamicAssignmentType.GeneralDirector),
            (stages[0].AssignmentType, stages[1].AssignmentType));
        Assert.Null(stages[1].AssigneePositionId);
    }

    [Fact]
    public async Task A_path_an_admin_already_changed_is_left_alone()
    {
        await using var db = NewDb();
        await SeedFirstVersionPathAsync(db, secondName: "مدير الشؤون الإدارية");

        await TrialHrPack.SeedAsync(db);

        var stages = await LeavePathAsync(db);
        Assert.Equal((DynamicAssignmentType.Static, 102L), (stages[1].AssignmentType, stages[1].AssigneePositionId!.Value));
    }

    [Fact]
    public async Task An_install_with_its_own_basic_tax_and_pension_keeps_them_and_gets_no_duplicates()
    {
        await using var db = NewDb();
        db.PayElements.AddRange(
            new PayElement { Code = "BASIC", Name = "أساسي", Kind = PayElementKind.Earning, Method = PayElementMethod.Basic },
            new PayElement { Code = "TAX", Name = "ضريبة", Kind = PayElementKind.Deduction, Method = PayElementMethod.Tax },
            new PayElement { Code = "PENSION", Name = "تقاعد", Kind = PayElementKind.Deduction, Method = PayElementMethod.PercentOfBasic, IsPreTax = true });
        await db.SaveChangesAsync();

        await TrialHrPack.SeedAsync(db);

        Assert.Equal(1, await db.PayElements.CountAsync(e => e.Method == PayElementMethod.Basic && e.IsActive));
        Assert.Equal(1, await db.PayElements.CountAsync(e => e.Method == PayElementMethod.Tax && e.IsActive));
        Assert.False(await db.PayElements.AnyAsync(e => e.Code == "TRIAL_PENSION"));
        var contract = await db.Employees.SingleAsync(e => e.EmployeeNumber == "TR-004");
        var basicId = await db.PayElements.Where(e => e.Code == "BASIC").Select(e => e.Id).SingleAsync();
        Assert.True(await db.EmployeePayElements.AnyAsync(x => x.EmployeeId == contract.Id && x.PayElementId == basicId));
    }

    [Fact]
    public async Task Existing_tax_brackets_are_never_mixed_with_trial_ones()
    {
        await using var db = NewDb();
        db.TaxBrackets.Add(new TaxBracket { EffectiveFrom = new DateOnly(2026, 1, 1), FromAmount = 0, Rate = 7 });
        await db.SaveChangesAsync();

        await TrialHrPack.SeedAsync(db);

        Assert.Equal(7, (await db.TaxBrackets.SingleAsync()).Rate);
    }

    [Fact]
    public async Task An_admins_edit_to_a_trial_row_survives_a_restart()
    {
        await using var db = NewDb();
        await TrialHrPack.SeedAsync(db);
        var annual = await db.LeaveTypes.SingleAsync(t => t.Code == "TRIAL_ANNUAL");
        annual.AnnualEntitlement = 21;
        await db.SaveChangesAsync();

        await TrialHrPack.SeedAsync(db);

        Assert.Equal(21, (await db.LeaveTypes.SingleAsync(t => t.Code == "TRIAL_ANNUAL")).AnnualEntitlement);
    }
}
