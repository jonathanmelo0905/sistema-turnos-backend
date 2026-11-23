using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PermisoAjustarDuracion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "PermissionId", "Code", "Description" },
                values: new object[] { 20, "appointments.adjustduration", "Ajustar la duración de sus turnos (liberar el tiempo que sobra)" });

            // Los Encargados que ya existen lo reciben (por defecto de su rol); los Colaboradores no: se les da en Permisos.
            // Lo otorga el propietario principal de la empresa (o la misma persona si no lo tiene).
            migrationBuilder.Sql(@"
INSERT IGNORE INTO UserPermissions (UserId, PermissionId, GrantedAt, GrantedByUserId)
SELECT u.UserId, 20, UTC_TIMESTAMP(6), COALESCE(b.OwnerUserId, u.UserId)
FROM Users u
JOIN Businesses b ON b.BusinessId = u.BusinessId
WHERE u.Role = 'Encargado';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 20);
        }
    }
}
