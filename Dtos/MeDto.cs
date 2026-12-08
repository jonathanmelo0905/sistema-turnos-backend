namespace AgendaApp.Dtos
{
    // Sesión actual: datos del usuario + permisos efectivos (para armar el menú del front)
    public class MeDto
    {
        public Guid UserId { get; set; }
        public Guid BusinessId { get; set; }
        public string BusinessName { get; set; } = null!;
        public string Name { get; set; } = null!;
        public string? Username { get; set; }
        public string? Email { get; set; }
        public string Role { get; set; } = null!;
        // Mi perfil
        public string? Phone { get; set; }
        public string? PhotoUrl { get; set; }
        public string? Bio { get; set; }
        public string? Nickname { get; set; }
        public string? PublicTitle { get; set; }
        // Experiencia completa: máximo de servicios seguidos con la misma clienta
        public int MaxConsecutiveServices { get; set; }
        public bool IsWorker { get; set; }
        public bool IsPrincipal { get; set; }
        // Puede cambiar su nombre y su foto (el dueño siempre; el resto según Businesses.TeamEditsPublicProfile)
        public bool CanEditPublicProfile { get; set; }
        // Fotos de «Su trabajo» de la empresa (TeamWorkPhotosModes): 0 solo quien gestiona, 1 con aprobación, 2 de una vez
        public int TeamWorkPhotos { get; set; }
        // La empresa protege el contacto de los clientes (solo el dueño y quien tiene clients.contacts.view lo ven)
        public bool ProtectClientContact { get; set; }
        public List<string> Permissions { get; set; } = new();
        // Pausa del servicio de la empresa (UTC; null = sin pausa). Si ya pasó, las reservas nuevas están detenidas.
        public DateTime? PausedFrom { get; set; }
        // WhatsApp de la plataforma (SiteSettings) para que el dueño escriba a soporte desde el aviso
        public string? SupportWhatsApp { get; set; }
        // Plan contratado por la empresa (null para el operador de la plataforma)
        public int? PlanId { get; set; }
        public string? PlanName { get; set; }
        // Etapa de la empresa (EtapaEmpresa; null para el operador) para el aviso del panel
        public string? Stage { get; set; }
        public DateTime? SetupEndsAt { get; set; }
        public int TrialDays { get; set; }
        public DateTime? TrialEndsAt { get; set; }
        public bool TrialExpired { get; set; }
        // La pausa la programó el inicio del plan sin el primer pago
        public bool AutoPaused { get; set; }
    }
}
