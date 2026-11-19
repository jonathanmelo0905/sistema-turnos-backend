namespace AgendaApp.Dtos
{
    public class CreateUserDto
    {
        // Se ignora: el negocio siempre sale del token de quien crea el usuario.
        public Guid BusinessId { get; set; }
        public string Name { get; set; } = null!;
        // Usuario único para entrar al panel (el panel lo exige); el correo es opcional.
        // Debe venir al menos uno de los dos.
        public string? Username { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string Password { get; set; } = null!;
        public string Role { get; set; } = AgendaApp.Context.Roles.Colaborador;
        // Trabajador (atiende) o administrativo; si no hay cupo en el plan, se crea desactivado
        public bool IsWorker { get; set; } = true;
        // Perfil público: null = no cambia (al crear, sin dato); "" = lo quita. La etiqueta solo aplica al propietario principal.
        public string? Bio { get; set; }
        public string? Nickname { get; set; }
        public string? PublicTitle { get; set; }
    }
}
