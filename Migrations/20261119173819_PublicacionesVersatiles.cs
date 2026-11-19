using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PublicacionesVersatiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ActionValue",
                table: "BusinessPosts",
                type: "varchar(500)",
                maxLength: 500,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ButtonText",
                table: "BusinessPosts",
                type: "varchar(25)",
                maxLength: 25,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "Pinned",
                table: "BusinessPosts",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PromotionId",
                table: "BusinessPosts",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessPosts_PromotionId",
                table: "BusinessPosts",
                column: "PromotionId");

            migrationBuilder.AddForeignKey(
                name: "FK_BusinessPosts_Promotions_PromotionId",
                table: "BusinessPosts",
                column: "PromotionId",
                principalTable: "Promotions",
                principalColumn: "PromotionId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BusinessPosts_Promotions_PromotionId",
                table: "BusinessPosts");

            migrationBuilder.DropIndex(
                name: "IX_BusinessPosts_PromotionId",
                table: "BusinessPosts");

            migrationBuilder.DropColumn(
                name: "ActionValue",
                table: "BusinessPosts");

            migrationBuilder.DropColumn(
                name: "ButtonText",
                table: "BusinessPosts");

            migrationBuilder.DropColumn(
                name: "Pinned",
                table: "BusinessPosts");

            migrationBuilder.DropColumn(
                name: "PromotionId",
                table: "BusinessPosts");
        }
    }
}
