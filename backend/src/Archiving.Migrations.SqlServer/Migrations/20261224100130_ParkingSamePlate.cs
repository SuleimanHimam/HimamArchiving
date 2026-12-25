using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ParkingSamePlate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_parking_requests_site_id_plate_key",
                schema: "parking",
                table: "parking_requests");

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_site_id_plate_key",
                schema: "parking",
                table: "parking_requests",
                columns: new[] { "site_id", "plate_key" },
                filter: "[status] = 0 AND [is_deleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_parking_requests_site_id_plate_key",
                schema: "parking",
                table: "parking_requests");

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_site_id_plate_key",
                schema: "parking",
                table: "parking_requests",
                columns: new[] { "site_id", "plate_key" },
                unique: true,
                filter: "[status] = 0 AND [is_deleted] = 0");
        }
    }
}
