using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Contenido editable de la página web de la plataforma (una sola fila, Id = 1).
    // Lo edita el operador en /plataforma/web; lo lee GET api/public/site.
    public class SiteSettings
    {
        [Key]
        public int Id { get; set; } = 1;

        [Required, MaxLength(60)]
        public string BrandName { get; set; } = "Turnos";

        [Required, MaxLength(120)]
        public string HeroTitle { get; set; } = null!;

        [MaxLength(300)]
        public string? HeroSubtitle { get; set; }

        [MaxLength(40)]
        public string? CtaText { get; set; }

        [MaxLength(1500)]
        public string? AboutText { get; set; }

        [MaxLength(30)]
        public string? WhatsApp { get; set; }

        [MaxLength(150)]
        public string? Email { get; set; }

        [MaxLength(100)]
        public string? City { get; set; }

        [MaxLength(200)]
        public string? Instagram { get; set; }

        [MaxLength(200)]
        public string? Facebook { get; set; }

        [MaxLength(200)]
        public string? TikTok { get; set; }

        // Cuentas nuevas: días de configuración al aprobar y días para el primer pago antes de la pausa automática
        public int SetupDays { get; set; } = 7;
        public int FirstPaymentGraceDays { get; set; } = 5;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
