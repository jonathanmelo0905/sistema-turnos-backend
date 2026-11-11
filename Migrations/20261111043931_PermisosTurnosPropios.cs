using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PermisosTurnosPropios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "PermissionId", "Code", "Description" },
                values: new object[,]
                {
                    { 9, "appointments.cancel", "Cancelar sus turnos" },
                    { 10, "appointments.noshow", "Marcar \"No asistió\" en sus turnos" },
                    { 11, "appointments.reschedule", "Reprogramar sus turnos (otra fecha u hora)" },
                    { 12, "appointments.transfer", "Ceder sus turnos a un compañero" },
                    { 13, "appointments.changeservice", "Cambiar el servicio de sus turnos" },
                    { 14, "appointments.book", "Agendar turnos en su agenda desde el panel" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 9);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 10);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 11);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 12);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 13);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 14);
        }
    }
}
