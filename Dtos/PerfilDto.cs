using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // PUT api/me — Mi perfil: lo que cada persona del equipo corrige de sí misma
    public class ActualizarPerfilDto
    {
        [Required(ErrorMessage = "Escribe tu nombre.")]
        [StringLength(150, MinimumLength = 2, ErrorMessage = "El nombre debe tener entre 2 y 150 caracteres.")]
        public string Name { get; set; } = null!;

        [RegularExpression(@"^\+?\d{7,15}$", ErrorMessage = "El teléfono debe tener solo números (7 a 15 dígitos).")]
        public string? Phone { get; set; }

        // "" o null = sin correo (el propietario principal sí lo necesita)
        [StringLength(150)]
        public string? Email { get; set; }

        // Perfil público (lo ven los clientes): null = no cambia; "" = lo quita. Mismo permiso que el nombre.
        // La etiqueta de la tarjeta solo la usa el propietario principal.
        public string? Bio { get; set; }
        public string? Nickname { get; set; }
        public string? PublicTitle { get; set; }
    }

    // POST api/me/password — cambia la propia contraseña; las demás sesiones se cierran
    public class CambiarClaveDto
    {
        [Required(ErrorMessage = "Escribe tu contraseña actual.")]
        public string CurrentPassword { get; set; } = null!;

        [Required(ErrorMessage = "Escribe la contraseña nueva.")]
        [StringLength(100, MinimumLength = 6, ErrorMessage = "La contraseña nueva debe tener al menos 6 caracteres.")]
        public string NewPassword { get; set; } = null!;

        // Refresh token de esta sesión: se conserva para no sacar a la persona del dispositivo donde la cambió
        public string? RefreshToken { get; set; }
    }
}
