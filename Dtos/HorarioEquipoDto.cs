using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // Resultado de guardar la semana: aplicada (Days) o enviada a aprobación (PendingApproval + Proposal)
    public class GuardarSemanaResultDto
    {
        public List<UserScheduleResponseDto> Days { get; set; } = new();
        public bool PendingApproval { get; set; }
        public ScheduleProposalDto? Proposal { get; set; }
    }

    // Cómo se arma la jornada de una persona y lo que la rodea (para Mi agenda y Equipo › Horario)
    public class HorarioPersonaInfoDto
    {
        public bool FollowsBusinessSchedule { get; set; }
        public int? LunchMinMin { get; set; }
        public int? LunchMaxMin { get; set; }
        // true = sus cambios van a aprobación (horario propio y sin permiso de gestionar el equipo)
        public bool RequiresApproval { get; set; }
        // La última propuesta (pendiente o la última revisada, para mostrar el rechazo)
        public ScheduleProposalDto? LastProposal { get; set; }
    }

    public class ScheduleModeDto
    {
        public bool FollowsBusinessSchedule { get; set; }
    }

    public class ScheduleProposalDto
    {
        public Guid ProposalId { get; set; }
        public Guid UserId { get; set; }
        public string UserName { get; set; } = "";
        public string? UserPhotoUrl { get; set; }
        public string Status { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? ReviewedByName { get; set; }
        public string? ReviewNote { get; set; }
        public List<ScheduleDayDto> Days { get; set; } = new();
        // Jornada vigente (para comparar antes y después)
        public List<UserScheduleResponseDto> Current { get; set; } = new();
    }

    public class ReviewProposalDto
    {
        public bool Approve { get; set; }
        [MaxLength(250)]
        public string? Note { get; set; }
    }

    // Turno que impide cerrar una fecha, quitar a alguien de ella o finalizar el día (sin contacto del cliente)
    public class TurnoAfectadoDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Status { get; set; } = "";
        public string? ClientName { get; set; }
        public string? ServiceName { get; set; }
        public Guid UserId { get; set; }
        public string? UserName { get; set; }
    }

    public class TurnosAfectadosDto
    {
        public string Message { get; set; } = "";
        public string Code { get; set; } = "TurnosPorResolver";
        public List<TurnoAfectadoDto> Appointments { get; set; } = new();
    }

    // "Finalizar mi día"
    public class FinDelDiaDto
    {
        public DateTime Date { get; set; }
        public bool Ended { get; set; }
        public DateTime? EndedAt { get; set; }
        // Hoy trabaja (jornada u horas extra): si no, no tiene sentido finalizar
        public bool WorksToday { get; set; }
    }

    // ---- Fechas especiales de la empresa ----
    public class FechaEspecialDto
    {
        public DateTime Date { get; set; }
        public bool Open { get; set; }
        public string? OpenTime { get; set; }
        public string? CloseTime { get; set; }
        [MaxLength(120)]
        public string? Reason { get; set; }
        public bool AllStaff { get; set; } = true;
        public List<Guid> StaffIds { get; set; } = new();

        // Solo en la respuesta
        public string? HolidayName { get; set; }
        // El día de la semana normalmente abre / su horario (para mostrarlo)
        public bool WeekdayOpen { get; set; }
        public string? WeekdayOpenTime { get; set; }
        public string? WeekdayCloseTime { get; set; }
    }

    public class AlmuerzoEquipoDto
    {
        // null = libre
        [Range(0, 600)]
        public int? LunchMinMin { get; set; }
        [Range(0, 600)]
        public int? LunchMaxMin { get; set; }
    }
}
