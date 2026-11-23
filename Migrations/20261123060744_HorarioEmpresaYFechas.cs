using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class HorarioEmpresaYFechas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FollowsBusinessSchedule",
                table: "Users",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LunchMaxMin",
                table: "Businesses",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LunchMinMin",
                table: "Businesses",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BusinessDateOverrides",
                columns: table => new
                {
                    OverrideId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Date = table.Column<DateTime>(type: "date", nullable: false),
                    Open = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    OpenTime = table.Column<string>(type: "varchar(8)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CloseTime = table.Column<string>(type: "varchar(8)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Reason = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AllStaff = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessDateOverrides", x => x.OverrideId);
                    table.ForeignKey(
                        name: "FK_BusinessDateOverrides_Businesses_BusinessId",
                        column: x => x.BusinessId,
                        principalTable: "Businesses",
                        principalColumn: "BusinessId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "UserDayEnds",
                columns: table => new
                {
                    DayEndId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Date = table.Column<DateTime>(type: "date", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UndoneAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserDayEnds", x => x.DayEndId);
                    table.ForeignKey(
                        name: "FK_UserDayEnds_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "UserScheduleProposals",
                columns: table => new
                {
                    ProposalId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DaysJson = table.Column<string>(type: "longtext", nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReviewedByUserId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReviewedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ReviewNote = table.Column<string>(type: "varchar(250)", maxLength: 250, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserScheduleProposals", x => x.ProposalId);
                    table.ForeignKey(
                        name: "FK_UserScheduleProposals_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "BusinessDateOverrideStaff",
                columns: table => new
                {
                    OverrideId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusinessDateOverrideStaff", x => new { x.OverrideId, x.UserId });
                    table.ForeignKey(
                        name: "FK_BusinessDateOverrideStaff_BusinessDateOverrides_OverrideId",
                        column: x => x.OverrideId,
                        principalTable: "BusinessDateOverrides",
                        principalColumn: "OverrideId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BusinessDateOverrideStaff_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDateOverrides_Business_Date",
                table: "BusinessDateOverrides",
                columns: new[] { "BusinessId", "Date" },
                unique: true);

            // Los festivos personalizados pasan a fechas especiales (todo el equipo, horario del día)
            migrationBuilder.Sql(@"INSERT INTO BusinessDateOverrides (OverrideId, BusinessId, Date, Open, AllStaff, CreatedAt)
                SELECT OverrideId, BusinessId, Date, Open, 1, CreatedAt FROM BusinessHolidayOverrides;");
            migrationBuilder.DropTable(
                name: "BusinessHolidayOverrides");

            migrationBuilder.CreateIndex(
                name: "IX_BusinessDateOverrideStaff_UserId",
                table: "BusinessDateOverrideStaff",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserDayEnds_User_Date",
                table: "UserDayEnds",
                columns: new[] { "UserId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_UserScheduleProposals_Business_Status",
                table: "UserScheduleProposals",
                columns: new[] { "BusinessId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_UserScheduleProposals_UserId",
                table: "UserScheduleProposals",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"CREATE TABLE BusinessHolidayOverrides (
                OverrideId char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
                BusinessId char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
                Date date NOT NULL, Open tinyint(1) NOT NULL, CreatedAt datetime(6) NOT NULL,
                PRIMARY KEY (OverrideId),
                UNIQUE KEY IX_BusinessHolidayOverrides_Business_Date (BusinessId, Date),
                CONSTRAINT FK_BusinessHolidayOverrides_Businesses_BusinessId FOREIGN KEY (BusinessId) REFERENCES Businesses (BusinessId) ON DELETE CASCADE
            ) CHARACTER SET utf8mb4;");
            migrationBuilder.Sql(@"INSERT INTO BusinessHolidayOverrides (OverrideId, BusinessId, Date, Open, CreatedAt)
                SELECT OverrideId, BusinessId, Date, Open, CreatedAt FROM BusinessDateOverrides;");

            migrationBuilder.DropTable(
                name: "BusinessDateOverrideStaff");

            migrationBuilder.DropTable(
                name: "UserDayEnds");

            migrationBuilder.DropTable(
                name: "UserScheduleProposals");

            migrationBuilder.DropTable(
                name: "BusinessDateOverrides");

            migrationBuilder.DropColumn(
                name: "FollowsBusinessSchedule",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "LunchMaxMin",
                table: "Businesses");

            migrationBuilder.DropColumn(
                name: "LunchMinMin",
                table: "Businesses");
        }
    }
}
