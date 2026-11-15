using System.Net;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Auditoria
{
    // Finanzas 2 T14 (REGLAS-CONTABLES §10.5, decisión 13): ancla externa de la bitácora. Una vez al día (desde las 9 p. m.
    // de Colombia) y solo si la cadena creció desde el último ancla, se le manda al dueño un correo con el último hash,
    // el conteo y la fecha, y se guarda en AuditAnchors. La verificación compara la cadena contra las anclas: borrar
    // registros del final y ajustar la cabeza (P-39) ya no pasa inadvertido. El correo es la copia fuera de la base:
    // con él, accounting/audit/verify-anchor verifica aunque alguien borre la tabla de anclas.
    public interface IAnclaAuditoria
    {
        // businessId null = todas las empresas; forzar = sin esperar la hora ni el "una vez al día"
        Task<int> EnviarAsync(Guid? businessId = null, bool forzar = false, CancellationToken ct = default);
    }

    public class AnclaAuditoria : IAnclaAuditoria
    {
        public const int HoraDeEnvio = 21;

        private readonly AgendaProDbContext _db;
        private readonly IEmailService _email;
        private readonly ILogger<AnclaAuditoria> _log;

        public AnclaAuditoria(AgendaProDbContext db, IEmailService email, ILogger<AnclaAuditoria> log)
        {
            _db = db;
            _email = email;
            _log = log;
        }

        public async Task<int> EnviarAsync(Guid? businessId = null, bool forzar = false, CancellationToken ct = default)
        {
            var ahora = FechaColombia.Ahora;
            if (!forzar && ahora.Hour < HoraDeEnvio) return 0;
            var inicioHoyUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(ahora.Date, DateTimeKind.Unspecified), FechaColombia.Zona);

            // Sin filtro global: el job corre sin sesión; el endpoint de desarrollo pasa su empresa
            var cabezas = await _db.AuditChainHeads.AsNoTracking().IgnoreQueryFilters()
                .Where(h => h.Count > 0 && (businessId == null || h.BusinessId == businessId)).ToListAsync(ct);
            var enviados = 0;
            foreach (var h in cabezas)
            {
                var ultima = await _db.AuditAnchors.AsNoTracking().IgnoreQueryFilters().Where(a => a.BusinessId == h.BusinessId)
                    .OrderByDescending(a => a.AnchorId).FirstOrDefaultAsync(ct);
                if (ultima != null && ultima.Count == h.Count && ultima.LastHash == h.LastHash) continue;   // sin movimiento
                if (!forzar && ultima != null && ultima.SentAt >= inicioHoyUtc) continue;                     // ya salió hoy

                var empresa = await _db.Businesses.AsNoTracking().IgnoreQueryFilters().Where(b => b.BusinessId == h.BusinessId)
                    .Select(b => new
                    {
                        b.Name, b.Email, b.Status,
                        Dueno = _db.Users.Where(u => u.UserId == b.OwnerUserId).Select(u => new { u.Name, u.Email }).FirstOrDefault()
                    }).FirstOrDefaultAsync(ct);
                if (empresa == null || empresa.Status == BusinessStatus.Internal) continue;
                var para = string.IsNullOrWhiteSpace(empresa.Dueno?.Email) ? empresa.Email : empresa.Dueno!.Email!;
                if (string.IsNullOrWhiteSpace(para)) continue;

                try
                {
                    await _email.SendAsync(para, $"Sello diario de la contabilidad de {empresa.Name}", Correo(empresa.Name, h, ahora),
                        remitente: EmailSenders.Plataforma);
                    _db.AuditAnchors.Add(new AuditAnchor
                    {
                        BusinessId = h.BusinessId, SentAt = DateTime.UtcNow, Count = h.Count, LastHash = h.LastHash, SentTo = Enmascarar(para)
                    });
                    await _db.SaveChangesAsync(ct);
                    enviados++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "No se pudo enviar el ancla de la bitácora de {BusinessId}.", h.BusinessId);
                }
            }
            return enviados;
        }

        private static string Correo(string empresa, AuditChainHead h, DateTime ahora)
        {
            static string H(string s) => WebUtility.HtmlEncode(s);
            return $"""
                <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:0 auto;padding:28px;color:#0f172a">
                  <h2 style="margin:0 0 12px;color:#4f46e5">Sello diario de la contabilidad</h2>
                  <p>Este es el sello de los registros financieros de <strong>{H(empresa)}</strong> al {ahora:dd/MM/yyyy HH:mm} (hora de Colombia).
                  Guarda este correo: sirve para comprobar que nadie borró ni cambió registros después de esta fecha.</p>
                  <table style="border-collapse:collapse;margin:16px 0;font-size:14px">
                    <tr><td style="padding:4px 12px 4px 0;color:#64748b">Registros</td><td style="padding:4px 0"><strong>{h.Count}</strong></td></tr>
                    <tr><td style="padding:4px 12px 4px 0;color:#64748b;vertical-align:top">Último sello</td>
                        <td style="padding:4px 0;font-family:Consolas,monospace;word-break:break-all">{h.LastHash}</td></tr>
                  </table>
                  <p style="font-size:13px;color:#475569">Para comprobarlo, en Contabilidad › Actividad usa "Verificar con un correo" y escribe estos dos datos.
                  No necesitas hacer nada más si no hubo cambios que no reconozcas.</p>
                  <p style="margin:24px 0 0;font-size:12px;color:#64748b">Azuenda · Agenda en línea para tu negocio</p>
                </div>
                """;
        }

        // jonathan@gmail.com → j•••@gmail.com
        private static string Enmascarar(string correo)
        {
            var at = correo.IndexOf('@');
            var r = at <= 0 ? DatoPersonal.Mascara : correo[0] + "•••" + correo[at..];
            return r.Length <= 120 ? r : r[..120];
        }
    }

    public class AnclaAuditoriaJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<AnclaAuditoriaJob> _log;

        public AnclaAuditoriaJob(IServiceScopeFactory scopes, ILogger<AnclaAuditoriaJob> log)
        {
            _scopes = scopes;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var n = await scope.ServiceProvider.GetRequiredService<IAnclaAuditoria>().EnviarAsync(ct: stoppingToken);
                    if (n > 0) _log.LogInformation("Anclas de la bitácora enviadas: {N}.", n);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló el envío de las anclas de la bitácora."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
