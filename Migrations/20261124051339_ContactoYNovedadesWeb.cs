using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    // Solo datos de la página web de la plataforma (azuenda.com); el modelo no cambia.
    // - Contacto nuevo (pedido del usuario, 2026-11-24): WhatsApp 3125056639 y correo jonathanmelo@azuenda.com.
    //   Ese WhatsApp es también el de soporte del panel (MeController lee SiteSettings.WhatsApp).
    // - Lista de "Incluido en todos los planes" con las funciones nuevas: solo si sigue igual a la sembrada
    //   en PaginaWeb (si el operador la editó en /plataforma/web, se respeta).
    // - Preguntas frecuentes de las funciones nuevas: solo si no existe una con la misma pregunta.
    /// <inheritdoc />
    public partial class ContactoYNovedadesWeb : Migration
    {
        private const string CaracteristicasViejas =
            @"[""Página de reservas con tu propio enlace"",""Agenda del equipo y horarios"",""Recordatorios automáticos por correo"",""WhatsApp asistido"",""Fichas de clientes y reseñas"",""Estadísticas y horas valle"",""Roles y permisos"",""Soporte continuo por WhatsApp"",""Mejoras y actualizaciones continuas""]";

        private const string CaracteristicasNuevas =
            @"[""Página de reservas con tu propio enlace"",""Página web del negocio con fotos, equipo y novedades"",""Agenda del equipo y horarios"",""Experiencia completa: varios servicios en una sola reserva"",""Turno exprés para quien llega sin cita"",""Recordatorios automáticos por correo"",""WhatsApp asistido: el chat se abre con el mensaje listo"",""Fichas de clientes y reseñas"",""Promociones, cupones y tarjetas de regalo"",""Caja y cuentas del negocio (herramienta de apoyo)"",""Estadísticas y horas valle"",""Roles y permisos"",""Soporte continuo por WhatsApp"",""Mejoras y actualizaciones continuas""]";

        private static readonly (string Pregunta, string Respuesta)[] Preguntas =
        {
            ("¿Mis clientes pueden reservar varios servicios en una sola visita?",
             "Sí. Con la Experiencia completa eligen varios servicios seguidos (por ejemplo, corte, cejas y manicura) en una sola reserva, con una o varias personas del equipo. La plataforma arma el itinerario con las horas libres de cada una y tú decides si la activas y cuántos servicios se pueden juntar."),
            ("¿Qué pasa con los clientes que llegan sin cita?",
             "Los registras como turno exprés en segundos: eliges el cliente (o lo creas con nombre y celular), el servicio, quién atiende y la hora de hoy. Si el servicio ya terminó, lo cobras de una vez."),
            ("¿Puedo ofrecer promociones o tarjetas de regalo?",
             "Sí. Creas promociones y cupones con código, descuentos automáticos en las horas con poca demanda y tarjetas de regalo con su certificado y código QR para canjearlas en tu negocio."),
            ("¿La plataforma lleva la contabilidad de mi negocio?",
             "Te ayuda a llevar las cuentas: cobros, caja del día, gastos y pagos al equipo, con reportes y una exportación para tu contador. Es una herramienta de apoyo: no reemplaza la contabilidad profesional ni hace cálculos legales o de impuestos.")
        };

        // Compara como JSON (el panel guarda la lista con JsonSerializer, que escapa las tildes); el CASE evita
        // convertir a JSON una lista que no sea JSON válido.
        private static string CambiarCaracteristicas(string desde, string hacia) =>
            $"UPDATE Plans SET Features = '{hacia}' WHERE (CASE WHEN JSON_VALID(Features) THEN CAST(Features AS JSON) = CAST('{desde}' AS JSON) ELSE 0 END);";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"UPDATE SiteSettings SET WhatsApp = '3125056639', Email = 'jonathanmelo@azuenda.com', UpdatedAt = UTC_TIMESTAMP() WHERE Id = 1;");

            migrationBuilder.Sql(CambiarCaracteristicas(CaracteristicasViejas, CaracteristicasNuevas));

            foreach (var (pregunta, respuesta) in Preguntas)
                migrationBuilder.Sql($@"INSERT INTO SiteFaqs (Question, Answer, SortOrder, Active)
                    SELECT '{pregunta}', '{respuesta}', COALESCE((SELECT MAX(f.SortOrder) FROM SiteFaqs f), 0) + 1, 1 FROM DUAL
                    WHERE NOT EXISTS (SELECT 1 FROM SiteFaqs x WHERE x.Question = '{pregunta}');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"UPDATE SiteSettings SET WhatsApp = '3118893461' WHERE Id = 1 AND WhatsApp = '3125056639';");
            migrationBuilder.Sql(@"UPDATE SiteSettings SET Email = 'jonathanmelo0905@gmail.com' WHERE Id = 1 AND Email = 'jonathanmelo@azuenda.com';");
            migrationBuilder.Sql(CambiarCaracteristicas(CaracteristicasNuevas, CaracteristicasViejas));
            foreach (var (pregunta, _) in Preguntas)
                migrationBuilder.Sql($"DELETE FROM SiteFaqs WHERE Question = '{pregunta}';");
        }
    }
}
