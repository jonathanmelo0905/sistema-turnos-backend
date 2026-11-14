using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Plan de la plataforma. Los visibles (IsPublic && Active) salen en la página web con su precio;
    // el operador los edita en /plataforma/web. La empresa elige el suyo al registrarse; el plan 1 es el de respaldo (operador, semillas).
    public class Plan
    {
        [Key]
        public int PlanId { get; set; }

        [Required, MaxLength(50)]
        public string Name { get; set; } = null!;

        [MaxLength(300)]
        public string? Description { get; set; }

        // Trabajadores activos (personas que atienden), incluido el dueño si atiende
        [Required]
        public int MaxUsers { get; set; }

        // Administrativos activos (gestionan sin atender), incluido el dueño si no atiende
        public int MaxStaff { get; set; } = 5;

        [Required]
        public int MaxAppointments { get; set; }

        // Precio mensual en pesos colombianos (0 = gratis)
        [Required]
        public decimal Price { get; set; }

        // Precio anual opcional (null = sin pago anual)
        public decimal? PriceYearly { get; set; }

        // Características para la web: JSON con una lista de textos
        public string? Features { get; set; }

        // Texto del botón en la web ("Empezar gratis", "Elegir plan"...)
        [MaxLength(40)]
        public string? CtaText { get; set; }

        public bool Highlighted { get; set; }

        // Prueba gratis que se ofrece en la web con este plan (0 = sin prueba)
        public int TrialDays { get; set; }

        public int SortOrder { get; set; }

        // Sale en la página web
        public bool IsPublic { get; set; }

        // Desactivado: no se ofrece ni se puede asignar; no se borra por las empresas que lo usan
        public bool Active { get; set; } = true;

        public ICollection<Business> Businesses { get; set; } = new List<Business>();
    }
}
