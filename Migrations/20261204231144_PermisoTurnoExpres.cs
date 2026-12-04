using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PermisoTurnoExpres : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "PermissionId", "Code", "Description" },
                values: new object[] { 24, "appointments.express", "Registrar turnos exprés en su agenda (clientes que llegan sin reserva)" });

            // Nadie pierde lo que ya podía hacer: lo reciben quienes hoy tienen «Agendar turnos» (14, que incluía el exprés)
            // y los Encargados (por defecto de su rol). Lo otorga el propietario principal (o la misma persona si no lo hay).
            migrationBuilder.Sql(@"
INSERT IGNORE INTO UserPermissions (UserId, PermissionId, GrantedAt, GrantedByUserId)
SELECT u.UserId, 24, UTC_TIMESTAMP(6), COALESCE(b.OwnerUserId, u.UserId)
FROM Users u
JOIN Businesses b ON b.BusinessId = u.BusinessId
WHERE u.Role = 'Encargado'
   OR EXISTS (SELECT 1 FROM UserPermissions up WHERE up.UserId = u.UserId AND up.PermissionId = 14);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM UserPermissions WHERE PermissionId = 24;");
            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 24);
        }
    }
}
