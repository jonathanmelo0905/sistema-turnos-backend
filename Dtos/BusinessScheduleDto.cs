using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    public class BusinessScheduleDayDto
    {
        [Required, Range(1, 7)]
        public byte DayOfWeek { get; set; } // 1=Lunes ... 7=Domingo

        public bool IsOpen { get; set; } = true;

        public string? OpenTime { get; set; }  // "HH:mm"
        public string? CloseTime { get; set; } // "HH:mm"
    }

    // Reemplazo completo del bloque de 7 días
    public class BusinessScheduleUpdateDto
    {
        [Required, MinLength(7), MaxLength(7)]
        public List<BusinessScheduleDayDto> Days { get; set; } = new();

        // null = se conserva el valor actual
        public bool? ClosedOnHolidays { get; set; }

        // Festivos puntuales que se apartan de la regla general. null = no se tocan (si cambia la regla general,
        // se borran los futuros: "cerrar todos" o "abrir todos" vale para todos); lista = reemplaza los futuros.
        public List<HolidayOverrideDto>? Holidays { get; set; }
    }

    public class HolidayOverrideDto
    {
        public DateTime Date { get; set; }
        public bool Open { get; set; }
    }

    public class BusinessScheduleResponseDto
    {
        public Guid BusinessId { get; set; }
        public List<BusinessScheduleDayDto> Days { get; set; } = new();
        public bool ClosedOnHolidays { get; set; }

        // Al guardar: jornadas de trabajadores que se ajustaron al nuevo horario (0 al consultar)
        public int AdjustedSchedules { get; set; }

        // Almuerzo del equipo (minutos; null = libre)
        public int? LunchMinMin { get; set; }
        public int? LunchMaxMin { get; set; }
        // Modo del almuerzo (true = Libre, false = Obligatorio) y rango (null = sin rango). Ver Services/Almuerzo.cs
        public bool FlexibleLunch { get; set; }
        public string? LunchWindowStart { get; set; }
        public string? LunchWindowEnd { get; set; }

        // Solo en un 409: turnos en festivos que quedarían cerrados
        public List<TurnoAfectadoDto>? Conflicts { get; set; }
    }

    public class HolidayDto
    {
        public DateTime Date { get; set; }
        public string Name { get; set; } = null!;
        // Solo en GET holidays del panel: si la empresa lo atiende y si es una excepción a la regla general
        public bool Open { get; set; }
        public bool Custom { get; set; }
    }
}
