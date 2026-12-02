using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <summary>
    /// Data only: the built-in "Manager" role no longer edits approval paths or escalation rules
    /// (Workflow.Edit). A path is institution-wide, so a department head editing one changed how every
    /// other department's requests are approved. PermissionCatalog no longer grants it; the seeder only
    /// adds permissions, so installs that already have the grant lose it here, once.
    /// A grant made to a user directly (UserPermissionGrants) is left alone: that was a deliberate choice.
    /// </summary>
    public partial class RevokeWorkflowEditFromManager : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE rp
                FROM [RolePermissions] rp
                INNER JOIN [Roles] r ON r.[Id] = rp.[RoleId]
                INNER JOIN [Permissions] p ON p.[Id] = rp.[PermissionId]
                WHERE r.[Name] = N'Manager' AND p.[Code] = N'Workflow.Edit';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO [RolePermissions] ([RoleId], [PermissionId])
                SELECT r.[Id], p.[Id]
                FROM [Roles] r
                CROSS JOIN [Permissions] p
                WHERE r.[Name] = N'Manager' AND p.[Code] = N'Workflow.Edit'
                  AND NOT EXISTS (SELECT 1 FROM [RolePermissions] x WHERE x.[RoleId] = r.[Id] AND x.[PermissionId] = p.[Id]);
                """);
        }
    }
}
