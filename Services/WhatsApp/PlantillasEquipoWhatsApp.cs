using AgendaApp.Context;

namespace AgendaApp.Services.WhatsApp
{
    public enum EventoEquipo { NuevaReserva, Cancelada, Cambiada, Confirmada }

    // Datos de la cita para el trabajador, ya formateados (null = texto de reserva). EnlaceAgenda es el sufijo después
    // de https://panel.azuenda.com/ (p. ej. "turnos?fecha=2026-12-05").
    public sealed record DatosEquipoWhatsApp
    {
        public string? Nombre { get; init; }
        public string? Empresa { get; init; }
        public string? Detalle { get; init; }
        public string? Fecha { get; init; }
        public string? Hora { get; init; }
        public string? Cliente { get; init; }
        public string? Servicio { get; init; }
        public string? EnlaceAgenda { get; init; }
    }

    // Avisos de WhatsApp al equipo: tipo de la campanita → plantilla (textos en docs/whatsapp-plantillas.md, sección Equipo).
    // Puro, con pruebas. Si cambia el orden o la cantidad de variables, hay que cambiar la plantilla en Meta.
    public static class PlantillasEquipoWhatsApp
    {
        public const string DominioBotones = "https://panel.azuenda.com/";

        public const string NuevaReserva = "equipo_nueva_reserva";
        public const string CitaCancelada = "equipo_cita_cancelada";
        public const string CitaCambiada = "equipo_cita_cambiada";
        public const string CitaConfirmada = "equipo_cita_confirmada";

        // Textos del detalle {{3}} (fijos: Meta revisa que las variables no sean texto libre del usuario)
        public const string PorLaWeb = "por la web";
        public const string DesdeElPanel = "desde el panel";
        public const string PorAprobar = "por aprobar: fuera del horario";
        public const string CanceloCliente = "la canceló el cliente";
        public const string CanceloNegocio = "la canceló el negocio";
        public const string CambioHora = "la cita cambió de hora";
        public const string ClienteReprogramo = "el cliente la reprogramó";
        public const string TeAsignaron = "te asignaron esta cita";
        public const string PasoAOtra = "esta cita pasó a otra persona";

        public const string SinNombre = "equipo";
        public const string SinCliente = "un cliente";

        // Qué aviso le toca a quien recibe la campanita. esDelTurno: la persona atiende hoy el turno (si no, es quien lo
        // tenía antes). null = este tipo de campanita no va por WhatsApp.
        public static (EventoEquipo Evento, string? Detalle)? Mapear(string tipo, bool esDelTurno, bool porAprobar) => tipo switch
        {
            NotificationTypes.WebBooking => (EventoEquipo.NuevaReserva, porAprobar ? PorAprobar : PorLaWeb),
            NotificationTypes.NewAppointment => (EventoEquipo.NuevaReserva, porAprobar ? PorAprobar : DesdeElPanel),
            NotificationTypes.AppointmentCancelled => (EventoEquipo.Cancelada, CanceloNegocio),
            NotificationTypes.ClientCancelled => (EventoEquipo.Cancelada, CanceloCliente),
            NotificationTypes.AppointmentMoved => (EventoEquipo.Cambiada, esDelTurno ? CambioHora : PasoAOtra),
            NotificationTypes.ClientRescheduled => (EventoEquipo.Cambiada, ClienteReprogramo),
            NotificationTypes.Reassigned => (EventoEquipo.Cambiada, TeAsignaron),
            NotificationTypes.ClientConfirmed => (EventoEquipo.Confirmada, null),
            _ => null
        };

        public static string Nombre(EventoEquipo e) => e switch
        {
            EventoEquipo.NuevaReserva => NuevaReserva,
            EventoEquipo.Cancelada => CitaCancelada,
            EventoEquipo.Cambiada => CitaCambiada,
            _ => CitaConfirmada
        };

        public static MensajeWhatsApp Construir(EventoEquipo e, DatosEquipoWhatsApp d)
        {
            static string L(string? v, string reserva) => PlantillasWhatsApp.Limpiar(v, reserva);
            var nombre = L(d.Nombre, SinNombre);
            var empresa = L(d.Empresa, PlantillasWhatsApp.SinEmpresa);
            var fecha = L(d.Fecha, PlantillasWhatsApp.SinFecha);
            var hora = L(d.Hora, PlantillasWhatsApp.SinFecha);
            var cliente = L(d.Cliente, SinCliente);
            var servicio = L(d.Servicio, PlantillasWhatsApp.SinServicio);
            var enlace = PlantillasWhatsApp.SufijoDe(d.EnlaceAgenda) is { } s && !s.Any(char.IsWhiteSpace) ? s : "turnos";

            if (e == EventoEquipo.Confirmada)
                return new(CitaConfirmada, new[] { nombre, cliente, empresa, fecha, hora, servicio }, new[] { enlace });
            var detalle = L(d.Detalle, e == EventoEquipo.Cancelada ? CanceloNegocio : e == EventoEquipo.Cambiada ? CambioHora : DesdeElPanel);
            return new(Nombre(e), new[] { nombre, empresa, detalle, fecha, hora, cliente, servicio }, new[] { enlace });
        }

        // Clave de idempotencia: cada aviso de la campanita es único
        public static string Clave(Guid notificationId) => $"equipo:{notificationId:N}";
    }
}
