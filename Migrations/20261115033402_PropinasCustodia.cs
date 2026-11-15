using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PropinasCustodia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "TipDeliveredCap",
                table: "Businesses",
                type: "decimal(12,2)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TipAlert",
                table: "AppointmentPayments",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TipApprovalNote",
                table: "AppointmentPayments",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "TipApprovedByUserId",
                table: "AppointmentPayments",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "TipStatus",
                table: "AppointmentPayments",
                type: "varchar(10)",
                maxLength: 10,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            // Cobros anteriores con propina (REGLAS-CONTABLES §9): en efectivo y con "propinas al momento"
            // (TipsPaidInClosure = 0) se tomaron como entregadas; todas las demás quedan en custodia.
            migrationBuilder.Sql(@"UPDATE AppointmentPayments p JOIN Businesses b ON b.BusinessId = p.BusinessId
                SET p.TipStatus = CASE WHEN p.Method = 'Efectivo' AND b.TipsPaidInClosure = 0 THEN 'Delivered' ELSE 'Held' END
                WHERE p.Tip > 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TipDeliveredCap",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "TipAlert",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "TipApprovalNote",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "TipApprovedByUserId",
                table: "AppointmentPayments");

            migrationBuilder.DropColumn(
                name: "TipStatus",
                table: "AppointmentPayments");
        }
    }
}
