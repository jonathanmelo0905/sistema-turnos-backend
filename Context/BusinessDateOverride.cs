using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Fecha especial de la empresa: se aparta de su horario semanal o de la regla de festivos (Businesses.ClosedOnHolidays).
    // - Festivo: Open abre o cierra ese festivo (si coincide con la regla general solo importa por quién trabaja u horario).
    // - Otro día: Open = false lo cierra ("este día no abrimos"); Open = true lo abre aunque normalmente cierre.
    // Si abre: OpenTime/CloseTime (null = el horario de ese día de la semana) y quién trabaja (AllStaff o Staff).
    // Única fuente para la disponibilidad, la agenda y la web: DiaEmpresa.
    public class BusinessDateOverride
    {
        [Key]
        public Guid OverrideId { get; set; }

        public Guid BusinessId { get; set; }

        [Column(TypeName = "date")]
        public DateTime Date { get; set; }

        public bool Open { get; set; }

        [Column(TypeName = "varchar(8)")]
        public string? OpenTime { get; set; }

        [Column(TypeName = "varchar(8)")]
        public string? CloseTime { get; set; }

        // Motivo que ve el equipo en la agenda (ej. "Inventario", "Temporada alta")
        [MaxLength(120)]
        public string? Reason { get; set; }

        // true = trabaja todo el equipo (según su jornada); false = solo las personas de Staff
        public bool AllStaff { get; set; } = true;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(BusinessId))]
        public Business Business { get; set; } = null!;

        public ICollection<BusinessDateOverrideStaff> Staff { get; set; } = new List<BusinessDateOverrideStaff>();

        // Personalizado más allá de abrir/cerrar: no se borra al cambiar la regla de festivos
        [NotMapped]
        public bool Personalizado => !AllStaff || !string.IsNullOrWhiteSpace(OpenTime) || !string.IsNullOrWhiteSpace(Reason);
    }

    // Persona que trabaja en una fecha especial abierta solo para algunos
    public class BusinessDateOverrideStaff
    {
        public Guid OverrideId { get; set; }
        public Guid UserId { get; set; }

        public BusinessDateOverride Override { get; set; } = null!;
    }
}
