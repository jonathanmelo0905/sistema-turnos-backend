using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class Suscripciones : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BillingCycle",
                table: "Businesses",
                type: "varchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Monthly")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "ContractPrice",
                table: "Businesses",
                type: "decimal(12,2)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaidUntil",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PlanStartedAt",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PriceLockedUntil",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PriceNoticeSentAt",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SubscriptionPayments",
                columns: table => new
                {
                    PaymentId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Amount = table.Column<decimal>(type: "decimal(12,2)", nullable: false),
                    PaidAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    PeriodFrom = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    PeriodTo = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    PlanName = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Cycle = table.Column<string>(type: "varchar(10)", maxLength: 10, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Method = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reference = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Note = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RecordedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    VoidedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    VoidReason = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionPayments", x => x.PaymentId);
                    table.ForeignKey(
                        name: "FK_SubscriptionPayments_Businesses_BusinessId",
                        column: x => x.BusinessId,
                        principalTable: "Businesses",
                        principalColumn: "BusinessId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionPayments_Business_PaidAt",
                table: "SubscriptionPayments",
                columns: new[] { "BusinessId", "PaidAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionPayments_PaidAt",
                table: "SubscriptionPayments",
                column: "PaidAt");

            // Empresas ya aprobadas: el plan empezó al aprobarlas, mensual, con el precio publicado hoy y fijo un año.
            // Sin pagos registrados: quedan con el pago del inicio pendiente hasta que el operador lo confirme o ajuste.
            // Nombres de tabla con mayúscula: Railway distingue mayúsculas (lower_case_table_names=0).
            migrationBuilder.Sql(@"UPDATE Businesses b JOIN Plans p ON p.PlanId = b.PlanId
                SET b.PlanStartedAt = DATE(COALESCE(b.ReviewedAt, b.CreatedAt)),
                    b.ContractPrice = p.Price,
                    b.PriceLockedUntil = DATE_ADD(DATE(COALESCE(b.ReviewedAt, b.CreatedAt)), INTERVAL 1 YEAR)
                WHERE b.Status = 'Approved' AND b.PlanStartedAt IS NULL;");

            migrationBuilder.Sql(@"INSERT INTO SiteFaqs (Question, Answer, SortOrder, Active)
                SELECT '¿El precio de mi plan puede cambiar?', 'El precio con el que empiezas se mantiene fijo durante el primer año. Al cumplir cada año, tu plan pasa al precio publicado en ese momento y queda fijo otros 12 meses; si va a cambiar, te avisamos por correo con 30 días de anticipación.', 7, 1
                FROM DUAL WHERE NOT EXISTS (SELECT 1 FROM SiteFaqs WHERE Question = '¿El precio de mi plan puede cambiar?');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DELETE FROM SiteFaqs WHERE Question = '¿El precio de mi plan puede cambiar?';");
            migrationBuilder.DropTable(
                name: "SubscriptionPayments");

            migrationBuilder.DropColumn(
                name: "BillingCycle",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "ContractPrice",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "PaidUntil",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "PlanStartedAt",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "PriceLockedUntil",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "PriceNoticeSentAt",
                table: "Businesses");
        }
    }
}
