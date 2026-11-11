using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface IReminderService
    {
        // Avisa en la campanita a cada colaborador por sus turnos de mañana sin recordar. Devuelve cuántos avisos creó.
        // Con el recordatorio automático de la empresa activo, solo por los clientes sin correo.
        Task<int> GenerarAsync(CancellationToken ct = default);

        // Recordatorios automáticos por correo (24 h y 2 h antes, según la empresa). Devuelve cuántos encoló.
        Task<int> AutomaticosAsync(CancellationToken ct = default);

        // Registra el recordatorio (WhatsApp: ya lo abrió el colaborador; Email: lo envía aquí)
        Task<ServiceResult<AppointmentDto>> RecordarAsync(Guid businessId, Guid id, Guid byUserId, string channel);
    }

    public static class ReminderChannels
    {
        public const string WhatsApp = "WhatsApp";
        public const string Email = "Email";
        public const string Auto = "Auto";
    }

    public class ReminderService : IReminderService
    {
        private static readonly string[] Activos = { AppointmentStatus.Pending, AppointmentStatus.Confirmed };

        private readonly AgendaProDbContext _context;
        private readonly INotificationService _notifications;
        private readonly IAppointmentService _appointments;
        private readonly ICorreoCitasService _correos;

        public ReminderService(AgendaProDbContext context, INotificationService notifications,
            IAppointmentService appointments, ICorreoCitasService correos)
        {
            _context = context;
            _notifications = notifications;
            _appointments = appointments;
            _correos = correos;
        }

        public async Task<int> GenerarAsync(CancellationToken ct = default)
        {
            var manana = DateTime.Today.AddDays(1);
            var pasado = manana.AddDays(1);

            // Sin aviso previo de tipo Reminder para el turno: correr el job varias veces no duplica
            var turnos = await _context.Appointments.AsNoTracking()
                .Where(a => a.DateTimeStart >= manana && a.DateTimeStart < pasado
                    && Activos.Contains(a.Status) && a.ReminderSentAt == null
                    && !(a.Business.AutoReminder24h && a.Client.Email != null && a.Client.Email != "")
                    && !_context.StaffNotifications.Any(n => n.AppointmentId == a.AppointmentId && n.Type == NotificationTypes.Reminder))
                .Select(a => new { a.AppointmentId, a.BusinessId, a.UserId, a.DateTimeStart, Cliente = a.Client.Name, Servicio = a.Service.Name })
                .ToListAsync(ct);

            foreach (var t in turnos)
            {
                await _notifications.NotifyAsync(t.BusinessId, new[] { t.UserId }, NotificationTypes.Reminder,
                    "Recordar turno de mañana",
                    $"{t.Cliente} · {t.Servicio} a las {t.DateTimeStart:HH:mm}. Avísale por WhatsApp o correo.",
                    "inicio", t.AppointmentId);
            }
            if (turnos.Count > 0) await _context.SaveChangesAsync(ct);
            return turnos.Count;
        }

        // Reglas (Fase 10 T2):
        // - 24 h: turnos Pending/Confirmed con correo que empiezan en las próximas 24 h, sin recordatorio previo,
        //   reservados (o movidos) con al menos 24 h de antelación: si no, el correo de confirmación es reciente.
        //   Si la empresa también tiene el de 2 h y ya falta menos de eso, se deja al de 2 h.
        // - 2 h: lo mismo con 2 h, si la empresa lo activó y se reservó (o movió) con más de 3 h de antelación.
        public async Task<int> AutomaticosAsync(CancellationToken ct = default)
        {
            var ahora = DateTime.Now;
            var hasta = ahora.AddHours(24);
            var candidatos = await _context.Appointments.AsNoTracking()
                .Where(a => a.DateTimeStart > ahora && a.DateTimeStart <= hasta
                    && Activos.Contains(a.Status) && a.Business.Status == BusinessStatus.Approved
                    && a.Client.Email != null && a.Client.Email != ""
                    && ((a.Business.AutoReminder24h && a.ReminderSentAt == null)
                        || (a.Business.AutoReminder2h && a.Reminder2hSentAt == null && a.DateTimeStart <= ahora.AddHours(2))))
                .Select(a => new
                {
                    a.AppointmentId, a.DateTimeStart, a.CreatedAt, a.ReminderSentAt, a.Reminder2hSentAt,
                    a.Business.AutoReminder24h, a.Business.AutoReminder2h,
                    UltimoCambio = a.History.Where(h => h.Action == "Rescheduled" || h.Action == "Reassigned")
                        .Max(h => (DateTime?)h.At)
                })
                .ToListAsync(ct);

            var n = 0;
            foreach (var c in candidatos)
            {
                // CreatedAt y el historial están en UTC; DateTimeStart, en la hora local del negocio
                var desdeUtc = c.UltimoCambio is { } u && u > c.CreatedAt ? u : c.CreatedAt;
                var desde = DateTime.SpecifyKind(desdeUtc, DateTimeKind.Utc).ToLocalTime();
                var antelacion = c.DateTimeStart - desde;
                var falta = c.DateTimeStart - ahora;

                TipoCorreoCita? tipo = null;
                if (c.AutoReminder2h && c.Reminder2hSentAt == null && falta <= TimeSpan.FromHours(2))
                {
                    if (antelacion > TimeSpan.FromHours(3)) tipo = TipoCorreoCita.RecordatorioHoy;
                }
                else if (c.AutoReminder24h && c.ReminderSentAt == null && antelacion >= TimeSpan.FromHours(24))
                {
                    tipo = TipoCorreoCita.Recordatorio;
                }
                if (tipo == null) continue;

                // Se marca antes de encolar: si el job corre dos veces no se duplica el correo
                var a = await _context.Appointments.FirstAsync(x => x.AppointmentId == c.AppointmentId, ct);
                if (tipo == TipoCorreoCita.RecordatorioHoy) a.Reminder2hSentAt = DateTime.UtcNow;
                else { a.ReminderSentAt = DateTime.UtcNow; a.ReminderChannel = ReminderChannels.Auto; }
                _context.AppointmentHistory.Add(new AppointmentHistory
                {
                    HistoryId = Guid.NewGuid(),
                    AppointmentId = a.AppointmentId,
                    Action = "Reminder",
                    FromStatus = a.Status,
                    ToStatus = a.Status,
                    ByUserId = null,
                    At = DateTime.UtcNow,
                    Note = tipo == TipoCorreoCita.RecordatorioHoy
                        ? "Recordatorio automático por correo (2 h antes)."
                        : "Recordatorio automático por correo (24 h antes)."
                });
                await _context.SaveChangesAsync(ct);
                if (await _correos.EnviarAsync(a.AppointmentId, tipo.Value)) n++;
            }
            return n;
        }

        public async Task<ServiceResult<AppointmentDto>> RecordarAsync(Guid businessId, Guid id, Guid byUserId, string channel)
        {
            var canal = channel?.Trim();
            if (canal != ReminderChannels.WhatsApp && canal != ReminderChannels.Email)
                return ServiceResult<AppointmentDto>.BadRequest("Canal inválido: usa WhatsApp o Email.");

            var a = await _context.Appointments
                .Include(x => x.Client).Include(x => x.Service).Include(x => x.User).Include(x => x.Business)
                .FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            if (!Activos.Contains(a.Status))
                return ServiceResult<AppointmentDto>.BadRequest("Solo se recuerdan turnos pendientes o confirmados.");

            if (canal == ReminderChannels.Email)
            {
                if (string.IsNullOrWhiteSpace(a.Client.Email))
                    return ServiceResult<AppointmentDto>.BadRequest("El cliente no tiene correo registrado.");
                if (!await _correos.EnviarAsync(a.AppointmentId, TipoCorreoCita.Recordatorio))
                    return ServiceResult<AppointmentDto>.BadRequest("No se pudo enviar el correo. Inténtalo de nuevo o avísale por WhatsApp.");
            }

            a.ReminderSentAt = DateTime.UtcNow;
            a.ReminderChannel = canal;
            _context.AppointmentHistory.Add(new AppointmentHistory
            {
                HistoryId = Guid.NewGuid(),
                AppointmentId = id,
                Action = "Reminder",
                FromStatus = a.Status,
                ToStatus = a.Status,
                ByUserId = byUserId,
                At = DateTime.UtcNow,
                Note = canal == ReminderChannels.Email ? "Recordatorio enviado por correo." : "Recordatorio enviado por WhatsApp."
            });

            // El aviso de la campanita deja de tener sentido
            var avisos = await _context.StaffNotifications
                .Where(n => n.AppointmentId == id && n.Type == NotificationTypes.Reminder && n.ReadAt == null).ToListAsync();
            foreach (var n in avisos) n.ReadAt = DateTime.UtcNow;

            await _context.SaveChangesAsync();
            return ServiceResult<AppointmentDto>.Ok((await _appointments.GetDetailAsync(businessId, id))!);
        }
    }

    // Cada 10 min: recordatorios automáticos por correo y avisos de la campanita para los turnos de mañana
    public class ReminderJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ReminderJob> _log;

        public ReminderJob(IServiceScopeFactory scopes, ILogger<ReminderJob> log)
        {
            _scopes = scopes;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var servicio = scope.ServiceProvider.GetRequiredService<IReminderService>();
                    var correos = await servicio.AutomaticosAsync(stoppingToken);
                    var n = await servicio.GenerarAsync(stoppingToken);
                    if (correos > 0 || n > 0) _log.LogInformation("Recordatorios: {C} correos automáticos y {N} avisos en la campanita.", correos, n);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló la generación de recordatorios."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
