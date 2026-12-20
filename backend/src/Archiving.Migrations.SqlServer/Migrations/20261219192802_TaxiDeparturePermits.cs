using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class TaxiDeparturePermits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "parking");

            migrationBuilder.CreateTable(
                name: "departure_permits",
                schema: "parking",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    receipt_id = table.Column<long>(type: "bigint", nullable: true),
                    request_key = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    site_id = table.Column<long>(type: "bigint", nullable: false),
                    driver_permit_number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    driver_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    plate_number = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    plate_key = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    search_key = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    mobile_enc = table.Column<byte[]>(type: "varbinary(512)", maxLength: 512, nullable: true),
                    kind = table.Column<int>(type: "int", nullable: false),
                    movement = table.Column<int>(type: "int", nullable: false),
                    passenger_count = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    method = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    issued_by_employee_id = table.Column<long>(type: "bigint", nullable: false),
                    issued_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    print_count = table.Column<int>(type: "int", nullable: false),
                    gate_employee_id = table.Column<long>(type: "bigint", nullable: true),
                    departed_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    gate_passenger_count = table.Column<int>(type: "int", nullable: true),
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
                    table.PrimaryKey("PK_departure_permits", x => x.id);
                    table.ForeignKey(
                        name: "FK_departure_permits_employees_gate_employee_id",
                        column: x => x.gate_employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_departure_permits_employees_issued_by_employee_id",
                        column: x => x.issued_by_employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_departure_permits_sites_site_id",
                        column: x => x.site_id,
                        principalSchema: "core",
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_gate_employee_id",
                schema: "parking",
                table: "departure_permits",
                column: "gate_employee_id");

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_issued_at",
                schema: "parking",
                table: "departure_permits",
                column: "issued_at");

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_issued_by_employee_id",
                schema: "parking",
                table: "departure_permits",
                column: "issued_by_employee_id");

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_number",
                schema: "parking",
                table: "departure_permits",
                column: "number",
                unique: true,
                filter: "[number] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_receipt_id",
                schema: "parking",
                table: "departure_permits",
                column: "receipt_id",
                unique: true,
                filter: "[receipt_id] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_request_key",
                schema: "parking",
                table: "departure_permits",
                column: "request_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_site_id_plate_key",
                schema: "parking",
                table: "departure_permits",
                columns: new[] { "site_id", "plate_key" });

            migrationBuilder.CreateIndex(
                name: "IX_departure_permits_site_id_status_issued_at",
                schema: "parking",
                table: "departure_permits",
                columns: new[] { "site_id", "status", "issued_at" });

            // The cash desk knows a permit by its id. Applied again after a rollback, the table must not hand out ids whose
            // receipts are still there: the new permits would count as already paid.
            migrationBuilder.Sql("""
                DECLARE @next bigint = (SELECT MAX(source_id) + 1 FROM fin.receipts WHERE source_type = N'taxi.permit');
                IF @next IS NOT NULL DBCC CHECKIDENT (N'parking.departure_permits', RESEED, @next) WITH NO_INFOMSGS;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "departure_permits",
                schema: "parking");
        }
    }
}
