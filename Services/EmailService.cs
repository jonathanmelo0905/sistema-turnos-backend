using AgendaApp.Context;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace AgendaApp.Services
{
    public interface IEmailService
    {
        // Encola el correo (Fase 10 T1): vuelve al instante y EmailOutboxJob lo envía con reintentos.
        // Solo lanza si no se pudo guardar en la cola. remitente: EmailSenders (null = Citas).
        Task SendAsync(string to, string subject, string html, string? fromName = null, string? replyTo = null, string? remitente = null);
    }

    // Envío real de un correo. Hoy SMTP; para enviar por HTTPS (p. ej. Brevo) basta otra implementación.
    public interface IEnvioCorreo
    {
        Task EnviarAsync(string to, string subject, string html, string? fromName, string? replyTo, string? remitente = null, CancellationToken ct = default);
    }

    // Despierta a EmailOutboxJob cuando entra un correo nuevo (así no espera al siguiente ciclo de 1 hora)
    public class SenalCorreos
    {
        private readonly SemaphoreSlim _senal = new(0, 1);

        public void Avisar()
        {
            if (_senal.CurrentCount == 0)
            {
                try { _senal.Release(); } catch (SemaphoreFullException) { }
            }
        }

        public Task<bool> EsperarAsync(TimeSpan max, CancellationToken ct) => _senal.WaitAsync(max, ct);
    }

    public class EmailService : IEmailService
    {
        private readonly DbContextOptions<AgendaProDbContext> _opciones;
        private readonly SenalCorreos _senal;

        public EmailService(DbContextOptions<AgendaProDbContext> opciones, SenalCorreos senal)
        {
            _opciones = opciones;
            _senal = senal;
        }

        public async Task SendAsync(string to, string subject, string html, string? fromName = null, string? replyTo = null, string? remitente = null)
        {
            // Contexto propio: encolar no debe guardar de paso los cambios pendientes de quien llama
            await using var db = new AgendaProDbContext(_opciones);
            var ahora = DateTime.UtcNow;
            db.EmailOutbox.Add(new EmailOutbox
            {
                EmailOutboxId = Guid.NewGuid(),
                To = Cortar(to.Trim(), 250),
                Subject = Cortar(subject, 300),
                Html = html,
                FromName = string.IsNullOrWhiteSpace(fromName) ? null : Cortar(fromName, 150),
                ReplyTo = string.IsNullOrWhiteSpace(replyTo) ? null : Cortar(replyTo.Trim(), 150),
                Sender = remitente == EmailSenders.Plataforma ? EmailSenders.Plataforma : null,
                CreatedAt = ahora,
                NextAttemptAt = ahora
            });
            await db.SaveChangesAsync();
            _senal.Avisar();
        }

        private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max];
    }

    // Correo por SMTP con MailKit (sección "Smtp" de appsettings.json).
    // Sin Smtp:Host deja cada correo como .eml en "correos-dev/" para probar en local.
    public class EnvioSmtp : IEnvioCorreo
    {
        private readonly IConfiguration _config;
        private readonly IWebHostEnvironment _env;

        public EnvioSmtp(IConfiguration config, IWebHostEnvironment env)
        {
            _config = config;
            _env = env;
        }

        public async Task EnviarAsync(string to, string subject, string html, string? fromName, string? replyTo, string? remitente = null, CancellationToken ct = default)
        {
            var smtp = _config.GetSection("Smtp");
            // Vacío cuenta como sin configurar (appsettings.json trae "From": "")
            var from = string.IsNullOrWhiteSpace(smtp["From"]) ? "no-responder@turnos.local" : smtp["From"]!;
            // Correos de la plataforma (aprobaciones, contraseñas, planes…): su propia dirección y, si no se
            // indicó a quién responder, Smtp:ReplyToPlataforma. Sin configurar, salen como los de citas.
            if (remitente == EmailSenders.Plataforma)
            {
                if (!string.IsNullOrWhiteSpace(smtp["FromPlataforma"])) from = smtp["FromPlataforma"]!;
                if (string.IsNullOrWhiteSpace(replyTo)) replyTo = smtp["ReplyToPlataforma"];
            }

            // Servidor de pruebas con datos copiados de producción: si Correo:RedirigirA tiene una dirección,
            // todo correo va solo a ella (el destinatario real queda en el asunto) y nunca a los clientes reales
            var redirigirA = _config["Correo:RedirigirA"];
            var redirigido = !string.IsNullOrWhiteSpace(redirigirA);
            if (redirigido)
            {
                subject = $"[Pruebas, era para {to}] {subject}";
                to = redirigirA!;
            }

            var msg = new MimeMessage();
            msg.From.Add(new MailboxAddress(fromName ?? "Azuenda", from));
            msg.To.Add(MailboxAddress.Parse(to));
            // Copia oculta de los correos de la plataforma (Smtp:BccPlataforma, vacía = sin copia).
            // Nunca con Correo:RedirigirA: en pruebas todo va solo a esa dirección
            var bcc = smtp["BccPlataforma"];
            if (remitente == EmailSenders.Plataforma && !redirigido && !string.IsNullOrWhiteSpace(bcc))
                msg.Bcc.Add(MailboxAddress.Parse(bcc.Trim()));
            // Las respuestas del cliente le llegan a la empresa, no al remitente del sistema
            if (!string.IsNullOrWhiteSpace(replyTo)) msg.ReplyTo.Add(MailboxAddress.Parse(replyTo));
            msg.Subject = subject;
            msg.Body = new BodyBuilder { HtmlBody = html }.ToMessageBody();

            if (string.IsNullOrWhiteSpace(smtp["Host"]))
            {
                var carpeta = Path.Combine(_env.ContentRootPath, "correos-dev");
                Directory.CreateDirectory(carpeta);
                await msg.WriteToAsync(Path.Combine(carpeta, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.eml"), ct);
                return;
            }

            var port = int.TryParse(smtp["Port"], out var p) ? p : 587;
            var ssl = !bool.TryParse(smtp["EnableSsl"], out var s) || s;

            // Límite de 15 s para todo el envío: si el servidor de correo no responde (p. ej. el puerto
            // bloqueado), falla rápido y la cola lo reintenta después
            using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limite.CancelAfter(TimeSpan.FromSeconds(15));
            using var client = new SmtpClient { Timeout = 15000 };
            await client.ConnectAsync(smtp["Host"], port, ssl ? SecureSocketOptions.StartTls : SecureSocketOptions.None, limite.Token);
            if (!string.IsNullOrWhiteSpace(smtp["User"]))
                await client.AuthenticateAsync(smtp["User"], smtp["Password"], limite.Token);
            await client.SendAsync(msg, limite.Token);
            await client.DisconnectAsync(true, limite.Token);
        }
    }

    // Procesa la cola de correos: al entrar uno nuevo (o cada hora) envía los que tocan.
    // Reintentos tras cada fallo según "Correo:EsperasMinutos" (por defecto 1, 5, 30 y 30 min):
    // al 5.º fallo queda Failed con el error. El operador los ve y los reintenta en /plataforma.
    public class EmailOutboxJob : BackgroundService
    {
        private const int Lote = 20;

        private readonly IServiceScopeFactory _scopes;
        private readonly SenalCorreos _senal;
        private readonly ILogger<EmailOutboxJob> _log;
        private readonly double[] _esperas;
        private readonly TimeSpan _intervalo;
        private readonly bool _conservarHtml;
        private DateTime _ultimaPurga = DateTime.MinValue;

        public EmailOutboxJob(IServiceScopeFactory scopes, SenalCorreos senal, IConfiguration config, ILogger<EmailOutboxJob> log)
        {
            _scopes = scopes;
            _senal = senal;
            _log = log;
            _esperas = (config["Correo:EsperasMinutos"] ?? "1,5,30,30")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (_esperas.Length == 0) _esperas = new[] { 1d, 5, 30, 30 };
            // Revisión periódica cada hora: los correos nuevos salen al instante por SenalCorreos;
            // el ciclo solo recoge reintentos pendientes y hace la purga
            _intervalo = TimeSpan.FromSeconds(config.GetValue("Correo:IntervaloSegundos", 3600));
            // Solo para pruebas en local (appsettings.Development.json): no borra el HTML al enviar
            _conservarHtml = config.GetValue("Correo:ConservarHtml", false);
        }

        // Intentos totales: el primero más uno por cada espera
        private int MaxIntentos => _esperas.Length + 1;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Si el lote salió lleno, puede haber más: repetir sin esperar
                    while (await ProcesarAsync(stoppingToken) >= Lote) { }
                    await PurgarAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló el procesamiento de la cola de correos."); }

                try { await _senal.EsperarAsync(_intervalo, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task<int> ProcesarAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AgendaProDbContext>();
            var envio = scope.ServiceProvider.GetRequiredService<IEnvioCorreo>();

            var ahora = DateTime.UtcNow;
            var lote = await db.EmailOutbox
                .Where(e => e.Status == EmailOutboxStatus.Pending && e.NextAttemptAt <= ahora)
                .OrderBy(e => e.NextAttemptAt).Take(Lote).ToListAsync(ct);

            foreach (var e in lote)
            {
                try
                {
                    await envio.EnviarAsync(e.To, e.Subject, e.Html ?? "", e.FromName, e.ReplyTo, e.Sender, ct);
                    e.Status = EmailOutboxStatus.Sent;
                    e.SentAt = DateTime.UtcNow;
                    e.Attempts++;
                    e.LastError = null;
                    if (!_conservarHtml) e.Html = null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    e.Attempts++;
                    var error = $"{ex.GetType().Name}: {ex.Message}";
                    e.LastError = error.Length <= 500 ? error : error[..500];
                    if (e.Attempts >= MaxIntentos)
                    {
                        e.Status = EmailOutboxStatus.Failed;
                        _log.LogError("Correo {Id} a {To} falló definitivamente tras {N} intentos: {Error}", e.EmailOutboxId, e.To, e.Attempts, e.LastError);
                    }
                    else
                    {
                        e.NextAttemptAt = DateTime.UtcNow.AddMinutes(_esperas[e.Attempts - 1]);
                        _log.LogWarning("Correo {Id} a {To} falló (intento {N}); se reintenta a las {Next:HH:mm:ss} UTC: {Error}", e.EmailOutboxId, e.To, e.Attempts, e.NextAttemptAt, e.LastError);
                    }
                }
                // Guardar uno por uno: si el proceso se cae, no se reenvían los ya enviados
                await db.SaveChangesAsync(CancellationToken.None);
            }
            return lote.Count;
        }

        // Una vez por hora: borra los enviados de hace más de 30 días y los fallidos de hace más de 14
        private async Task PurgarAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow - _ultimaPurga < TimeSpan.FromHours(1)) return;
            _ultimaPurga = DateTime.UtcNow;
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AgendaProDbContext>();
            var enviados = DateTime.UtcNow.AddDays(-30);
            var fallidos = DateTime.UtcNow.AddDays(-14);
            var n = await db.EmailOutbox
                .Where(e => (e.Status == EmailOutboxStatus.Sent && e.CreatedAt < enviados)
                         || (e.Status == EmailOutboxStatus.Failed && e.CreatedAt < fallidos))
                .ExecuteDeleteAsync(ct);
            if (n > 0) _log.LogInformation("Cola de correos: {N} registros viejos borrados.", n);
        }
    }
}
