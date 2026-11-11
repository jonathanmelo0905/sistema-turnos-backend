using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Complemento de la plataforma: herramienta opcional que una empresa suma a su plan
    // (p. ej. asistente de WhatsApp con IA). Sale en la página web; sin precio dice "Consultar".
    public class SiteAddon
    {
        [Key]
        public int AddonId { get; set; }

        [Required, MaxLength(80)]
        public string Name { get; set; } = null!;

        [MaxLength(300)]
        public string? Description { get; set; }

        // Ícono de Material Symbols (p. ej. "smart_toy")
        [Required, MaxLength(40)]
        public string Icon { get; set; } = "extension";

        // ComingSoon / Available (AddonStatus)
        [Required, MaxLength(20)]
        public string Status { get; set; } = AddonStatus.ComingSoon;

        // Texto libre del precio ("Desde $30.000/mes"); vacío = "Consultar"
        [MaxLength(60)]
        public string? PriceText { get; set; }

        public int SortOrder { get; set; }

        // Sale en la web
        public bool Active { get; set; } = true;
    }

    public static class AddonStatus
    {
        public const string ComingSoon = "ComingSoon";
        public const string Available = "Available";

        public static bool EsValido(string? s) => s == ComingSoon || s == Available;
    }
}
