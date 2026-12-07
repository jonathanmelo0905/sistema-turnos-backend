using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    /// <summary>
    /// Almuerzo del día en Inicio (ver Almuerzo): estado con sugerencias según la agenda y con las citas que quedaron
    /// encima, marcarlo (hoy o mañana) y quitarlo. Endpoints en SchedulesController (lunch).
    /// </summary>
    public class AlmuerzoService
    {
        private readonly AgendaProDbContext _context;
        private readonly AvailabilityService _availability;
        private readonly ILogger<AlmuerzoService> _logger;

        private const int MaxSugerencias = 4;
        private static readonly string[] Abiertos =
            { AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.PendingOutOfHours, AppointmentStatus.InProgress };

        public AlmuerzoService(AgendaProDbContext context, AvailabilityService availability, ILogger<AlmuerzoService> logger)
        {
            _context = context;
            _availability = availability;
            _logger = logger;
        }

        public static bool FechaPermitida(DateTime fecha) => fecha.Date == DateTime.Today || fecha.Date == DateTime.Today.AddDays(1);

        private record Contexto(bool Libre, int? Min, int? Max, TimeSpan? FranjaIni, TimeSpan? FranjaFin,
            (TimeSpan Inicio, TimeSpan Fin)? Jornada, (TimeSpan Inicio, TimeSpan Fin)? Fija, (TimeSpan Inicio, TimeSpan Fin)? Efectivo,
            UserSchedule? Semanal);

        private async Task<Contexto> ContextoAsync(Guid userId, Guid businessId, DateTime fecha)
        {
            var b = await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                .Select(x => new { x.FlexibleLunch, x.LunchMinMin, x.LunchMaxMin, x.LunchWindowStart, x.LunchWindowEnd }).FirstAsync();
            var sigue = await _context.Users.AsNoTracking().Where(x => x.UserId == userId).Select(x => x.FollowsBusinessSchedule).FirstAsync();
            TimeSpan? fi = Almuerzo.Hora(b.LunchWindowStart, out var a) ? a : null;
            TimeSpan? ff = Almuerzo.Hora(b.LunchWindowEnd, out var z) ? z : null;
            var dia = await DiaEmpresa.DeAsync(_context, businessId, fecha);
            var dow = DiaEmpresa.DiaSemana(fecha);
            var h = await _context.UserSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.DayOfWeek == dow);
            var delDia = (await Almuerzo.DelDiaAsync(_context, new[] { userId }, fecha)).TryGetValue(userId, out var m) ? m : ((TimeSpan, TimeSpan)?)null;
            // La jornada sin almuerzo (es justo lo que se elige) y el almuerzo que rige ese día (recortado a la jornada)
            var j = dia.Jornada(userId, sigue, Almuerzo.SinAlmuerzo(h));
            var e = dia.Jornada(userId, sigue, Almuerzo.Aplicar(h, delDia));
            (TimeSpan, TimeSpan)? efectivo = e is { PausaInicio: { } p1, PausaFin: { } p2 } ? (p1, p2) : null;
            return new Contexto(b.FlexibleLunch, b.LunchMinMin, b.LunchMaxMin, fi, ff,
                j is { } x ? (x.Inicio, x.Fin) : null, Almuerzo.Fija(h), efectivo, h);
        }

        public async Task<AlmuerzoDiaDto> EstadoAsync(Guid userId, Guid businessId, DateTime fecha)
        {
            fecha = fecha.Date;
            var c = await ContextoAsync(userId, businessId, fecha);
            var actual = await _context.UserDayBreaks.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId && x.Date == fecha);
            var encima = c.Efectivo is { } ef ? await ChoquesAsync(userId, fecha, ef.Inicio, ef.Fin) : new();
            var dur = Almuerzo.DuracionSugerida(c.Min, c.Max);
            var r = new AlmuerzoDiaDto
            {
                Date = fecha,
                FreeMode = c.Libre,
                // Con una marca del día ya puesta (solo se guarda si se podía) también se puede ajustar o quitar
                CanChange = Almuerzo.PuedeMarcar(c.Libre, c.Semanal, encima.Count > 0) || actual != null,
                Works = c.Jornada != null,
                JornadaStart = c.Jornada is { } j ? Almuerzo.Fmt(j.Inicio) : null,
                JornadaEnd = c.Jornada is { } j2 ? Almuerzo.Fmt(j2.Fin) : null,
                WindowStart = c.FranjaIni is { } fi ? Almuerzo.Fmt(fi) : null,
                WindowEnd = c.FranjaFin is { } ff ? Almuerzo.Fmt(ff) : null,
                MinMin = c.Min,
                MaxMin = c.Max,
                SuggestedMin = dur,
                FixedStart = c.Fija is { } f1 ? Almuerzo.Fmt(f1.Inicio) : null,
                FixedEnd = c.Fija is { } f2 ? Almuerzo.Fmt(f2.Fin) : null,
                Start = actual?.BreakStart,
                End = actual?.BreakEnd,
                Overlaps = encima
            };
            if (!r.CanChange || c.Jornada is not { } jor) return r;

            // Sugerencias: huecos libres de su agenda (sin turnos, ausencias ni lo ya pasado) dentro del rango de la
            // empresa (o desde las 11:00) y de la jornada; uno por hueco, en la hora exacta en que queda libre
            var disp = await _availability.GetAvailableSlotsAsync(userId, null, fecha, fecha, publico: false);
            var libres = disp.Data?.Days.FirstOrDefault()?.Slots.Select(s => (s.Start.TimeOfDay, Fin: s.End.Date > fecha ? TimeSpan.FromDays(1) : s.End.TimeOfDay)).ToList() ?? new();
            // El almuerzo que rige se cuenta como libre (se puede mover dentro del mismo hueco), salvo lo que ocupan
            // las citas que quedaron encima
            if (c.Efectivo is { } act)
            {
                var propio = new List<(TimeSpan, TimeSpan)> { (act.Inicio, act.Fin) };
                foreach (var t in encima)
                    propio = Restar(propio, t.Start.TimeOfDay, t.End.Date > fecha ? TimeSpan.FromDays(1) : t.End.TimeOfDay);
                libres = Unir(libres.Concat(propio));
            }
            var (desde, hasta) = Almuerzo.VentanaSugerencias(jor.Inicio, jor.Fin, c.FranjaIni, c.FranjaFin);
            foreach (var (ini, fin) in libres.OrderBy(l => l.Item1))
            {
                var a = ini > desde ? ini : desde;
                var z = fin < hasta ? fin : hasta;
                a = TimeSpan.FromMinutes(Math.Ceiling(a.TotalMinutes / 5) * 5);
                if (a + TimeSpan.FromMinutes(dur) > z) continue;
                r.Suggestions.Add(new AlmuerzoSugerenciaDto
                {
                    Start = Almuerzo.Fmt(a), End = Almuerzo.Fmt(a + TimeSpan.FromMinutes(dur)), FreeUntil = Almuerzo.Fmt(z)
                });
                if (r.Suggestions.Count == MaxSugerencias) break;
            }
            return r;
        }

        private static List<(TimeSpan, TimeSpan)> Unir(IEnumerable<(TimeSpan Ini, TimeSpan Fin)> lista)
        {
            var r = new List<(TimeSpan Ini, TimeSpan Fin)>();
            foreach (var x in lista.OrderBy(x => x.Ini))
            {
                if (r.Count > 0 && x.Ini <= r[^1].Fin) r[^1] = (r[^1].Ini, x.Fin > r[^1].Fin ? x.Fin : r[^1].Fin);
                else r.Add(x);
            }
            return r.Select(x => (x.Ini, x.Fin)).ToList();
        }

        private static List<(TimeSpan, TimeSpan)> Restar(List<(TimeSpan Ini, TimeSpan Fin)> lista, TimeSpan a, TimeSpan b)
        {
            var r = new List<(TimeSpan, TimeSpan)>();
            foreach (var (ini, fin) in lista)
            {
                if (b <= ini || a >= fin) { r.Add((ini, fin)); continue; }
                if (a > ini) r.Add((ini, a));
                if (b < fin) r.Add((b, fin));
            }
            return r;
        }

        /// <summary>Turnos abiertos de la persona que chocan con ese almuerzo (409 TurnosPorResolver).</summary>
        public Task<List<TurnoAfectadoDto>> ChoquesAsync(Guid userId, DateTime fecha, TimeSpan ini, TimeSpan fin)
        {
            var desde = fecha.Date + ini;
            var hasta = fecha.Date + fin;
            return _context.Appointments.AsNoTracking()
                .Where(a => a.UserId == userId && a.DateTimeStart < hasta && a.DateTimeEnd > desde && Abiertos.Contains(a.Status))
                .OrderBy(a => a.DateTimeStart)
                .Select(a => new TurnoAfectadoDto
                {
                    AppointmentId = a.AppointmentId, Start = a.DateTimeStart, End = a.DateTimeEnd, Status = a.Status,
                    ClientName = a.Client.Name, ServiceName = a.Service.Name, UserId = a.UserId, UserName = a.User.Name
                }).ToListAsync();
        }

        /// <summary>Marca (o cambia) el almuerzo de ese día. Los choques con turnos se revisan antes (ChoquesAsync).</summary>
        public async Task<ServiceResult<AlmuerzoDiaDto>> GuardarAsync(Guid userId, Guid businessId, GuardarAlmuerzoDiaDto dto, Guid porUsuario)
        {
            var fecha = dto.Date.Date;
            if (!FechaPermitida(fecha)) return ServiceResult<AlmuerzoDiaDto>.BadRequest("El almuerzo se marca para hoy o para mañana.");
            if (!Almuerzo.Hora(dto.Start, out var ini) || !Almuerzo.Hora(dto.End, out var fin))
                return ServiceResult<AlmuerzoDiaDto>.BadRequest("Revisa las horas del almuerzo.");
            var c = await ContextoAsync(userId, businessId, fecha);
            if (c.Jornada is not { } jor) return ServiceResult<AlmuerzoDiaDto>.BadRequest("Ese día no tiene jornada: no hay almuerzo que marcar.");
            var encima = c.Efectivo is { } ef && (await ChoquesAsync(userId, fecha, ef.Inicio, ef.Fin)).Count > 0;
            var marcado = await _context.UserDayBreaks.AnyAsync(x => x.UserId == userId && x.Date == fecha);
            if (!Almuerzo.PuedeMarcar(c.Libre, c.Semanal, encima) && !marcado)
                return ServiceResult<AlmuerzoDiaDto>.BadRequest("La empresa pide almorzar a la hora fija de tu jornada: ese día no se cambia en Inicio.");
            if (Almuerzo.Validar(ini, fin, jor.Inicio, jor.Fin, c.Min, c.Max, c.FranjaIni, c.FranjaFin) is { } error)
                return ServiceResult<AlmuerzoDiaDto>.BadRequest(error);

            var fila = await _context.UserDayBreaks.FirstOrDefaultAsync(x => x.UserId == userId && x.Date == fecha);
            if (fila == null)
            {
                fila = new UserDayBreak { DayBreakId = Guid.NewGuid(), BusinessId = businessId, UserId = userId, Date = fecha };
                _context.UserDayBreaks.Add(fila);
            }
            fila.BreakStart = Almuerzo.Fmt(ini);
            fila.BreakEnd = Almuerzo.Fmt(fin);
            fila.SetByUserId = porUsuario;
            fila.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Almuerzo de {UserId} el {Fecha:yyyy-MM-dd}: {Ini}–{Fin}.", userId, fecha, fila.BreakStart, fila.BreakEnd);
            return ServiceResult<AlmuerzoDiaDto>.Ok(await EstadoAsync(userId, businessId, fecha));
        }

        /// <summary>Quita la marca del día: vuelve a regir el almuerzo fijo (o ninguno).</summary>
        public async Task<AlmuerzoDiaDto> QuitarAsync(Guid userId, Guid businessId, DateTime fecha)
        {
            fecha = fecha.Date;
            var filas = await _context.UserDayBreaks.Where(x => x.UserId == userId && x.Date == fecha).ToListAsync();
            if (filas.Count > 0)
            {
                _context.UserDayBreaks.RemoveRange(filas);
                await _context.SaveChangesAsync();
            }
            return await EstadoAsync(userId, businessId, fecha);
        }

        /// <summary>
        /// Almuerzo que rige ese día (recortado a la jornada), o null. Para advertir al agendar encima desde el panel.
        /// </summary>
        public async Task<(TimeSpan Inicio, TimeSpan Fin)?> EfectivoAsync(Guid userId, Guid businessId, DateTime fecha) =>
            (await ContextoAsync(userId, businessId, fecha.Date)).Efectivo;
    }
}
