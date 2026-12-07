using System.Globalization;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    /// <summary>
    /// Almuerzo del equipo (reorganizado el 2026-12-07). La empresa define el rango (LunchWindowStart/End, opcional), la
    /// duración (LunchMinMin/MaxMin) y el modo (Businesses.FlexibleLunch: true = Libre, false = Obligatorio).
    /// - Cada persona pone, si quiere, su almuerzo fijo por día en su jornada (UserSchedules.BreakStart/End).
    /// - En Inicio marca el de hoy o mañana (UserDayBreaks) cuando puede (PuedeMarcar): modo Libre, día sin hora fija o
    ///   una cita encima de su almuerzo. La marca del día manda sobre la fija (Aplicar).
    /// - Sin hora fija ni marca, ese día no tiene almuerzo (no se bloquea nada).
    /// El almuerzo efectivo se resta en DiaEmpresa.Jornada: lo respetan la web, la disponibilidad y la agenda. El panel
    /// puede agendar encima con confirmación (AvailabilityReason.OverlapsBreak, 409 "Almuerzo").
    /// </summary>
    public static class Almuerzo
    {
        /// <summary>Sin rango de la empresa, las sugerencias empiezan a esta hora.</summary>
        public static readonly TimeSpan InicioSugerencias = TimeSpan.FromHours(11);

        /// <summary>¿Puede marcar o cambiar su almuerzo ese día en Inicio?</summary>
        public static bool PuedeMarcar(bool modoLibre, UserSchedule? semanal, bool citaEncima) =>
            modoLibre || Fija(semanal) == null || citaEncima;

        /// <summary>Almuerzo fijo de ese día de la semana (null = no tiene).</summary>
        public static (TimeSpan Inicio, TimeSpan Fin)? Fija(UserSchedule? h) =>
            h != null && Hora(h.BreakStart, out var a) && Hora(h.BreakEnd, out var b) && a < b ? (a, b) : null;

        /// <summary>Almuerzo marcado para esa fecha, por persona.</summary>
        public static async Task<Dictionary<Guid, (TimeSpan Inicio, TimeSpan Fin)>> DelDiaAsync(AgendaProDbContext context, IEnumerable<Guid> userIds, DateTime fecha)
        {
            var ids = userIds.ToList();
            var dia = fecha.Date;
            var filas = await context.UserDayBreaks.AsNoTracking().Where(b => ids.Contains(b.UserId) && b.Date == dia).ToListAsync();
            var r = new Dictionary<Guid, (TimeSpan, TimeSpan)>();
            foreach (var f in filas)
                if (Hora(f.BreakStart, out var a) && Hora(f.BreakEnd, out var b) && a < b) r[f.UserId] = (a, b);
            return r;
        }

        /// <summary>
        /// Horario del día con el almuerzo que manda: la marca del día si la hay; si no, la fija tal cual. Con marca
        /// devuelve una copia (no se toca la fila de la base).
        /// </summary>
        public static UserSchedule? Aplicar(UserSchedule? h, (TimeSpan Inicio, TimeSpan Fin)? delDia)
        {
            if (delDia is not { } p) return h;
            var copia = h == null
                ? new UserSchedule { IsAvailable = false }
                : new UserSchedule { ScheduleId = h.ScheduleId, UserId = h.UserId, DayOfWeek = h.DayOfWeek, IsAvailable = h.IsAvailable, StartTime = h.StartTime, EndTime = h.EndTime };
            copia.BreakStart = Fmt(p.Inicio);
            copia.BreakEnd = Fmt(p.Fin);
            return copia;
        }

        /// <summary>Copia del horario sin almuerzo (para saber qué cabría si no almorzara).</summary>
        public static UserSchedule? SinAlmuerzo(UserSchedule? h) => h == null ? null
            : new UserSchedule { ScheduleId = h.ScheduleId, UserId = h.UserId, DayOfWeek = h.DayOfWeek, IsAvailable = h.IsAvailable, StartTime = h.StartTime, EndTime = h.EndTime };

        /// <summary>
        /// Regla de un almuerzo (pura; fijo o del día): dentro de la jornada y del rango de la empresa (si lo hay) y con
        /// la duración que define la empresa. null = válido; si no, el mensaje.
        /// </summary>
        public static string? Validar(TimeSpan ini, TimeSpan fin, TimeSpan jornadaIni, TimeSpan jornadaFin,
            int? minMin, int? maxMin, TimeSpan? franjaIni, TimeSpan? franjaFin)
        {
            if (ini >= fin) return "La hora de regreso debe ser después de la de salida.";
            if (ini < jornadaIni || fin > jornadaFin)
                return $"El almuerzo debe quedar dentro de la jornada ({Hora12(jornadaIni)} a {Hora12(jornadaFin)}).";
            if (FueraDelRango(ini, fin, franjaIni, franjaFin) is { } rango) return rango;
            return FueraDeDuracion((int)(fin - ini).TotalMinutes, minMin, maxMin);
        }

        public static string? FueraDelRango(TimeSpan ini, TimeSpan fin, TimeSpan? franjaIni, TimeSpan? franjaFin) =>
            franjaIni is { } fi && franjaFin is { } ff && (ini < fi || fin > ff)
                ? $"La empresa define el almuerzo entre las {Hora12(fi)} y las {Hora12(ff)}." : null;

        public static string? FueraDeDuracion(int dur, int? minMin, int? maxMin)
        {
            if (minMin is { } mn && dur < mn) return $"El almuerzo debe durar al menos {Duracion(mn)} (lo define la empresa).";
            if (maxMin is { } mx && dur > mx) return $"El almuerzo puede durar máximo {Duracion(mx)} (lo define la empresa).";
            return null;
        }

        /// <summary>
        /// Desde y hasta dónde se sugiere: el rango de la empresa (o desde las 11:00 si no hay) recortado a la jornada.
        /// </summary>
        public static (TimeSpan Desde, TimeSpan Hasta) VentanaSugerencias(TimeSpan jornadaIni, TimeSpan jornadaFin, TimeSpan? franjaIni, TimeSpan? franjaFin)
        {
            var piso = franjaIni ?? InicioSugerencias;
            var desde = piso > jornadaIni ? piso : jornadaIni;
            var hasta = franjaFin is { } ff && ff < jornadaFin ? ff : jornadaFin;
            return (desde, hasta);
        }

        /// <summary>Duración que se propone al elegir una sugerencia: el mínimo de la empresa o 1 h, sin pasar del máximo.</summary>
        public static int DuracionSugerida(int? minMin, int? maxMin)
        {
            var d = minMin ?? 60;
            return maxMin is { } mx && d > mx ? mx : d;
        }

        public static string Duracion(int min) => min % 60 == 0 ? $"{min / 60} h" : min > 60 ? $"{min / 60} h {min % 60} min" : $"{min} min";

        public static string Hora12(TimeSpan t) => DateTime.Today.Add(t).ToString("h:mm tt", new CultureInfo("es-CO")).Replace(" ", " ");

        public static string Fmt(TimeSpan t) => t.ToString(@"hh\:mm");

        public static bool Hora(string? v, out TimeSpan t) =>
            TimeSpan.TryParse(v, out t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
    }
}
