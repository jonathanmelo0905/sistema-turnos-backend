using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class Complementos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AddonId",
                table: "ContactRequests",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SiteAddons",
                columns: table => new
                {
                    AddonId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Name = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Icon = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PriceText = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteAddons", x => x.AddonId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ContactRequests_AddonId",
                table: "ContactRequests",
                column: "AddonId");

            migrationBuilder.AddForeignKey(
                name: "FK_ContactRequests_SiteAddons_AddonId",
                table: "ContactRequests",
                column: "AddonId",
                principalTable: "SiteAddons",
                principalColumn: "AddonId",
                onDelete: ReferentialAction.SetNull);

            // Primer complemento, sin precio público ("Consultar"): se cobra aparte del plan
            migrationBuilder.Sql(@"INSERT INTO SiteAddons (Name, Description, Icon, Status, PriceText, SortOrder, Active) VALUES
                ('Asistente de WhatsApp con IA', 'Tus clientes agendan, reprograman y cancelan escribiendo por WhatsApp, a cualquier hora, sin que tengas que responder.', 'smart_toy', 'ComingSoon', NULL, 1, 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ContactRequests_SiteAddons_AddonId",
                table: "ContactRequests");

            migrationBuilder.DropTable(
                name: "SiteAddons");

            migrationBuilder.DropIndex(
                name: "IX_ContactRequests_AddonId",
                table: "ContactRequests");

            migrationBuilder.DropColumn(
                name: "AddonId",
                table: "ContactRequests");
        }
    }
}
