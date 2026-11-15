using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class BaseComision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CommissionBase",
                table: "WorkerPayProfiles",
                type: "varchar(12)",
                maxLength: 12,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Base",
                table: "PayClosureLines",
                type: "varchar(12)",
                maxLength: 12,
                nullable: false,
                defaultValue: "Attended")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "ListPrice",
                table: "PayClosureLines",
                type: "decimal(12,2)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PaymentId",
                table: "PayClosureLines",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "BusinessCommissionBases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ValidFrom = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Base = table.Column<string>(type: "varchar(12)", maxLength: 12, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessCommissionBases", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessCommissionBases_Business_From",
                table: "BusinessCommissionBases",
                columns: new[] { "BusinessId", "ValidFrom" });
        
            // T11 (decisión 10): la base por defecto es "cobrado", también en los negocios existentes, desde el inicio del
            // periodo sin cerrar. Lo ya cerrado se liquidó "sobre lo atendido": queda así hasta el último cierre vigente.
            migrationBuilder.Sql(@"INSERT INTO BusinessCommissionBases (Id, BusinessId, ValidFrom, Base, CreatedAt)
                SELECT UUID(), b.BusinessId, '2000-01-01', 'Attended', UTC_TIMESTAMP(6) FROM Businesses b
                WHERE EXISTS (SELECT 1 FROM PayClosures c WHERE c.BusinessId = b.BusinessId AND c.VoidedAt IS NULL AND c.ReplacedByClosureId IS NULL);");
            migrationBuilder.Sql(@"INSERT INTO BusinessCommissionBases (Id, BusinessId, ValidFrom, Base, CreatedAt)
                SELECT UUID(), b.BusinessId,
                    COALESCE((SELECT DATE_ADD(MAX(c.`To`), INTERVAL 1 DAY) FROM PayClosures c
                              WHERE c.BusinessId = b.BusinessId AND c.VoidedAt IS NULL AND c.ReplacedByClosureId IS NULL), '2000-01-01'),
                    'Collected', UTC_TIMESTAMP(6)
                FROM Businesses b;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BusinessCommissionBases");

            migrationBuilder.DropColumn(
                name: "CommissionBase",
                table: "WorkerPayProfiles");

            migrationBuilder.DropColumn(
                name: "Base",
                table: "PayClosureLines");

            migrationBuilder.DropColumn(
                name: "ListPrice",
                table: "PayClosureLines");

            migrationBuilder.DropColumn(
                name: "PaymentId",
                table: "PayClosureLines");
        }
    }
}
