using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // Perfil y políticas de la empresa (PUT /api/businesses/{id})
    public class BusinessUpdateDto
    {
        [Required, MinLength(3), MaxLength(150)]
        public string Name { get; set; } = null!;

        [Required, EmailAddress, MaxLength(150)]
        public string Email { get; set; } = null!;

        [MaxLength(30)]
        public string? Phone { get; set; }

        [MaxLength(250)]
        public string? Address { get; set; }

        [MaxLength(500)]
        public string? Description { get; set; }

        [MaxLength(30)]
        public string? WhatsApp { get; set; }

        [MaxLength(200)]
        public string? Instagram { get; set; }

        [MaxLength(200)]
        public string? Facebook { get; set; }

        [MaxLength(200)]
        public string? TikTok { get; set; }

        public bool AllowOutOfHoursBooking { get; set; }
        public bool CollaboratorApprovesOutOfHours { get; set; }

        // Dirección pública (/{slug}); vacío = se conserva la actual
        [MaxLength(60)]
        public string? Slug { get; set; }

        [Range(0, 72)]
        public int CancelLimitHours { get; set; } = 2;

        [Range(0, 1440)]
        public int MinAdvanceMinutes { get; set; } = 30;

        [Range(0, 120)]
        public int BufferMinutes { get; set; } = 0;

        [Range(1, 90)]
        public int MaxDaysAhead { get; set; } = 8;

        // null = no cambia (pantallas que no lo envían)
        public int? SlotIntervalMin { get; set; }

        public bool ValleyOnReschedule { get; set; }

        // Recordatorio automático por correo al cliente (Fase 10 T2). null = se conserva el valor actual
        public bool? AutoReminder24h { get; set; }
        public bool? AutoReminder2h { get; set; }
        // null = no cambia (clientes anteriores)
        public bool? TeamEditsPublicProfile { get; set; }
        // Fotos de «Su trabajo» (TeamWorkPhotosModes: 0, 1 o 2; null = no cambia)
        public int? TeamWorkPhotos { get; set; }
        // Contacto protegido (null = no cambia)
        public bool? ProtectClientContact { get; set; }
        // Formulario de reserva web (null = no cambia)
        public bool? AskBirthday { get; set; }
        // Se guarda junto con AskBirthday (vacío = sin mensaje)
        [MaxLength(200)]
        public string? BirthdayMessage { get; set; }
        public bool? ShowServiceNotice { get; set; }
        [MaxLength(90)]
        public string? ServiceNoticeTitle { get; set; }
        [MaxLength(600)]
        public string? ServiceNoticeText { get; set; }
        // Colores de la marca #RRGGBB (null = no cambia; vacío = se quita). Sin principal, los otros dos no se usan
        [RegularExpression("^(|#[0-9A-Fa-f]{6})$", ErrorMessage = "El color debe ser #RRGGBB.")]
        public string? BrandPrimary { get; set; }
        [RegularExpression("^(|#[0-9A-Fa-f]{6})$", ErrorMessage = "El color debe ser #RRGGBB.")]
        public string? BrandSecondary { get; set; }
        [RegularExpression("^(|#[0-9A-Fa-f]{6})$", ErrorMessage = "El color debe ser #RRGGBB.")]
        public string? BrandAccent { get; set; }
        // Usar los colores en la página web (null = no cambia)
        public bool? BrandOnWeb { get; set; }
    }

    public class BusinessVisibilityDto
    {
        public bool Published { get; set; }
    }
}
