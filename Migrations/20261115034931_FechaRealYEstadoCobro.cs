using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class FechaRealYEstadoCobro : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ChargeDecidedAt",
                table: "Appointments",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ChargeDecidedByUserId",
                table: "Appointments",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ChargeNote",
                table: "Appointments",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ChargeStatus",
                table: "Appointments",
                type: "varchar(12)",
                maxLength: 12,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "PriceBeforeCourtesy",
                table: "Appointments",
                type: "decimal(10,2)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CountedInSessionId",
                table: "AppointmentPayments",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "RegularizationApprovedByUserId",
                table: "AppointmentPayments",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RegularizationNote",
                table: "AppointmentPayments",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChargeDecidedAt",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ChargeDecidedByUserId",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ChargeNote",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "ChargeStatus",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "PriceBeforeCourtesy",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "CountedInSessionId",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "RegularizationApprovedByUserId",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "RegularizationNote",
                table: "AppointmentPayments");
        }
    }
}
