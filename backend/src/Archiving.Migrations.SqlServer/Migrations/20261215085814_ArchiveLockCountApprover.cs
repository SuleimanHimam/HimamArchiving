using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ArchiveLockCountApprover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LockedAtUtc",
                table: "Documents",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Paper",
                table: "DispositionCertificates",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaperBoxCode",
                table: "DispositionCertificates",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaperNote",
                table: "DispositionCertificates",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "custodian_employee_id",
                schema: "supply",
                table: "count_cycles",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "barred_user_ids",
                schema: "core",
                table: "approval_requests",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_count_cycles_custodian_employee_id",
                schema: "supply",
                table: "count_cycles",
                column: "custodian_employee_id");

            migrationBuilder.AddForeignKey(
                name: "FK_count_cycles_employees_custodian_employee_id",
                schema: "supply",
                table: "count_cycles",
                column: "custodian_employee_id",
                principalSchema: "core",
                principalTable: "employees",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // What is archived already is locked too: copies of letters, what the archive holds, and what a renewal put back in use.
            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE d SET LockedAtUtc = d.CreatedAt
                FROM Documents d
                WHERE d.Status IN (SELECT v FROM (VALUES (2), (3), (4)) x(v))
                   OR EXISTS (SELECT 1 FROM InternalMails m WHERE m.ArchivedDocumentId = d.Id)
                   OR EXISTS (SELECT 1 FROM DiwanMails m WHERE m.ArchivedDocumentId = d.Id)
                   OR EXISTS (SELECT 1 FROM DispositionRequests r WHERE r.DocumentId = d.Id AND r.RequestedAction = 1 AND r.Status = 4);')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_count_cycles_employees_custodian_employee_id",
                schema: "supply",
                table: "count_cycles");

            migrationBuilder.DropIndex(
                name: "IX_count_cycles_custodian_employee_id",
                schema: "supply",
                table: "count_cycles");

            migrationBuilder.DropColumn(
                name: "LockedAtUtc",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "Paper",
                table: "DispositionCertificates");

            migrationBuilder.DropColumn(
                name: "PaperBoxCode",
                table: "DispositionCertificates");

            migrationBuilder.DropColumn(
                name: "PaperNote",
                table: "DispositionCertificates");

            migrationBuilder.DropColumn(
                name: "custodian_employee_id",
                schema: "supply",
                table: "count_cycles");

            migrationBuilder.DropColumn(
                name: "barred_user_ids",
                schema: "core",
                table: "approval_requests");
        }
    }
}
