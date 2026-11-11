using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Pregunta frecuente de la página web de la plataforma
    public class SiteFaq
    {
        [Key]
        public int FaqId { get; set; }

        [Required, MaxLength(200)]
        public string Question { get; set; } = null!;

        [Required, MaxLength(1000)]
        public string Answer { get; set; } = null!;

        public int SortOrder { get; set; }

        public bool Active { get; set; } = true;
    }
}
