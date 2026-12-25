using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ParkingIntake : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "document_hash_keys",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    key_enc = table.Column<byte[]>(type: "varbinary(512)", maxLength: 512, nullable: false),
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
                    table.PrimaryKey("PK_document_hash_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "lots",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    site_location_id = table.Column<long>(type: "bigint", nullable: false),
                    capacity = table.Column<int>(type: "int", nullable: false),
                    is_vip = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_lots", x => x.id);
                    table.ForeignKey(
                        name: "FK_lots_site_locations_site_location_id",
                        column: x => x.site_location_id,
                        principalSchema: "core",
                        principalTable: "site_locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vehicle_types",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_vehicle_types", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "parking_requests",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    request_key = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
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
                    color = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    odometer = table.Column<int>(type: "int", nullable: true),
                    paper_ticket_number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    parked_by_employee_id = table.Column<long>(type: "bigint", nullable: false),
                    other_receiver_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    other_receiver_document_enc = table.Column<byte[]>(type: "varbinary(512)", maxLength: 512, nullable: true),
                    expected_return_date = table.Column<DateTime>(type: "datetime2", nullable: true),
                    note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    status = table.Column<int>(type: "int", nullable: false),
                    received_by_employee_id = table.Column<long>(type: "bigint", nullable: false),
                    received_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    cancelled_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    cancelled_by = table.Column<long>(type: "bigint", nullable: true),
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
                    table.PrimaryKey("PK_parking_requests", x => x.id);
                    table.ForeignKey(
                        name: "FK_parking_requests_employees_parked_by_employee_id",
                        column: x => x.parked_by_employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_requests_employees_received_by_employee_id",
                        column: x => x.received_by_employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_requests_lots_lot_id",
                        column: x => x.lot_id,
                        principalSchema: "parking",
                        principalTable: "lots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_requests_sites_site_id",
                        column: x => x.site_id,
                        principalSchema: "core",
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_parking_requests_vehicle_types_vehicle_type_id",
                        column: x => x.vehicle_type_id,
                        principalSchema: "parking",
                        principalTable: "vehicle_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "request_events",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    request_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<int>(type: "int", nullable: false),
                    changes = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_request_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_request_events_parking_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "parking",
                        principalTable: "parking_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "request_photos",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    request_id = table.Column<long>(type: "bigint", nullable: false),
                    storage_key = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    content_type = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    checksum = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    remove_reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_request_photos", x => x.id);
                    table.ForeignKey(
                        name: "FK_request_photos_parking_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "parking",
                        principalTable: "parking_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lots_site_location_id",
                schema: "parking",
                table: "lots",
                column: "site_location_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_lot_id",
                schema: "parking",
                table: "parking_requests",
                column: "lot_id");

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_number",
                schema: "parking",
                table: "parking_requests",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_parked_by_employee_id",
                schema: "parking",
                table: "parking_requests",
                column: "parked_by_employee_id");

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_received_by_employee_id",
                schema: "parking",
                table: "parking_requests",
                column: "received_by_employee_id");

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_request_key",
                schema: "parking",
                table: "parking_requests",
                column: "request_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_site_id_document_hash",
                schema: "parking",
                table: "parking_requests",
                columns: new[] { "site_id", "document_hash" });

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_site_id_plate_key",
                schema: "parking",
                table: "parking_requests",
                columns: new[] { "site_id", "plate_key" },
                unique: true,
                filter: "[status] = 0 AND [is_deleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_site_id_status_received_at",
                schema: "parking",
                table: "parking_requests",
                columns: new[] { "site_id", "status", "received_at" });

            migrationBuilder.CreateIndex(
                name: "IX_parking_requests_vehicle_type_id",
                schema: "parking",
                table: "parking_requests",
                column: "vehicle_type_id");

            migrationBuilder.CreateIndex(
                name: "IX_request_events_request_id",
                schema: "parking",
                table: "request_events",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "IX_request_photos_request_id",
                schema: "parking",
                table: "request_photos",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "IX_vehicle_types_name",
                schema: "parking",
                table: "vehicle_types",
                column: "name",
                unique: true,
                filter: "[is_deleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_hash_keys",
                schema: "parking");

            migrationBuilder.DropTable(
                name: "request_events",
                schema: "parking");

            migrationBuilder.DropTable(
                name: "request_photos",
                schema: "parking");

            migrationBuilder.DropTable(
                name: "parking_requests",
                schema: "parking");

            migrationBuilder.DropTable(
                name: "lots",
                schema: "parking");

            migrationBuilder.DropTable(
                name: "vehicle_types",
                schema: "parking");
        }
    }
}
