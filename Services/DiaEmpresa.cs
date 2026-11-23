using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    /// <summary>
    /// Cómo atiende la empresa una fecha: horario semanal, festivos (regla general) y fechas especiales
    /// (BusinessDateOverride: cerrar un día, abrir uno cerrado, quién trabaja). Única fuente para la disponibilidad,
    /// la agenda del panel, las horas extra y la web.
    /// </summary>
    public sealed class DiaEmpresa
    {
        public DateTime Fecha { get; init; }
        public bool Abre { get; init; }
        public TimeSpan Apertura { get; init; }
        public TimeSpan Cierre { get; init; }
        // Por qué no abre (para la agenda): "Festivo: …", el motivo de la fecha especial o "La empresa no atiende"
        public string? Etiqueta { get; init; }
        // null = trabaja todo el equipo; si no, solo estas personas
        public HashSet<Guid>? Solo { get; init; }
        // Ese día de la semana normalmente no abre (se abrió como fecha especial)
        public bool DiaNormalCerrado { get; init; }
        public string? Festivo { get; init; }
        public BusinessDateOverride? Especial { get; init; }

        public bool Trabaja(Guid userId) => Abre && (Solo == null || Solo.Contains(userId));
        public bool Elegido(Guid userId) => Solo != null && Solo.Contains(userId);

        public static byte DiaSemana(DateTime d) => (byte)(d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek);

        public static async Task<DiaEmpresa> DeAsync(AgendaProDbContext context, Guid businessId, DateTime fecha)
        {
            fecha = fecha.Date;
            var dow = DiaSemana(fecha);
            var bs = await context.BusinessSchedules.AsNoTracking()
                .FirstOrDefaultAsync(x => x.BusinessId == businessId && x.DayOfWeek == dow);
            var especial = await context.BusinessDateOverrides.AsNoTracking().Include(o => o.Staff)
                .FirstOrDefaultAsync(o => o.BusinessId == businessId && o.Date == fecha);
            var festivo = FestivosColombia.De(fecha);
            var cierraFestivos = festivo != null && await context.Businesses.AsNoTracking()
                .Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstOrDefaultAsync();
            return Armar(fecha, bs, especial, festivo?.Nombre, cierraFestivos);
        }

        /// <summary>Puro (sin base): la regla completa, para usarla también en lote y en pruebas.</summary>
        public static DiaEmpresa Armar(DateTime fecha, BusinessSchedule? bs, BusinessDateOverride? especial, string? festivo, bool cierraFestivos)
        {
            TimeSpan ap = default, ci = default;
            var semanalAbre = bs != null && bs.IsOpen && Hora(bs.OpenTime, out ap) && Hora(bs.CloseTime, out ci) && ap < ci;

            var abre = especial != null ? especial.Open : festivo != null ? semanalAbre && !cierraFestivos : semanalAbre;
            if (abre && especial != null && Hora(especial.OpenTime, out var ea) && Hora(especial.CloseTime, out var ec) && ea < ec)
            {
                ap = ea; ci = ec;
            }
            else if (abre && !semanalAbre)
            {
                abre = false; // abierta sin horario propio un día que no tiene horario semanal: no hay con qué abrir
            }

            string? etiqueta = null;
            if (!abre)
                etiqueta = festivo != null ? $"Festivo: {festivo}"
                    : especial != null ? (string.IsNullOrWhiteSpace(especial.Reason) ? "Cerrado este día" : $"Cerrado: {especial.Reason}")
                    : "La empresa no atiende";

            return new DiaEmpresa
            {
                Fecha = fecha.Date,
                Abre = abre,
                Apertura = abre ? ap : TimeSpan.Zero,
                Cierre = abre ? ci : TimeSpan.Zero,
                Etiqueta = etiqueta,
                Solo = abre && especial is { AllStaff: false } ? especial.Staff.Select(s => s.UserId).ToHashSet() : null,
                DiaNormalCerrado = !semanalAbre,
                Festivo = festivo,
                Especial = especial
            };
        }

        /// <summary>
        /// Jornada regular de una persona ese día (sin horas extra ni ausencias), o null si no trabaja.
        /// - Sigue el horario de la empresa: todo el horario del día, con su almuerzo.
        /// - Horario propio: su jornada aprobada recortada al horario del día. Si ese día de la semana normalmente no
        ///   abre, o la eligieron para esta fecha y ese día está libre, trabaja el horario completo de la fecha.
        /// </summary>
        public (TimeSpan Inicio, TimeSpan Fin, TimeSpan? PausaInicio, TimeSpan? PausaFin)? Jornada(Guid userId, bool sigueEmpresa, UserSchedule? h)
        {
            if (!Trabaja(userId)) return null;
            TimeSpan ini, fin;
            if (sigueEmpresa)
            {
                ini = Apertura; fin = Cierre;
            }
            else if (h != null && h.IsAvailable && Hora(h.StartTime, out var hi) && Hora(h.EndTime, out var hf) && hi < hf
                     && (hi > Apertura ? hi : Apertura) < (hf < Cierre ? hf : Cierre))
            {
                ini = hi > Apertura ? hi : Apertura;
                fin = hf < Cierre ? hf : Cierre;
            }
            else if (DiaNormalCerrado || Elegido(userId))
            {
                ini = Apertura; fin = Cierre;
            }
            else return null;

            TimeSpan? p1 = null, p2 = null;
            if (h != null && Hora(h.BreakStart, out var b1) && Hora(h.BreakEnd, out var b2) && b1 < b2)
            {
                var a = b1 > ini ? b1 : ini;
                var b = b2 < fin ? b2 : fin;
                if (a < b) { p1 = a; p2 = b; }
            }
            return (ini, fin, p1, p2);
        }

        /// <summary>Hora en que la persona finalizó ese día (null = no lo finalizó o lo deshizo).</summary>
        public static async Task<TimeSpan?> FinalizadoAsync(AgendaProDbContext context, Guid userId, DateTime fecha)
        {
            var dia = fecha.Date;
            var fin = await context.UserDayEnds.AsNoTracking()
                .Where(d => d.UserId == userId && d.Date == dia && d.UndoneAt == null)
                .OrderByDescending(d => d.CreatedAt).Select(d => (DateTime?)d.EndedAt).FirstOrDefaultAsync();
            return fin?.TimeOfDay;
        }

        private static bool Hora(string? v, out TimeSpan t) =>
            TimeSpan.TryParse(v, out t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);
    }
}
