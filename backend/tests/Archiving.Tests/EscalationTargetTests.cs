using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Archiving.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// An overdue task moves to the seat above its assignee. The assignee is usually the head of their own
/// unit, whose manager seat is their own seat: escalating "to the unit's manager" used to hand the task
/// straight back to them.
/// </summary>
public sealed class EscalationTargetTests
{
    private const long Directorate = 1, Department = 2, Section = 3;
    private const long DirectorSeat = 100, DepartmentSeat = 101, SectionSeat = 102, ClerkSeat = 103;
    private const long Director = 10, DepartmentHead = 11, SectionHead = 12, Clerk = 13;

    private static AppDbContext NewDb(bool departmentVacant = false)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Institutions.Add(new Institution { Id = 1, Name = "مؤسسة الاختبار" });
        db.OrgUnits.AddRange(
            new OrgUnit { Id = Directorate, InstitutionId = 1, Name = "إدارة تجريبية", ManagerPositionId = DirectorSeat },
            new OrgUnit { Id = Department, InstitutionId = 1, ParentId = Directorate, Name = "دائرة تجريبية", ManagerPositionId = DepartmentSeat },
            new OrgUnit { Id = Section, InstitutionId = 1, ParentId = Department, Name = "قسم تجريبي", ManagerPositionId = SectionSeat });
        db.Positions.AddRange(
            new Position { Id = DirectorSeat, Title = "المدير", OrgUnitId = Directorate, CurrentOccupantUserId = Director },
            new Position { Id = DepartmentSeat, Title = "مدير الدائرة", OrgUnitId = Department, CurrentOccupantUserId = departmentVacant ? null : DepartmentHead },
            new Position { Id = SectionSeat, Title = "رئيس القسم", OrgUnitId = Section, CurrentOccupantUserId = SectionHead },
            new Position { Id = ClerkSeat, Title = "موظف", OrgUnitId = Section, CurrentOccupantUserId = Clerk });
        db.SaveChanges();
        return db;
    }

    private static WorkflowTask TaskOn(long seat, string entityType = "Document", long? requester = null) => new()
    {
        AssignedToPositionId = seat,
        WorkflowInstance = new WorkflowInstance { EntityType = entityType, InitiatedByUserId = requester },
    };

    [Fact]
    public async Task A_section_heads_overdue_task_goes_to_the_department_not_back_to_him()
    {
        await using var db = NewDb();
        Assert.Equal(DepartmentSeat, await EscalationBackgroundService.ManagerOfAssigneeAsync(db, TaskOn(SectionSeat), default));
    }

    [Fact]
    public async Task A_staff_members_overdue_task_goes_to_the_head_of_their_unit()
    {
        await using var db = NewDb();
        Assert.Equal(SectionSeat, await EscalationBackgroundService.ManagerOfAssigneeAsync(db, TaskOn(ClerkSeat), default));
    }

    [Fact]
    public async Task A_vacant_seat_above_is_passed_over()
    {
        await using var db = NewDb(departmentVacant: true);
        Assert.Equal(DirectorSeat, await EscalationBackgroundService.ManagerOfAssigneeAsync(db, TaskOn(SectionSeat), default));
    }

    [Fact]
    public async Task An_approval_request_never_escalates_to_its_own_requester()
    {
        await using var db = NewDb();
        var task = TaskOn(SectionSeat, Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType, requester: DepartmentHead);
        Assert.Equal(DirectorSeat, await EscalationBackgroundService.ManagerOfAssigneeAsync(db, task, default));
    }

    [Fact]
    public async Task The_top_seat_has_nowhere_to_go()
    {
        await using var db = NewDb();
        Assert.Null(await EscalationBackgroundService.ManagerOfAssigneeAsync(db, TaskOn(DirectorSeat), default));
    }
}
