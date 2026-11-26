using System.Globalization;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    /// <summary>
    /// Almuerzo variable (2026-11-26): para quien tiene muchos turnos y no puede fijar una hora de almuerzo. Si la
    /// empresa lo permite (Businesses.FlexibleLunch) y la persona lo eligió (Users.FlexibleLunch), su semana no lleva
    /// pausa y cada día (hoy o mañana) marca cuándo almuerza (UserDayBreaks). Ese almuerzo reemplaza la pausa semanal en
    /// DiaEmpresa.Jornada: así lo respetan la disponibilidad (web, panel, reprogramar, exprés) y la agenda. Si no lo
    /// marca, ese día no tiene pausa (no se bloquea nada: decisión del usuario).
    /// Por defecto (2026-11-26): con la empresa permitiéndolo, un día sin pausa fija también es variable, aunque la
    /// persona no lo haya elegido (quien no definió almuerzo lo marca en Inicio).
    /// </summary>
    public static class AlmuerzoVariable
    {
        /// <summary>¿Ese día su almuerzo es variable? La empresa lo permite y la persona lo eligió o no tiene pausa fija ese día.</summary>
        public static bool EsVariable(bool empresaPermite, bool personaLoEligio, UserSchedule? semanal) =>
            empresaPermite && (personaLoEligio || semanal == null || string.IsNullOrWhiteSpace(semanal.BreakStart) || string.IsNullOrWhiteSpace(semanal.BreakEnd));

        public static Task<bool> EmpresaPermiteAsync(AgendaProDbContext context, Guid businessId) =>
            context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId).Select(b => b.FlexibleLunch).FirstOrDefaultAsync();

        /// <summary>De esas personas, quiénes eligieron el almuerzo variable (Users.FlexibleLunch).</summary>
        public static async Task<HashSet<Guid>> LoEligieronAsync(AgendaProDbContext context, IEnumerable<Guid> userIds)
        {
            var ids = userIds.ToList();
            if (ids.Count == 0) return new();
            return (await context.Users.AsNoTracking().Where(u => ids.Contains(u.UserId) && u.FlexibleLunch)
                .Select(u => u.UserId).ToListAsync()).ToHashSet();
        }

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
        /// Horario del día con la pausa que manda: si la persona tiene almuerzo variable, la del día (o ninguna); si no,
        /// la semanal tal cual. Devuelve una copia (no se toca la fila de la base).
        /// </summary>
        public static UserSchedule? Aplicar(UserSchedule? h, bool variable, (TimeSpan Inicio, TimeSpan Fin)? delDia)
        {
            if (!variable) return h;
            var copia = h == null
                ? new UserSchedule { IsAvailable = false }
                : new UserSchedule { ScheduleId = h.ScheduleId, UserId = h.UserId, DayOfWeek = h.DayOfWeek, IsAvailable = h.IsAvailable, StartTime = h.StartTime, EndTime = h.EndTime };
            if (delDia is { } p) { copia.BreakStart = Fmt(p.Inicio); copia.BreakEnd = Fmt(p.Fin); }
            return copia;
        }

        /// <summary>
        /// Regla del almuerzo de un día (pura): dentro de la jornada y de la franja de la empresa (si la hay) y con la
        /// duración que define la empresa. null = válido; si no, el mensaje.
        /// </summary>
        public static string? Validar(TimeSpan ini, TimeSpan fin, TimeSpan jornadaIni, TimeSpan jornadaFin,
            int? minMin, int? maxMin, TimeSpan? franjaIni, TimeSpan? franjaFin)
        {
            if (ini >= fin) return "La hora de regreso debe ser después de la de salida.";
            if (ini < jornadaIni || fin > jornadaFin)
                return $"Tu almuerzo debe quedar dentro de tu jornada ({Hora12(jornadaIni)} a {Hora12(jornadaFin)}).";
            if (franjaIni is { } fi && franjaFin is { } ff && (ini < fi || fin > ff))
                return $"La empresa define el almuerzo entre las {Hora12(fi)} y las {Hora12(ff)}.";
            var dur = (int)(fin - ini).TotalMinutes;
            if (minMin is { } mn && dur < mn) return $"El almuerzo debe durar al menos {Duracion(mn)} (lo define la empresa).";
            if (maxMin is { } mx && dur > mx) return $"El almuerzo puede durar máximo {Duracion(mx)} (lo define la empresa).";
            return null;
        }

        /// <summary>Duración que se propone al elegir una sugerencia: el mínimo de la empresa o 1 h, sin pasar del máximo.</summary>
        public static int DuracionSugerida(int? minMin, int? maxMin)
        {
            var d = minMin ?? 60;
            return maxMin is { } mx && d > mx ? mx : d;
        }

        public static string Duracion(int min) => min % 60 == 0 ? $"{min / 60} h" : min > 60 ? $"{min / 60} h {min % 60} min" : $"{min} min";

        public static string Hora12(TimeSpan t) => DateTime.Today.Add(t).ToString("h:mm tt", new CultureInfo("es-CO")).Replace(" ", " ");

        public static string Fmt(TimeSpan t) => t.ToString(@"hh\:mm");

        public static bool Hora(string? v, out TimeSpan t) =>
            TimeSpan.TryParse(v, out t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
    }
}
