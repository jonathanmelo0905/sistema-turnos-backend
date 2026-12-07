using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Resultado de guardar una fecha: la fecha, un error o los turnos que hay que resolver antes (409)
    public class ResultadoFecha
    {
        public FechaEspecialDto? Data { get; init; }
        public string? Error { get; init; }
        public ServiceErrorType ErrorType { get; init; }
        public TurnosAfectadosDto? Conflicto { get; init; }
    }

    // Fechas especiales: cerrar un día que abre, abrir uno que cierra (también festivos) y quién trabaja.
    // Nunca se cierra una fecha (ni se saca a alguien de ella) con turnos sin resolver: 409 con la lista.
    public partial class BusinessScheduleService
    {
        private static readonly System.Globalization.CultureInfo EsCo = new("es-CO");

        public async Task<List<FechaEspecialDto>> FechasAsync(Guid businessId, DateTime desde, DateTime hasta)
        {
            var semana = await _context.BusinessSchedules.AsNoTracking().Where(b => b.BusinessId == businessId).ToDictionaryAsync(b => b.DayOfWeek);
            var filas = await _context.BusinessDateOverrides.AsNoTracking().Include(o => o.Staff)
                .Where(o => o.BusinessId == businessId && o.Date >= desde.Date && o.Date <= hasta.Date)
                .OrderBy(o => o.Date).ToListAsync();
            return filas.Select(o => ADto(o, semana.GetValueOrDefault(DiaEmpresa.DiaSemana(o.Date)))).ToList();
        }

        private static FechaEspecialDto ADto(BusinessDateOverride o, BusinessSchedule? bs) => new()
        {
            Date = o.Date,
            Open = o.Open,
            OpenTime = o.OpenTime,
            CloseTime = o.CloseTime,
            Reason = o.Reason,
            AllStaff = o.AllStaff,
            StaffIds = o.Staff.Select(s => s.UserId).ToList(),
            HolidayName = FestivosColombia.De(o.Date)?.Nombre,
            WeekdayOpen = bs is { IsOpen: true },
            WeekdayOpenTime = bs?.IsOpen == true ? bs.OpenTime : null,
            WeekdayCloseTime = bs?.IsOpen == true ? bs.CloseTime : null
        };

        /// <summary>Crea o cambia la fecha especial. Si queda igual al día normal, se borra (no hace falta guardarla).</summary>
        public async Task<ResultadoFecha> GuardarFechaAsync(Guid businessId, FechaEspecialDto dto, Guid porUsuario)
        {
            var fecha = dto.Date.Date;
            if (fecha < DateTime.Today) return Mal("No se puede cambiar una fecha pasada.");
            if (fecha > DateTime.Today.AddYears(2)) return Mal("Elige una fecha dentro de los próximos dos años.");

            string? ap = null, ci = null;
            if (dto.Open && (!string.IsNullOrWhiteSpace(dto.OpenTime) || !string.IsNullOrWhiteSpace(dto.CloseTime)))
            {
                if (!TryTime(dto.OpenTime, out var a) || !TryTime(dto.CloseTime, out var c) || a >= c)
                    return Mal("El cierre debe ser después de la apertura.");
                ap = Fmt(a); ci = Fmt(c);
            }
            var staff = dto.Open && !dto.AllStaff ? dto.StaffIds.Distinct().ToList() : new List<Guid>();
            if (dto.Open && !dto.AllStaff)
            {
                if (staff.Count == 0) return Mal("Elige al menos una persona que trabaje ese día, o marca «Todo el equipo».");
                var validos = await _context.Users.CountAsync(u => u.BusinessId == businessId && staff.Contains(u.UserId) && u.Active && u.IsWorker);
                if (validos != staff.Count) return Mal("Alguna de las personas elegidas no está activa o no atiende clientes.");
            }

            var dow = DiaEmpresa.DiaSemana(fecha);
            var bs = await _context.BusinessSchedules.AsNoTracking().FirstOrDefaultAsync(b => b.BusinessId == businessId && b.DayOfWeek == dow);
            var semanalAbre = bs is { IsOpen: true } && TryTime(bs.OpenTime, out _) && TryTime(bs.CloseTime, out _);
            if (dto.Open && !semanalAbre && ap == null)
                return Mal("Ese día normalmente no abren: indica el horario de apertura y cierre.");

            var festivo = FestivosColombia.De(fecha);
            var cierraFestivos = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstAsync();
            var nueva = new BusinessDateOverride
            {
                OverrideId = Guid.NewGuid(), BusinessId = businessId, Date = fecha, Open = dto.Open,
                OpenTime = dto.Open ? ap : null, CloseTime = dto.Open ? ci : null,
                Reason = string.IsNullOrWhiteSpace(dto.Reason) ? null : dto.Reason.Trim(),
                AllStaff = !dto.Open || dto.AllStaff,
                Staff = staff.Select(u => new BusinessDateOverrideStaff { UserId = u }).ToList()
            };
            foreach (var s in nueva.Staff) s.OverrideId = nueva.OverrideId;

            // ¿Qué turnos quedarían fuera?
            var diaNuevo = DiaEmpresa.Armar(fecha, bs, nueva, festivo?.Nombre, cierraFestivos);
            var afectados = await TurnosFueraAsync(businessId, diaNuevo);
            if (afectados.Count > 0)
                return new ResultadoFecha
                {
                    ErrorType = ServiceErrorType.Conflict,
                    Conflicto = new TurnosAfectadosDto
                    {
                        Message = (afectados.Count == 1 ? "Hay 1 turno" : $"Hay {afectados.Count} turnos") +
                                  $" el {fecha.ToString("dddd d 'de' MMMM", EsCo)} que {(afectados.Count == 1 ? "quedaría" : "quedarían")} por fuera. " +
                                  "Reprograma, pasa a otra persona o cancela con aviso cada uno, y vuelve a guardar.",
                        Appointments = afectados
                    }
                };

            var anterior = await _context.BusinessDateOverrides.Include(o => o.Staff).FirstOrDefaultAsync(o => o.BusinessId == businessId && o.Date == fecha);
            var antesStaff = anterior?.Staff.Select(s => s.UserId).ToHashSet() ?? new HashSet<Guid>();
            if (anterior != null) _context.BusinessDateOverrides.Remove(anterior);

            // Igual al día normal (sin personalizar): no se guarda
            var normalAbre = festivo != null ? semanalAbre && !cierraFestivos : semanalAbre;
            var igualAlNormal = nueva.Open == normalAbre && !nueva.Personalizado;
            if (!igualAlNormal)
            {
                if (anterior != null) await _context.SaveChangesAsync(); // el índice único (empresa, fecha) exige borrar primero
                _context.BusinessDateOverrides.Add(nueva);
            }

            // Avisos: a quien eligieron (y no estaba) y, si cierra, a todo el equipo que atiende
            var cuando = fecha.ToString("dddd d 'de' MMMM", EsCo);
            if (nueva.Open && !nueva.AllStaff)
            {
                var nuevos = staff.Where(u => !antesStaff.Contains(u)).ToList();
                if (nuevos.Count > 0)
                    await _notify.NotifyAsync(businessId, nuevos, NotificationTypes.SpecialDate, $"Trabajas el {cuando}",
                        $"Horario: {Hora12(diaNuevo.Apertura)} a {Hora12(diaNuevo.Cierre)}" + (nueva.Reason is { } r ? $" · {r}" : ""), "agenda-laboral", null, porUsuario);
            }
            else if (!nueva.Open && normalAbre)
            {
                var equipo = await _context.Users.Where(u => u.BusinessId == businessId && u.Active && u.IsWorker).Select(u => u.UserId).ToListAsync();
                await _notify.NotifyAsync(businessId, equipo, NotificationTypes.SpecialDate, $"La empresa cierra el {cuando}",
                    nueva.Reason ?? "Ese día no se atiende.", "agenda-laboral", null, porUsuario);
            }

            await _context.SaveChangesAsync();
            _logger.LogInformation("Fecha especial {Fecha} de {BusinessId}: abre={Abre}.", fecha, businessId, nueva.Open);
            return new ResultadoFecha { Data = ADto(nueva, bs) };
        }

        /// <summary>Quita la fecha especial (vuelve al día normal). También revisa los turnos.</summary>
        public async Task<ResultadoFecha> QuitarFechaAsync(Guid businessId, DateTime fecha)
        {
            fecha = fecha.Date;
            var fila = await _context.BusinessDateOverrides.Include(o => o.Staff).FirstOrDefaultAsync(o => o.BusinessId == businessId && o.Date == fecha);
            if (fila == null) return new ResultadoFecha { ErrorType = ServiceErrorType.NotFound, Error = "Esa fecha no tiene cambios." };
            var dow = DiaEmpresa.DiaSemana(fecha);
            var bs = await _context.BusinessSchedules.AsNoTracking().FirstOrDefaultAsync(b => b.BusinessId == businessId && b.DayOfWeek == dow);
            var festivo = FestivosColombia.De(fecha);
            var cierraFestivos = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstAsync();
            if (fecha >= DateTime.Today)
            {
                var afectados = await TurnosFueraAsync(businessId, DiaEmpresa.Armar(fecha, bs, null, festivo?.Nombre, cierraFestivos));
                if (afectados.Count > 0)
                    return new ResultadoFecha
                    {
                        ErrorType = ServiceErrorType.Conflict,
                        Conflicto = new TurnosAfectadosDto
                        {
                            Message = $"Volver al horario normal dejaría {afectados.Count} turno(s) por fuera. Resuélvelos primero.",
                            Appointments = afectados
                        }
                    };
            }
            _context.BusinessDateOverrides.Remove(fila);
            await _context.SaveChangesAsync();
            return new ResultadoFecha();
        }

        /// <summary>
        /// Turnos vigentes de esa fecha que quedarían por fuera de cómo atenderá la empresa: la persona no trabaja o el
        /// turno sale del horario. No cuentan los que caben en horas extra de la persona ese día.
        /// </summary>
        private async Task<List<TurnoAfectadoDto>> TurnosFueraAsync(Guid businessId, DiaEmpresa dia)
        {
            var desde = dia.Fecha;
            var hasta = desde.AddDays(1);
            var ahora = DateTime.Now;
            var turnos = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.DateTimeStart >= desde && a.DateTimeStart < hasta && a.DateTimeEnd > ahora
                    && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed
                        || a.Status == AppointmentStatus.PendingOutOfHours || a.Status == AppointmentStatus.InProgress))
                .OrderBy(a => a.DateTimeStart)
                .Select(a => new TurnoAfectadoDto
                {
                    AppointmentId = a.AppointmentId, Start = a.DateTimeStart, End = a.DateTimeEnd, Status = a.Status,
                    ClientName = a.Client.Name, ServiceName = a.Service.Name, UserId = a.UserId, UserName = a.User.Name
                }).ToListAsync();
            if (turnos.Count == 0) return turnos;
            var extras = await _context.UserScheduleExceptions.AsNoTracking()
                .Where(e => e.Date == desde && e.IsAvailable && e.User.BusinessId == businessId).ToListAsync();
            bool EnExtras(TurnoAfectadoDto t) => extras.Any(e => e.UserId == t.UserId
                && TryTime(e.StartTime, out var x) && TryTime(e.EndTime, out var y)
                && t.Start.TimeOfDay >= x && (t.End.Date > desde ? TimeSpan.FromHours(24) : t.End.TimeOfDay) <= y);
            return turnos.Where(t =>
            {
                if (EnExtras(t)) return false;
                if (!dia.Trabaja(t.UserId)) return true;
                var fin = t.End.Date > desde ? TimeSpan.FromHours(24) : t.End.TimeOfDay;
                return t.Start.TimeOfDay < dia.Apertura || fin > dia.Cierre;
            }).ToList();
        }

        public async Task<ServiceResult<AlmuerzoEquipoDto>> GuardarAlmuerzoAsync(Guid businessId, AlmuerzoEquipoDto dto)
        {
            int? min = dto.LunchMinMin is > 0 ? dto.LunchMinMin : null;
            int? max = dto.LunchMaxMin is > 0 ? dto.LunchMaxMin : null;
            if (min.HasValue && max.HasValue && min > max)
                return ServiceResult<AlmuerzoEquipoDto>.BadRequest("El mínimo del almuerzo no puede ser mayor que el máximo.");
            // Rango del almuerzo (fijo y del día): las dos horas o ninguna, y que quepa el mínimo
            var conIni = !string.IsNullOrWhiteSpace(dto.LunchWindowStart);
            var conFin = !string.IsNullOrWhiteSpace(dto.LunchWindowEnd);
            if (conIni != conFin) return ServiceResult<AlmuerzoEquipoDto>.BadRequest("Indica las dos horas del rango del almuerzo, o ninguna.");
            string? fIni = null, fFin = null;
            if (conIni)
            {
                if (!Almuerzo.Hora(dto.LunchWindowStart, out var a) || !Almuerzo.Hora(dto.LunchWindowEnd, out var z) || a >= z)
                    return ServiceResult<AlmuerzoEquipoDto>.BadRequest("Revisa el rango del almuerzo: la hora final debe ser después de la inicial.");
                if (min is { } m && (z - a).TotalMinutes < m)
                    return ServiceResult<AlmuerzoEquipoDto>.BadRequest($"En el rango del almuerzo no cabe el mínimo ({Almuerzo.Duracion(m)}).");
                fIni = Almuerzo.Fmt(a); fFin = Almuerzo.Fmt(z);
            }
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            b.LunchMinMin = min;
            b.LunchMaxMin = max;
            if (dto.FlexibleLunch is { } flex) b.FlexibleLunch = flex;
            b.LunchWindowStart = fIni;
            b.LunchWindowEnd = fFin;
            await _context.SaveChangesAsync();

            // Almuerzos fijos que quedaron fuera de las reglas nuevas: no se tocan (rigen igual); se pide ajustarlos al
            // guardar la jornada, que ya valida con estas reglas
            TimeSpan? ri = Almuerzo.Hora(fIni, out var x1) ? x1 : null;
            TimeSpan? rf = Almuerzo.Hora(fFin, out var x2) ? x2 : null;
            var fijos = await _context.UserSchedules.AsNoTracking()
                .Where(s => s.IsAvailable && s.BreakStart != null && s.User.BusinessId == businessId && s.User.Active)
                .Select(s => new { s.User.Name, s.BreakStart, s.BreakEnd }).ToListAsync();
            var fuera = fijos.Where(f => Almuerzo.Hora(f.BreakStart, out var p1) && Almuerzo.Hora(f.BreakEnd, out var p2) && p1 < p2
                    && (Almuerzo.FueraDelRango(p1, p2, ri, rf) ?? Almuerzo.FueraDeDuracion((int)(p2 - p1).TotalMinutes, min, max)) != null)
                .Select(f => f.Name).Distinct().OrderBy(n => n).ToList();

            return ServiceResult<AlmuerzoEquipoDto>.Ok(new AlmuerzoEquipoDto
            {
                LunchMinMin = min, LunchMaxMin = max, FlexibleLunch = b.FlexibleLunch, LunchWindowStart = fIni, LunchWindowEnd = fFin,
                OutsideRules = fuera
            });
        }

        private static ResultadoFecha Mal(string m) => new() { ErrorType = ServiceErrorType.BadRequest, Error = m };

        private static string Hora12(TimeSpan t) => DateTime.Today.Add(t).ToString("h:mm tt", EsCo);
    }
}
