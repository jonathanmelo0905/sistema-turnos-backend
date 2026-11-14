using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // ---- Página web de la plataforma (landing) ----

    public class SiteSettingsDto
    {
        [Required(ErrorMessage = "Escribe el nombre de la marca."), StringLength(60, MinimumLength = 2)]
        public string BrandName { get; set; } = null!;

        [Required(ErrorMessage = "Escribe el título principal."), StringLength(120, MinimumLength = 5)]
        public string HeroTitle { get; set; } = null!;

        [MaxLength(300)]
        public string? HeroSubtitle { get; set; }

        [MaxLength(40)]
        public string? CtaText { get; set; }

        [MaxLength(1500)]
        public string? AboutText { get; set; }

        [MaxLength(30)]
        public string? WhatsApp { get; set; }

        [MaxLength(150), EmailAddress(ErrorMessage = "El correo no es válido.")]
        public string? Email { get; set; }

        [MaxLength(100)]
        public string? City { get; set; }

        [MaxLength(200)]
        public string? Instagram { get; set; }

        [MaxLength(200)]
        public string? Facebook { get; set; }

        [MaxLength(200)]
        public string? TikTok { get; set; }

        public DateTime? UpdatedAt { get; set; }
    }

    public class SiteFaqDto
    {
        public int? FaqId { get; set; }

        [Required(ErrorMessage = "Escribe la pregunta."), StringLength(200, MinimumLength = 5)]
        public string Question { get; set; } = null!;

        [Required(ErrorMessage = "Escribe la respuesta."), StringLength(1000, MinimumLength = 5)]
        public string Answer { get; set; } = null!;

        public int SortOrder { get; set; }

        public bool Active { get; set; } = true;
    }

    public class PlanWebDto
    {
        public int PlanId { get; set; }
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public decimal Price { get; set; }
        public decimal? PriceYearly { get; set; }
        public List<string> Features { get; set; } = new();
        public string? CtaText { get; set; }
        public bool Highlighted { get; set; }
        public int SortOrder { get; set; }
        public bool IsPublic { get; set; }
        public bool Active { get; set; }
        public int MaxUsers { get; set; }
        public int MaxStaff { get; set; }
        public int MaxAppointments { get; set; }
        // Prueba gratis que ofrece la web con este plan (0 = sin prueba)
        public int TrialDays { get; set; }
        // Solo en el panel del operador: empresas que tienen este plan
        public int BusinessesCount { get; set; }
    }

    public class PlanSaveDto
    {
        [Required(ErrorMessage = "Escribe el nombre del plan."), StringLength(50, MinimumLength = 2)]
        public string Name { get; set; } = null!;

        [MaxLength(300)]
        public string? Description { get; set; }

        [Range(0, 100000000, ErrorMessage = "El precio mensual no es válido.")]
        public decimal Price { get; set; }

        [Range(0, 1000000000, ErrorMessage = "El precio anual no es válido.")]
        public decimal? PriceYearly { get; set; }

        public List<string> Features { get; set; } = new();

        [MaxLength(40)]
        public string? CtaText { get; set; }

        public bool Highlighted { get; set; }

        public int SortOrder { get; set; }

        public bool IsPublic { get; set; }

        public bool Active { get; set; } = true;

        [Range(0, 90, ErrorMessage = "La prueba gratis debe ser de 0 a 90 días.")]
        public int TrialDays { get; set; }

        [Range(1, 100000, ErrorMessage = "El máximo de usuarios debe ser de 1 a 100000.")]
        public int MaxUsers { get; set; } = 10;

        [Range(0, 100, ErrorMessage = "El máximo de administrativos debe ser de 0 a 100.")]
        public int MaxStaff { get; set; } = 5;

        [Range(1, 10000000, ErrorMessage = "El máximo de turnos no es válido.")]
        public int MaxAppointments { get; set; } = 100000;
    }

    public class AddonDto
    {
        public int AddonId { get; set; }
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string Icon { get; set; } = null!;
        public string Status { get; set; } = null!;
        public string? PriceText { get; set; }
        public int SortOrder { get; set; }
        public bool Active { get; set; }
    }

    public class AddonSaveDto
    {
        [Required(ErrorMessage = "Escribe el nombre del complemento."), StringLength(80, MinimumLength = 3)]
        public string Name { get; set; } = null!;

        [MaxLength(300)]
        public string? Description { get; set; }

        [Required, RegularExpression("^[a-z0-9_]{2,40}$", ErrorMessage = "El ícono no es válido.")]
        public string Icon { get; set; } = "extension";

        [Required]
        public string Status { get; set; } = null!;

        [MaxLength(60)]
        public string? PriceText { get; set; }

        public int SortOrder { get; set; }

        public bool Active { get; set; } = true;
    }

    public class PublicShowcaseDto
    {
        public string Name { get; set; } = null!;
        public string LogoUrl { get; set; } = null!;
        public string Slug { get; set; } = null!;
    }

    public class PublicSiteDto
    {
        public SiteSettingsDto Settings { get; set; } = null!;
        public List<PlanWebDto> Plans { get; set; } = new();
        public List<SiteFaqDto> Faqs { get; set; } = new();
        public List<AddonDto> Addons { get; set; } = new();
        public List<PublicShowcaseDto> Showcase { get; set; } = new();
        // Panel del negocio (App:AdminUrl), sin barra final: los planes llevan a {AdminUrl}/registro?plan=
        public string AdminUrl { get; set; } = null!;
    }

    public class PublicContactDto
    {
        [Required(ErrorMessage = "Escribe tu nombre."), StringLength(150, MinimumLength = 2, ErrorMessage = "El nombre debe tener entre 2 y 150 caracteres.")]
        public string Name { get; set; } = null!;

        [MaxLength(150)]
        public string? BusinessName { get; set; }

        [MaxLength(80)]
        public string? BusinessType { get; set; }

        [MaxLength(30)]
        public string? Phone { get; set; }

        [MaxLength(150), EmailAddress(ErrorMessage = "El correo no es válido.")]
        public string? Email { get; set; }

        [MaxLength(100)]
        public string? City { get; set; }

        public int? PlanId { get; set; }

        public int? AddonId { get; set; }

        [MaxLength(1000, ErrorMessage = "El mensaje admite hasta 1000 caracteres.")]
        public string? Message { get; set; }

        public bool AcceptPrivacy { get; set; }

        // Campo trampa: invisible para las personas; si llega con texto, es un robot
        [MaxLength(200)]
        public string? Website { get; set; }
    }

    // ---- Panel del operador ----

    public class PlatformSiteDto
    {
        // Dirección de la web (App:ClienteUrl) para el botón "Ver la web" del panel
        public string ClientUrl { get; set; } = null!;
        public SiteSettingsDto Settings { get; set; } = null!;
        public List<SiteFaqDto> Faqs { get; set; } = new();
    }

    public class PlatformSiteSaveDto
    {
        [Required]
        public SiteSettingsDto Settings { get; set; } = null!;

        [MaxLength(30, ErrorMessage = "Máximo 30 preguntas frecuentes.")]
        public List<SiteFaqDto> Faqs { get; set; } = new();
    }

    public class ContactRequestDto
    {
        public Guid ContactRequestId { get; set; }
        public string Name { get; set; } = null!;
        public string? BusinessName { get; set; }
        public string? BusinessType { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? City { get; set; }
        public int? PlanId { get; set; }
        public string? PlanName { get; set; }
        public int? AddonId { get; set; }
        public string? AddonName { get; set; }
        public string? Message { get; set; }
        public string Status { get; set; } = null!;
        public string? OperatorNotes { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public class ContactRequestListDto
    {
        public List<ContactRequestDto> Items { get; set; } = new();
        public int New { get; set; }
        public int Contacted { get; set; }
        public int Closed { get; set; }
    }

    public class ContactRequestUpdateDto
    {
        [Required]
        public string Status { get; set; } = null!;

        [MaxLength(500, ErrorMessage = "Las notas admiten hasta 500 caracteres.")]
        public string? OperatorNotes { get; set; }
    }

    public class PlatformShowcaseDto
    {
        public bool Show { get; set; }
    }
}
