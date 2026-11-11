using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Solicitud de información enviada desde el formulario de la página web.
    // La atiende el operador en /plataforma/solicitudes.
    public class ContactRequest
    {
        [Key]
        public Guid ContactRequestId { get; set; } = Guid.NewGuid();

        [Required, MaxLength(150)]
        public string Name { get; set; } = null!;

        [MaxLength(150)]
        public string? BusinessName { get; set; }

        [MaxLength(80)]
        public string? BusinessType { get; set; }

        [MaxLength(30)]
        public string? Phone { get; set; }

        [MaxLength(150)]
        public string? Email { get; set; }

        [MaxLength(100)]
        public string? City { get; set; }

        // Plan que le interesó (si eligió uno en la web)
        public int? PlanId { get; set; }
        public Plan? Plan { get; set; }

        // Complemento que le interesó (si llegó desde "Quiero saber más")
        public int? AddonId { get; set; }
        public SiteAddon? Addon { get; set; }

        [MaxLength(1000)]
        public string? Message { get; set; }

        // New / Contacted / Closed (ContactRequestStatus)
        [Required, MaxLength(20)]
        public string Status { get; set; } = ContactRequestStatus.New;

        [MaxLength(500)]
        public string? OperatorNotes { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? UpdatedAt { get; set; }
    }

    public static class ContactRequestStatus
    {
        public const string New = "New";
        public const string Contacted = "Contacted";
        public const string Closed = "Closed";

        public static readonly string[] All = { New, Contacted, Closed };
        public static bool EsValido(string? s) => s != null && All.Contains(s);
    }
}
