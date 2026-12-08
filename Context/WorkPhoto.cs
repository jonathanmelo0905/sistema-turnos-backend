using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Foto de trabajo (docs/GALERIAS.md): «Su trabajo» de una persona del equipo (UserId) o la Galería de la empresa
    // (UserId null). Cada foto se guarda en 3 tamaños WEBP sin metadatos (ProcesadorImagenes); límites en
    // LimitesContenido. Se clasifica con un servicio (recomendado: la web ofrece reservarlo) o una etiqueta libre.
    public class WorkPhoto
    {
        [Key]
        public Guid PhotoId { get; set; }

        public Guid BusinessId { get; set; }

        // null = galería de la empresa
        public Guid? UserId { get; set; }

        public Guid? ServiceId { get; set; }

        [MaxLength(24)]
        public string? Tag { get; set; }

        [MaxLength(120)]
        public string? Caption { get; set; }

        public int SortOrder { get; set; }

        // Una por galería: sale primero
        public bool IsCover { get; set; }

        // La guarda sin que los clientes la vean
        public bool IsHidden { get; set; }

        // Publicada o Pendiente (con aprobación, hasta que la revisen). Las rechazadas se borran.
        [Required, MaxLength(12)]
        public string Status { get; set; } = WorkPhotoStatuses.Publicada;

        // 400 / 1080 / 1600 px de lado mayor
        [Required, MaxLength(300)]
        public string UrlSmall { get; set; } = null!;
        [Required, MaxLength(300)]
        public string UrlMedium { get; set; } = null!;
        [Required, MaxLength(300)]
        public string UrlLarge { get; set; } = null!;

        // Tamaño de la versión grande (la proporción para aspect-ratio y el fondo desenfocado)
        public int Width { get; set; }
        public int Height { get; set; }

        // Suma de los 3 archivos
        public int Bytes { get; set; }

        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Guid? ReviewedByUserId { get; set; }
        public DateTime? ReviewedAt { get; set; }

        [ForeignKey(nameof(BusinessId))]
        public Business Business { get; set; } = null!;

        [ForeignKey(nameof(UserId))]
        public User? User { get; set; }

        [ForeignKey(nameof(ServiceId))]
        public Service? Service { get; set; }
    }

    public static class WorkPhotoStatuses
    {
        public const string Publicada = "Publicada";
        public const string Pendiente = "Pendiente";
    }

    // Quién sube las fotos del trabajo de cada persona (Businesses.TeamWorkPhotos)
    public static class TeamWorkPhotosModes
    {
        // Solo el dueño o quien tenga workphotos.manage
        public const int SoloGestion = 0;
        // La persona sube las suyas y esperan aprobación
        public const int ConAprobacion = 1;
        // La persona sube las suyas y salen al momento (aviso a los dueños)
        public const int DeUnaVez = 2;

        public static bool Valido(int v) => v is SoloGestion or ConAprobacion or DeUnaVez;
    }
}
