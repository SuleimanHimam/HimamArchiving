using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class PunchKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "kind",
                schema: "hr",
                table: "punch_corrections",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "kind",
                schema: "hr",
                table: "attendance_punches",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "kind",
                schema: "hr",
                table: "punch_corrections");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "hr",
                table: "attendance_punches");
        }
    }
}
