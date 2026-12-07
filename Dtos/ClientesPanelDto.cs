namespace AgendaApp.Dtos
{
    // Pestaña Clientes del panel (clients.contacts.view)

    public class ClientesFiltroDto
    {
        public string? Q { get; set; }
        // todos | nuevos | frecuentes | inactivos | cuenta | faltas | bloqueados | cumple (próximos 7 días)
        public string? Segment { get; set; }
        public Guid? StaffId { get; set; }
        // ultima | visitas | gasto | nombre | recientes | numero | cumple
        public string? Sort { get; set; }
        public int Page { get; set; } = 1;
        public int Size { get; set; } = 15;
    }

    public class ClienteListaItemDto
    {
        public Guid ClientId { get; set; }
        public string? Name { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public DateTime? Since { get; set; }
        // Con acceso web (cuenta fácil): tiene correo (entra con un código) o contraseña
        public bool HasAccount { get; set; }
        public bool Blocked { get; set; }
        public bool IsNew { get; set; }
        public int Visits { get; set; }
        public int NoShows { get; set; }
        public int Cancelled { get; set; }
        public decimal Spent { get; set; }
        public DateTime? LastVisit { get; set; }
        public DateTime? NextAppointment { get; set; }
        public string? FavoriteStaff { get; set; }
        public string? FirstSource { get; set; }
        // Número de cliente (2026-11-26): orden de llegada a la empresa (#1 = el primero), contando a todos los clientes
        public int Number { get; set; }
        public byte? BirthDay { get; set; }
        public byte? BirthMonth { get; set; }
        // Días para su cumpleaños (0 = hoy; null sin cumpleaños)
        public int? BirthdayInDays { get; set; }
    }

    // Inicio: clientes que cumplen años hoy o en los próximos días (GET api/clients/birthdays)
    public class ClienteCumpleDto
    {
        public Guid ClientId { get; set; }
        public string? Name { get; set; }
        public string? Phone { get; set; }
        public byte BirthDay { get; set; }
        public byte BirthMonth { get; set; }
        public int InDays { get; set; }
        public int Visits { get; set; }
        public DateTime? LastVisit { get; set; }
        public DateTime? NextAppointment { get; set; }
    }

    public class ClientesKpisDto
    {
        public int Total { get; set; }
        public int NewRecent { get; set; }   // últimos 30 días (igual que el segmento "nuevos")
        public int WithAccount { get; set; }
        public int Recurring { get; set; }
        public int RecurringPct { get; set; }
        public int Inactive { get; set; }
    }

    public class ClientesListaDto
    {
        public List<ClienteListaItemDto> Items { get; set; } = new();
        public int Total { get; set; }
        public ClientesKpisDto Kpis { get; set; } = new();
        // Cuántos hay en cada segmento (para los chips)
        public Dictionary<string, int> Segments { get; set; } = new();
    }

    public class ClienteTurnoDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime Start { get; set; }
        public string Service { get; set; } = "";
        public string Staff { get; set; } = "";
        public string Status { get; set; } = "";
        public decimal? Price { get; set; }
        public string Source { get; set; } = "";
        public string? BundleKind { get; set; }
        public string? GuestName { get; set; }
        public string? GuestRelation { get; set; }
    }

    public class ClienteResenaDto
    {
        public int Rating { get; set; }
        public string? Comment { get; set; }
        public string? Reply { get; set; }
        public DateTime CreatedAt { get; set; }
        public string Staff { get; set; } = "";
        public string Service { get; set; } = "";
        public bool Hidden { get; set; }
    }

    public class ClienteDetalleDto
    {
        public ClienteListaItemDto Resumen { get; set; } = new();
        public string? Notes { get; set; }
        public DateTime? TermsAcceptedAt { get; set; }
        public byte? BirthDay { get; set; }
        public byte? BirthMonth { get; set; }
        public DateTime? LastAccess { get; set; }
        public DateTime? BlockedAt { get; set; }
        public string? BlockedReason { get; set; }
        // Avisos de citas por WhatsApp (por defecto no)
        public bool WhatsAppOptIn { get; set; }
        public DateTime? WhatsAppOptInAt { get; set; }
        public DateTime? WhatsAppOptOutAt { get; set; }
        public decimal AverageTicket { get; set; }
        public double? AverageRating { get; set; }
        public string? FavoriteService { get; set; }
        public List<ClienteTurnoDto> History { get; set; } = new();
        public List<ClienteResenaDto> Reviews { get; set; } = new();
    }

    public class ConsentimientoWhatsAppDto
    {
        public bool OptIn { get; set; }
    }

    public class BloquearClienteDto
    {
        [System.ComponentModel.DataAnnotations.MaxLength(250)]
        public string? Reason { get; set; }
    }

    // Enlace de acceso que el negocio manda por WhatsApp (cuenta fácil T3)
    public class EnlaceAccesoDto
    {
        public string Url { get; set; } = null!;
        public DateTime ExpiresAt { get; set; }
        public string? ClientName { get; set; }
        public string? Phone { get; set; }
        public string Business { get; set; } = null!;
        public bool Blocked { get; set; }
    }
}
