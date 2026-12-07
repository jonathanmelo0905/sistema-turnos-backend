using System.Globalization;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.WhatsApp
{
    public interface IWhatsAppCitasService : ICanalCitas { }

    // Canal de WhatsApp a CLIENTES (apagado mientras WHATSAPP_CLIENTS_ENABLED=false: NotificadorCitas no lo llama).
    // Arma la plantilla del evento y la deja en WhatsAppOutbox (no llama a Meta: eso lo hace
    // WhatsAppOutboxJob). Siempre deja una fila, también si se omite (con su motivo), salvo si la clave ya existe.
    // Va al celular de la titular del turno (también si el turno es de un acompañante), como el correo.
    public class WhatsAppCitasService : IWhatsAppCitasService
    {
        private static readonly CultureInfo Es = new("es-CO");

        private readonly AgendaProDbContext _context;
        private readonly DbContextOptions<AgendaProDbContext> _opciones;
        private readonly OpcionesWhatsApp _o;
        private readonly SenalWhatsApp _senal;
        private readonly IEnlaceFirmado _enlaces;
        private readonly IEnlaceAccesoCliente _acceso;
        private readonly ILogger<WhatsAppCitasService> _log;

        public WhatsAppCitasService(AgendaProDbContext context, DbContextOptions<AgendaProDbContext> opciones, OpcionesWhatsApp o,
            SenalWhatsApp senal, IEnlaceFirmado enlaces, IEnlaceAccesoCliente acceso, ILogger<WhatsAppCitasService> log)
        {
            _context = context;
            _opciones = opciones;
            _o = o;
            _senal = senal;
            _enlaces = enlaces;
            _acceso = acceso;
            _log = log;
        }

        public async Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null, string? marca = null)
        {
            try
            {
                var a = await Turnos().FirstOrDefaultAsync(x => x.AppointmentId == appointmentId);
                if (a == null) return false;
                var evento = PlantillasWhatsApp.Evento(tipo, a.Status == AppointmentStatus.PendingOutOfHours);
                var datos = Datos(a, new List<Appointment> { a }, evento);
                return await EncolarAsync(a, evento, datos, PlantillasWhatsApp.Clave(a.AppointmentId, evento, marca ?? Marca(a, evento)));
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "WhatsApp: no se pudo registrar el aviso {Tipo} del turno {Id}.", tipo, appointmentId);
                return false;
            }
        }

        public async Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null)
        {
            if (appointmentIds.Count == 1) return await EnviarAsync(appointmentIds[0], TipoCorreoCita.Confirmacion, detalle);
            try
            {
                var turnos = await Turnos().Where(x => appointmentIds.Contains(x.AppointmentId))
                    .OrderBy(x => x.GuestSlot).ThenBy(x => x.DateTimeStart).ToListAsync();
                if (turnos.Count == 0) return false;
                var a = turnos[0];
                var evento = PlantillasWhatsApp.Evento(TipoCorreoCita.Confirmacion, a.Status == AppointmentStatus.PendingOutOfHours);
                return await EncolarAsync(a, evento, Datos(a, turnos, evento), PlantillasWhatsApp.Clave(a.AppointmentId, evento, Marca(a, evento)));
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "WhatsApp: no se pudo registrar la confirmación de servicios seguidos ({Ids}).", string.Join(",", appointmentIds));
                return false;
            }
        }

        private IQueryable<Appointment> Turnos() => _context.Appointments.AsNoTracking()
            .Include(x => x.Client).Include(x => x.Service).Include(x => x.User).Include(x => x.Business);

        // Marca de idempotencia por evento: la confirmación y la cancelación salen una vez; la reprogramación, una por
        // cada nueva hora/profesional; los recordatorios, una por cada vez que el job los marcó (Reprogramar reinicia la marca)
        private static string Marca(Appointment a, EventoWhatsApp e) => e switch
        {
            EventoWhatsApp.Recordatorio => a.ReminderSentAt is { } r ? r.Ticks.ToString() : "sin-marca",
            EventoWhatsApp.RecordatorioHoy => a.Reminder2hSentAt is { } r2 ? r2.Ticks.ToString() : "sin-marca",
            EventoWhatsApp.Reprogramacion => $"{a.DateTimeStart:yyyyMMddHHmm}-{a.UserId:N}-{a.UpdatedAt?.Ticks ?? 0}",
            _ => "unica"
        };

        private DatosCitaWhatsApp Datos(Appointment a, List<Appointment> turnos, EventoWhatsApp evento)
        {
            var b = a.Business;
            var varios = turnos.Count > 1;
            var inicio = a.DateTimeStart.ToString("h:mm tt", Es);
            var hora = varios ? $"{inicio} a {turnos[^1].DateTimeEnd.ToString("h:mm tt", Es)}" : inicio;

            static bool SinCotizar(Appointment x) => x.IsQuoted && x.QuotedAt == null;
            string? valor;
            if (!varios) valor = SinCotizar(a) || !a.Price.HasValue ? null : a.Price.Value.ToString("C0", Es);
            else
            {
                var fijos = turnos.Where(x => !SinCotizar(x)).ToList();
                valor = fijos.Count == 0 || fijos.Any(x => !x.Price.HasValue) ? null
                    : fijos.Sum(x => x.Price!.Value).ToString("C0", Es) + (fijos.Count < turnos.Count ? " + valor a cotizar" : "");
            }

            // Enlaces: solo el sufijo después de https://azuenda.com/ (sirve igual desde cualquier entorno)
            string? gestion = string.IsNullOrWhiteSpace(b.Slug) ? null
                : PlantillasWhatsApp.SufijoDe(_acceso.Url(b.Slug, a.ClientId, EnlaceAccesoCliente.VenceParaTurno(a.DateTimeStart), a.AppointmentId));
            string? confirmar = null;
            if (evento == EventoWhatsApp.Recordatorio)
            {
                var venceUtc = DateTime.SpecifyKind(a.DateTimeStart, DateTimeKind.Local).ToUniversalTime();
                confirmar = "confirmar?t=" + Uri.EscapeDataString(_enlaces.Crear(a.AppointmentId, ConfirmacionAsistencia.Proposito, venceUtc));
            }

            return new DatosCitaWhatsApp
            {
                Nombre = (a.Client.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
                Empresa = b.Name,
                Fecha = a.DateTimeStart.ToString("dddd d 'de' MMMM", Es),
                Hora = hora,
                HoraInicio = inicio,
                Servicio = PlantillasWhatsApp.Unir(turnos.Select(x => x.Service.Name
                    + (string.IsNullOrWhiteSpace(x.GuestName) ? "" : $" (para {Acompanantes.Texto(x.GuestName, x.GuestRelation)})"))),
                Profesional = PlantillasWhatsApp.Unir(turnos.Select(x => x.User?.Name)),
                Valor = valor,
                Direccion = b.Address,
                Codigo = string.Join(" · ", turnos.Select(x => x.AppointmentId.ToString("N")[..8].ToUpperInvariant())),
                EnlaceGestion = gestion,
                EnlaceConfirmar = confirmar
            };
        }

        private async Task<bool> EncolarAsync(Appointment a, EventoWhatsApp evento, DatosCitaWhatsApp datos, string clave)
        {
            // Contexto propio: registrar el aviso no guarda de paso los cambios pendientes de quien llama
            await using var db = new AgendaProDbContext(_opciones);
            if (await db.WhatsAppOutbox.AnyAsync(x => x.IdempotencyKey == clave))
            {
                _log.LogInformation("WhatsApp {Evento} del turno {Id}: ya registrado, no se duplica.", evento, a.AppointmentId);
                return false;
            }

            var c = a.Client;
            var destino = DestinoWhatsApp.Resolver(_o, c.Phone, c.WhatsAppOptIn, c.WhatsAppOptInAt, c.WhatsAppOptOutAt);
            var mensaje = destino.Motivo == null ? PlantillasWhatsApp.Construir(evento, datos) : null;
            var motivo = destino.Motivo ?? (mensaje == null ? WhatsAppSkipReasons.SinEnlace : null);
            var ahora = DateTime.UtcNow;

            db.WhatsAppOutbox.AddRange(FilasWhatsApp.Crear(_o, a.BusinessId, a.AppointmentId, a.ClientId, evento.ToString(),
                PlantillasWhatsApp.Nombre(evento), clave, destino, mensaje, motivo, ahora));
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                // Otro proceso lo registró al mismo tiempo (índice único de la clave): no se duplica
                await using var otra = new AgendaProDbContext(_opciones);
                if (await otra.WhatsAppOutbox.AnyAsync(x => x.IdempotencyKey == clave)) return false;
                throw;
            }

            if (motivo != null)
            {
                _log.LogInformation("WhatsApp {Evento} del turno {Id} omitido: {Motivo}.", evento, a.AppointmentId, motivo);
                return false;
            }
            _log.LogInformation("WhatsApp {Evento} del turno {Id} encolado para {Destino}.", evento, a.AppointmentId, TelefonoWhatsApp.Enmascarar(destino.Efectivo));
            _senal.Avisar();
            return true;
        }
    }
}
