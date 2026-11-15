using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class CajaFondoYTraslados : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "RetainedForNext",
                table: "CashSessions",
                type: "decimal(12,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AtClose",
                table: "CashMovements",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Nature",
                table: "CashMovements",
                type: "varchar(25)",
                maxLength: 25,
                nullable: false,
                defaultValue: "Other")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Place",
                table: "CashMovements",
                type: "varchar(10)",
                maxLength: 10,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReceiverName",
                table: "CashMovements",
                type: "varchar(120)",
                maxLength: 120,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "CashMovements",
                type: "varchar(80)",
                maxLength: 80,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AlterColumn<bool>(
                name: "RequireOpenCash",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "tinyint(1)",
                oldDefaultValue: false);

            // Decisión del usuario (2026-11-14): la caja abierta se exige siempre (se puede apagar en Ajustes; T8 lo
            // vuelve modo contingencia). Los movimientos manuales anteriores quedan con naturaleza "Other".
            migrationBuilder.Sql("UPDATE Businesses SET RequireOpenCash = 1;");

            migrationBuilder.AddColumn<decimal>(
                name: "CashTargetBase",
                table: "Businesses",
                type: "decimal(12,2)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SafeDeposits",
                columns: table => new
                {
                    DepositId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Date = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(12,2)", nullable: false),
                    Reference = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecordedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RecordedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    VoidedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    VoidReason = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    VoidedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SafeDeposits", x => x.DepositId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_CashMovements_Business_Place",
                table: "CashMovements",
                columns: new[] { "BusinessId", "Place" });

            migrationBuilder.CreateIndex(
                name: "IX_SafeDeposits_Business_Date",
                table: "SafeDeposits",
                columns: new[] { "BusinessId", "Date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SafeDeposits");

            migrationBuilder.DropIndex(
                name: "IX_CashMovements_Business_Place",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "RetainedForNext",
                table: "CashSessions");

            migrationBuilder.DropColumn(
                name: "AtClose",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "Nature",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "Place",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "ReceiverName",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "CashMovements");

            migrationBuilder.DropColumn(
                name: "CashTargetBase",
                table: "Businesses");

            migrationBuilder.AlterColumn<bool>(
                name: "RequireOpenCash",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "tinyint(1)",
                oldDefaultValue: true);
        }
    }
}
