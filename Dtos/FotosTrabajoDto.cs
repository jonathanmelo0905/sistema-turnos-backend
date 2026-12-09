using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // ---- Fotos de trabajo (docs/GALERIAS.md): «Su trabajo» por persona y Galería de la empresa ----

    public class FotoTrabajoDto
    {
        public Guid PhotoId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? ServiceId { get; set; }
        public string? ServiceName { get; set; }
        // El servicio ligado está inactivo o (en «Su trabajo») la persona ya no lo hace: la web no ofrece «Reservar»
        public bool ServiceUnavailable { get; set; }
        public string? Tag { get; set; }
        public string? Caption { get; set; }
        public int SortOrder { get; set; }
        public bool IsCover { get; set; }
        public bool IsHidden { get; set; }
        // Publicada | Pendiente
        public string Status { get; set; } = null!;
        public string UrlSmall { get; set; } = null!;
        public string UrlMedium { get; set; } = null!;
        public string UrlLarge { get; set; } = null!;
        public int Width { get; set; }
        public int Height { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    // Lo que ve el panel de una galería
    // GET businesses/{id}/gallery/team: fotos del equipo que ya salen en la galería (solo lectura), por persona
    public class GaleriaEquipoPersonaDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = null!;
        public string? PhotoUrl { get; set; }
        public List<PublicFotoTrabajoDto> Photos { get; set; } = new();
    }

    public class GaleriaTrabajoDto
    {
        public List<FotoTrabajoDto> Photos { get; set; } = new();
        public int Max { get; set; }
        // Businesses.TeamWorkPhotos (0 solo gestión, 1 con aprobación, 2 de una vez)
        public int Mode { get; set; }
        // Quien mira puede subir, ordenar, editar y borrar
        public bool CanEdit { get; set; }
        // Lo que suba quien mira queda pendiente de aprobación
        public bool RequiresReview { get; set; }
    }

    // Subir (multipart: "file" + estos campos)
    public class FotoTrabajoSubirDto
    {
        public Guid? ServiceId { get; set; }
        [MaxLength(24)] public string? Tag { get; set; }
        [MaxLength(120)] public string? Caption { get; set; }
        public bool IsCover { get; set; }
        public bool IsHidden { get; set; }
    }

    // Editar: reemplaza la clasificación completa (null = sin servicio / sin etiqueta / sin descripción)
    public class FotoTrabajoEditarDto
    {
        public Guid? ServiceId { get; set; }
        [MaxLength(24)] public string? Tag { get; set; }
        [MaxLength(120)] public string? Caption { get; set; }
        public bool IsCover { get; set; }
        public bool IsHidden { get; set; }
    }

    public class FotoTrabajoOrdenDto
    {
        [Required] public List<Guid> PhotoIds { get; set; } = new();
    }

    public class FotoTrabajoRevisarDto
    {
        public bool Approve { get; set; }
        // Motivo del rechazo (lo ve la persona)
        [MaxLength(160)] public string? Note { get; set; }
    }

    public class FotoTrabajoPendienteDto : FotoTrabajoDto
    {
        public string UserName { get; set; } = null!;
        public string? UserPhotoUrl { get; set; }
    }

    // Para Equipo: fotos por revisar y cuántas tiene cada persona (todas, también las ocultas)
    public class FotosTrabajoResumenDto
    {
        public int Pending { get; set; }
        public Dictionary<Guid, int> Counts { get; set; } = new();
    }

    // ---- Web pública: solo publicadas y no ocultas, la portada primero ----
    public class PublicFotoTrabajoDto
    {
        public Guid PhotoId { get; set; }
        public string UrlSmall { get; set; } = null!;
        public string UrlMedium { get; set; } = null!;
        public string UrlLarge { get; set; } = null!;
        public int Width { get; set; }
        public int Height { get; set; }
        public string? Caption { get; set; }
        public Guid? ServiceId { get; set; }
        // Nombre del servicio (también si ya no se reserva) o la etiqueta
        public string? Label { get; set; }
        // Grupo de la galería de la empresa: la categoría del servicio o la etiqueta
        public string? Group { get; set; }
        // Se ofrece «Reservar {servicio}» (y en «Su trabajo», con esa persona)
        public bool Bookable { get; set; }
        // De dónde sale: "empresa" (galería de la empresa) o "equipo" («Su trabajo» de una persona)
        public string Source { get; set; } = FuentesFotoTrabajo.Empresa;
        // Solo en la galería pública, para las del equipo: quién la hizo (crédito «Por {nombre}» y «Reservar con…»)
        public Guid? UserId { get; set; }
        public string? AuthorName { get; set; }
        public string? AuthorPhotoUrl { get; set; }
    }

    public static class FuentesFotoTrabajo
    {
        public const string Empresa = "empresa";
        public const string Equipo = "equipo";
        // Grupo de la galería para una foto del equipo con solo etiqueta libre
        public const string GrupoDisenos = "Diseños";
    }
}
