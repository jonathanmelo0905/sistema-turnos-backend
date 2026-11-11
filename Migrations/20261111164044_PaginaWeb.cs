using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    /// <inheritdoc />
    public partial class PaginaWeb : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Active",
                table: "Plans",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "CtaText",
                table: "Plans",
                type: "varchar(40)",
                maxLength: 40,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Description",
                table: "Plans",
                type: "varchar(300)",
                maxLength: 300,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "Features",
                table: "Plans",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "Highlighted",
                table: "Plans",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsPublic",
                table: "Plans",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "PriceYearly",
                table: "Plans",
                type: "decimal(65,30)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "Plans",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "ShowOnLanding",
                table: "Businesses",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ContactRequests",
                columns: table => new
                {
                    ContactRequestId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "utf8mb4_0900_ai_ci")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessName = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    BusinessType = table.Column<string>(type: "varchar(80)", maxLength: 80, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Phone = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Email = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    City = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PlanId = table.Column<int>(type: "int", nullable: true),
                    Message = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Status = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OperatorNotes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContactRequests", x => x.ContactRequestId);
                    table.ForeignKey(
                        name: "FK_ContactRequests_Plans_PlanId",
                        column: x => x.PlanId,
                        principalTable: "Plans",
                        principalColumn: "PlanId",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SiteFaqs",
                columns: table => new
                {
                    FaqId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    Question = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Answer = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteFaqs", x => x.FaqId);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "SiteSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    BrandName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HeroTitle = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HeroSubtitle = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CtaText = table.Column<string>(type: "varchar(40)", maxLength: 40, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AboutText = table.Column<string>(type: "varchar(1500)", maxLength: 1500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    WhatsApp = table.Column<string>(type: "varchar(30)", maxLength: 30, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Email = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    City = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Instagram = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Facebook = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TikTok = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SiteSettings", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ContactRequests_PlanId",
                table: "ContactRequests",
                column: "PlanId");

            migrationBuilder.CreateIndex(
                name: "IX_ContactRequests_Status_CreatedAt",
                table: "ContactRequests",
                columns: new[] { "Status", "CreatedAt" });

            // Contenido inicial de la página web (el operador lo cambia en /plataforma/web).
            // No hay plan gratis: los tres planes incluyen todo y solo cambia cuántos trabajadores activos admiten
            // (MaxUsers 5, 10 y 20). El 1 es el que reciben las empresas nuevas. Los planes 2 y 3 (Pro/Premium de prueba
            // del esquema inicial, si existen) se sobrescriben. Precios definidos por el usuario (2026-11-11); el operador los cambia en /plataforma/web.
            migrationBuilder.Sql(@"INSERT INTO Plans (PlanId, Name, Description, MaxUsers, MaxAppointments, Price, PriceYearly, Features, CtaText, Highlighted, SortOrder, IsPublic, Active) VALUES
                (1, 'Básico', 'Para negocios pequeños que empiezan a recibir reservas en línea.', 5, 100000, 70000, 756000,
                 '[""Página de reservas con tu propio enlace"",""Agenda del equipo y horarios"",""Recordatorios automáticos por correo"",""WhatsApp asistido"",""Fichas de clientes y reseñas"",""Estadísticas y horas valle"",""Roles y permisos"",""Soporte continuo por WhatsApp"",""Mejoras y actualizaciones continuas""]',
                 'Elegir Básico', 0, 1, 1, 1),
                (2, 'Equipo', 'Para negocios con un equipo en crecimiento.', 10, 100000, 95000, 1026000,
                 '[""Página de reservas con tu propio enlace"",""Agenda del equipo y horarios"",""Recordatorios automáticos por correo"",""WhatsApp asistido"",""Fichas de clientes y reseñas"",""Estadísticas y horas valle"",""Roles y permisos"",""Soporte continuo por WhatsApp"",""Mejoras y actualizaciones continuas""]',
                 'Elegir Equipo', 1, 2, 1, 1),
                (3, 'Empresa', 'Para negocios con equipos grandes.', 20, 100000, 130000, 1404000,
                 '[""Página de reservas con tu propio enlace"",""Agenda del equipo y horarios"",""Recordatorios automáticos por correo"",""WhatsApp asistido"",""Fichas de clientes y reseñas"",""Estadísticas y horas valle"",""Roles y permisos"",""Soporte continuo por WhatsApp"",""Mejoras y actualizaciones continuas""]',
                 'Elegir Empresa', 0, 3, 1, 1)
                ON DUPLICATE KEY UPDATE Name = VALUES(Name), Description = VALUES(Description), MaxUsers = VALUES(MaxUsers),
                  Price = VALUES(Price), PriceYearly = VALUES(PriceYearly), Features = VALUES(Features), CtaText = VALUES(CtaText),
                  Highlighted = VALUES(Highlighted), SortOrder = VALUES(SortOrder), IsPublic = VALUES(IsPublic), Active = VALUES(Active);");
            migrationBuilder.Sql(@"INSERT IGNORE INTO SiteSettings (Id, BrandName, HeroTitle, HeroSubtitle, CtaText, AboutText, WhatsApp, Email, City, UpdatedAt) VALUES
                (1, 'Turnos', 'Tu agenda llena, sin llamadas ni mensajes perdidos',
                 'Tus clientes reservan solos desde tu propio enlace, a cualquier hora. Tú y tu equipo atienden con la agenda ordenada, recordatorios automáticos y cifras claras.',
                 'Solicitar información',
                 'Somos un equipo colombiano que crea herramientas sencillas para negocios de servicios. Acompañamos a cada empresa desde la configuración hasta su primera reserva, y seguimos mejorando la plataforma con lo que nos piden nuestros clientes.',
                 '3118893461', 'jonathanmelo0905@gmail.com', 'Villeta, Cundinamarca', UTC_TIMESTAMP());");
            migrationBuilder.Sql(@"INSERT INTO SiteFaqs (Question, Answer, SortOrder, Active) VALUES
                ('¿Mis clientes necesitan instalar algo o crear una cuenta?', 'No. Reservan desde el enlace de tu negocio en el navegador del celular, como invitados. Si quieren, pueden crear una contraseña para ver y gestionar sus turnos.', 1, 1),
                ('¿Cómo comparto mi página de reservas?', 'Cada negocio tiene su propio enlace con su nombre. Lo pones en tu Instagram, en el estado de WhatsApp o en un código QR en el local.', 2, 1),
                ('¿Puedo controlar lo que hace cada persona de mi equipo?', 'Sí. Hay roles de dueño, encargado y colaborador, y permisos para decidir quién cancela, reprograma o ve los datos de contacto de los clientes.', 3, 1),
                ('¿Cómo se recuerda a los clientes su turno?', 'La plataforma envía recordatorios por correo 24 horas antes (y opcionalmente 2 horas antes) con un botón para confirmar asistencia. Para quien no tiene correo, te avisa para escribirle por WhatsApp.', 4, 1),
                ('¿Puedo cambiar de plan después?', 'Sí. Todos los planes incluyen todas las funciones; solo cambia cuántos trabajadores activos puedes tener. Si tu equipo crece, pasas al plan siguiente cuando lo necesites.', 5, 1),
                ('¿Cuánto tarda empezar?', 'Puedes tener tu página lista el mismo día: registras el negocio, cargas servicios, horario y equipo, y la publicas.', 6, 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContactRequests");

            migrationBuilder.DropTable(
                name: "SiteFaqs");

            migrationBuilder.DropTable(
                name: "SiteSettings");

            migrationBuilder.DropColumn(
                name: "Active",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "CtaText",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "Description",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "Features",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "Highlighted",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "IsPublic",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "PriceYearly",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "SortOrder",
                table: "Plans");

            migrationBuilder.DropColumn(
                name: "ShowOnLanding",
                table: "Businesses");
        }
    }
}
