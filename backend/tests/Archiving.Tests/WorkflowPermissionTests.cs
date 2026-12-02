using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Infrastructure.Persistence;
using Xunit;

namespace Archiving.Tests;

/// <summary>
/// Approval paths and escalation rules are institution-wide, so only the System Administrator edits
/// them (Workflow.Edit). A department head approves inside a path but cannot change it.
/// </summary>
public sealed class WorkflowPermissionTests
{
    private static Func<Permission, bool> Defaults(string role) =>
        PermissionCatalog.RoleDefaults.Single(r => r.Name == role).Pick;

    private static Permission Workflow(PermissionAction action) => new() { Resource = "Workflow", Action = action, Code = $"Workflow.{action}" };

    [Fact]
    public void Only_the_system_administrator_edits_approval_paths()
    {
        foreach (var (name, _, pick) in PermissionCatalog.RoleDefaults)
            Assert.Equal(name == "System Administrator", pick(Workflow(PermissionAction.Edit)));
    }

    [Fact]
    public void A_manager_still_sees_the_paths()
    {
        Assert.True(Defaults("Manager")(Workflow(PermissionAction.View)));
    }
}
