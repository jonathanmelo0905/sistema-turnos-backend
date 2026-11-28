using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{// DTO para crear un nuevo servicio
    public class ServiceCreateDto
    {
        [Required]
        public Guid BusinessId { get; set; } // ID del negocio al que pertenece el servicio

        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty; // Nombre del servicio

        [MaxLength(500)]
        public string? Description { get; set; } // Descripción opcional del servicio

        [Required]
        public int DurationMin { get; set; } // Duración del servicio en minutos

        [Required]
        public decimal Price { get; set; } // Precio del servicio
        public Guid? CategoryId { get; set; }
        public bool AllowsSimultaneous { get; set; }
        public bool QuoteOnly { get; set; }
        // null o "" = como su categoría; All = para todos; Women | Men
        public string? Audience { get; set; }
        // Jornadas en que la web deja reservarlo: Mañana 1, Tarde 2, Noche 4 (suma; sin enviar = todas, 7)
        public int? AllowedShifts { get; set; }
        // "También aparece en" (otras categorías, solo para la web)
        public List<Guid>? AlsoCategoryIds { get; set; }

        // Opcional: trabajadores a quienes se les asigna de una vez (todo o nada con la creación)
        public List<Guid>? UserIds { get; set; }
    }
}
