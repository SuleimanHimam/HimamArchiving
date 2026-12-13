using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class DepartureMonthlyLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "monthly_limit_hours",
                schema: "hr",
                table: "leave_types",
                type: "decimal(9,2)",
                precision: 9,
                scale: 2,
                nullable: true);

            // The Authority's 7 hours a month, interim: HR changes it or clears it per type in the leave settings.
            // In EXEC: the column does not exist yet when a script with the whole migration is compiled.
            migrationBuilder.Sql("EXEC(N'UPDATE hr.leave_types SET monthly_limit_hours = 7 WHERE kind = 1')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "monthly_limit_hours",
                schema: "hr",
                table: "leave_types");
        }
    }
}
