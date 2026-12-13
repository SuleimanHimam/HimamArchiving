using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ArchiveAccessPunchDevice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsRestricted",
                table: "Documents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "DocumentAttachments",
                type: "int",
                nullable: false,
                defaultValue: 1);

            // Letters archived before this were filed under the archive itself: they go back to the unit of whoever sent them
            // (a message written by an approval path, of whoever made the request), readable by its parties and not the unit.
            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE d SET IsRestricted = 1, OwningOrgUnitId = COALESCE(o.SenderOrgUnitId, u.OrgUnitId, d.OwningOrgUnitId)
                FROM Documents d
                JOIN InternalMails m ON m.ArchivedDocumentId = d.Id
                JOIN InternalMails o ON o.Id = CASE WHEN m.WorkflowRole IN (1, 2) AND m.ParentId IS NOT NULL THEN m.ParentId ELSE m.Id END
                LEFT JOIN Users u ON u.Id = o.SenderUserId;
                UPDATE d SET IsRestricted = 1, OwningOrgUnitId = COALESCE(u.OrgUnitId, d.OwningOrgUnitId)
                FROM Documents d
                JOIN DiwanMails m ON m.ArchivedDocumentId = d.Id
                LEFT JOIN Users u ON u.Id = m.CreatedBy;')
                """);

            migrationBuilder.AddColumn<string>(
                name: "device_id",
                schema: "hr",
                table: "attendance_punches",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "device_info",
                schema: "hr",
                table: "attendance_punches",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ip_address",
                schema: "hr",
                table: "attendance_punches",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsRestricted",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "DocumentAttachments");

            migrationBuilder.DropColumn(
                name: "device_id",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "device_info",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "ip_address",
                schema: "hr",
                table: "attendance_punches");
        }
    }
}
