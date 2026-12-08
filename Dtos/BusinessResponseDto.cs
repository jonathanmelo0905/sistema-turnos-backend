namespace AgendaApp.Dtos
{
    public class BusinessResponseDto
    {
        public Guid BusinessId { get; set; }
        public string Name { get; set; } = null!;
        public string Email { get; set; } = null!;
        public string? Phone { get; set; }
        public string? LogoUrl { get; set; }
        // Dirección del front de clientes (App:ClienteUrl), sin barra final: la página es {ClientUrl}/{Slug}
        public string ClientUrl { get; set; } = null!;
        public bool IsPublished { get; set; }
        public string? CoverUrl { get; set; }
        public string? Address { get; set; }
        public string? Description { get; set; }
        public string? WhatsApp { get; set; }
        public string? Instagram { get; set; }
        public string? Facebook { get; set; }
        public string? TikTok { get; set; }
        public bool AllowOutOfHoursBooking { get; set; }
        public bool CollaboratorApprovesOutOfHours { get; set; }
        public Guid? OwnerUserId { get; set; }   // propietario principal
        public string? Slug { get; set; }
        public int CancelLimitHours { get; set; }
        public int MinAdvanceMinutes { get; set; }
        public int BufferMinutes { get; set; }
        public int MaxDaysAhead { get; set; }
        public int SlotIntervalMin { get; set; }
        public bool ValleyOnReschedule { get; set; }
        public bool AutoReminder24h { get; set; }
        public bool AutoReminder2h { get; set; }
        public bool TeamEditsPublicProfile { get; set; }
        public int TeamWorkPhotos { get; set; }
        public bool ProtectClientContact { get; set; }
        public string? BrandPrimary { get; set; }
        public string? BrandSecondary { get; set; }
        public string? BrandAccent { get; set; }
        public bool BrandOnWeb { get; set; }
        public bool AskBirthday { get; set; }
        public string? BirthdayMessage { get; set; }
        public bool ShowServiceNotice { get; set; }
        public string? ServiceNoticeTitle { get; set; }
        public string? ServiceNoticeText { get; set; }
        public int PlanId { get; set; }
        public DateTime CreatedAt { get; set; }

        public List<UserResponseDto> Users { get; set; } = new();
    }

    // Guía "Configura tu empresa" (Inicio del dueño): qué pasos ya están hechos
    public class BusinessSetupDto
    {
        public bool Datos { get; set; }          // teléfono o WhatsApp, dirección y descripción
        public bool Imagenes { get; set; }       // logo y portada
        public bool Horario { get; set; }        // al menos un día abierto
        public bool Categorias { get; set; }     // al menos una activa
        public bool Servicios { get; set; }      // al menos uno activo
        public bool Equipo { get; set; }         // alguien activo con servicios asignados
        public bool Publicada { get; set; }
    }
}
