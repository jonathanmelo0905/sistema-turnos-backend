using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // ---- Página web propia de la empresa ("Mi página web" del panel) ----
    // Se guarda como JSON en Businesses.PageJson (PaginaConfig); las fotos van en BusinessPhotos.

    public class PaginaDestacadoDto
    {
        [Required, MaxLength(40)] public string Icon { get; set; } = null!;
        [Required, MaxLength(60)] public string Text { get; set; } = null!;
    }

    public class PaginaPreguntaDto
    {
        [Required, MaxLength(120)] public string Question { get; set; } = null!;
        [Required, MaxLength(500)] public string Answer { get; set; } = null!;
    }

    // Lo que el dueño edita (y lo que se guarda en PageJson)
    public class PaginaConfigDto
    {
        [MaxLength(120)] public string? Tagline { get; set; }
        public bool AnnouncementActive { get; set; }
        [MaxLength(160)] public string? AnnouncementText { get; set; }
        [MaxLength(300)] public string? AnnouncementUrl { get; set; }
        [MaxLength(80)] public string? AboutTitle { get; set; }
        [MaxLength(800)] public string? AboutText { get; set; }
        [MaxLength(4)] public List<PaginaDestacadoDto> Highlights { get; set; } = new();
        [MaxLength(6)] public List<PaginaPreguntaDto> Faqs { get; set; } = new();
        // Secciones visibles en orden (equipo, servicios, destacados, nosotros, resenas, preguntas); null = orden por defecto
        public List<string>? Sections { get; set; }

        // Experiencia completa: banner en la web y paquete de 2 a ExperienceMaxServices servicios seguidos
        public bool ExperienceEnabled { get; set; }
        public int ExperienceMaxServices { get; set; } = AgendaApp.Services.PaginaService.ExperienciaMaxDefecto;
        // Dónde se ofrece (LugaresExperiencia: 1 banner de la página, 2 al empezar a reservar, 4 al terminar una reserva)
        public int ExperiencePlacements { get; set; } = AgendaApp.Services.LugaresExperiencia.PorDefectoCompleta;

        // Experiencia compartida: quien reserva y de 1 a SharedMaxGuests acompañantes, cada una con 1 a
        // SharedMaxServices servicios seguidos, todas a la misma hora
        public bool SharedEnabled { get; set; }
        public int SharedMaxGuests { get; set; } = AgendaApp.Services.PaginaService.CompartidaAcompanantesDefecto;
        public int SharedMaxServices { get; set; } = AgendaApp.Services.PaginaService.CompartidaServiciosDefecto;
        public int SharedPlacements { get; set; } = AgendaApp.Services.LugaresExperiencia.PorDefectoCompartida;

        // Orden del equipo en la web: "default" (dueño primero y por nombre), "rating" (mejor calificación primero)
        // o "manual" (StaffIds en orden; quien no esté va al final en el orden por defecto)
        [MaxLength(10)] public string StaffOrder { get; set; } = AgendaApp.Services.PaginaService.OrdenEquipoDefecto;
        [MaxLength(100)] public List<Guid>? StaffIds { get; set; }

        // Galería de la empresa (docs/GALERIAS.md): nombre de la sección (null = «Galería») y si ya se agregó sola a
        // un orden de secciones guardado antes de que existiera (FotosTrabajoService.AgregarSeccionGaleriaAsync)
        [MaxLength(30)] public string? GalleryTitle { get; set; }
        public bool GallerySectionAdded { get; set; }
        // La galería suma las fotos de «Su trabajo» del equipo (GALERIAS.md §9). null = sí (por defecto); un panel
        // que no lo manda conserva lo guardado
        public bool? GalleryIncludeTeam { get; set; }
    }

    public class PaginaFotoDto
    {
        public Guid PhotoId { get; set; }
        public string Url { get; set; } = null!;
    }

    // Para el panel: la configuración y las fotos
    public class PaginaDto
    {
        public PaginaConfigDto Config { get; set; } = new();
        public List<PaginaFotoDto> Photos { get; set; } = new();
        public int MaxPhotos { get; set; }
        // Quienes salen hoy en la web, ya en el orden elegido (para la pestaña Orden del panel)
        public List<PaginaPersonaDto> WebStaff { get; set; } = new();
    }

    public class PaginaPersonaDto : IPersonaWeb
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = null!;
        public string? PhotoUrl { get; set; }
        public bool IsOwner { get; set; }
        public double RatingAverage { get; set; }
        public int RatingCount { get; set; }
    }

    // Lo mínimo para ordenar al equipo de la web (PaginaService.OrdenarEquipo)
    public interface IPersonaWeb
    {
        Guid UserId { get; }
        bool IsOwner { get; }
        double RatingAverage { get; }
        int RatingCount { get; }
    }

    public class PaginaOrdenFotosDto
    {
        [Required] public List<Guid> PhotoIds { get; set; } = new();
    }

    // ---- Lo que recibe la web pública (solo lo activo y con contenido) ----
    public class PublicPageDto
    {
        public string? Tagline { get; set; }
        public PublicAnnouncementDto? Announcement { get; set; }
        public List<PaginaDestacadoDto> Highlights { get; set; } = new();
        public PublicAboutDto? About { get; set; }
        public List<PaginaFotoDto> Photos { get; set; } = new();
        public List<PaginaPreguntaDto> Faqs { get; set; } = new();
        public List<string> Sections { get; set; } = new();
        // Fotos de trabajo publicadas y no ocultas: primero las de la empresa (la portada primero) y después las del
        // equipo en el orden del equipo en la web (GALERIAS.md §9). La sección «Galería» muestra las del equipo solo si
        // GalleryIncludeTeam; las miniaturas de «Servicios» usan siempre las dos. Vacía si ni la galería ni los
        // servicios se muestran.
        public string? GalleryTitle { get; set; }
        public bool GalleryIncludeTeam { get; set; } = true;
        public List<PublicFotoTrabajoDto> Gallery { get; set; } = new();
    }

    public class PublicAnnouncementDto
    {
        public string Text { get; set; } = null!;
        public string? Url { get; set; }
    }

    public class PublicAboutDto
    {
        public string? Title { get; set; }
        public string? Text { get; set; }
    }
}
