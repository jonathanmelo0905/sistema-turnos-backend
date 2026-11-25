using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // ---- Experiencia completa (web): paquete de servicios seguidos con una o varias personas ----

    public class ExperienciaItemDto
    {
        [Required] public Guid ServiceId { get; set; }
        // null = cualquier persona que lo preste
        public Guid? UserId { get; set; }
    }

    // POST public/businesses/{slug}/experience/options
    public class ExperienciaOpcionesRequestDto
    {
        [Required] public List<ExperienciaItemDto> Items { get; set; } = new();
        // Desde qué día buscar (null = hoy); se devuelven hasta Days días con opciones
        public DateTime? From { get; set; }
        [Range(1, 14)] public int Days { get; set; } = 10;
    }

    public class ExperienciaPasoDto
    {
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = null!;
        public Guid UserId { get; set; }
        public string UserName { get; set; } = null!;
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public decimal ListPrice { get; set; }
        public decimal Price { get; set; }
        public int ValleyPct { get; set; }
        public bool QuoteOnly { get; set; }
    }

    public class ExperienciaOpcionDto
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        // Se cambió el orden elegido para que todo quedara seguido
        public bool Reordered { get; set; }
        public decimal ListTotal { get; set; }
        public decimal Total { get; set; }
        public List<ExperienciaPasoDto> Steps { get; set; } = new();
    }

    public class ExperienciaDiaDto
    {
        public DateTime Date { get; set; }
        public List<ExperienciaOpcionDto> Options { get; set; } = new();
    }

    public class ExperienciaOpcionesDto
    {
        public List<ExperienciaDiaDto> Days { get; set; } = new();
        // Para "Ver más": desde qué día seguir buscando (null = ya no hay más días permitidos)
        public DateTime? Next { get; set; }
    }

    // Un paso del itinerario elegido, al reservar (PublicBookDto.Steps)
    public class PublicBookStepDto
    {
        [Required] public Guid ServiceId { get; set; }
        [Required] public Guid UserId { get; set; }
        [Required] public DateTime Start { get; set; }
    }
}
