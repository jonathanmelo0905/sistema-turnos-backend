using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public partial class BusinessScheduleService : IBusinessScheduleService
    {
        private readonly AgendaProDbContext _context;
        private readonly ILogger<BusinessScheduleService> _logger;
        private readonly INotificationService _notify;
        private readonly ISchedulesService _jornadas;

        public BusinessScheduleService(AgendaProDbContext context, ILogger<BusinessScheduleService> logger, INotificationService notify, ISchedulesService jornadas)
        {
            _context = context;
            _logger = logger;
            _notify = notify;
            _jornadas = jornadas;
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
                ClosedOnHolidays = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstAsync(),
                LunchMinMin = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.LunchMinMin).FirstAsync(),
                LunchMaxMin = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.LunchMaxMin).FirstAsync(),
                FlexibleLunch = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.FlexibleLunch).FirstAsync(),
                LunchWindowStart = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.LunchWindowStart).FirstAsync(),
                LunchWindowEnd = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.LunchWindowEnd).FirstAsync()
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

            // Festivos puntuales (solo desde hoy: los pasados quedan como estaban). Los que tienen más que abrir/cerrar
            // (quién trabaja, horario o motivo) se conservan y solo cambia si abren.
            if (dto.Holidays != null || reglaCambio)
            {
                var hoy = DateTime.Today;
                foreach (var h in dto.Holidays ?? new())
                    if (FestivosColombia.De(h.Date) == null)
                        return ServiceResult<BusinessScheduleResponseDto>.BadRequest($"El {h.Date:dd/MM/yyyy} no es festivo en Colombia.");

                var pedidos = (dto.Holidays ?? new()).Where(h => h.Date.Date >= hoy).GroupBy(h => h.Date.Date).ToDictionary(g => g.Key, g => g.Last().Open);
                var futuras = await _context.BusinessDateOverrides.Include(o => o.Staff)
                    .Where(o => o.BusinessId == businessId && o.Date >= hoy).ToListAsync();
                futuras = futuras.Where(o => FestivosColombia.De(o.Date) != null).ToList();
                var fechas = futuras.Select(o => o.Date.Date).Union(pedidos.Keys).ToList();
                var antesCierra = !reglaCambio ? business.ClosedOnHolidays : !business.ClosedOnHolidays;

                // Festivos que pasan de abiertos a cerrados: no se cierran con turnos sin resolver
                var semana = newSchedule.ToDictionary(d => d.DayOfWeek);
                var semanaAntes = existing.ToDictionary(d => d.DayOfWeek);
                var conflictos = new List<TurnoAfectadoDto>();
                foreach (var f in FestivosColombia.Entre(hoy, hoy.AddYears(1)).Select(x => x.Fecha.Date).Union(fechas).Distinct())
                {
                    var fila = futuras.FirstOrDefault(o => o.Date.Date == f);
                    var abreAntes = fila?.Open ?? !antesCierra;
                    var abreAhora = pedidos.TryGetValue(f, out var pedido) ? pedido : (fila?.Personalizado == true ? fila.Open : !business.ClosedOnHolidays);
                    if (abreAntes && !abreAhora && semanaAntes.GetValueOrDefault(DiaEmpresa.DiaSemana(f))?.IsOpen == true)
                    {
                        var dia = DiaEmpresa.Armar(f, semana.GetValueOrDefault(DiaEmpresa.DiaSemana(f)),
                            new BusinessDateOverride { Date = f, Open = false }, FestivosColombia.De(f)?.Nombre, business.ClosedOnHolidays);
                        conflictos.AddRange(await TurnosFueraAsync(businessId, dia));
                    }
                }
                if (conflictos.Count > 0)
                    return new ServiceResult<BusinessScheduleResponseDto>
                    {
                        ErrorType = ServiceErrorType.Conflict,
                        Error = $"Hay {conflictos.Count} turno(s) en festivos que quedarían cerrados. Resuélvelos (reprogramar, pasar a otra persona o cancelar con aviso) y vuelve a guardar.",
                        Data = new BusinessScheduleResponseDto { Conflicts = conflictos }
                    };

                foreach (var f in fechas)
                {
                    var fila = futuras.FirstOrDefault(o => o.Date.Date == f);
                    var abre = pedidos.TryGetValue(f, out var pedido) ? pedido : !business.ClosedOnHolidays;
                    if (fila != null && fila.Personalizado) { fila.Open = abre; continue; }
                    if (fila != null) _context.BusinessDateOverrides.Remove(fila);
                    // Solo se guardan las diferencias con la regla general
                    if (abre == business.ClosedOnHolidays)
                    {
                        if (fila != null) await _context.SaveChangesAsync(); // índice único (empresa, fecha)
                        _context.BusinessDateOverrides.Add(new BusinessDateOverride
                        {
                            OverrideId = Guid.NewGuid(),
                            BusinessId = businessId,
                            Date = f,
                            Open = abre
                        });
                    }
                }
            }

            // Las jornadas de los trabajadores no pueden quedar por fuera del nuevo horario: se llevan a su límite
            var ajustadas = await AjustarJornadasAsync(businessId, newSchedule);
            // Quien sigue el horario de la empresa queda igual a él
            ajustadas += await _jornadas.SincronizarConEmpresaAsync(null, businessId);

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
