using System.Globalization;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.WhatsApp
{
    public interface IWhatsAppEquipoService
    {
        // La llama NotificationService con cada aviso de la campanita que acaba de agregar (persona → id del aviso).
        // Agrega las filas de WhatsApp al MISMO contexto: se guardan (o se descartan) con la acción de quien llama.
        // Nunca lanza.
        Task RegistrarAsync(Guid businessId, string tipo, IReadOnlyList<(Guid UserId, Guid NotificationId)> avisos, Guid? appointmentId);
    }

    // WhatsApp al trabajador de la cita (nueva, cancelada, cambiada, confirmada), en los mismos momentos que la campanita
    // (que ya no avisa a quien hizo el cambio). Solo en empresas con el complemento WhatsApp (Businesses.WhatsAppEnabled)
    // y, en pruebas, solo a números de WHATSAPP_ALLOWED_RECIPIENTS (más la copia de WHATSAPP_COPY_TO).
    public class WhatsAppEquipoService : IWhatsAppEquipoService
    {
        private static readonly CultureInfo Es = new("es-CO");

        private readonly AgendaProDbContext _context;
        private readonly OpcionesWhatsApp _o;
        private readonly SenalWhatsApp _senal;
        private readonly ILogger<WhatsAppEquipoService> _log;

        public WhatsAppEquipoService(AgendaProDbContext context, OpcionesWhatsApp o, SenalWhatsApp senal, ILogger<WhatsAppEquipoService> log)
        {
            _context = context;
            _o = o;
            _senal = senal;
            _log = log;
        }

        public async Task RegistrarAsync(Guid businessId, string tipo, IReadOnlyList<(Guid UserId, Guid NotificationId)> avisos, Guid? appointmentId)
        {
            try
            {
                if (avisos.Count == 0 || appointmentId is not Guid id) return;
                if (PlantillasEquipoWhatsApp.Mapear(tipo, true, false) == null) return;

                // Se lee sin rastrear nada nuevo (no cambia lo que guardará quien llama)
                var empresa = await _context.Businesses.AsNoTracking()
                    .Where(b => b.BusinessId == businessId).Select(b => new { b.Name, b.WhatsAppEnabled }).FirstOrDefaultAsync();
                if (empresa == null || !empresa.WhatsAppEnabled) return;
                // El turno del contexto trae la nueva hora o persona aunque todavía no se guarde
                var rastreado = _context.Appointments.Local.FirstOrDefault(x => x.AppointmentId == id);
                var a = rastreado ?? await _context.Appointments.AsNoTracking().FirstOrDefaultAsync(x => x.AppointmentId == id);
                if (a == null) return;

                // La nueva reserva junta los servicios seguidos de cada persona; los demás avisos hablan de ese turno
                var esReserva = tipo is NotificationTypes.WebBooking or NotificationTypes.NewAppointment;
                var turnos = esReserva ? await TurnosDelPaqueteAsync(a) : new List<Appointment> { a };
                // Estos tipos también le llegan a los dueños en la campanita: por WhatsApp solo a quien atiende
                var soloQuienAtiende = esReserva || tipo is NotificationTypes.ClientCancelled or NotificationTypes.ClientRescheduled;
                var cliente = await _context.Clients.AsNoTracking()
                    .Where(c => c.ClientId == a.ClientId).Select(c => c.Name).FirstOrDefaultAsync();
                // A qué hora estaba antes del cambio (valor original en la base): es la que ve quien perdió el turno
                var inicioAntes = rastreado != null && _context.Entry(rastreado).State != EntityState.Added
                    ? _context.Entry(rastreado).Property(x => x.DateTimeStart).OriginalValue
                    : a.DateTimeStart;

                var ahora = DateTime.UtcNow;
                var hay = false;
                foreach (var (userId, notificationId) in avisos)
                {
                    var suyos = turnos.Where(t => t.UserId == userId).ToList();
                    var esDelTurno = suyos.Count > 0;
                    if (!esDelTurno && soloQuienAtiende) continue;
                    var mapa = PlantillasEquipoWhatsApp.Mapear(tipo, esDelTurno, a.Status == AppointmentStatus.PendingOutOfHours);
                    if (mapa == null) continue;
                    var persona = await _context.Users.AsNoTracking()
                        .Where(u => u.UserId == userId).Select(u => new { u.Name, u.Phone }).FirstOrDefaultAsync();
                    if (persona == null) continue;

                    if (!esDelTurno) suyos = new List<Appointment> { a };
                    var inicio = esDelTurno ? suyos[0].DateTimeStart : inicioAntes;
                    var fin = esDelTurno ? suyos[^1].DateTimeEnd : inicioAntes + (a.DateTimeEnd - a.DateTimeStart);
                    var servicios = new List<string?>();
                    foreach (var t in suyos)
                        servicios.Add(await _context.Services.AsNoTracking()
                            .Where(x => x.ServiceId == t.serviceId).Select(x => x.Name).FirstOrDefaultAsync());

                    var datos = new DatosEquipoWhatsApp
                    {
                        Nombre = (persona.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
                        Empresa = empresa.Name,
                        Detalle = mapa.Value.Detalle,
                        Fecha = inicio.ToString("dddd d 'de' MMMM", Es),
                        Hora = suyos.Count > 1 ? $"{inicio.ToString("h:mm tt", Es)} a {fin.ToString("h:mm tt", Es)}" : inicio.ToString("h:mm tt", Es),
                        Cliente = cliente + (string.IsNullOrWhiteSpace(a.GuestName) ? "" : $" · para {Acompanantes.Texto(a.GuestName, a.GuestRelation)}"),
                        Servicio = PlantillasWhatsApp.Unir(servicios),
                        EnlaceAgenda = $"turnos?fecha={inicio:yyyy-MM-dd}"
                    };
                    var evento = mapa.Value.Evento;
                    var mensaje = PlantillasEquipoWhatsApp.Construir(evento, datos);
                    var destino = DestinoWhatsApp.ResolverEquipo(_o, persona.Phone);
                    var filas = FilasWhatsApp.Crear(_o, businessId, a.AppointmentId, null, $"Equipo.{evento}", mensaje.Plantilla,
                        PlantillasEquipoWhatsApp.Clave(notificationId), destino, mensaje, destino.Motivo, ahora);
                    _context.WhatsAppOutbox.AddRange(filas);
                    hay |= destino.Motivo == null;
                    _log.LogInformation("WhatsApp al equipo ({Evento}) del turno {Id} para {Persona}: {Estado}.", evento, a.AppointmentId, userId,
                        destino.Motivo ?? $"encolado a {TelefonoWhatsApp.Enmascarar(destino.Efectivo)}{(filas.Count > 1 ? " (+ copia)" : "")}");
                }
                // Se guarda con la acción de quien llama; el job también revisa cada minuto
                if (hay) _senal.Avisar();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "WhatsApp al equipo: no se pudo registrar el aviso {Tipo} del turno {Id}. La acción no se afecta.", tipo, appointmentId);
            }
        }

        // El turno y, si es parte de un paquete (servicios seguidos, experiencia), los demás del paquete, en orden.
        // Primero los del contexto (recién creados o cambiados) y luego los de la base que no estén ahí.
        private async Task<List<Appointment>> TurnosDelPaqueteAsync(Appointment a)
        {
            if (a.BundleId is not Guid paquete) return new List<Appointment> { a };
            var locales = _context.Appointments.Local.Where(x => x.BundleId == paquete).ToList();
            var ids = locales.Select(x => x.AppointmentId).ToList();
            var guardados = await _context.Appointments.AsNoTracking()
                .Where(x => x.BundleId == paquete && !ids.Contains(x.AppointmentId)).ToListAsync();
            return locales.Concat(guardados)
                .Where(x => !AppointmentFreeStatus.All.Contains(x.Status) || x.AppointmentId == a.AppointmentId)
                .OrderBy(x => x.DateTimeStart).ToList();
        }
    }
}
