using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class SalidasCajaFuerte : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Reference",
                table: "SafeDeposits",
                type: "varchar(80)",
                maxLength: 80,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "varchar(80)",
                oldMaxLength: 80)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "SafeDeposits",
                type: "varchar(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Bank")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReceiverName",
                table: "SafeDeposits",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RecipientDocument",
                table: "SafeDeposits",
                type: "varchar(512)",
                maxLength: 512,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "RecipientId",
                table: "SafeDeposits",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RecipientPhone",
                table: "SafeDeposits",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "RecipientUserId",
                table: "SafeDeposits",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Kind",
                table: "SafeDeposits");

            migrationBuilder.DropColumn(
                name: "ReceiverName",
                table: "SafeDeposits");

            migrationBuilder.DropColumn(
                name: "RecipientDocument",
                table: "SafeDeposits");

            migrationBuilder.DropColumn(
                name: "RecipientId",
                table: "SafeDeposits");

            migrationBuilder.DropColumn(
                name: "RecipientPhone",
                table: "SafeDeposits");

            migrationBuilder.DropColumn(
                name: "RecipientUserId",
                table: "SafeDeposits");

            migrationBuilder.UpdateData(
                table: "SafeDeposits",
                keyColumn: "Reference",
                keyValue: null,
                column: "Reference",
                value: "");

            migrationBuilder.AlterColumn<string>(
                name: "Reference",
                table: "SafeDeposits",
                type: "varchar(80)",
                maxLength: 80,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(80)",
                oldMaxLength: 80,
                oldNullable: true)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");
        }
    }
}
