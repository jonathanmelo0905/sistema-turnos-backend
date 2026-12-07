using AgendaApp.Services.WhatsApp;

namespace AgendaApp.Services
{
    // Un canal de avisos de citas al cliente: correo (CorreoCitasService) o WhatsApp (WhatsAppCitasService).
    // Nunca lanzan: si no pueden, devuelven false y queda en el log (y, en WhatsApp, en WhatsAppOutbox con su motivo).
    public interface ICanalCitas
    {
        // marca: distingue avisos repetidos del mismo tipo para la idempotencia de WhatsApp
        // (null = la calcula el canal: hora del recordatorio, nueva hora del turno…). El correo la ignora.
        Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null, string? marca = null);

        // Confirmación única de varios servicios seguidos (experiencia, seguidos o compartida)
        Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null);
    }

    // Lo que llaman los puntos donde antes se mandaba solo el correo: el mismo evento sale por todos los canales.
    // Devuelve el resultado del correo (las reglas de hoy dependen de él); WhatsApp va después, solo encola
    // (no llama a Meta aquí) y un fallo suyo nunca afecta al correo ni a la reserva.
    public interface INotificadorCitas : ICanalCitas { }

    public class NotificadorCitas : INotificadorCitas
    {
        private readonly ICorreoCitasService _correo;
        private readonly IWhatsAppCitasService _whatsApp;
        private readonly OpcionesWhatsApp _o;
        private readonly ILogger<NotificadorCitas> _log;

        public NotificadorCitas(ICorreoCitasService correo, IWhatsAppCitasService whatsApp, OpcionesWhatsApp o, ILogger<NotificadorCitas> log)
        {
            _correo = correo;
            _whatsApp = whatsApp;
            _o = o;
            _log = log;
        }

        public async Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null, string? marca = null)
        {
            var correo = await _correo.EnviarAsync(appointmentId, tipo, detalle, marca);
            await WhatsAppAsync(() => _whatsApp.EnviarAsync(appointmentId, tipo, detalle, marca), $"{tipo} del turno {appointmentId}");
            return correo;
        }

        public async Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null)
        {
            var correo = await _correo.EnviarVariosAsync(appointmentIds, detalle);
            await WhatsAppAsync(() => _whatsApp.EnviarVariosAsync(appointmentIds, detalle), $"confirmación de {appointmentIds.Count} turnos");
            return correo;
        }

        // WhatsApp a clientes solo con WHATSAPP_CLIENTS_ENABLED=true (hasta pasar a producción, solo correo).
        // Los avisos al equipo salen aparte, con la campanita (WhatsAppEquipoService).
        private async Task WhatsAppAsync(Func<Task<bool>> enviar, string que)
        {
            if (!_o.ClientesEnabled) return;
            try { await enviar(); }
            catch (Exception ex) { _log.LogError(ex, "WhatsApp: no se pudo registrar el aviso ({Que}). El correo no se afecta.", que); }
        }
    }
}
