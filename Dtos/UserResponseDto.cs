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
        public string? Bio { get; set; }
        public string? Nickname { get; set; }
        public string? PublicTitle { get; set; }
        // Experiencia completa: máximo de servicios seguidos con la misma clienta
        public int MaxConsecutiveServices { get; set; }
        public string Role { get; set; } = null!;
        public bool Active { get; set; }
        public bool IsPrincipal { get; set; }   // propietario principal de la empresa
        public bool IsWorker { get; set; }      // atiende clientes; si no, administrativo
        public bool ShowOnWeb { get; set; }     // sale en la página web y recibe reservas en línea
        public bool FollowsBusinessSchedule { get; set; }   // sigue el horario de la empresa (solo elige su almuerzo)
        // Posición en el orden del equipo de la web (Mi página web › Orden); la agenda de Turnos lo usa
        public int WebOrder { get; set; }
        // Solo al crear: no había cupo en el plan y quedó desactivado (con el motivo)
        public string? InactiveReason { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    // Turno abierto de una persona (antes de desactivarla hay que cederlo, reprogramarlo o terminarlo)
    public class OpenAppointmentDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime DateTimeStart { get; set; }
        public DateTime DateTimeEnd { get; set; }
        public string Status { get; set; } = "";
        public string? ClientName { get; set; }
        public Guid ServiceId { get; set; }
        public string? ServiceName { get; set; }
        // Ya pasó o está en atención: no se puede ceder, hay que cerrarlo (atendido, no asistió o cancelado)
        public bool MustClose { get; set; }
    }

    public class TransferOpenDto
    {
        // null = a quien esté libre a esa hora y preste el servicio (el de menos turnos ese día)
        public Guid? ToUserId { get; set; }
    }

    public class TransferOpenResultDto
    {
        public int Transferred { get; set; }
        public List<TransferFailDto> Failed { get; set; } = new();
    }

    public class TransferFailDto
    {
        public Guid AppointmentId { get; set; }
        public string Reason { get; set; } = "";
    }

    public class ShowOnWebDto
    {
        public bool ShowOnWeb { get; set; }
    }
}
