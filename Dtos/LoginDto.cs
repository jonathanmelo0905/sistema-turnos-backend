namespace AgendaApp.Dtos
{
    public class LoginDto
    {
        // Usuario o correo: si trae "@" se busca por correo, si no por Users.Username.
        // "Email" se mantiene por compatibilidad (scripts y clientes anteriores).
        public string? Usuario { get; set; }
        public string? Email { get; set; }
        public string Password { get; set; } = null!;
    }
}
