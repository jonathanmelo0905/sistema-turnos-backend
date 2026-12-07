using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    public class Client
    {
        public Guid ClientId { get; set; }
        public Guid BusinessId { get; set; }
        public string? Name { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? Notes { get; set; }

        // Intentos fallidos de "buscar mis turnos" (código de reserva + contacto); a los 5 se pausa 15 min
        public int LookupAttempts { get; set; }
        public DateTime? LookupBlockedUntil { get; set; }

        public DateTime? CreatedAt { get; set; }

        // Código de acceso por correo: solo el hash; vence a los 10 min y admite 5 intentos
        [System.ComponentModel.DataAnnotations.MaxLength(64)]
        public string? AccessCodeHash { get; set; }
        public DateTime? AccessCodeExpiresAt { get; set; }
        public int AccessCodeAttempts { get; set; }

        // Contraseña opcional (BCrypt) para entrar sin pedir código; vacía si no la creó
        [System.ComponentModel.DataAnnotations.MaxLength(100)]
        public string? PasswordHash { get; set; }

        // Última vez que aceptó términos y privacidad al reservar por la web
        public DateTime? TermsAcceptedAt { get; set; }

        // Cumpleaños opcional (solo día y mes), si la empresa lo pide al reservar (Businesses.AskBirthday)
        public byte? BirthDay { get; set; }
        public byte? BirthMonth { get; set; }

        // Bloqueado por el negocio (p. ej. falta mucho): no puede reservar ni reprogramar por la web;
        // el personal sí puede agendarle desde el panel. Lo maneja la pestaña Clientes.
        public bool Blocked { get; set; }
        public DateTime? BlockedAt { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(250)]
        public string? BlockedReason { get; set; }

        // Consentimiento para avisos de citas por WhatsApp (por defecto no). Lo da el cliente al reservar por la web
        // o el negocio en la ficha del cliente. Sin él no se envía WhatsApp (el correo sigue igual).
        // WhatsAppOptOutAt: última baja (preparado para la respuesta "BAJA" cuando exista el webhook).
        public bool WhatsAppOptIn { get; set; }
        public DateTime? WhatsAppOptInAt { get; set; }
        public DateTime? WhatsAppOptOutAt { get; set; }


        // 👇 Relación uno-a-muchos con Appointment
        public ICollection<Appointment> Appointments { get; set; } = new List<Appointment>();
        // 🔗 Relaciones
        [ForeignKey("BusinessId")]
        public Business Business { get; set; } = null!;
    }
}
