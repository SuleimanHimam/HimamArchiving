using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class FinanceCashDesk : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "fin");

            migrationBuilder.CreateTable(
                name: "bank_deposits",
                schema: "fin",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    stream = table.Column<int>(type: "int", nullable: false),
                    site_id = table.Column<long>(type: "bigint", nullable: false),
                    deposit_date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    status = table.Column<int>(type: "int", nullable: false),
                    slip_number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    slip_amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    slip_storage_key = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    slip_content_type = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    slip_checksum = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    difference_reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    matched_by = table.Column<long>(type: "bigint", nullable: true),
                    matched_at = table.Column<DateTime>(type: "datetime2", nullable: true),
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
                    table.PrimaryKey("PK_bank_deposits", x => x.id);
                    table.ForeignKey(
                        name: "FK_bank_deposits_sites_site_id",
                        column: x => x.site_id,
                        principalSchema: "core",
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tariffs",
                schema: "fin",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    kind = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    from_date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    decision_number = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    decision_date = table.Column<DateTime>(type: "datetime2", nullable: true),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_tariffs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "shifts",
                schema: "fin",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    stream = table.Column<int>(type: "int", nullable: false),
                    site_id = table.Column<long>(type: "bigint", nullable: false),
                    cashier_employee_id = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    opened_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    closed_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    counted_cash = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    counted_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    expected_cash = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    expected_card = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    difference = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    difference_reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    return_reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    reconciled_by = table.Column<long>(type: "bigint", nullable: true),
                    reconciled_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    bank_deposit_id = table.Column<long>(type: "bigint", nullable: true),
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
                    table.PrimaryKey("PK_shifts", x => x.id);
                    table.ForeignKey(
                        name: "FK_shifts_bank_deposits_bank_deposit_id",
                        column: x => x.bank_deposit_id,
                        principalSchema: "fin",
                        principalTable: "bank_deposits",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_shifts_employees_cashier_employee_id",
                        column: x => x.cashier_employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_shifts_sites_site_id",
                        column: x => x.site_id,
                        principalSchema: "core",
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cash_counts",
                schema: "fin",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    cash_shift_id = table.Column<long>(type: "bigint", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_cash_counts", x => x.id);
                    table.ForeignKey(
                        name: "FK_cash_counts_shifts_cash_shift_id",
                        column: x => x.cash_shift_id,
                        principalSchema: "fin",
                        principalTable: "shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipts",
                schema: "fin",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    number = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    cash_shift_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<int>(type: "int", nullable: false),
                    tariff_id = table.Column<long>(type: "bigint", nullable: false),
                    source_type = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    source_id = table.Column<long>(type: "bigint", nullable: false),
                    reference = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    quantity = table.Column<int>(type: "int", nullable: false),
                    unit_amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    method = table.Column<int>(type: "int", nullable: false),
                    card_reference = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    issued_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    is_voided = table.Column<bool>(type: "bit", nullable: false),
                    reverses_receipt_id = table.Column<long>(type: "bigint", nullable: true),
                    void_reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_receipts", x => x.id);
                    table.ForeignKey(
                        name: "FK_receipts_receipts_reverses_receipt_id",
                        column: x => x.reverses_receipt_id,
                        principalSchema: "fin",
                        principalTable: "receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_receipts_shifts_cash_shift_id",
                        column: x => x.cash_shift_id,
                        principalSchema: "fin",
                        principalTable: "shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_receipts_tariffs_tariff_id",
                        column: x => x.tariff_id,
                        principalSchema: "fin",
                        principalTable: "tariffs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_bank_deposits_number",
                schema: "fin",
                table: "bank_deposits",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_bank_deposits_site_id",
                schema: "fin",
                table: "bank_deposits",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "IX_bank_deposits_status_stream_site_id",
                schema: "fin",
                table: "bank_deposits",
                columns: new[] { "status", "stream", "site_id" });

            migrationBuilder.CreateIndex(
                name: "IX_cash_counts_cash_shift_id",
                schema: "fin",
                table: "cash_counts",
                column: "cash_shift_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_cash_shift_id",
                schema: "fin",
                table: "receipts",
                column: "cash_shift_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_issued_at",
                schema: "fin",
                table: "receipts",
                column: "issued_at");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_number",
                schema: "fin",
                table: "receipts",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipts_reverses_receipt_id",
                schema: "fin",
                table: "receipts",
                column: "reverses_receipt_id",
                unique: true,
                filter: "[reverses_receipt_id] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_source_type_source_id_kind",
                schema: "fin",
                table: "receipts",
                columns: new[] { "source_type", "source_id", "kind" },
                unique: true,
                filter: "[is_voided] = 0 AND [reverses_receipt_id] IS NULL AND [is_deleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_receipts_tariff_id",
                schema: "fin",
                table: "receipts",
                column: "tariff_id");

            migrationBuilder.CreateIndex(
                name: "IX_shifts_bank_deposit_id",
                schema: "fin",
                table: "shifts",
                column: "bank_deposit_id");

            migrationBuilder.CreateIndex(
                name: "IX_shifts_cashier_employee_id_stream",
                schema: "fin",
                table: "shifts",
                columns: new[] { "cashier_employee_id", "stream" },
                unique: true,
                filter: "[status] = 0 AND [is_deleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_shifts_number",
                schema: "fin",
                table: "shifts",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_shifts_opened_at",
                schema: "fin",
                table: "shifts",
                column: "opened_at");

            migrationBuilder.CreateIndex(
                name: "IX_shifts_site_id",
                schema: "fin",
                table: "shifts",
                column: "site_id");

            migrationBuilder.CreateIndex(
                name: "IX_shifts_status_stream_site_id",
                schema: "fin",
                table: "shifts",
                columns: new[] { "status", "stream", "site_id" });

            migrationBuilder.CreateIndex(
                name: "IX_tariffs_kind_from_date",
                schema: "fin",
                table: "tariffs",
                columns: new[] { "kind", "from_date" },
                unique: true,
                filter: "[is_deleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cash_counts",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "receipts",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "shifts",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "tariffs",
                schema: "fin");

            migrationBuilder.DropTable(
                name: "bank_deposits",
                schema: "fin");
        }
    }
}
