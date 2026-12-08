using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Aviso dentro del panel para una persona del equipo (la campanita).
    // La tabla "Notifications" del script original es para mensajes salientes al cliente (v2).
    public class StaffNotification
    {
        [Key]
        public Guid NotificationId { get; set; }

        public Guid BusinessId { get; set; }

        // Destinatario
        public Guid UserId { get; set; }

        [Required, MaxLength(40)]
        public string Type { get; set; } = null!;

        [Required, MaxLength(150)]
        public string Title { get; set; } = null!;

        [MaxLength(300)]
        public string? Body { get; set; }

        // Ruta del panel a la que lleva (ej. "turnos?fecha=2026-10-12")
        [MaxLength(200)]
        public string? Link { get; set; }

        public Guid? AppointmentId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ReadAt { get; set; }
    }

    public static class NotificationTypes
    {
        public const string WebBooking = "WebBooking";
        public const string ClientCancelled = "ClientCancelled";
        public const string ClientRescheduled = "ClientRescheduled";
        // Avisos al profesional en los mismos eventos en que el cliente recibe correo (mientras llega WhatsApp):
        // turno agendado desde el panel, cambio de hora o cancelación hechos por el equipo, y recordatorio de 24 h / 2 h
        public const string NewAppointment = "NewAppointment";
        public const string AppointmentMoved = "AppointmentMoved";
        public const string AppointmentCancelled = "AppointmentCancelled";
        public const string UpcomingAppointment = "UpcomingAppointment";
        public const string OutOfHours = "OutOfHours";
        public const string TimeOffRequested = "TimeOffRequested";
        public const string TimeOffReviewed = "TimeOffReviewed";
        public const string Reassigned = "Reassigned";
        public const string NewReview = "NewReview";
        public const string Reminder = "Reminder";
        public const string ClientConfirmed = "ClientConfirmed";
        // Alguien del equipo cambió su nombre o su foto en Mi perfil (aviso a los dueños)
        public const string ProfileChanged = "ProfileChanged";
        // Contabilidad: comprobante de pago listo o anulado (aviso a la persona liquidada)
        public const string PayslipReady = "PayslipReady";
        public const string PayslipVoided = "PayslipVoided";
        public const string PayslipReplaced = "PayslipReplaced";
        // Contacto protegido: alguien del equipo pide que avisen al cliente de un turno
        public const string ContactRequested = "ContactRequested";
        // Caja fuerte T2: te ofrecen la caja fuerte (aceptar o rechazar) y la respuesta a quien la ofreció
        public const string SafeCustodyOffered = "SafeCustodyOffered";
        public const string SafeCustodyDecided = "SafeCustodyDecided";
        // Horario propio: alguien propone su jornada (aviso a quien gestiona el equipo) y la respuesta
        public const string ScheduleProposed = "ScheduleProposed";
        public const string ScheduleReviewed = "ScheduleReviewed";
        // Fecha especial: te incluyeron o te quitaron de un día que la empresa abre o cierra
        public const string SpecialDate = "SpecialDate";
        // Corrección del servicio de un turno finalizado hecha por alguien que no es dueño (aviso a los dueños)
        public const string ServiceCorrected = "ServiceCorrected";
        // Corrección de un turno atendido (REGLAS §5.6): a la persona anterior y a la nueva y, si no corrigió un dueño, a los dueños
        public const string AppointmentCorrected = "AppointmentCorrected";
        // El panel agendó un turno encima de tu almuerzo (2026-12-07): en Inicio puedes elegir otro rato. Sin WhatsApp.
        public const string BreakOverlap = "BreakOverlap";
        // Fotos de trabajo (docs/GALERIAS.md): alguien subió una foto de su trabajo que espera revisión (a quien aprueba),
        // la publicó de una vez (aviso a los dueños) y la respuesta a la persona. Sin WhatsApp.
        public const string WorkPhotoPending = "WorkPhotoPending";
        public const string WorkPhotoAdded = "WorkPhotoAdded";
        public const string WorkPhotoReviewed = "WorkPhotoReviewed";
    }
}
