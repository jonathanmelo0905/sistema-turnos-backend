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
    }
}
