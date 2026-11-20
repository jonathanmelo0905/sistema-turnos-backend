using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class BusinessScheduleService : IBusinessScheduleService
    {
        private readonly AgendaProDbContext _context;
        private readonly ILogger<BusinessScheduleService> _logger;

        public BusinessScheduleService(AgendaProDbContext context, ILogger<BusinessScheduleService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<ServiceResult<BusinessScheduleResponseDto>> GetScheduleAsync(Guid businessId)
        {
            var businessExists = await _context.Businesses.AnyAsync(b => b.BusinessId == businessId);
            if (!businessExists)
                return ServiceResult<BusinessScheduleResponseDto>.NotFound("El negocio especificado no existe.");

            var days = await _context.BusinessSchedules
                .Where(bs => bs.BusinessId == businessId)
                .OrderBy(bs => bs.DayOfWeek)
                .Select(bs => new BusinessScheduleDayDto
                {
                    DayOfWeek = bs.DayOfWeek,
                    IsOpen = bs.IsOpen,
                    OpenTime = bs.OpenTime,
                    CloseTime = bs.CloseTime
                })
                .ToListAsync();

            return ServiceResult<BusinessScheduleResponseDto>.Ok(new BusinessScheduleResponseDto
            {
                BusinessId = businessId,
                Days = days,
                ClosedOnHolidays = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstAsync()
            });
        }

        public async Task<ServiceResult<BusinessScheduleResponseDto>> UpdateScheduleAsync(Guid businessId, BusinessScheduleUpdateDto dto)
        {
            var businessExists = await _context.Businesses.AnyAsync(b => b.BusinessId == businessId);
            if (!businessExists)
                return ServiceResult<BusinessScheduleResponseDto>.NotFound("El negocio especificado no existe.");

            var daysOfWeek = dto.Days.Select(d => d.DayOfWeek).ToList();
            if (daysOfWeek.Distinct().Count() != 7 || !Enumerable.Range(1, 7).All(d => daysOfWeek.Contains((byte)d)))
                return ServiceResult<BusinessScheduleResponseDto>.BadRequest("El horario debe incluir exactamente los 7 días de la semana (1 a 7), sin duplicados.");

            foreach (var day in dto.Days)
            {
                if (day.IsOpen && (string.IsNullOrWhiteSpace(day.OpenTime) || string.IsNullOrWhiteSpace(day.CloseTime)))
                    return ServiceResult<BusinessScheduleResponseDto>.BadRequest($"El día {day.DayOfWeek} está marcado como abierto pero falta OpenTime o CloseTime.");
            }

            var existing = await _context.BusinessSchedules
                .Where(bs => bs.BusinessId == businessId)
                .ToListAsync();

            _context.BusinessSchedules.RemoveRange(existing);

            var newSchedule = dto.Days.Select(d => new BusinessSchedule
            {
                ScheduleId = Guid.NewGuid(),
                BusinessId = businessId,
                DayOfWeek = d.DayOfWeek,
                IsOpen = d.IsOpen,
                OpenTime = d.IsOpen ? d.OpenTime : null,
                CloseTime = d.IsOpen ? d.CloseTime : null
            }).ToList();

            _context.BusinessSchedules.AddRange(newSchedule);

            var business = await _context.Businesses.FirstAsync(b => b.BusinessId == businessId);
            var reglaCambio = dto.ClosedOnHolidays.HasValue && dto.ClosedOnHolidays.Value != business.ClosedOnHolidays;
            if (dto.ClosedOnHolidays.HasValue) business.ClosedOnHolidays = dto.ClosedOnHolidays.Value;

            // Festivos puntuales (solo desde hoy: los pasados quedan como estaban)
            if (dto.Holidays != null || reglaCambio)
            {
                var hoy = DateTime.Today;
                foreach (var h in dto.Holidays ?? new())
                    if (FestivosColombia.De(h.Date) == null)
                        return ServiceResult<BusinessScheduleResponseDto>.BadRequest($"El {h.Date:dd/MM/yyyy} no es festivo en Colombia.");

                var futuras = await _context.BusinessHolidayOverrides
                    .Where(o => o.BusinessId == businessId && o.Date >= hoy).ToListAsync();
                _context.BusinessHolidayOverrides.RemoveRange(futuras);
                // Solo se guardan las diferencias con la regla general
                foreach (var h in (dto.Holidays ?? new()).Where(h => h.Date.Date >= hoy && h.Open == business.ClosedOnHolidays)
                             .GroupBy(h => h.Date.Date).Select(g => g.Last()))
                    _context.BusinessHolidayOverrides.Add(new BusinessHolidayOverride
                    {
                        OverrideId = Guid.NewGuid(),
                        BusinessId = businessId,
                        Date = h.Date.Date,
                        Open = h.Open
                    });
            }

            // Las jornadas de los trabajadores no pueden quedar por fuera del nuevo horario: se llevan a su límite
            var ajustadas = await AjustarJornadasAsync(businessId, newSchedule);

            await _context.SaveChangesAsync();

            _logger.LogInformation("Horario semanal del negocio {BusinessId} actualizado; {Ajustadas} jornada(s) de trabajadores ajustada(s).", businessId, ajustadas);

            return ServiceResult<BusinessScheduleResponseDto>.Ok(new BusinessScheduleResponseDto
            {
                BusinessId = businessId,
                Days = newSchedule
                    .OrderBy(d => d.DayOfWeek)
                    .Select(d => new BusinessScheduleDayDto
                    {
                        DayOfWeek = d.DayOfWeek,
                        IsOpen = d.IsOpen,
                        OpenTime = d.OpenTime,
                        CloseTime = d.CloseTime
                    }).ToList(),
                ClosedOnHolidays = business.ClosedOnHolidays,
                AdjustedSchedules = ajustadas
            });
        }

        // ---- Ajuste de las jornadas al horario de la empresa ----
        // Mismas reglas que el editor de la jornada en el panel (jornada-semanal.component.ts):
        // - Día que la empresa no atiende: el trabajador queda libre ese día.
        // - Entrada y salida se llevan al mínimo o al máximo de la empresa; si la jornada queda vacía
        //   (p. ej. 6 a 9 pm con cierre a las 5) toma el horario completo de la empresa.
        // - La pausa queda estrictamente dentro de la jornada (regla de SchedulesService.ValidarDia), corrida sin
        //   cambiar su duración; si ya no cabe, se quita.
        // Devuelve cuántos días de trabajadores cambiaron (se guardan con el SaveChanges de quien llama).
        private async Task<int> AjustarJornadasAsync(Guid businessId, List<BusinessSchedule> horario)
        {
            var empresa = horario.ToDictionary(h => h.DayOfWeek);
            var jornadas = await _context.UserSchedules
                .Where(s => s.IsAvailable && s.User.BusinessId == businessId)
                .ToListAsync();

            var ajustadas = 0;
            foreach (var s in jornadas)
                if (AjustarDia(s, empresa.GetValueOrDefault(s.DayOfWeek))) ajustadas++;
            return ajustadas;
        }

        private static bool AjustarDia(UserSchedule s, BusinessSchedule? b)
        {
            var antes = (s.IsAvailable, s.StartTime, s.EndTime, s.BreakStart, s.BreakEnd);

            if (b == null || !b.IsOpen || !TryTime(b.OpenTime, out var abre) || !TryTime(b.CloseTime, out var cierra) || abre >= cierra)
            {
                s.IsAvailable = false;
                s.StartTime = s.EndTime = s.BreakStart = s.BreakEnd = null;
                return true;
            }

            var ini = TryTime(s.StartTime, out var e) ? Limitar(e, abre, cierra) : abre;
            var fin = TryTime(s.EndTime, out var sa) ? Limitar(sa, abre, cierra) : cierra;
            if (ini >= fin) { ini = abre; fin = cierra; }
            s.StartTime = Fmt(ini);
            s.EndTime = Fmt(fin);

            if (TryTime(s.BreakStart, out var p1) && TryTime(s.BreakEnd, out var p2) && p1 < p2)
            {
                if (p1 <= ini || p2 >= fin)
                {
                    var quince = TimeSpan.FromMinutes(15);
                    var desde = ini + quince;
                    var hasta = fin - quince;
                    if (desde >= hasta)
                    {
                        s.BreakStart = s.BreakEnd = null;
                    }
                    else
                    {
                        var dur = p2 - p1;
                        if (dur > hasta - desde) dur = hasta - desde;
                        var nuevoInicio = Limitar(p1, desde, hasta - dur);
                        s.BreakStart = Fmt(nuevoInicio);
                        s.BreakEnd = Fmt(nuevoInicio + dur);
                    }
                }
                else
                {
                    s.BreakStart = Fmt(p1);
                    s.BreakEnd = Fmt(p2);
                }
            }
            else
            {
                // Pausa incompleta o al revés: no es válida para la API, se quita
                s.BreakStart = s.BreakEnd = null;
            }

            return antes != (s.IsAvailable, s.StartTime, s.EndTime, s.BreakStart, s.BreakEnd);
        }

        private static TimeSpan Limitar(TimeSpan v, TimeSpan min, TimeSpan max) => v < min ? min : v > max ? max : v;

        private static bool TryTime(string? value, out TimeSpan time) =>
            TimeSpan.TryParse(value, out time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);

        private static string Fmt(TimeSpan t) => t.ToString(@"hh\:mm");
    }
}
