using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface IConfirmacionAsistencia
    {
        // Datos del turno del enlace del recordatorio (sin confirmar nada: los lectores de correo abren los enlaces)
        Task<ServiceResult<PublicConfirmDto>> VerAsync(string? token);

        // El cliente confirma: Pending → Confirmed (o solo marca, si ya estaba confirmado), historial y campanita
        Task<ServiceResult<PublicConfirmDto>> ConfirmarAsync(string? token);
    }

    // Confirmación de asistencia desde el correo de recordatorio (Fase 10 T2). El enlace va firmado
    // (IEnlaceFirmado, propósito "confirmar") y vence a la hora del turno; si el turno cambió de hora, deja de servir.
    public class ConfirmacionAsistencia : IConfirmacionAsistencia
    {
        public const string Proposito = "confirmar";

        private readonly AgendaProDbContext _context;
        private readonly IEnlaceFirmado _enlaces;
        private readonly INotificationService _notify;
        private readonly ILogger<ConfirmacionAsistencia> _logger;

        public ConfirmacionAsistencia(AgendaProDbContext context, IEnlaceFirmado enlaces, INotificationService notify, ILogger<ConfirmacionAsistencia> logger)
        {
            _context = context;
            _enlaces = enlaces;
            _notify = notify;
            _logger = logger;
        }

        public async Task<ServiceResult<PublicConfirmDto>> VerAsync(string? token)
        {
            var (a, error) = await TurnoAsync(token);
            return a == null ? ServiceResult<PublicConfirmDto>.BadRequest(error!) : ServiceResult<PublicConfirmDto>.Ok(ToDto(a));
        }

        public async Task<ServiceResult<PublicConfirmDto>> ConfirmarAsync(string? token)
        {
            var (a, error) = await TurnoAsync(token);
            if (a == null) return ServiceResult<PublicConfirmDto>.BadRequest(error!);
            if (a.ClientConfirmedAt != null) return ServiceResult<PublicConfirmDto>.Ok(ToDto(a));
            if (a.Status != AppointmentStatus.Pending && a.Status != AppointmentStatus.Confirmed)
                return ServiceResult<PublicConfirmDto>.BadRequest("Este turno ya no se puede confirmar.");

            var antes = a.Status;
            a.Status = AppointmentStatus.Confirmed;
            a.ClientConfirmedAt = DateTime.UtcNow;
            a.UpdatedAt = DateTime.UtcNow;
            _context.AppointmentHistory.Add(new AppointmentHistory
            {
                HistoryId = Guid.NewGuid(),
                AppointmentId = a.AppointmentId,
                Action = "ClientConfirmed",
                FromStatus = antes,
                ToStatus = a.Status,
                ByUserId = null,
                At = DateTime.UtcNow,
                Note = "El cliente confirmó su asistencia desde el correo."
            });
            await _notify.NotifyAsync(a.BusinessId, new[] { a.UserId }, NotificationTypes.ClientConfirmed,
                $"{a.Client.Name} confirmó su asistencia",
                $"{a.Service.Name} · {a.DateTimeStart:dddd d 'de' MMMM, h:mm tt}",
                $"turnos?fecha={a.DateTimeStart:yyyy-MM-dd}", a.AppointmentId);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Turno {Id}: el cliente confirmó su asistencia.", a.AppointmentId);
            return ServiceResult<PublicConfirmDto>.Ok(ToDto(a));
        }

        private async Task<(Appointment? Turno, string? Error)> TurnoAsync(string? token)
        {
            const string invalido = "Este enlace no es válido o ya venció. Si necesitas algo de tu turno, escríbele a la empresa.";
            var datos = _enlaces.Validar(token, Proposito);
            if (datos == null) return (null, invalido);

            var a = await _context.Appointments
                .Include(x => x.Client).Include(x => x.Service).Include(x => x.User).Include(x => x.Business)
                .FirstOrDefaultAsync(x => x.AppointmentId == datos.Value.Id);
            if (a == null) return (null, invalido);

            // El enlace se firmó con la hora del turno: si lo movieron, el enlace viejo ya no confirma la hora nueva
            var inicioUtc = DateTime.SpecifyKind(a.DateTimeStart, DateTimeKind.Local).ToUniversalTime();
            if (Math.Abs((inicioUtc - datos.Value.VenceUtc).TotalSeconds) >= 1)
                return (null, "Tu turno cambió de hora después de este correo. Revisa el correo más reciente o entra a Mis turnos.");
            return (a, null);
        }

        private static PublicConfirmDto ToDto(Appointment a) => new()
        {
            BusinessName = a.Business.Name,
            Slug = a.Business.Slug,
            LogoUrl = a.Business.LogoUrl,
            Address = a.Business.Address,
            Theme = PublicThemeDto.De(a.Business.BrandOnWeb, a.Business.BrandPrimary, a.Business.BrandSecondary, a.Business.BrandAccent),
            AppointmentId = a.AppointmentId,
            Code = a.AppointmentId.ToString("N")[..8].ToUpperInvariant(),
            ClientFirstName = (a.Client.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "",
            ServiceName = a.Service.Name,
            StaffName = a.User.Name,
            Start = a.DateTimeStart,
            End = a.DateTimeEnd,
            Status = a.Status,
            Confirmed = a.ClientConfirmedAt != null,
            CanConfirm = a.ClientConfirmedAt == null && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed)
        };
    }
}
