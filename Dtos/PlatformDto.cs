using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // Empresa vista desde el panel de plataforma (operador)
    public class PlatformBusinessDto
    {
        public Guid BusinessId { get; set; }
        public string Name { get; set; } = null!;
        public string Email { get; set; } = null!;
        public string? Phone { get; set; }
        public string? Address { get; set; }
        public string? Slug { get; set; }
        public string Status { get; set; } = null!;
        public DateTime CreatedAt { get; set; }
        public DateTime? TermsAcceptedAt { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? RejectionReason { get; set; }
        public string? OwnerName { get; set; }
        public string? OwnerEmail { get; set; }
        public string? OwnerPhone { get; set; }
        public int UsersCount { get; set; }
        // Plan (el que eligió al registrarse o el que le asignó el operador) y su uso
        public int PlanId { get; set; }
        public string PlanName { get; set; } = null!;
        public int Workers { get; set; }
        public int MaxWorkers { get; set; }
        public int Staff { get; set; }
        public int MaxStaff { get; set; }
        // Pausa del servicio: fecha en que empieza (UTC; si ya pasó, está pausada) y nota interna del operador
        public DateTime? PausedFrom { get; set; }
        public string? PauseNote { get; set; }
        // Suscripción: ciclo, inicio, precio contratado (fijo hasta PriceLockedUntil), precio publicado hoy y cobro
        public string BillingCycle { get; set; } = null!;
        public DateTime? PlanStartedAt { get; set; }
        public decimal? ContractPrice { get; set; }
        public DateTime? PriceLockedUntil { get; set; }
        public decimal CurrentPlanPrice { get; set; }
        public DateTime? PaidUntil { get; set; }
        public DateTime? NextPaymentDue { get; set; }
        public string? PaymentStatus { get; set; }      // AlDia, PorVencer, Vencido (null sin plan activo)
        public int? DaysToDue { get; set; }             // negativo = vencido hace N días
        public decimal TotalPaid { get; set; }
        // Actividad
        public int TeamTotal { get; set; }              // cuentas del equipo, activas e inactivas
        public int TeamInactive { get; set; }
        public int ClientsCount { get; set; }
        public int AppointmentsThisMonth { get; set; }
        public DateTime? LastAppointmentAt { get; set; }
        public bool IsPublished { get; set; }
        public bool ShowOnLanding { get; set; }
        // Complemento WhatsApp
        public bool WhatsAppEnabled { get; set; }
        public decimal WhatsAppPrice { get; set; }
        public DateTime? WhatsAppEnabledAt { get; set; }
        public bool HasLogo { get; set; }
        public string? LogoUrl { get; set; }
        // Dirección pública de su página (App:ClienteUrl + slug)
        public string? PageUrl { get; set; }
        // Etapa (EtapaEmpresa): configuración hasta SetupEndsAt, prueba hasta TrialEndsAt, luego el plan
        public string Stage { get; set; } = null!;
        public DateTime? StageChangedAt { get; set; }
        public DateTime? SetupEndsAt { get; set; }
        public int TrialDays { get; set; }
        public DateTime? TrialEndsAt { get; set; }
        public bool TrialRequested { get; set; }
        public int PlanTrialDays { get; set; }
        public bool TrialExpired { get; set; }
        public bool AutoPaused { get; set; }
    }

    public class PlatformWhatsAppDto
    {
        public bool Enabled { get; set; }
        // Valor mensual en COP (pesos enteros, 0 o más)
        [System.ComponentModel.DataAnnotations.Range(0, 100_000_000)]
        public decimal Price { get; set; }
    }

    public class PlatformPauseDto
    {
        // Días de plazo antes de que la pausa empiece (0 = desde ya)
        [Range(0, 30, ErrorMessage = "El plazo debe ser de 0 a 30 días.")]
        public int GraceDays { get; set; } = 2;

        [MaxLength(300)]
        public string? Note { get; set; }
    }

    public class PlatformRejectDto
    {
        [Required(ErrorMessage = "Escribe el motivo del rechazo.")]
        [StringLength(500, MinimumLength = 5, ErrorMessage = "El motivo debe tener entre 5 y 500 caracteres.")]
        public string Reason { get; set; } = null!;
    }

    public class PasswordResetSentDto
    {
        public string Email { get; set; } = null!;
        public DateTime ExpiresAt { get; set; }
        // Solo en Development, para los scripts de prueba (en producción el enlace solo va por correo)
        public string? DevLink { get; set; }
    }

    public class PasswordResetCheckDto
    {
        public string Name { get; set; } = null!;
        public string Email { get; set; } = null!;
    }

    public class PasswordResetTokenDto
    {
        [Required]
        public string Token { get; set; } = null!;
    }

    public class PasswordResetDto
    {
        [Required]
        public string Token { get; set; } = null!;

        [Required, MinLength(8, ErrorMessage = "La contraseña debe tener al menos 8 caracteres.")]
        [MaxLength(100)]
        public string Password { get; set; } = null!;
    }
}
