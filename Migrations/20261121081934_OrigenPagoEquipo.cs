using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class OrigenPagoEquipo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "WorkerPayouts",
                type: "varchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Owner")
                .Annotation("MySql:CharSet", "utf8mb4");

            // Los pagos que ya existían: los ligados a una caja salieron de ella; el resto, de las cuentas de la empresa
            migrationBuilder.Sql("UPDATE WorkerPayouts SET Source = CASE WHEN CashSessionId IS NOT NULL THEN 'Cash' ELSE 'Accounts' END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Source",
                table: "WorkerPayouts");
        }
    }
}
