using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class CumpleanosYAvisoServicios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "BirthDay",
                table: "Clients",
                type: "tinyint unsigned",
                nullable: true);

            migrationBuilder.AddColumn<byte>(
                name: "BirthMonth",
                table: "Clients",
                type: "tinyint unsigned",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AskBirthday",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ServiceNoticeText",
                table: "Businesses",
                type: "varchar(600)",
                maxLength: 600,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ServiceNoticeTitle",
                table: "Businesses",
                type: "varchar(90)",
                maxLength: 90,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "ShowServiceNotice",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BirthDay",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "BirthMonth",
                table: "Clients");

            migrationBuilder.DropColumn(
                name: "AskBirthday",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "ServiceNoticeText",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "ServiceNoticeTitle",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "ShowServiceNotice",
                table: "Businesses");
        }
    }
}
