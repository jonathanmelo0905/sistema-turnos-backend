using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Jornada semanal que propone una persona con horario propio (Users.FollowsBusinessSchedule = false) y que la
    // empresa aprueba. Mientras está pendiente rige la anterior (UserSchedules); al aprobarla se copia allí.
    public class UserScheduleProposal
    {
        [Key]
        public Guid ProposalId { get; set; }
        public Guid BusinessId { get; set; }
        public Guid UserId { get; set; }

        // Los 7 días propuestos (List<ScheduleDayDto> en JSON)
        [Column(TypeName = "longtext")]
        public string DaysJson { get; set; } = "[]";

        [Required, MaxLength(20)]
        public string Status { get; set; } = TimeOffStatus.Pending;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public Guid? ReviewedByUserId { get; set; }
        public DateTime? ReviewedAt { get; set; }

        [MaxLength(250)]
        public string? ReviewNote { get; set; }

        public User User { get; set; } = null!;
    }

    // Almuerzo variable: a qué hora almuerza una persona ese día (uno por persona y fecha). Reemplaza la pausa semanal
    // en DiaEmpresa.Jornada mientras la persona y la empresa tengan el almuerzo variable (AlmuerzoVariable).
    public class UserDayBreak
    {
        [Key]
        public Guid DayBreakId { get; set; }
        public Guid BusinessId { get; set; }
        public Guid UserId { get; set; }

        [Column(TypeName = "date")]
        public DateTime Date { get; set; }

        [Column(TypeName = "varchar(8)")]
        public string BreakStart { get; set; } = "";
        [Column(TypeName = "varchar(8)")]
        public string BreakEnd { get; set; } = "";

        public Guid? SetByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public User User { get; set; } = null!;
    }

    // "Finalizar mi día": la persona cierra el resto de su día de hoy (web y panel) y queda la hora para la traza.
    // Deshacerlo el mismo día deja UndoneAt; vigente = el último sin UndoneAt.
    public class UserDayEnd
    {
        [Key]
        public Guid DayEndId { get; set; }
        public Guid BusinessId { get; set; }
        public Guid UserId { get; set; }

        [Column(TypeName = "date")]
        public DateTime Date { get; set; }

        // Hora local (de pared) en que terminó
        public DateTime EndedAt { get; set; }
        public DateTime? UndoneAt { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public User User { get; set; } = null!;
    }
}
