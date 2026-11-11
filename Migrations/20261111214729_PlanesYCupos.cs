using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PlanesYCupos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsWorker",
                table: "Users",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxStaff",
                table: "Plans",
                type: "int",
                nullable: false,
                defaultValue: 5);

            // Quien ya tiene servicios asignados atiende (trabajador); el resto queda como administrativo.
            // Nombres de tabla con mayúscula: Railway distingue mayúsculas (lower_case_table_names=0).
            migrationBuilder.Sql(@"UPDATE Users u SET u.IsWorker = EXISTS (SELECT 1 FROM UserServices us WHERE us.UserId = u.UserId);");

            // Botón de los planes (lleva al registro) y la pregunta frecuente sobre cambiar de plan; nueva pregunta sobre los cupos
            migrationBuilder.Sql(@"UPDATE Plans SET CtaText = 'Empezar con Básico' WHERE PlanId = 1;");
            migrationBuilder.Sql(@"UPDATE Plans SET CtaText = 'Empezar con Equipo' WHERE PlanId = 2;");
            migrationBuilder.Sql(@"UPDATE Plans SET CtaText = 'Empezar con Empresa' WHERE PlanId = 3;");
            migrationBuilder.Sql(@"UPDATE SiteFaqs SET Answer = 'Sí. Todos los planes incluyen todas las funciones; solo cambia cuántas personas activas puedes tener. Si tu equipo crece, escríbenos y te pasamos al plan siguiente.' WHERE Question = '¿Puedo cambiar de plan después?';");
            migrationBuilder.Sql(@"INSERT INTO SiteFaqs (Question, Answer, SortOrder, Active)
                SELECT '¿Qué cuenta como trabajador activo?', 'Cada persona que atiende clientes y está activa en tu equipo, incluido tú si atiendes. Además puedes tener hasta 5 administrativos activos (recepción, contabilidad o quien gestione sin atender). Las personas desactivadas no cuentan: no reciben turnos, pero las sigues viendo y puedes volver a activarlas cuando haya cupo.', 6, 1
                FROM DUAL WHERE NOT EXISTS (SELECT 1 FROM SiteFaqs WHERE Question = '¿Qué cuenta como trabajador activo?');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DELETE FROM SiteFaqs WHERE Question = '¿Qué cuenta como trabajador activo?';");
            migrationBuilder.DropColumn(
                name: "IsWorker",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "MaxStaff",
                table: "Plans");
        }
    }
}
