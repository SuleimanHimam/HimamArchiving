using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class EmployeeImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "applies_to_daily_wage",
                schema: "hr",
                table: "pay_elements",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "applies_to_daily_wage",
                schema: "hr",
                table: "leave_types",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "gender",
                schema: "hr",
                table: "employee_profiles",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "applies_to_daily_wage",
                schema: "hr",
                table: "pay_elements");

            migrationBuilder.DropColumn(
                name: "applies_to_daily_wage",
                schema: "hr",
                table: "leave_types");

            migrationBuilder.DropColumn(
                name: "gender",
                schema: "hr",
                table: "employee_profiles");
        }
    }
}
