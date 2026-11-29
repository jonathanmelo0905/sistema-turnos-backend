using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PaqueteTurnos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BundleId",
                table: "Appointments",
                type: "char(36)",
                nullable: true,
                collation: "utf8mb4_0900_ai_ci")
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "BundleIndex",
                table: "Appointments",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BundleKind",
                table: "Appointments",
                type: "varchar(20)",
                maxLength: 20,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Appointments_BundleId",
                table: "Appointments",
                column: "BundleId");

            // Turnos ya reservados en paquete: se reconocen por la nota de creación del historial
            // ("Experiencia completa (k de N): ..." o "Servicios seguidos (k de N): ..."). Los tramos de una misma
            // reserva comparten empresa, cliente, CreatedAt (ReservarAsync usa el mismo instante) y día del turno
            // (las pruebas reservan dos paquetes del mismo cliente en el mismo segundo, en días distintos).
            migrationBuilder.Sql(@"
CREATE TEMPORARY TABLE tmp_paquete_turnos AS
SELECT a.AppointmentId, a.BusinessId, a.ClientId, a.CreatedAt, DATE(a.DateTimeStart) AS Dia,
       CASE WHEN h.Note LIKE 'Experiencia completa (%' THEN 'Experiencia' ELSE 'Seguidos' END AS Kind,
       CAST(SUBSTRING_INDEX(SUBSTRING(h.Note, LOCATE('(', h.Note) + 1), ' de ', 1) AS UNSIGNED) AS Idx
FROM Appointments a
JOIN AppointmentHistory h ON h.AppointmentId = a.AppointmentId AND h.Action = 'Created'
WHERE h.Note LIKE 'Experiencia completa (%' OR h.Note LIKE 'Servicios seguidos (%';");
            migrationBuilder.Sql(@"
CREATE TEMPORARY TABLE tmp_paquete_grupos AS
SELECT BusinessId, ClientId, CreatedAt, Dia, Kind, UUID() AS BundleId
FROM tmp_paquete_turnos GROUP BY BusinessId, ClientId, CreatedAt, Dia, Kind;");
            migrationBuilder.Sql(@"
UPDATE Appointments a
JOIN tmp_paquete_turnos t ON t.AppointmentId = a.AppointmentId
JOIN tmp_paquete_grupos g ON g.BusinessId = t.BusinessId AND g.ClientId = t.ClientId AND g.CreatedAt = t.CreatedAt AND g.Dia = t.Dia AND g.Kind = t.Kind
SET a.BundleId = g.BundleId, a.BundleKind = t.Kind, a.BundleIndex = t.Idx
WHERE a.BundleId IS NULL;");
            migrationBuilder.Sql("DROP TEMPORARY TABLE tmp_paquete_grupos;");
            migrationBuilder.Sql("DROP TEMPORARY TABLE tmp_paquete_turnos;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Appointments_BundleId",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "BundleId",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "BundleIndex",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "BundleKind",
                table: "Appointments");
        }
    }
}
