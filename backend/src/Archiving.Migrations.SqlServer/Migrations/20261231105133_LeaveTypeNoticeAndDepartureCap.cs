using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class LeaveTypeNoticeAndDepartureCap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "max_hours_per_request",
                schema: "hr",
                table: "leave_types",
                type: "decimal(9,2)",
                precision: 9,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "min_notice_days",
                schema: "hr",
                table: "leave_types",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "max_hours_per_request",
                schema: "hr",
                table: "leave_types");

            migrationBuilder.DropColumn(
                name: "min_notice_days",
                schema: "hr",
                table: "leave_types");
        }
    }
}
