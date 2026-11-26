using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    /// <summary>
    /// Almuerzo variable de cada día (ver AlmuerzoVariable): estado con sugerencias según la agenda, marcarlo (hoy o
    /// mañana), quitarlo y elegir entre almuerzo fijo o variable. Endpoints en SchedulesController (lunch, lunch-mode).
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

        private record Contexto(bool Permite, bool Flexible, int? Min, int? Max, TimeSpan? FranjaIni, TimeSpan? FranjaFin,
            (TimeSpan Inicio, TimeSpan Fin)? Jornada);

        private async Task<Contexto> ContextoAsync(Guid userId, Guid businessId, DateTime fecha)
        {
            var b = await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                .Select(x => new { x.FlexibleLunch, x.LunchMinMin, x.LunchMaxMin, x.LunchWindowStart, x.LunchWindowEnd }).FirstAsync();
            var u = await _context.Users.AsNoTracking().Where(x => x.UserId == userId)
                .Select(x => new { x.FlexibleLunch, x.FollowsBusinessSchedule }).FirstAsync();
            TimeSpan? fi = AlmuerzoVariable.Hora(b.LunchWindowStart, out var a) ? a : null;
            TimeSpan? ff = AlmuerzoVariable.Hora(b.LunchWindowEnd, out var z) ? z : null;
            var dia = await DiaEmpresa.DeAsync(_context, businessId, fecha);
            var dow = DiaEmpresa.DiaSemana(fecha);
            var h = await _context.UserSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.DayOfWeek == dow);
            // La jornada sin pausa (el almuerzo del día es justo lo que se elige)
            var j = dia.Jornada(userId, u.FollowsBusinessSchedule, AlmuerzoVariable.Aplicar(h, true, null));
            // Variable ese día: la eligió o no tiene pausa fija (por defecto, si la empresa lo permite)
            return new Contexto(b.FlexibleLunch, AlmuerzoVariable.EsVariable(b.FlexibleLunch, u.FlexibleLunch, h), b.LunchMinMin, b.LunchMaxMin, fi, ff,
                j is { } x ? (x.Inicio, x.Fin) : null);
        }

        public async Task<AlmuerzoDiaDto> EstadoAsync(Guid userId, Guid businessId, DateTime fecha)
        {
            fecha = fecha.Date;
            var c = await ContextoAsync(userId, businessId, fecha);
            var actual = await _context.UserDayBreaks.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId && x.Date == fecha);
            var dur = AlmuerzoVariable.DuracionSugerida(c.Min, c.Max);
            var r = new AlmuerzoDiaDto
            {
                Date = fecha,
                Available = c.Permite,
                Flexible = c.Flexible,
                Works = c.Jornada != null,
                JornadaStart = c.Jornada is { } j ? AlmuerzoVariable.Fmt(j.Inicio) : null,
                JornadaEnd = c.Jornada is { } j2 ? AlmuerzoVariable.Fmt(j2.Fin) : null,
                WindowStart = c.FranjaIni is { } fi ? AlmuerzoVariable.Fmt(fi) : null,
                WindowEnd = c.FranjaFin is { } ff ? AlmuerzoVariable.Fmt(ff) : null,
                MinMin = c.Min,
                MaxMin = c.Max,
                SuggestedMin = dur,
                Start = actual?.BreakStart,
                End = actual?.BreakEnd
            };
            if (!r.Flexible || c.Jornada is not { } jor) return r;

            // Sugerencias: huecos libres de su agenda (sin turnos, ausencias ni lo ya pasado) dentro de la franja o de
            // la jornada donde cabe el almuerzo; uno por hueco, en la hora exacta en que queda libre
            var disp = await _availability.GetAvailableSlotsAsync(userId, null, fecha, fecha, publico: false);
            var libres = disp.Data?.Days.FirstOrDefault()?.Slots.Select(s => (s.Start.TimeOfDay, Fin: s.End.Date > fecha ? TimeSpan.FromDays(1) : s.End.TimeOfDay)).ToList() ?? new();
            // El almuerzo ya marcado se cuenta como libre (se puede mover dentro del mismo hueco)
            if (actual != null && AlmuerzoVariable.Hora(actual.BreakStart, out var aIni) && AlmuerzoVariable.Hora(actual.BreakEnd, out var aFin))
                libres = Unir(libres.Append((aIni, aFin)));
            var desde = c.FranjaIni is { } f1 && f1 > jor.Inicio ? f1 : jor.Inicio;
            var hasta = c.FranjaFin is { } f2 && f2 < jor.Fin ? f2 : jor.Fin;
            foreach (var (ini, fin) in libres.OrderBy(l => l.Item1))
            {
                var a = ini > desde ? ini : desde;
                var z = fin < hasta ? fin : hasta;
                a = TimeSpan.FromMinutes(Math.Ceiling(a.TotalMinutes / 5) * 5);
                if (a + TimeSpan.FromMinutes(dur) > z) continue;
                r.Suggestions.Add(new AlmuerzoSugerenciaDto
                {
                    Start = AlmuerzoVariable.Fmt(a), End = AlmuerzoVariable.Fmt(a + TimeSpan.FromMinutes(dur)), FreeUntil = AlmuerzoVariable.Fmt(z)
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
            if (!AlmuerzoVariable.Hora(dto.Start, out var ini) || !AlmuerzoVariable.Hora(dto.End, out var fin))
                return ServiceResult<AlmuerzoDiaDto>.BadRequest("Revisa las horas del almuerzo.");
            var c = await ContextoAsync(userId, businessId, fecha);
            if (!c.Permite) return ServiceResult<AlmuerzoDiaDto>.BadRequest("La empresa no tiene activo el almuerzo variable.");
            if (!c.Flexible) return ServiceResult<AlmuerzoDiaDto>.BadRequest("Ese día tiene almuerzo fijo: se cambia en Mi agenda.");
            if (c.Jornada is not { } jor) return ServiceResult<AlmuerzoDiaDto>.BadRequest("Ese día no tiene jornada: no hay almuerzo que marcar.");
            if (AlmuerzoVariable.Validar(ini, fin, jor.Inicio, jor.Fin, c.Min, c.Max, c.FranjaIni, c.FranjaFin) is { } error)
                return ServiceResult<AlmuerzoDiaDto>.BadRequest(error);

            var fila = await _context.UserDayBreaks.FirstOrDefaultAsync(x => x.UserId == userId && x.Date == fecha);
            if (fila == null)
            {
                fila = new UserDayBreak { DayBreakId = Guid.NewGuid(), BusinessId = businessId, UserId = userId, Date = fecha };
                _context.UserDayBreaks.Add(fila);
            }
            fila.BreakStart = AlmuerzoVariable.Fmt(ini);
            fila.BreakEnd = AlmuerzoVariable.Fmt(fin);
            fila.SetByUserId = porUsuario;
            fila.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Almuerzo de {UserId} el {Fecha:yyyy-MM-dd}: {Ini}–{Fin}.", userId, fecha, fila.BreakStart, fila.BreakEnd);
            return ServiceResult<AlmuerzoDiaDto>.Ok(await EstadoAsync(userId, businessId, fecha));
        }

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
        /// Almuerzo fijo o variable. Al pasar a variable, la semana queda sin pausa (cada día se marca en Inicio); al
        /// volver a fijo, la pausa se elige en Mi agenda. No requiere aprobación (es solo el almuerzo).
        /// </summary>
        public async Task<ServiceResult<bool>> ModoAsync(Guid userId, Guid businessId, bool flexible)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.BusinessId == businessId);
            if (user == null) return ServiceResult.NotFound("No se encontró la persona.");
            if (flexible && !await _context.Businesses.AnyAsync(b => b.BusinessId == businessId && b.FlexibleLunch))
                return ServiceResult.BadRequest("La empresa no tiene activo el almuerzo variable.");
            user.FlexibleLunch = flexible;
            if (flexible)
                foreach (var s in await _context.UserSchedules.Where(s => s.UserId == userId).ToListAsync())
                    s.BreakStart = s.BreakEnd = null;
            await _context.SaveChangesAsync();
            return ServiceResult.Ok();
        }
    }
}
