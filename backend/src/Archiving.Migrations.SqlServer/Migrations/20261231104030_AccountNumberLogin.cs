using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Archiving.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AccountNumberLogin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Users_Email",
                table: "Users");

            migrationBuilder.AddColumn<string>(
                name: "AccountNumber",
                table: "Users",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Every account already linked to an employee signs in with that employee's number from now on.
            // A number held by two linked employees is left out rather than given to either.
            migrationBuilder.Sql(@"
UPDATE u SET u.[AccountNumber] = UPPER(LTRIM(RTRIM(e.[employee_number])))
FROM [Users] u
JOIN [core].[employees] e ON e.[user_id] = u.[Id] AND e.[is_deleted] = 0
WHERE u.[AccountNumber] IS NULL
  AND LEN(LTRIM(RTRIM(e.[employee_number]))) BETWEEN 1 AND 30
  AND NOT EXISTS (
      SELECT 1 FROM [core].[employees] d
      WHERE d.[is_deleted] = 0 AND d.[user_id] IS NOT NULL AND d.[id] <> e.[id]
        AND UPPER(LTRIM(RTRIM(d.[employee_number]))) = UPPER(LTRIM(RTRIM(e.[employee_number]))));");

            migrationBuilder.CreateIndex(
                name: "IX_Users_AccountNumber",
                table: "Users",
                column: "AccountNumber",
                unique: true,
                filter: "[AccountNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true,
                filter: "[Email] <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Users_AccountNumber",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_Users_Email",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "AccountNumber",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "Users");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);
        }
    }
}
