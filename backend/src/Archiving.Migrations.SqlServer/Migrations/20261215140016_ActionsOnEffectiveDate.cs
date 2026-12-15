using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ActionsOnEffectiveDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "gap_notified_on",
                schema: "hr",
                table: "shift_rosters",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "execution_error",
                schema: "hr",
                table: "personnel_actions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            // Management's decision of 2026-12-15: daily-wage staff have Friday alone, for now. Saving the settings screen had
            // stored the former default for every category; a weekend HR chose that is not that default stays.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE hr.settings SET value = N''Friday'', updated_at = SYSUTCDATETIME()
                WHERE [key] = N''weekend_days.DailyWage'' AND value = N''Friday,Saturday'';')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The version before this one neither applies nor cancels an approved action that waits for its date.
            migrationBuilder.Sql("""
                EXEC(N'IF EXISTS (SELECT 1 FROM hr.personnel_actions WHERE status = 6 AND is_deleted = 0)
                    THROW 51000, N''Approved personnel actions are waiting for their effective date. Cancel them before rolling back.'', 1;')
                """);

            migrationBuilder.DropColumn(
                name: "gap_notified_on",
                schema: "hr",
                table: "shift_rosters");

            migrationBuilder.DropColumn(
                name: "execution_error",
                schema: "hr",
                table: "personnel_actions");
        }
    }
}
