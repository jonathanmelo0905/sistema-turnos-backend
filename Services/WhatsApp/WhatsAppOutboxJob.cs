using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.WhatsApp
{
    // Despierta a WhatsAppOutboxJob cuando entra un aviso nuevo
    public class SenalWhatsApp : SenalCorreos { }

    // Qué hacer con una fila pendiente (con pruebas). Orden:
    // 1) WHATSAPP_ENABLED=false → Skipped · Deshabilitado.
    // 2) Destino: el de la fila (el número real, o WHATSAPP_COPY_TO en la copia). En pruebas debe estar en
    //    WHATSAPP_ALLOWED_RECIPIENTS (o ser la copia): si no → Failed · FueraDeListaPruebas, aunque la fila diga Pending.
    // 3) WHATSAPP_DRY_RUN → DryRun (solo se registra; nunca se llama a Meta). Tiene prioridad sobre el envío.
    // 4) Sin id del número o token → Failed · FaltaConfiguracion.
    // 5) Envío. Error 5xx/429/tiempo/red → reintento tras 1, 5 y 30 min; cualquier otro error de Meta → Failed sin reintento.
    public static class ProcesadorWhatsApp
    {
        public static readonly TimeSpan[] Esperas = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30) };

        public static async Task ProcesarAsync(WhatsAppOutbox x, OpcionesWhatsApp o, IClienteWhatsApp cliente, DateTime ahoraUtc,
            ILogger log, CancellationToken ct = default)
        {
            if (!o.Enabled) { Terminar(x, WhatsAppOutboxStatus.Skipped, WhatsAppSkipReasons.Deshabilitado); return; }

            var destino = OpcionesWhatsApp.Numero(x.EffectiveRecipient);
            if (destino == null) { Terminar(x, WhatsAppOutboxStatus.Failed, WhatsAppSkipReasons.TelefonoInvalido); return; }
            if (!o.Permitido(destino)) { Terminar(x, WhatsAppOutboxStatus.Failed, WhatsAppSkipReasons.FueraDeListaPruebas); return; }

            var m = MensajeWhatsApp.DeJson(x.Template, x.ParametersJson);
            if (m == null)
            {
                Terminar(x, WhatsAppOutboxStatus.Failed, WhatsAppSkipReasons.ErrorMeta);
                x.Error = "Sin parámetros para la plantilla.";
                return;
            }

            if (o.DryRun)
            {
                Terminar(x, WhatsAppOutboxStatus.DryRun, null);
                x.SentAt = ahoraUtc;
                log.LogInformation("WhatsApp simulado (WHATSAPP_DRY_RUN): {Plantilla} para {Real} → {Efectivo}, variables: {Variables}.",
                    m.Plantilla, TelefonoWhatsApp.Enmascarar(x.RealRecipient), TelefonoWhatsApp.Enmascarar(destino), string.Join(" | ", m.Cuerpo));
                return;
            }

            if (!o.Configurado) { Terminar(x, WhatsAppOutboxStatus.Failed, WhatsAppSkipReasons.FaltaConfiguracion); return; }

            x.Attempts++;
            var r = await cliente.EnviarPlantillaAsync(destino, m, ct);
            if (r.Ok)
            {
                Terminar(x, WhatsAppOutboxStatus.Sent, null);
                x.WaMessageId = r.WaMessageId;
                x.SentAt = ahoraUtc;
                x.Error = null;
                x.ParametersJson = null; // traen enlaces firmados
                return;
            }

            x.Error = Cortar(r.Error ?? "Error desconocido.", 1000);
            if (r.Reintentable && x.Attempts <= Esperas.Length)
            {
                x.NextAttemptAt = ahoraUtc + Esperas[x.Attempts - 1];
                return;
            }
            Terminar(x, WhatsAppOutboxStatus.Failed, r.Reintentable ? WhatsAppSkipReasons.Reintentos : WhatsAppSkipReasons.ErrorMeta);
        }

        private static void Terminar(WhatsAppOutbox x, string estado, string? motivo)
        {
            x.Status = estado;
            x.SkipReason = motivo;
            x.NextAttemptAt = null;
        }

        private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max];
    }

    // Procesa la cola: al entrar un aviso (o cada minuto, para los reintentos y los avisos del equipo) envía los que tocan; purga a los 30 días.
    public class WhatsAppOutboxJob : BackgroundService
    {
        private const int Lote = 20;
        // Cada minuto: los avisos del equipo se guardan con la acción de quien llama, un instante después de la señal
        private static readonly TimeSpan Intervalo = TimeSpan.FromMinutes(1);

        private readonly IServiceScopeFactory _scopes;
        private readonly SenalWhatsApp _senal;
        private readonly OpcionesWhatsApp _o;
        private readonly ILogger<WhatsAppOutboxJob> _log;
        private DateTime _ultimaPurga = DateTime.MinValue;

        public WhatsAppOutboxJob(IServiceScopeFactory scopes, SenalWhatsApp senal, OpcionesWhatsApp o, ILogger<WhatsAppOutboxJob> log)
        {
            _scopes = scopes;
            _senal = senal;
            _o = o;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _log.LogInformation("WhatsApp: {Estado}.", _o.Describir());
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    while (await ProcesarAsync(stoppingToken) >= Lote) { }
                    await PurgarAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló el procesamiento de la cola de WhatsApp."); }

                try { await _senal.EsperarAsync(Intervalo, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        private async Task<int> ProcesarAsync(CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AgendaProDbContext>();
            var cliente = scope.ServiceProvider.GetRequiredService<IClienteWhatsApp>();
            var ahora = DateTime.UtcNow;
            var lote = await db.WhatsAppOutbox.IgnoreQueryFilters()
                .Where(x => x.Status == WhatsAppOutboxStatus.Pending && x.NextAttemptAt <= ahora)
                .OrderBy(x => x.NextAttemptAt).Take(Lote).ToListAsync(ct);
            foreach (var x in lote)
            {
                try { await ProcesadorWhatsApp.ProcesarAsync(x, _o, cliente, DateTime.UtcNow, _log, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // Nunca deja la fila trabada: cuenta como intento con reintento
                    _log.LogError(ex, "Error inesperado con el aviso de WhatsApp {Id}.", x.WhatsAppOutboxId);
                    x.Attempts++;
                    x.Error = "Error inesperado: " + ex.GetType().Name;
                    if (x.Attempts > ProcesadorWhatsApp.Esperas.Length) { x.Status = WhatsAppOutboxStatus.Failed; x.SkipReason = WhatsAppSkipReasons.Reintentos; x.NextAttemptAt = null; }
                    else x.NextAttemptAt = DateTime.UtcNow + ProcesadorWhatsApp.Esperas[x.Attempts - 1];
                }
                await db.SaveChangesAsync(ct);
            }
            return lote.Count;
        }

        private async Task PurgarAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow - _ultimaPurga < TimeSpan.FromHours(12)) return;
            _ultimaPurga = DateTime.UtcNow;
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AgendaProDbContext>();
            var hace30 = DateTime.UtcNow.AddDays(-30);
            var n = await db.WhatsAppOutbox.IgnoreQueryFilters()
                .Where(x => x.Status != WhatsAppOutboxStatus.Pending && x.CreatedAt < hace30)
                .ExecuteDeleteAsync(ct);
            if (n > 0) _log.LogInformation("WhatsApp: se purgaron {N} avisos de más de 30 días.", n);
        }
    }
}
