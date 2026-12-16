using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class DocumentSearchIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Documents",
                type: "nvarchar(max)",
                maxLength: 256,
                nullable: true,
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<DateTime>(
                name: "WordsIndexedAt",
                table: "DocumentAttachments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SearchWords",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Word = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SearchWords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DocumentWords",
                columns: table => new
                {
                    WordId = table.Column<int>(type: "int", nullable: false),
                    DocumentId = table.Column<long>(type: "bigint", nullable: false),
                    AttachmentId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentWords", x => new { x.WordId, x.DocumentId, x.AttachmentId });
                    table.ForeignKey(
                        name: "FK_DocumentWords_DocumentAttachments_AttachmentId",
                        column: x => x.AttachmentId,
                        principalTable: "DocumentAttachments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DocumentWords_SearchWords_WordId",
                        column: x => x.WordId,
                        principalTable: "SearchWords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentAttachments_WordsIndexedAt",
                table: "DocumentAttachments",
                column: "WordsIndexedAt");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentWords_AttachmentId",
                table: "DocumentWords",
                column: "AttachmentId");

            migrationBuilder.CreateIndex(
                name: "IX_SearchWords_Word",
                table: "SearchWords",
                column: "Word",
                unique: true);

            // Word and Excel files were passed over, and the Arabic of a digital PDF was kept as it is drawn, left to right: both are
            // read again in the background. Scanned files keep what was recognised in them. (0 = waiting, 1 = done, 3 = passed over)
            migrationBuilder.Sql(@"UPDATE DocumentAttachments SET ExtractionStatus = 0
                WHERE ContentDestroyed = 0 AND ((ExtractionStatus = 3 AND FileExtension IN ('docx', 'xlsx')) OR (ExtractionStatus = 1 AND ExtractionSource = 'Embedded' AND FileExtension = 'pdf'))");
            migrationBuilder.Sql("UPDATE DocumentAttachments SET ExtractedText = NULL WHERE ContentDestroyed = 1 AND ExtractedText IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentWords");

            migrationBuilder.DropTable(
                name: "SearchWords");

            migrationBuilder.DropIndex(
                name: "IX_DocumentAttachments_WordsIndexedAt",
                table: "DocumentAttachments");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "WordsIndexedAt",
                table: "DocumentAttachments");
        }
    }
}
