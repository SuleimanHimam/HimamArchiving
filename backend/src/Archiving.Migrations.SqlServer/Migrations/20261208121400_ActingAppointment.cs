using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ActingAppointment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ActingUntil",
                table: "Positions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ActingUserId",
                table: "Positions",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Positions_ActingUserId",
                table: "Positions",
                column: "ActingUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Positions_Users_ActingUserId",
                table: "Positions",
                column: "ActingUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Positions_Users_ActingUserId",
                table: "Positions");

            migrationBuilder.DropIndex(
                name: "IX_Positions_ActingUserId",
                table: "Positions");

            migrationBuilder.DropColumn(
                name: "ActingUntil",
                table: "Positions");

            migrationBuilder.DropColumn(
                name: "ActingUserId",
                table: "Positions");
        }
    }
}
