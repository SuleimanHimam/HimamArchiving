using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class PunchReviewAndCorrections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "decided_at",
                schema: "hr",
                table: "attendance_punches",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "decided_by",
                schema: "hr",
                table: "attendance_punches",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "decision",
                schema: "hr",
                table: "attendance_punches",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "decision_note",
                schema: "hr",
                table: "attendance_punches",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "punch_corrections",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    employee_id = table.Column<long>(type: "bigint", nullable: false),
                    punch_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    approval_request_id = table.Column<long>(type: "bigint", nullable: true),
                    decided_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    decision_note = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    punch_id = table.Column<long>(type: "bigint", nullable: true),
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
                    table.PrimaryKey("PK_punch_corrections", x => x.id);
                    table.ForeignKey(
                        name: "FK_punch_corrections_approval_requests_approval_request_id",
                        column: x => x.approval_request_id,
                        principalSchema: "core",
                        principalTable: "approval_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_punch_corrections_attendance_punches_punch_id",
                        column: x => x.punch_id,
                        principalSchema: "hr",
                        principalTable: "attendance_punches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_punch_corrections_employees_employee_id",
                        column: x => x.employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refused_punches",
                schema: "hr",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    employee_id = table.Column<long>(type: "bigint", nullable: false),
                    attempted_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    reason = table.Column<int>(type: "int", nullable: false),
                    site_id = table.Column<long>(type: "bigint", nullable: true),
                    distance_meters = table.Column<int>(type: "int", nullable: true),
                    accuracy_meters = table.Column<int>(type: "int", nullable: true),
                    device_id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    device_info = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ip_address = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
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
                    table.PrimaryKey("PK_refused_punches", x => x.id);
                    table.ForeignKey(
                        name: "FK_refused_punches_employees_employee_id",
                        column: x => x.employee_id,
                        principalSchema: "core",
                        principalTable: "employees",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_refused_punches_sites_site_id",
                        column: x => x.site_id,
                        principalSchema: "core",
                        principalTable: "sites",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_punch_corrections_approval_request_id",
                schema: "hr",
                table: "punch_corrections",
                column: "approval_request_id");

            migrationBuilder.CreateIndex(
                name: "IX_punch_corrections_employee_id_punch_at",
                schema: "hr",
                table: "punch_corrections",
                columns: new[] { "employee_id", "punch_at" });

            migrationBuilder.CreateIndex(
                name: "IX_punch_corrections_punch_id",
                schema: "hr",
                table: "punch_corrections",
                column: "punch_id");

            migrationBuilder.CreateIndex(
                name: "IX_refused_punches_employee_id_attempted_at",
                schema: "hr",
                table: "refused_punches",
                columns: new[] { "employee_id", "attempted_at" });

            migrationBuilder.CreateIndex(
                name: "IX_refused_punches_site_id",
                schema: "hr",
                table: "refused_punches",
                column: "site_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "punch_corrections",
                schema: "hr");

            migrationBuilder.DropTable(
                name: "refused_punches",
                schema: "hr");

            migrationBuilder.DropColumn(
                name: "decided_at",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "decided_by",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "decision",
                schema: "hr",
                table: "attendance_punches");

            migrationBuilder.DropColumn(
                name: "decision_note",
                schema: "hr",
                table: "attendance_punches");
        }
    }
}
