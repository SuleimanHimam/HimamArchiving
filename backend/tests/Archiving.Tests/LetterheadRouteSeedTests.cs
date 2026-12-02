using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// The seeded letterhead route used a Role assignee, which the engine never resolves: every department
/// letterhead edit waited on nobody. New installs get the top seat; old ones are healed on startup.
/// </summary>
public sealed class LetterheadRouteSeedTests
{
    private const long TopSeat = 1, Director = 50;

    private static AppDbContext NewDb()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.Users.Add(new User { Id = Director, FullName = "مدير عام تجريبي", Email = "gm@test.invalid" });
        db.OrgUnits.Add(new OrgUnit { Id = 1, InstitutionId = 1, Name = "الإدارة العامة", ManagerPositionId = TopSeat });
        db.OrgUnits.Add(new OrgUnit { Id = 2, InstitutionId = 1, Name = "دائرة فرعية", ParentId = 1 });
        db.Positions.Add(new Position { Id = TopSeat, Title = "مدير عام", OrgUnitId = 1, CurrentOccupantUserId = Director });
        db.SaveChanges();
        return db;
    }

    [Fact]
    public async Task A_new_install_routes_letterhead_edits_to_the_top_seat()
    {
        await using var db = NewDb();

        await DbSeeder.SeedLetterheadApprovalAsync(db, CancellationToken.None);

        var stage = (await db.WorkflowDefinitions.Include(d => d.Stages)
            .SingleAsync(d => d.Name == DbSeeder.LetterheadApprovalWorkflowName)).Stages.Single();
        Assert.Equal((StageAssigneeType.Position, (long?)TopSeat), (stage.AssigneeType, stage.AssigneePositionId));
    }

    [Fact]
    public async Task An_install_seeded_with_a_role_is_healed_with_its_stranded_tasks()
    {
        await using var db = NewDb();
        var def = new WorkflowDefinition
        {
            Name = DbSeeder.LetterheadApprovalWorkflowName, TriggerModule = "Letterhead",
            Stages = { new WorkflowStage { Name = "اعتماد هوية المؤسسة", Order = 1, IsFinal = true, AssigneeType = StageAssigneeType.Role, AssigneeRoleId = 1 } },
        };
        db.WorkflowDefinitions.Add(def);
        await db.SaveChangesAsync();
        var instance = new WorkflowInstance { WorkflowDefinitionId = def.Id, EntityType = "Letterhead", EntityId = 7, Status = WorkflowStatus.Running };
        db.WorkflowInstances.Add(instance);
        await db.SaveChangesAsync();
        db.WorkflowTasks.Add(new WorkflowTask { WorkflowInstanceId = instance.Id, StageId = def.Stages.Single().Id, Status = WorkflowTaskStatus.Pending });
        await db.SaveChangesAsync();

        await DbSeeder.SeedLetterheadApprovalAsync(db, CancellationToken.None);
        await DbSeeder.SeedLetterheadApprovalAsync(db, CancellationToken.None);   // idempotent

        var stage = await db.WorkflowStages.SingleAsync();
        Assert.Equal((StageAssigneeType.Position, (long?)TopSeat, (long?)null), (stage.AssigneeType, stage.AssigneePositionId, stage.AssigneeRoleId));
        var task = await db.WorkflowTasks.SingleAsync();
        Assert.Equal(((long?)TopSeat, (long?)Director), (task.AssignedToPositionId, task.AssignedToUserId));
        var note = await db.Notifications.SingleAsync();
        Assert.Equal((Director, "Letterhead", 7L), (note.RecipientUserId, note.EntityType, note.EntityId));
    }
}
