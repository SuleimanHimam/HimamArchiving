using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class EmailNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveries_NotificationId",
                table: "NotificationDeliveries");

            migrationBuilder.AddColumn<bool>(
                name: "EmailMuted",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "NotificationEmail",
                table: "Users",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "NotificationDeliveries",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Attempts",
                table: "NotificationDeliveries",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextAttemptAt",
                table: "NotificationDeliveries",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "State",
                table: "NotificationDeliveries",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "EmailMutedTopics",
                table: "Institutions",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_Channel_State",
                table: "NotificationDeliveries",
                columns: new[] { "Channel", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_NotificationId_Channel",
                table: "NotificationDeliveries",
                columns: new[] { "NotificationId", "Channel" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveries_Channel_State",
                table: "NotificationDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_NotificationDeliveries_NotificationId_Channel",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "EmailMuted",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NotificationEmail",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "Attempts",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "NextAttemptAt",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "State",
                table: "NotificationDeliveries");

            migrationBuilder.DropColumn(
                name: "EmailMutedTopics",
                table: "Institutions");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationDeliveries_NotificationId",
                table: "NotificationDeliveries",
                column: "NotificationId");
        }
    }
}
