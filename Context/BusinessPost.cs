using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Publicación del negocio (sección "Novedades" de su página pública): tarjeta temporal con vigencia.
    // Solo se guarda Borrador / Activa / Retirada; Programada, Publicada y Vencida se calculan con las fechas
    // (ver PublicacionesService.Estado), así el vencimiento no depende de ningún proceso.
    public class BusinessPost
    {
        [Key]
        public Guid PostId { get; set; }

        public Guid BusinessId { get; set; }

        [Required, MaxLength(70)]
        public string Title { get; set; } = null!;

        [Required, MaxLength(500)]
        public string Description { get; set; } = null!;

        [Required, MaxLength(20)]
        public string Type { get; set; } = PostTypes.Novedad;

        [MaxLength(500)]
        public string? ImageUrl { get; set; }

        [Required, MaxLength(20)]
        public string ActionType { get; set; } = PostActions.Ninguna;

        // Servicio de la acción (Reservar: opcional; VerServicio: obligatorio). Nunca se guarda una URL libre.
        public Guid? ServiceId { get; set; }

        // Mensaje prellenado de WhatsApp (el número es siempre el del negocio)
        [MaxLength(200)]
        public string? ActionText { get; set; }

        // Hora de Colombia (igual que los turnos)
        public DateTime StartsAt { get; set; }
        public int DurationDays { get; set; }
        public DateTime EndsAt { get; set; }

        [Required, MaxLength(20)]
        public string Status { get; set; } = PostStatuses.Borrador;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(BusinessId))]
        public Business Business { get; set; } = null!;
    }

    public static class PostStatuses
    {
        public const string Borrador = "Borrador";
        public const string Activa = "Activa";       // programada, publicada o vencida según las fechas
        public const string Retirada = "Retirada";
    }

    public static class PostTypes
    {
        public const string Novedad = "Novedad";
        public const string Anuncio = "Anuncio";
        public const string NuevoServicio = "NuevoServicio";
        public const string Evento = "Evento";
        public const string Importante = "Importante";
        public static readonly string[] Todos = { Novedad, Anuncio, NuevoServicio, Evento, Importante };
    }

    public static class PostActions
    {
        public const string Ninguna = "Ninguna";
        public const string Reservar = "Reservar";
        public const string WhatsApp = "WhatsApp";
        public const string VerServicio = "VerServicio";
        public static readonly string[] Todas = { Ninguna, Reservar, WhatsApp, VerServicio };
    }
}
