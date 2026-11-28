using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class JornadasEIntercambio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "AllowedShifts",
                table: "Services",
                type: "tinyint unsigned",
                nullable: false,
                // Los servicios que ya existen se reservan en las tres jornadas (Mañana 1 + Tarde 2 + Noche 4)
                defaultValue: (byte)7);

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "PermissionId", "Code", "Description" },
                values: new object[] { 22, "appointments.swap", "Intercambiar turnos que se cruzan entre dos personas (antes de empezar)" });

            // Los Encargados que ya existen lo reciben (viene por defecto con el rol; el dueño puede quitarlo)
            migrationBuilder.Sql(@"
                INSERT IGNORE INTO UserPermissions (UserId, PermissionId, GrantedAt, GrantedByUserId)
                SELECT u.UserId, 22, UTC_TIMESTAMP(6), COALESCE(b.OwnerUserId, u.UserId)
                FROM Users u JOIN Businesses b ON b.BusinessId = u.BusinessId
                WHERE u.Role = 'Encargado';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM UserPermissions WHERE PermissionId = 22;");

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "PermissionId",
                keyValue: 22);

            migrationBuilder.DropColumn(
                name: "AllowedShifts",
                table: "Services");
        }
    }
}
