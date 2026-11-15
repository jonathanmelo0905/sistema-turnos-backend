using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class DescuentosYAnticipos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ConsentNote",
                table: "WorkerAdvances",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "WorkerConsent",
                table: "WorkerAdvances",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "ConsentNote",
                table: "PayClosureAdjustments",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Group",
                table: "PayClosureAdjustments",
                type: "varchar(15)",
                maxLength: 15,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "PayClosureAdjustments",
                type: "varchar(25)",
                maxLength: 25,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "WorkerConsent",
                table: "PayClosureAdjustments",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "DeductionCap",
                table: "Businesses",
                type: "decimal(12,2)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WorkerAdvanceApplications",
                columns: table => new
                {
                    ApplicationId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AdvanceId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ClosureId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Amount = table.Column<decimal>(type: "decimal(12,2)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkerAdvanceApplications", x => x.ApplicationId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_WorkerAdvanceApplications_Advance",
                table: "WorkerAdvanceApplications",
                column: "AdvanceId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkerAdvanceApplications_Closure",
                table: "WorkerAdvanceApplications",
                column: "ClosureId");
        
            // T12: los anticipos ya descontados (completos, en un cierre) pasan a la tabla de aplicaciones
            migrationBuilder.Sql(@"INSERT INTO WorkerAdvanceApplications (ApplicationId, BusinessId, AdvanceId, ClosureId, UserId, Amount, CreatedAt)
                SELECT UUID(), a.BusinessId, a.AdvanceId, a.ClosureId, a.UserId, a.Amount, UTC_TIMESTAMP(6)
                FROM WorkerAdvances a WHERE a.ClosureId IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WorkerAdvanceApplications");

            migrationBuilder.DropColumn(
                name: "ConsentNote",
                table: "WorkerAdvances");

            migrationBuilder.DropColumn(
                name: "WorkerConsent",
                table: "WorkerAdvances");

            migrationBuilder.DropColumn(
                name: "ConsentNote",
                table: "PayClosureAdjustments");

            migrationBuilder.DropColumn(
                name: "Group",
                table: "PayClosureAdjustments");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "PayClosureAdjustments");

            migrationBuilder.DropColumn(
                name: "WorkerConsent",
                table: "PayClosureAdjustments");

            migrationBuilder.DropColumn(
                name: "DeductionCap",
                table: "Businesses");
        }
    }
}
