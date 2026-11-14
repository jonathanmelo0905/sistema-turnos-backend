using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Cola de correos (Fase 10 T1): EmailService encola y EmailOutboxJob envía con reintentos.
    // El HTML se borra al enviarse (puede traer códigos de acceso o enlaces de restablecer);
    // los Sent se purgan a los 30 días y los Failed a los 14.
    public class EmailOutbox
    {
        public Guid EmailOutboxId { get; set; }

        [Required, MaxLength(250)]
        public string To { get; set; } = null!;

        [Required, MaxLength(300)]
        public string Subject { get; set; } = null!;

        public string? Html { get; set; }

        [MaxLength(150)]
        public string? FromName { get; set; }

        [MaxLength(150)]
        public string? ReplyTo { get; set; }

        // Remitente (EmailSenders): null = Citas. Plataforma sale de Smtp:FromPlataforma
        [MaxLength(20)]
        public string? Sender { get; set; }

        public int Attempts { get; set; }

        public DateTime NextAttemptAt { get; set; }

        // Pending / Sent / Failed (EmailOutboxStatus)
        [Required, MaxLength(20)]
        public string Status { get; set; } = EmailOutboxStatus.Pending;

        [MaxLength(500)]
        public string? LastError { get; set; }

        public DateTime CreatedAt { get; set; }
        public DateTime? SentAt { get; set; }
    }

    // De qué dirección sale cada correo: citas@ (clientes de las empresas) o plataforma@ (Azuenda con los dueños)
    public static class EmailSenders
    {
        public const string Citas = "Citas";
        public const string Plataforma = "Plataforma";
    }

    public static class EmailOutboxStatus
    {
        public const string Pending = "Pending";
        public const string Sent = "Sent";
        public const string Failed = "Failed";
    }
}
