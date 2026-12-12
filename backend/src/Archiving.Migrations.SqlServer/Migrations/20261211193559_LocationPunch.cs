using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class LocationPunch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "latitude",
                schema: "core",
                table: "sites",
                type: "decimal(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "longitude",
                schema: "core",
                table: "sites",
                type: "decimal(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "punch_radius_meters",
                schema: "core",
                table: "sites",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "accuracy_meters",
                schema: "hr",
                table: "attendance_punches",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "distance_meters",
                schema: "hr",
                table: "attendance_punches",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "latitude",
                schema: "hr",
                table: "attendance_punches",
                type: "decimal(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "longitude",
                schema: "hr",
                table: "attendance_punches",
                type: "decimal(9,6)",
                precision: 9,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "site_id",
                schema: "hr",
                table: "attendance_punches",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_attendance_punches_site_id",
                schema: "hr",
                table: "attendance_punches",
                column: "site_id");

            migrationBuilder.AddForeignKey(
                name: "FK_attendance_punches_sites_site_id",
                schema: "hr",
                table: "attendance_punches",
                column: "site_id",
                principalSchema: "core",
                principalTable: "sites",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_attendance_punches_sites_site_id",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropIndex(
                name: "IX_attendance_punches_site_id",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "latitude",
                schema: "core",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "longitude",
                schema: "core",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "punch_radius_meters",
                schema: "core",
                table: "sites");

            migrationBuilder.DropColumn(
                name: "accuracy_meters",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "distance_meters",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "latitude",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "longitude",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "site_id",
                schema: "hr",
                table: "attendance_punches");
        }
    }
}
