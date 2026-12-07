using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public partial class SchedulesService : ISchedulesService
    {
        private static readonly string[] Dias = { "", "lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo" };

        private readonly AgendaProDbContext _context;
        private readonly ILogger<SchedulesService> _logger;
        private readonly INotificationService _notify;

        public SchedulesService(AgendaProDbContext context, ILogger<SchedulesService> logger, INotificationService notify)
        {
            _context = context;
            _logger = logger;
            _notify = notify;
        }

        public async Task<List<UserScheduleResponseDto>> GetWeeklyScheduleAsync(Guid userId)
        {
            return await _context.UserSchedules
                .Where(s => s.UserId == userId)
                .OrderBy(s => s.DayOfWeek)
                .Select(s => new UserScheduleResponseDto
                {
                    ScheduleId = s.ScheduleId,
                    UserId = s.UserId,
                    DayOfWeek = s.DayOfWeek,
                    IsAvailable = s.IsAvailable,
                    StartTime = s.StartTime,
                    EndTime = s.EndTime,
                    BreakStart = s.BreakStart,
                    BreakEnd = s.BreakEnd
                })
                .ToListAsync();
        }

        // Un día trabajado: jornada válida, dentro del horario de la empresa y con la pausa dentro. null = sin errores.
        private static string? ValidarDia(ScheduleDayDto d, IReadOnlyDictionary<byte, BusinessSchedule> empresa, ReglasAlmuerzo? almuerzo = null)
        {
            var dia = Dias[d.DayOfWeek];
            if (!TryTime(d.StartTime, out var ini) || !TryTime(d.EndTime, out var fin) || ini >= fin)
                return $"El {dia}: la salida debe ser después de la entrada.";

            if (!empresa.TryGetValue(d.DayOfWeek, out var b) || !b.IsOpen
                || !TryTime(b.OpenTime, out var abre) || !TryTime(b.CloseTime, out var cierra))
                return $"El {dia} la empresa no atiende; desactiva ese día.";

            if (ini < abre || fin > cierra)
                return $"El {dia} tu jornada debe estar dentro del horario de la empresa ({Fmt(abre)}–{Fmt(cierra)}).";

            var tieneInicioPausa = !string.IsNullOrWhiteSpace(d.BreakStart);
            var tieneFinPausa = !string.IsNullOrWhiteSpace(d.BreakEnd);
            if (tieneInicioPausa != tieneFinPausa)
                return $"El {dia}: indica inicio y fin de la pausa, o ninguno.";

            if (tieneInicioPausa)
            {
                if (!TryTime(d.BreakStart, out var p1) || !TryTime(d.BreakEnd, out var p2) || p1 >= p2)
                    return $"El {dia}: el fin de la pausa debe ser después del inicio.";
                if (p1 <= ini || p2 >= fin)
                    return $"El {dia}: la pausa debe quedar dentro de la jornada.";
                // Rango y duración de la empresa (misma regla que el almuerzo del día en Inicio)
                if (almuerzo != null && (Almuerzo.FueraDelRango(p1, p2, almuerzo.FranjaIni, almuerzo.FranjaFin)
                        ?? Almuerzo.FueraDeDuracion((int)(p2 - p1).TotalMinutes, almuerzo.Min, almuerzo.Max)) is { } regla)
                    return $"El {dia}: {char.ToLower(regla[0])}{regla[1..]}";
            }
            return null;
        }

        public async Task<List<UserScheduleExceptionResponseDto>> GetExceptionsAsync(Guid userId, DateTime from)
        {
            var lista = await _context.UserScheduleExceptions.AsNoTracking()
                .Where(e => e.UserId == userId && e.Date >= from.Date)
                .OrderBy(e => e.Date).ThenBy(e => e.StartTime)
                .Select(e => new UserScheduleExceptionResponseDto
                {
                    ExceptionId = e.ExceptionId,
                    UserId = e.UserId,
                    Date = e.Date,
                    IsAvailable = e.IsAvailable,
                    StartTime = e.StartTime,
                    EndTime = e.EndTime,
                    Reason = e.Reason
                })
                .ToListAsync();

            // Horas extra en días que la empresa no atiende: se marcan "solo panel"
            var businessId = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.BusinessId).FirstOrDefaultAsync();
            foreach (var e in lista.Where(e => e.IsAvailable))
                e.SoloPanel = (await DiaEmpresaAsync(businessId, e.Date)).Cerrado;
            return lista;
        }

        // Cómo atiende la empresa ese día: cerrado (sin horario, no abre, festivo o fecha especial cerrada) o su horario
        private async Task<(bool Cerrado, TimeSpan Abre, TimeSpan Cierra)> DiaEmpresaAsync(Guid businessId, DateTime date)
        {
            var d = await DiaEmpresa.DeAsync(_context, businessId, date);
            return (!d.Abre, d.Apertura, d.Cierre);
        }

        public async Task<ServiceResult<UserScheduleExceptionResponseDto>> AddExceptionAsync(Guid userId, Guid businessId, UserScheduleExceptionCreateDto dto)
        {
            var date = dto.Date.Date;
            if (date < DateTime.Today)
                return ServiceResult<UserScheduleExceptionResponseDto>.BadRequest("La fecha no puede estar en el pasado.");

            if (!TryTime(dto.StartTime, out var ini) || !TryTime(dto.EndTime, out var fin) || ini >= fin)
                return ServiceResult<UserScheduleExceptionResponseDto>.BadRequest("Indica un rango de horas válido.");

            var soloPanel = false;
            if (dto.IsAvailable)
            {
                // Horas extra: pueden salir del horario de la empresa. Si ese día la empresa no atiende
                // (cerrado o festivo) se permiten igual, pero solo se agendan desde el panel.
                var dow = (byte)(date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek);
                var dia = await DiaEmpresaAsync(businessId, date);
                soloPanel = dia.Cerrado;

                // Solo donde no trabaja ya: jornada regular de ese día (sin el almuerzo; no cuenta si la empresa
                // no atiende) y horas extra abiertas antes
                var ocupado = await JornadaDelDiaAsync(userId, date, dow, dia.Abre, dia.Cierra, soloExtras: dia.Cerrado);
                if (ocupado.Any(o => ini < o.Fin && fin > o.Inicio))
                {
                    var libres = Restar(new() { (TimeSpan.Zero, new TimeSpan(23, 59, 0)) }, ocupado).Where(l => l.Fin - l.Inicio >= TimeSpan.FromMinutes(15)).ToList();
                    var jornada = string.Join(" y ", ocupado.Select(o => $"{Fmt(o.Inicio)}–{Fmt(o.Fin)}"));
                    return ServiceResult<UserScheduleExceptionResponseDto>.BadRequest(libres.Count == 0
                        ? "Ese día ya trabajas todo el día: no hay horas extra que abrir."
                        : $"Ese día ya trabajas {jornada}. Puedes abrir horas extra en: {string.Join(", ", libres.Select(l => $"{Fmt(l.Inicio)}–{Fmt(l.Fin)}"))}.");
                }
            }

            var exception = new UserScheduleException
            {
                ExceptionId = Guid.NewGuid(),
                UserId = userId,
                Date = date,
                IsAvailable = dto.IsAvailable,
                StartTime = Fmt(ini),
                EndTime = Fmt(fin),
                Reason = string.IsNullOrWhiteSpace(dto.Reason) ? null : dto.Reason.Trim()
            };

            _context.UserScheduleExceptions.Add(exception);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Excepción de horario {ExceptionId} agregada para usuario {UserId}.", exception.ExceptionId, userId);

            return ServiceResult<UserScheduleExceptionResponseDto>.Ok(new UserScheduleExceptionResponseDto
            {
                ExceptionId = exception.ExceptionId,
                UserId = userId,
                Date = date,
                IsAvailable = exception.IsAvailable,
                StartTime = exception.StartTime,
                EndTime = exception.EndTime,
                Reason = exception.Reason,
                SoloPanel = soloPanel
            });
        }

        // Horas en que la persona ya trabaja ese día, acotadas al horario de la empresa: su jornada semanal (con
        // el almuerzo, que no se abre como hora extra) (vacía si ese día está libre) más las horas extra ya abiertas para esa fecha.
        private async Task<List<(TimeSpan Inicio, TimeSpan Fin)>> JornadaDelDiaAsync(Guid userId, DateTime date, byte dow, TimeSpan abre, TimeSpan cierra, bool soloExtras = false)
        {
            var ocupado = new List<(TimeSpan Inicio, TimeSpan Fin)>();
            if (!soloExtras)
            {
                // La pausa (almuerzo) es parte de la jornada: ahí no se abren horas extra
                var businessId = await _context.Users.AsNoTracking().Where(x => x.UserId == userId).Select(x => new { x.BusinessId, x.FollowsBusinessSchedule }).FirstAsync();
                var dia = await DiaEmpresa.DeAsync(_context, businessId.BusinessId, date);
                var u = await _context.UserSchedules.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId && x.DayOfWeek == dow);
                if (dia.Jornada(userId, businessId.FollowsBusinessSchedule, u) is { } j)
                    ocupado.Add((j.Inicio, j.Fin));
            }

            var extras = await _context.UserScheduleExceptions.AsNoTracking()
                .Where(x => x.UserId == userId && x.Date == date && x.IsAvailable)
                .ToListAsync();
            foreach (var x in extras)
                if (TryTime(x.StartTime, out var xi) && TryTime(x.EndTime, out var xf) && xi < xf)
                    ocupado.Add((xi, xf));

            // Ordenado y unido, para mostrarlo claro en el mensaje
            var unido = new List<(TimeSpan Inicio, TimeSpan Fin)>();
            foreach (var o in ocupado.OrderBy(o => o.Inicio))
            {
                if (unido.Count > 0 && o.Inicio <= unido[^1].Fin)
                    unido[^1] = (unido[^1].Inicio, o.Fin > unido[^1].Fin ? o.Fin : unido[^1].Fin);
                else
                    unido.Add(o);
            }
            return unido;
        }

        // Intervalos de "base" que no cubre ninguno de "quitar"
        private static List<(TimeSpan Inicio, TimeSpan Fin)> Restar(List<(TimeSpan Inicio, TimeSpan Fin)> base_, List<(TimeSpan Inicio, TimeSpan Fin)> quitar)
        {
            var resultado = base_;
            foreach (var (qi, qf) in quitar)
            {
                var siguiente = new List<(TimeSpan Inicio, TimeSpan Fin)>();
                foreach (var (bi, bf) in resultado)
                {
                    if (qf <= bi || qi >= bf) { siguiente.Add((bi, bf)); continue; }
                    if (qi > bi) siguiente.Add((bi, qi));
                    if (qf < bf) siguiente.Add((qf, bf));
                }
                resultado = siguiente;
            }
            return resultado;
        }

        public async Task<ServiceResult<bool>> DeleteExceptionAsync(Guid userId, Guid exceptionId)
        {
            var exception = await _context.UserScheduleExceptions
                .FirstOrDefaultAsync(e => e.ExceptionId == exceptionId && e.UserId == userId);

            if (exception == null)
                return ServiceResult.NotFound("No se encontró la excepción.");

            _context.UserScheduleExceptions.Remove(exception);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Excepción de horario {ExceptionId} eliminada.", exceptionId);
            return ServiceResult.Ok();
        }

        private static bool TryTime(string? value, out TimeSpan time) =>
            TimeSpan.TryParse(value, out time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1);

        private static string? Norm(string? value) => TryTime(value, out var t) ? Fmt(t) : null;

        private static string Fmt(TimeSpan t) => t.ToString(@"hh\:mm");
    }
}
