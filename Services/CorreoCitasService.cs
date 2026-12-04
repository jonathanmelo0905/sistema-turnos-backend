using System.Globalization;
using System.Net;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // RecordatorioHoy: el de 2 h antes (Fase 10 T2)
    public enum TipoCorreoCita { Confirmacion, Cancelacion, Reprogramacion, Recordatorio, RecordatorioHoy }

    public interface ICorreoCitasService
    {
        // Envía al cliente el correo del turno con la plantilla común. Nunca lanza: si falla
        // (o el cliente no tiene correo) devuelve false y queda en el log.
        Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null);

        // Confirmación única de varios servicios seguidos con la misma persona (una fila por servicio). Nunca lanza.
        Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null);

        // Código de acceso a "Mis turnos" con la misma cabecera. Nunca lanza.
        Task<bool> EnviarCodigoAccesoAsync(Business b, Client client, string codigo, int minutos);
    }

    // Correos al cliente: remitente del sistema con el nombre de la empresa y Reply-To al correo de la empresa
    public class CorreoCitasService : ICorreoCitasService
    {
        private static readonly CultureInfo Es = new("es-CO");

        private readonly AgendaProDbContext _context;
        private readonly IEmailService _email;
        private readonly IConfiguration _config;
        private readonly ILogger<CorreoCitasService> _logger;
        private readonly IEnlaceFirmado _enlaces;
        private readonly IEnlaceAccesoCliente _acceso;

        public CorreoCitasService(AgendaProDbContext context, IEmailService email, IConfiguration config, ILogger<CorreoCitasService> logger, IEnlaceFirmado enlaces, IEnlaceAccesoCliente acceso)
        {
            _acceso = acceso;
            _enlaces = enlaces;
            _context = context;
            _email = email;
            _config = config;
            _logger = logger;
        }

        public async Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null)
        {
            try
            {
                var a = await _context.Appointments.AsNoTracking()
                    .Include(x => x.Client).Include(x => x.Service).Include(x => x.User).Include(x => x.Business)
                    .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId);
                if (a == null || string.IsNullOrWhiteSpace(a.Client.Email)) return false;

                var (asunto, titulo, texto) = Textos(tipo, a);
                // El de 2 h ya deja el turno confirmado: solo el de 24 h pide confirmar
                var conConfirmar = tipo == TipoCorreoCita.Recordatorio;
                // Desglose del precio (P3): líneas de descuento vigentes del turno; en turnos viejos, Horas Valle
                var descuentos = await _context.AppointmentDiscounts.AsNoTracking()
                    .Where(d => d.AppointmentId == appointmentId && d.VoidedAt == null)
                    .Select(d => new { d.Origin, d.Pct, d.Amount, Nombre = _context.Promotions.Where(p => p.PromotionId == d.PromotionId).Select(p => p.Name).FirstOrDefault() })
                    .ToListAsync();
                var lineas = descuentos.Select(d => ($"{(d.Origin == DiscountOrigins.Valley ? "Hora valle" : d.Nombre ?? "Promoción")}{(d.Pct.HasValue ? $" {d.Pct} %" : "")}", d.Amount)).ToList();
                if (lineas.Count == 0 && a.ValleyDiscountPct is > 0 && a.ListPrice > a.Price)
                    lineas.Add(($"Hora valle {a.ValleyDiscountPct} %", a.ListPrice!.Value - (a.Price ?? 0)));
                var html = Plantilla(a, titulo, texto, detalle, mostrarBoton: tipo != TipoCorreoCita.Cancelacion, conConfirmar, lineas);
                await _email.SendAsync(a.Client.Email, asunto, html, a.Business.Name, a.Business.Email);
                _logger.LogInformation("Correo {Tipo} del turno {Id} encolado para {Email}.", tipo, appointmentId, a.Client.Email);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo enviar el correo {Tipo} del turno {Id}.", tipo, appointmentId);
                return false;
            }
        }

        public async Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null)
        {
            if (appointmentIds.Count == 1) return await EnviarAsync(appointmentIds[0], TipoCorreoCita.Confirmacion, detalle);
            try
            {
                var turnos = await _context.Appointments.AsNoTracking()
                    .Include(x => x.Client).Include(x => x.Service).Include(x => x.User).Include(x => x.Business)
                    .Where(x => appointmentIds.Contains(x.AppointmentId))
                    .OrderBy(x => x.GuestSlot).ThenBy(x => x.DateTimeStart)
                    .ToListAsync();
                if (turnos.Count == 0) return false;
                var a = turnos[0];
                if (string.IsNullOrWhiteSpace(a.Client.Email)) return false;
                var compartida = a.BundleKind == BundleKinds.Compartida;
                var variasPersonas = turnos.Select(x => x.UserId).Distinct().Count() > 1;
                var invitados = turnos.Select(x => x.GuestSlot ?? 0).Distinct().Count();
                var asunto = compartida ? $"Tu experiencia compartida en {a.Business.Name} está reservada"
                    : variasPersonas ? $"Tu experiencia completa en {a.Business.Name} está reservada"
                    : $"Tus {turnos.Count} servicios en {a.Business.Name} quedaron reservados";
                var texto = compartida ? $"Preparamos todo para que {invitados} personas disfruten juntas, a la misma hora y cada una con su profesional. ¡Las esperamos!"
                    : variasPersonas ? $"Preparamos todo para que disfrutes estos {turnos.Count} servicios, uno tras otro y sin esperas. ¡Te esperamos!"
                    : $"Reservaste {turnos.Count} servicios seguidos con {a.User.Name}, uno tras otro:";
                var titulo = compartida ? "¡Su experiencia compartida está lista!" : variasPersonas ? "¡Tu experiencia está lista!" : "¡Tus servicios quedaron reservados!";
                var html = Plantilla(a, titulo, texto, detalle, mostrarBoton: true, seguidos: turnos);
                await _email.SendAsync(a.Client.Email, asunto, html, a.Business.Name, a.Business.Email);
                _logger.LogInformation("Correo de {N} servicios seguidos ({Id}…) encolado para {Email}.", turnos.Count, a.AppointmentId, a.Client.Email);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo enviar el correo de servicios seguidos ({Ids}).", string.Join(",", appointmentIds));
                return false;
            }
        }

        public async Task<bool> EnviarCodigoAccesoAsync(Business b, Client client, string codigo, int minutos)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(client.Email)) return false;
                static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
                var nombre = (client.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                var html = $"""
                    <div style="background:#f3f4f6;padding:24px 12px;font-family:Segoe UI,Arial,sans-serif;color:#1f2937">
                      <div style="max-width:520px;margin:auto;background:#fff;border-radius:12px;overflow:hidden;border:1px solid #e5e7eb">
                        {Cabecera(b)}
                        <div style="padding:24px">
                          <h2 style="margin:0 0 12px;color:#4f46e5;font-size:20px">Tu código para entrar</h2>
                          <p style="margin:0 0 8px">Hola {H(nombre)},</p>
                          <p style="margin:0 0 16px">Usa este código para ver y gestionar tus turnos en {H(b.Name)}. Vence en {minutos} minutos.</p>
                          <p style="margin:0 0 16px;text-align:center;font-size:32px;font-weight:700;letter-spacing:8px;color:#312e81">{codigo}</p>
                          {(string.IsNullOrWhiteSpace(b.Slug) ? "" : $"""<p style="margin:0 0 16px;text-align:center"><a href="{H(_acceso.Url(b.Slug, client.ClientId, DateTime.UtcNow + EnlaceAccesoCliente.Vigencia))}" style="display:inline-block;padding:12px 22px;border-radius:8px;text-decoration:none;font-weight:600;background:#4f46e5;color:#fff">Entrar a mis turnos</a></p>""")}
                          <p style="margin:0;color:#6b7280;font-size:13px">Si no pediste este código, ignora este correo: nadie puede entrar sin él ni sin este botón.</p>
                        </div>
                      </div>
                    </div>
                    """;
                await _email.SendAsync(client.Email, $"{codigo} es tu código de {b.Name}", html, b.Name, b.Email);
                _logger.LogInformation("Código de acceso enviado al cliente {Id}.", client.ClientId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "No se pudo enviar el código de acceso al cliente {Id}.", client.ClientId);
                return false;
            }
        }

        // Franja superior con el logo y el nombre de la empresa
        private string Cabecera(Business b)
        {
            static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
            var apiUrl = (_config["App:ApiUrl"] ?? "https://localhost:7122").TrimEnd('/');
            var logo = string.IsNullOrWhiteSpace(b.LogoUrl) ? null
                : b.LogoUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? b.LogoUrl : apiUrl + b.LogoUrl;
            return $"""
                <div style="background:#4f46e5;padding:18px 24px;color:#fff">
                  {(logo == null ? "" : $"""<img src="{H(logo)}" alt="" width="44" height="44" style="border-radius:8px;vertical-align:middle;margin-right:10px;background:#fff">""")}
                  <span style="font-size:18px;font-weight:600;vertical-align:middle">{H(b.Name)}</span>
                </div>
                """;
        }

        private static (string Asunto, string Titulo, string Texto) Textos(TipoCorreoCita tipo, Appointment a)
        {
            var empresa = a.Business.Name;
            return tipo switch
            {
                TipoCorreoCita.Confirmacion => ($"Tu turno en {empresa} quedó reservado", "¡Tu turno quedó reservado!",
                    a.Status == AppointmentStatus.PendingOutOfHours
                        ? "Recibimos tu reserva. Como es fuera del horario habitual, la empresa debe aprobarla; te avisaremos."
                        : "Estos son los datos de tu turno:"),
                TipoCorreoCita.Cancelacion => ($"Tu turno en {empresa} fue cancelado", "Tu turno fue cancelado",
                    "Se canceló este turno. Si quieres, puedes reservar otro cuando gustes."),
                TipoCorreoCita.Reprogramacion => ($"Tu turno en {empresa} cambió", "Tu turno cambió",
                    "Actualizamos tu turno. Estos son los nuevos datos:"),
                TipoCorreoCita.RecordatorioHoy => ($"Recordatorio y confirmación: hoy a las {a.DateTimeStart.ToString("h:mm tt", Es)} en {empresa}", "Tu turno de hoy está confirmado",
                    "Te recordamos tu turno de hoy y lo dejamos confirmado. Te esperamos. Si al final no puedes ir, avísanos para darle la hora a otra persona."),
                _ => ($"Recordatorio: tu turno en {empresa}", "Te recordamos tu turno",
                    "¿Nos confirmas que vienes? Si no puedes asistir, avísanos con tiempo.")
            };
        }

        private string Plantilla(Appointment a, string titulo, string texto, string? detalle, bool mostrarBoton, bool conConfirmar = false,
            List<(string Texto, decimal Monto)>? descuentos = null, List<Appointment>? seguidos = null)
        {
            static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
            var b = a.Business;
            var nombre = (a.Client.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var fecha = a.DateTimeStart.ToString("dddd d 'de' MMMM 'de' yyyy", Es);
            var hora = a.DateTimeStart.ToString("h:mm tt", Es);
            if (seguidos != null) hora = $"{hora} a {seguidos[^1].DateTimeEnd.ToString("h:mm tt", Es)}";

            var clienteUrl = (_config["App:ClienteUrl"] ?? "http://localhost:4400").TrimEnd('/');
            // "Gestionar mi cita" entra directo a Mis turnos (enlace de acceso firmado, cuenta fácil T3)
            var enlace = string.IsNullOrWhiteSpace(b.Slug) ? null
                : _acceso.Url(b.Slug, a.ClientId, EnlaceAccesoCliente.VenceParaTurno(a.DateTimeStart), a.AppointmentId);

            string Fila(string etiqueta, string? valor) => string.IsNullOrWhiteSpace(valor) ? "" :
                $"""<tr><td style="padding:6px 0;color:#6b7280;width:110px">{etiqueta}</td><td style="padding:6px 0;font-weight:600">{H(valor)}</td></tr>""";

            // Recordatorio: "Confirmo mi asistencia" (enlace firmado, sin sesión) y "No puedo ir" (Gestionar mi cita)
            string Botones()
            {
                const string estilo = "display:inline-block;padding:12px 22px;border-radius:8px;text-decoration:none;font-weight:600;margin:4px";
                if (conConfirmar && enlace != null && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed))
                {
                    var venceUtc = DateTime.SpecifyKind(a.DateTimeStart, DateTimeKind.Local).ToUniversalTime();
                    var confirmar = $"{clienteUrl}/confirmar?t={Uri.EscapeDataString(_enlaces.Crear(a.AppointmentId, ConfirmacionAsistencia.Proposito, venceUtc))}";
                    return $"""
                        <p style="margin:24px 0 0;text-align:center">
                          <a href="{H(confirmar)}" style="{estilo};background:#4f46e5;color:#fff">Confirmo mi asistencia</a>
                          <a href="{H(enlace)}" style="{estilo};background:#fff;color:#4f46e5;border:1px solid #c7d2fe">No puedo ir</a>
                        </p>
                        """;
                }
                return mostrarBoton && enlace != null
                    ? $"""<p style="margin:24px 0 0;text-align:center"><a href="{H(enlace)}" style="{estilo};background:#4f46e5;color:#fff">Gestionar mi cita</a></p>"""
                    : "";
            }

            // A cotizar (§5.4): sin valor fijado no se muestra el precio base
            static bool SinCotizar(Appointment x) => x.IsQuoted && x.QuotedAt == null;
            const string ACotizar = "A cotizar";
            var precio = SinCotizar(a) ? ACotizar : a.Price.HasValue ? a.Price.Value.ToString("C0", Es) : null;
            // Con descuentos: precio de lista, cada descuento y el precio final
            var conDescuentos = descuentos is { Count: > 0 } && a.ListPrice.HasValue && precio != null;
            var filasPrecio = conDescuentos
                ? Fila("Precio de lista", a.ListPrice!.Value.ToString("C0", Es))
                  + string.Concat(descuentos!.Select(d => Fila(d.Texto, "− " + d.Monto.ToString("C0", Es))))
                  + Fila("Precio", precio)
                : Fila("Precio", precio);
            // Servicios seguidos: una fila por servicio (hora y precio final) y el total
            var filasServicio = Fila("Servicio", a.Service.Name)
                + (string.IsNullOrWhiteSpace(a.GuestName) ? "" : Fila("Para", Acompanantes.Texto(a.GuestName, a.GuestRelation)));
            var codigo = a.AppointmentId.ToString("N")[..8].ToUpperInvariant();
            if (seguidos != null)
            {
                filasServicio = string.Concat(seguidos.Select(x => Fila(H(x.Service.Name),
                    $"{x.DateTimeStart.ToString("h:mm tt", Es)} a {x.DateTimeEnd.ToString("h:mm tt", Es)} · con {x.User.Name}"
                    + (string.IsNullOrWhiteSpace(x.GuestName) ? (x.BundleKind == BundleKinds.Compartida ? " · para ti" : "") : $" · para {Acompanantes.Texto(x.GuestName, x.GuestRelation)}")
                    + (SinCotizar(x) ? $" · {ACotizar}" : x.Price.HasValue ? $" · {x.Price.Value.ToString("C0", Es)}" : ""))));
                var cotizar = seguidos.Any(SinCotizar);
                var fijos = seguidos.Where(x => !SinCotizar(x)).ToList();
                filasPrecio = Fila("Total", fijos.All(x => x.Price.HasValue)
                    ? (fijos.Count == 0 ? ACotizar : fijos.Sum(x => x.Price!.Value).ToString("C0", Es) + (cotizar ? " + valor a cotizar" : ""))
                    : null);
                codigo = string.Join(" · ", seguidos.Select(x => x.AppointmentId.ToString("N")[..8].ToUpperInvariant()));
            }
            var contacto = string.Join(" · ", new[] { b.Address, b.Phone, b.Email }.Where(x => !string.IsNullOrWhiteSpace(x)));

            return $"""
                <div style="background:#f3f4f6;padding:24px 12px;font-family:Segoe UI,Arial,sans-serif;color:#1f2937">
                  <div style="max-width:520px;margin:auto;background:#fff;border-radius:12px;overflow:hidden;border:1px solid #e5e7eb">
                    {Cabecera(b)}
                    <div style="padding:24px">
                      <h2 style="margin:0 0 12px;color:#4f46e5;font-size:20px">{H(titulo)}</h2>
                      <p style="margin:0 0 8px">Hola {H(nombre)},</p>
                      <p style="margin:0 0 16px">{H(texto)}</p>
                      <table style="width:100%;border-collapse:collapse;font-size:14px;border-top:1px solid #e5e7eb;border-bottom:1px solid #e5e7eb">
                        {filasServicio}
                        {Fila("Con", seguidos != null ? string.Join(", ", seguidos.Select(x => x.User.Name).Distinct()) : a.User.Name)}
                        {Fila("Fecha", fecha)}
                        {Fila("Hora", hora)}
                        {filasPrecio}
                        {Fila("Dirección", b.Address)}
                        {Fila(seguidos != null ? "Códigos" : "Código", codigo)}
                      </table>
                      {(string.IsNullOrWhiteSpace(detalle) ? "" : $"""<p style="margin:16px 0 0;color:#374151">{H(detalle)}</p>""")}
                      {Botones()}
                    </div>
                    <div style="padding:16px 24px;background:#f9fafb;color:#6b7280;font-size:12px;line-height:1.5">
                      {(contacto == "" ? "" : $"{H(b.Name)} · {H(contacto)}<br>")}
                      Recibes este correo porque reservaste un turno en {H(b.Name)}. Si respondes, tu mensaje le llega a la empresa.
                      Tus datos se usan solo para gestionar tus citas.
                    </div>
                  </div>
                </div>
                """;
        }
    }
}
