namespace AgendaApp.Dtos
{
    public class UpdateUserDto
    {
        public string Name { get; set; } = null!;
        // null = no cambia; "" = lo quita. Debe quedar al menos uno de los dos (con qué entrar al panel).
        public string? Username { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string Role { get; set; } = null!;
        public bool Active { get; set; } = true;
        // null = no cambia. Activar o cambiar de tipo exige cupo en el plan (CuposService)
        public bool? IsWorker { get; set; }
        // null = no cambia. false = sigue activo pero no sale en la página web ni recibe reservas en línea
        public bool? ShowOnWeb { get; set; }
        // Perfil público: null = no cambia (al crear, sin dato); "" = lo quita. La etiqueta solo aplica al propietario principal.
        public string? Bio { get; set; }
        public string? Nickname { get; set; }
        public string? PublicTitle { get; set; }

        // Experiencia completa: máximo de servicios seguidos con la misma clienta (1 a 6); null = no cambia
        [System.ComponentModel.DataAnnotations.Range(1, 6, ErrorMessage = "Los servicios seguidos van de 1 a 6.")]
        public int? MaxConsecutiveServices { get; set; }

        // Opcional: el dueño asigna una contraseña nueva (mínimo 6 caracteres)
        public string? NewPassword { get; set; }
    }
}
