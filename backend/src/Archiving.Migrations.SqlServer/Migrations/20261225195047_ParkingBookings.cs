using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ParkingBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "parking_bookings",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    external_reference = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    site_id = table.Column<long>(type: "bigint", nullable: false),
                    lot_id = table.Column<long>(type: "bigint", nullable: false),
                    document_kind = table.Column<int>(type: "int", nullable: false),
                    document_number_enc = table.Column<byte[]>(type: "varbinary(512)", maxLength: 512, nullable: false),
                    document_hash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                    driver_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    mobile_enc = table.Column<byte[]>(type: "varbinary(512)", maxLength: 512, nullable: false),
                    search_key = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    plate_number = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    plate_key = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    vehicle_type_id = table.Column<long>(type: "bigint", nullable: false),
                    other_receiver_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    departure_date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    return_date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    request_id = table.Column<long>(type: "bigint", nullable: true),
                    closed_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    closed_by = table.Column<long>(type: "bigint", nullable: true),
                    cancel_reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    deleted_by = table.Column<long>(type: "bigint", nullable: true),
                    row_version = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_parking_bookings", x => x.id);
                    table.ForeignKey(
                        name: "FK_parking_bookings_lots_lot_id",
                        column: x => x.lot_id,
                        principalSchema: "parking",
                        principalTable: "lots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_bookings_parking_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "parking",
                        principalTable: "parking_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_bookings_sites_site_id",
                        column: x => x.site_id,
                        principalSchema: "core",
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_bookings_vehicle_types_vehicle_type_id",
                        column: x => x.vehicle_type_id,
                        principalSchema: "parking",
                        principalTable: "vehicle_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_parking_bookings_external_reference",
                schema: "parking",
                table: "parking_bookings",
                column: "external_reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_parking_bookings_lot_id",
                schema: "parking",
                table: "parking_bookings",
                column: "lot_id");

            migrationBuilder.CreateIndex(
                name: "IX_parking_bookings_number",
                schema: "parking",
                table: "parking_bookings",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_parking_bookings_request_id",
                schema: "parking",
                table: "parking_bookings",
                column: "request_id",
                unique: true,
                filter: "[request_id] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_parking_bookings_site_id_status",
                schema: "parking",
                table: "parking_bookings",
                columns: new[] { "site_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_parking_bookings_vehicle_type_id",
                schema: "parking",
                table: "parking_bookings",
                column: "vehicle_type_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "parking_bookings",
                schema: "parking");
        }
    }
}
