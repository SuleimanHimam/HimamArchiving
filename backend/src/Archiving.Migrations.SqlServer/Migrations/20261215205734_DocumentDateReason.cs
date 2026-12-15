using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class DocumentDateReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DateReason",
                table: "Documents",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StatusBeforeDisposal",
                table: "Documents",
                type: "int",
                nullable: true);

            // QA 90. What the archive sent back is in no box, and a document somebody asked to destroy waits for that decision.
            migrationBuilder.Sql("""
                EXEC(N'DECLARE @boxes TABLE (Id bigint);
                INSERT INTO @boxes SELECT DISTINCT BoxId FROM Documents WHERE BoxId IS NOT NULL AND Status = 1 AND ArchiveReturnReason IS NOT NULL;
                UPDATE Documents SET BoxId = NULL WHERE BoxId IS NOT NULL AND Status = 1 AND ArchiveReturnReason IS NOT NULL;
                UPDATE b SET CurrentCount = (SELECT COUNT(*) FROM Documents d WHERE d.BoxId = b.Id AND d.IsDeleted = 0) FROM Boxes b WHERE b.Id IN (SELECT Id FROM @boxes);
                UPDATE d SET StatusBeforeDisposal = d.Status, Status = 3 FROM Documents d
                WHERE d.IsTombstone = 0 AND d.IsDeleted = 0 AND d.Status IN (1, 2)
                  AND EXISTS (SELECT 1 FROM DispositionRequests r WHERE r.DocumentId = d.Id AND r.RequestedAction = 0 AND r.Status IN (0, 1));')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The version before this one did not keep a document waiting for its destruction in a status of its own.
            migrationBuilder.Sql("""
                EXEC(N'UPDATE Documents SET Status = StatusBeforeDisposal WHERE Status = 3 AND StatusBeforeDisposal IS NOT NULL;')
                """);

            migrationBuilder.DropColumn(
                name: "StatusBeforeDisposal",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "DateReason",
                table: "Documents");
        }
    }
}
