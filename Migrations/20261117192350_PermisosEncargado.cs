using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PermisosEncargado : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Solo datos: los Encargados que ya existen reciben los permisos por defecto de su rol (todos menos gestionar la
            // contabilidad, PermissionCodes.PorDefectoEncargado). No quita ni duplica nada (la llave es UserId + PermissionId).
            // Los otorga el propietario principal de la empresa (o la misma persona si la empresa no lo tiene).
            migrationBuilder.Sql(@"
INSERT IGNORE INTO UserPermissions (UserId, PermissionId, GrantedAt, GrantedByUserId)
SELECT u.UserId, p.PermissionId, UTC_TIMESTAMP(6), COALESCE(b.OwnerUserId, u.UserId)
FROM Users u
JOIN Businesses b ON b.BusinessId = u.BusinessId
JOIN Permissions p ON p.Code <> 'accounting.manage'
WHERE u.Role = 'Encargado';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // No se quitan: no se puede distinguir lo que se otorgó aquí de lo que el dueño ya había marcado
        }
    }
}
