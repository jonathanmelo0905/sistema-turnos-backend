namespace AgendaApp.Dtos
{
    public class UserResponseDto
    {
        public Guid UserId { get; set; }
        public Guid BusinessId { get; set; }
        public string Name { get; set; } = null!;
        public string? Username { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? PhotoUrl { get; set; }
        public string Role { get; set; } = null!;
        public bool Active { get; set; }
        public bool IsPrincipal { get; set; }   // propietario principal de la empresa
        public bool IsWorker { get; set; }      // atiende clientes; si no, administrativo
        // Solo al crear: no había cupo en el plan y quedó desactivado (con el motivo)
        public string? InactiveReason { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
