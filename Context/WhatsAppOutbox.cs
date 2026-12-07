using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Registro y cola de avisos por WhatsApp (plantillas de la Cloud API de Meta).
    // Cada evento de cita deja una fila, también si se omitió (con su motivo), para ver en pruebas por qué no salió.
    // IdempotencyKey es única: el mismo aviso (turno + evento + marca) no se encola dos veces.
    // Los parámetros (traen enlaces firmados) se borran al enviarse; las filas se purgan a los 30 días.
    public class WhatsAppOutbox
    {
        public Guid WhatsAppOutboxId { get; set; }

        public Guid? BusinessId { get; set; }
        public Guid? AppointmentId { get; set; }
        public Guid? ClientId { get; set; }

        // Evento: al cliente (EventoWhatsApp: Confirmacion, Reprogramacion…) o al equipo (Equipo.NuevaReserva, Equipo.Cancelada…)
        [Required, MaxLength(40)]
        public string Event { get; set; } = null!;

        [Required, MaxLength(60)]
        public string Template { get; set; } = null!;

        [Required, MaxLength(200)]
        public string IdempotencyKey { get; set; } = null!;

        // Destinatario real (E.164 si se pudo normalizar; si no, lo que había) y efectivo (al que de verdad se manda:
        // el mismo real, o WHATSAPP_COPY_TO en la fila de copia)
        [MaxLength(30)]
        public string? RealRecipient { get; set; }

        [MaxLength(30)]
        public string? EffectiveRecipient { get; set; }

        // JSON { body: [...], buttons: [...] }; null al omitirse o tras enviarse
        public string? ParametersJson { get; set; }

        // Pending / Sent / DryRun / Skipped / Failed (WhatsAppOutboxStatus)
        [Required, MaxLength(20)]
        public string Status { get; set; } = WhatsAppOutboxStatus.Pending;

        // Por qué se omitió o falló sin reintento (WhatsAppSkipReasons)
        [MaxLength(40)]
        public string? SkipReason { get; set; }

        // Id del mensaje de Meta (wamid)
        [MaxLength(150)]
        public string? WaMessageId { get; set; }

        [MaxLength(1000)]
        public string? Error { get; set; }

        public int Attempts { get; set; }
        public DateTime? NextAttemptAt { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime? SentAt { get; set; }
    }

    public static class WhatsAppOutboxStatus
    {
        public const string Pending = "Pending";
        public const string Sent = "Sent";
        // WHATSAPP_DRY_RUN: se registró sin enviar
        public const string DryRun = "DryRun";
        public const string Skipped = "Skipped";
        public const string Failed = "Failed";
    }

    public static class WhatsAppSkipReasons
    {
        public const string Deshabilitado = "Deshabilitado";            // WHATSAPP_ENABLED=false
        public const string SinConsentimiento = "SinConsentimiento";
        public const string SinTelefono = "SinTelefono";
        public const string TelefonoInvalido = "TelefonoInvalido";      // no es un celular colombiano válido
        public const string SinEnlace = "SinEnlace";                    // la empresa no tiene slug: no hay botón
        public const string FaltaConfiguracion = "FaltaConfiguracion";  // falta el id del número o el token
        public const string FueraDeListaPruebas = "FueraDeListaPruebas"; // en pruebas, el número no está en WHATSAPP_ALLOWED_RECIPIENTS
        public const string ErrorMeta = "ErrorMeta";                    // Meta rechazó el mensaje (sin reintento)
        public const string Reintentos = "Reintentos";                  // se agotaron los reintentos (5xx/429/red)
    }
}
