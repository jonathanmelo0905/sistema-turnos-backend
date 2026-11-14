using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class EtapasEmpresa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FirstPaymentGraceDays",
                table: "SiteSettings",
                type: "int",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<int>(
                name: "SetupDays",
                table: "SiteSettings",
                type: "int",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<int>(
                name: "TrialDays",
                table: "Plans",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "AutoPaused",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "SetupEndsAt",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "Businesses",
                type: "varchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Produccion")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "StageChangedAt",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TrialDays",
                table: "Businesses",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "TrialEndedNotified",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrialEndsAt",
                table: "Businesses",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TrialRequested",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FirstPaymentGraceDays",
                table: "SiteSettings");

            migrationBuilder.DropColumn(
                name: "SetupDays",
                table: "SiteSettings");

            migrationBuilder.DropColumn(
                name: "TrialDays",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "AutoPaused",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "SetupEndsAt",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "Stage",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "StageChangedAt",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "TrialDays",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "TrialEndedNotified",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "TrialEndsAt",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "TrialRequested",
                table: "Businesses");
        }
    }
}
