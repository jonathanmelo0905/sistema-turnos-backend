using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    public class RegisterBusinessDto
    {
        // Business
        [Required(ErrorMessage = "Escribe el nombre de la empresa."), MaxLength(150)]
        public string BusinessName { get; set; } = null!;

        [Required(ErrorMessage = "Escribe el correo de la empresa."), EmailAddress(ErrorMessage = "El correo de la empresa no es válido."), MaxLength(150)]
        public string BusinessEmail { get; set; } = null!;

        [MaxLength(30)]
        public string? Phone { get; set; }

        [MaxLength(250)]
        public string? Address { get; set; }

        // Usuario Admin
        [Required(ErrorMessage = "Escribe tu nombre."), MaxLength(100)]
        public string AdminName { get; set; } = null!;

        [Required(ErrorMessage = "Escribe tu correo."), EmailAddress(ErrorMessage = "Tu correo no es válido."), MaxLength(150)]
        public string AdminEmail { get; set; } = null!;

        [Required(ErrorMessage = "Escribe una contraseña."), MinLength(8, ErrorMessage = "La contraseña debe tener al menos 8 caracteres."), MaxLength(100)]
        public string Password { get; set; } = null!;

        // Plan elegido en el registro (público y activo); queda vigente cuando el operador aprueba la empresa
        [Range(1, int.MaxValue, ErrorMessage = "Elige un plan.")]
        public int PlanId { get; set; }

        // Monthly o Yearly (el selector Mensual/Anual del paso "Tu plan")
        public string BillingCycle { get; set; } = AgendaApp.Context.BillingCycles.Monthly;

        // Quiere empezar con la prueba gratis del plan (solo si el plan la ofrece)
        public bool TrialRequested { get; set; }

        public bool AcceptTerms { get; set; }

        // Cloudflare Turnstile (T13): hoy no se valida
        public string? CaptchaToken { get; set; }
    }
}
