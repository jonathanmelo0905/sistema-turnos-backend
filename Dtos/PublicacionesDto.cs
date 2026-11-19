using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // ---- Publicaciones del negocio (sección "Novedades" de la página pública) ----

    // Crear o editar. StartsAt null = publicar ahora (al publicar); la API valida todo de nuevo.
    public class PublicacionGuardarDto
    {
        [Required, MaxLength(70)] public string Title { get; set; } = null!;
        [Required, MaxLength(500)] public string Description { get; set; } = null!;
        [Required, MaxLength(20)] public string Type { get; set; } = null!;
        [MaxLength(20)] public string ActionType { get; set; } = "Ninguna";
        public Guid? ServiceId { get; set; }
        [MaxLength(200)] public string? ActionText { get; set; }
        // Destino propio (otro número, otra dirección o el enlace https); null = el del negocio
        [MaxLength(500)] public string? ActionValue { get; set; }
        [MaxLength(40)] public string? ButtonText { get; set; }
        public bool Pinned { get; set; }
        public Guid? PromotionId { get; set; }
        public DateTime? StartsAt { get; set; }
        [Range(1, 30)] public int DurationDays { get; set; } = 7;
        // Crear: true = queda Activa (publicada o programada), false = borrador. Editar: solo cuenta en una vencida
        // (true = vuelve a publicarse con las fechas pedidas; false = solo se corrige y sigue vencida)
        public bool Publish { get; set; }
    }

    public class PublicacionEstadoDto
    {
        // "publicar" | "retirar"
        [Required] public string Action { get; set; } = null!;
    }

    public class PublicacionDto
    {
        public Guid PostId { get; set; }
        public string Title { get; set; } = null!;
        public string Description { get; set; } = null!;
        public string Type { get; set; } = null!;
        public string? ImageUrl { get; set; }
        public string ActionType { get; set; } = null!;
        public Guid? ServiceId { get; set; }
        public string? ActionText { get; set; }
        public string? ActionValue { get; set; }
        public string? ButtonText { get; set; }
        public bool Pinned { get; set; }
        public Guid? PromotionId { get; set; }
        public DateTime StartsAt { get; set; }
        public int DurationDays { get; set; }
        public DateTime EndsAt { get; set; }
        // Borrador | Programada | Publicada | Retirada | Vencida (calculado con la hora de Colombia)
        public string State { get; set; } = null!;
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class PublicacionesResumenDto
    {
        public int Max { get; set; }
        public int Active { get; set; }        // publicadas + programadas (ocupan espacio)
        public int Scheduled { get; set; }
        public int Available { get; set; }
        // Hora de Colombia del servidor: el panel calcula "vence en" sin depender del reloj del equipo
        public DateTime Now { get; set; }
        // La sección "Novedades" está visible en la página (Mi página web)
        public bool SectionVisible { get; set; }
        public bool HasWhatsApp { get; set; }
        public bool HasPhone { get; set; }
        public bool HasAddress { get; set; }
        // Promociones con código que se pueden mostrar en una publicación (activas, web y vigentes)
        public List<PublicacionPromoDto> Promotions { get; set; } = new();
    }

    public class PublicacionPromoDto
    {
        public Guid PromotionId { get; set; }
        public string Name { get; set; } = null!;
        public string Code { get; set; } = null!;
    }

    public class PublicacionesListaDto
    {
        public PublicacionesResumenDto Summary { get; set; } = new();
        public List<PublicacionDto> Items { get; set; } = new();
    }

    // Lo que ve el cliente en la página pública (solo vigentes)
    public class PublicPostDto
    {
        public Guid PostId { get; set; }
        public string Title { get; set; } = null!;
        public string Description { get; set; } = null!;
        public string Type { get; set; } = null!;
        public string? ImageUrl { get; set; }
        public string ActionType { get; set; } = null!;
        public Guid? ServiceId { get; set; }
        public string? ActionText { get; set; }
        public string? ActionValue { get; set; }
        public string? ButtonText { get; set; }
        public bool Pinned { get; set; }
        // Solo si la promoción sigue activa, para la web y vigente hoy
        public string? PromoCode { get; set; }
        public string? PromoName { get; set; }
        // Sin fecha de fin: la vigencia no se muestra al cliente
    }
}
