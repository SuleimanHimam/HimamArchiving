using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class SupplyOpeningPerWarehouse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "opening_locked_on",
                schema: "supply",
                table: "warehouses",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "warehouse_id",
                schema: "supply",
                table: "opening_balance_imports",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disposal_committee",
                schema: "supply",
                table: "documents",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disposal_reason",
                schema: "supply",
                table: "documents",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_opening_balance_imports_warehouse_id",
                schema: "supply",
                table: "opening_balance_imports",
                column: "warehouse_id");

            migrationBuilder.AddForeignKey(
                name: "FK_opening_balance_imports_warehouses_warehouse_id",
                schema: "supply",
                table: "opening_balance_imports",
                column: "warehouse_id",
                principalSchema: "supply",
                principalTable: "warehouses",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // One date locked them all until now: each warehouse takes it over.
            migrationBuilder.Sql("""
                EXEC(N'
                UPDATE w SET opening_locked_on = TRY_CONVERT(date, s.value)
                FROM supply.warehouses w CROSS JOIN supply.settings s
                WHERE s.[key] = N''opening_locked_on'' AND LEN(s.value) = 10;')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_opening_balance_imports_warehouses_warehouse_id",
                schema: "supply",
                table: "opening_balance_imports");

            migrationBuilder.DropIndex(
                name: "IX_opening_balance_imports_warehouse_id",
                schema: "supply",
                table: "opening_balance_imports");

            migrationBuilder.DropColumn(
                name: "opening_locked_on",
                schema: "supply",
                table: "warehouses");

            migrationBuilder.DropColumn(
                name: "warehouse_id",
                schema: "supply",
                table: "opening_balance_imports");

            migrationBuilder.DropColumn(
                name: "disposal_committee",
                schema: "supply",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "disposal_reason",
                schema: "supply",
                table: "documents");
        }
    }
}
