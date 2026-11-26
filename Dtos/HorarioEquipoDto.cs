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
        // Almuerzo variable: la empresa lo permite (y su franja) y si esta persona lo eligió
        public bool BusinessFlexibleLunch { get; set; }
        public bool FlexibleLunch { get; set; }
        public string? LunchWindowStart { get; set; }
        public string? LunchWindowEnd { get; set; }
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
        // Almuerzo variable y su franja opcional ("HH:mm"; las dos o ninguna). null en FlexibleLunch = no cambia
        public bool? FlexibleLunch { get; set; }
        public string? LunchWindowStart { get; set; }
        public string? LunchWindowEnd { get; set; }
    }

    // Almuerzo variable de una persona para una fecha (hoy o mañana): Inicio
    public class AlmuerzoDiaDto
    {
        public DateTime Date { get; set; }
        // La empresa lo permite y la persona lo eligió
        public bool Available { get; set; }
        public bool Flexible { get; set; }
        // Trabaja ese día (si no, no hay nada que elegir)
        public bool Works { get; set; }
        public string? JornadaStart { get; set; }
        public string? JornadaEnd { get; set; }
        public string? WindowStart { get; set; }
        public string? WindowEnd { get; set; }
        public int? MinMin { get; set; }
        public int? MaxMin { get; set; }
        // Duración que se propone al elegir una sugerencia
        public int SuggestedMin { get; set; }
        // El que ya marcó (null = aún no)
        public string? Start { get; set; }
        public string? End { get; set; }
        // Huecos libres de su agenda donde cabe el almuerzo
        public List<AlmuerzoSugerenciaDto> Suggestions { get; set; } = new();
    }

    public class AlmuerzoSugerenciaDto
    {
        public string Start { get; set; } = "";
        public string End { get; set; } = "";
        // Hasta qué hora sigue libre ese hueco
        public string FreeUntil { get; set; } = "";
    }

    public class GuardarAlmuerzoDiaDto
    {
        public DateTime Date { get; set; }
        [Required] public string Start { get; set; } = "";
        [Required] public string End { get; set; } = "";
    }

    public class AlmuerzoModoDto
    {
        public bool Flexible { get; set; }
    }
}
