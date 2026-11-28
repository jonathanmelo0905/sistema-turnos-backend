using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    public class ServiceUpdateDto
    {
        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(500)]
        public string? Description { get; set; }

        [Required]
        public int DurationMin { get; set; }

        [Required]
        public decimal Price { get; set; }

        public bool Active { get; set; } = true;
        public Guid? CategoryId { get; set; }
        // Sin enviar se conserva el valor actual
        public bool? AllowsSimultaneous { get; set; }
        // Sin enviar se conserva el valor actual
        public bool? QuoteOnly { get; set; }
        // Sin enviar se conserva; "" = como su categoría; All = para todos; Women | Men
        public string? Audience { get; set; }
        // Sin enviar se conserva; Mañana 1, Tarde 2, Noche 4 (suma, 1 a 7)
        public int? AllowedShifts { get; set; }
        // Sin enviar se conservan; [] = ninguna
        public List<Guid>? AlsoCategoryIds { get; set; }
    }
}
