using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class ModoContingencia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CashContingencyByUserId",
                table: "Businesses",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "CashContingencyEndedAt",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CashContingencyFrom",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CashContingencyReason",
                table: "Businesses",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "CashContingencyUntil",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignNote",
                table: "AppointmentPayments",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "AssignedByUserId",
                table: "AppointmentPayments",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "AssignedToSessionAt",
                table: "AppointmentPayments",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WithoutCash",
                table: "AppointmentPayments",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        
            // La caja se exige siempre (T8): "cobrar sin caja" pasa a ser el modo contingencia
            migrationBuilder.Sql("UPDATE Businesses SET RequireOpenCash = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CashContingencyByUserId",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "CashContingencyEndedAt",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "CashContingencyFrom",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "CashContingencyReason",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "CashContingencyUntil",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "AssignNote",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "AssignedByUserId",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "AssignedToSessionAt",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "WithoutCash",
                table: "AppointmentPayments");
        }
    }
}
