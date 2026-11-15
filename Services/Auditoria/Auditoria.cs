using System.Text.Json;
using System.Text.Json.Serialization;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Auditoria
{
    // Bitácora financiera (docs/FINANZAS.md, F1). Registrar solo agrega la fila al contexto: se guarda (y se sella
    // en la cadena) con el mismo SaveChanges del movimiento, así nunca queda un movimiento sin su rastro.
    public interface IAuditoria
    {
        void Registrar(Guid businessId, Guid? userId, string entidad, Guid? entidadId, string accion,
            decimal? monto = null, object? antes = null, object? despues = null, string? motivo = null);

        Task<List<AgendaApp.Dtos.RegistroAuditoriaDto>> ListarAsync(Guid businessId, string? entidad, Guid? entidadId,
            DateTime? desdeUtc, DateTime? hastaUtc, Guid? usuario, int max);
    }

    public class Auditoria : IAuditoria
    {
        public const string CabeceraClave = "Idempotency-Key";

        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReferenceHandler = ReferenceHandler.IgnoreCycles
        };

        private readonly AgendaProDbContext _context;
        private readonly IHttpContextAccessor _http;

        public Auditoria(AgendaProDbContext context, IHttpContextAccessor http)
        {
            _context = context;
            _http = http;
        }

        public void Registrar(Guid businessId, Guid? userId, string entidad, Guid? entidadId, string accion,
            decimal? monto = null, object? antes = null, object? despues = null, string? motivo = null)
        {
            var ctx = _http.HttpContext;
            var clave = ctx?.Request.Headers[CabeceraClave].ToString();
            _context.AuditLogs.Add(new AuditLog
            {
                BusinessId = businessId,
                At = DateTime.UtcNow,
                UserId = userId,
                Category = AuditCategories.Finanzas,
                Entity = entidad,
                EntityId = entidadId,
                Action = accion,
                Amount = monto,
                // T14: el documento y la cuenta nunca entran completos a la bitácora
                BeforeJson = antes == null ? null : DatoPersonal.EnmascararJson(JsonSerializer.Serialize(antes, Json)),
                AfterJson = despues == null ? null : DatoPersonal.EnmascararJson(JsonSerializer.Serialize(despues, Json)),
                Reason = Cortar(motivo, 500),
                Ip = Cortar(ctx?.Connection.RemoteIpAddress?.ToString(), 45),
                RequestKey = Cortar(string.IsNullOrWhiteSpace(clave) ? null : clave.Trim(), 80)
            });
        }

        public async Task<List<AgendaApp.Dtos.RegistroAuditoriaDto>> ListarAsync(Guid businessId, string? entidad, Guid? entidadId,
            DateTime? desdeUtc, DateTime? hastaUtc, Guid? usuario, int max)
        {
            max = Math.Clamp(max, 1, 1000);
            var lista = await _context.AuditLogs.AsNoTracking()
                .Where(a => a.BusinessId == businessId
                            && (entidad == null || a.Entity == entidad)
                            && (entidadId == null || a.EntityId == entidadId)
                            && (usuario == null || a.UserId == usuario)
                            && (desdeUtc == null || a.At >= desdeUtc)
                            && (hastaUtc == null || a.At < hastaUtc))
                .OrderByDescending(a => a.AuditId).Take(max)
                .Select(a => new AgendaApp.Dtos.RegistroAuditoriaDto
                {
                    AuditId = a.AuditId, At = a.At, UserId = a.UserId,
                    UserName = _context.Users.Where(u => u.UserId == a.UserId).Select(u => u.Name).FirstOrDefault(),
                    Entity = a.Entity, EntityId = a.EntityId, Action = a.Action, Amount = a.Amount,
                    Before = a.BeforeJson, After = a.AfterJson, Reason = a.Reason, RequestKey = a.RequestKey
                })
                .ToListAsync();
            // T14: las filas de antes de T14 pueden traer el documento o la cuenta completos (no se reescriben: la cadena)
            foreach (var r in lista) { r.Before = DatoPersonal.EnmascararJson(r.Before); r.After = DatoPersonal.EnmascararJson(r.After); }
            return lista;
        }

        private static string? Cortar(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];

        // ── Verificación de la cadena (revisar-contabilidad y la pantalla Actividad)

        public record ResultadoCadena(int Filas, bool Integra, string? Problema);

        public static async Task<ResultadoCadena> VerificarAsync(AgendaProDbContext db, Guid businessId)
        {
            var filas = await db.AuditLogs.AsNoTracking().Where(a => a.BusinessId == businessId).OrderBy(a => a.AuditId).ToListAsync();
            var cabeza = await db.AuditChainHeads.AsNoTracking().FirstOrDefaultAsync(h => h.BusinessId == businessId);
            var anclas = await db.AuditAnchors.AsNoTracking().Where(a => a.BusinessId == businessId).OrderBy(a => a.Count).ToListAsync();
            return Verificar(businessId, filas, cabeza, anclas);
        }

        // Puro (pruebas unitarias): hash de cada fila con su versión, la cadena desde el inicio, la cabeza y las anclas enviadas
        public static ResultadoCadena Verificar(Guid businessId, List<AuditLog> filas, AuditChainHead? cabeza, IReadOnlyList<AuditAnchor> anclas)
        {
            if (filas.Count == 0)
            {
                if (anclas.Any(a => a.Count > 0))
                    return new(0, false, $"La bitácora no tiene registros, pero un ancla enviada certificó {anclas.Max(a => a.Count)}.");
                return cabeza == null || (cabeza.Count == 0 && cabeza.LastHash == AuditoriaHash.Genesis(businessId))
                    ? new(0, true, null)
                    : new(0, false, cabeza.Count > 0
                        ? $"La bitácora debería tener {cabeza.Count} registro(s) y no tiene ninguno."
                        : "La cabeza de la cadena no tiene el valor inicial esperado.");
            }
            if (cabeza == null) return new(filas.Count, false, "Hay registros pero falta la cabeza de la cadena.");

            foreach (var f in filas)
            {
                if (f.HashVersion is < 1 or > AuditoriaHash.VersionActual)
                    return new(filas.Count, false, $"El registro #{f.AuditId} tiene una versión de hash desconocida ({f.HashVersion}).");
                if (AuditoriaHash.Calcular(f) != f.Hash)
                    return new(filas.Count, false, $"El registro #{f.AuditId} ({f.Entity} {f.Action} del {f.At:yyyy-MM-dd HH:mm} UTC) fue modificado.");
            }

            // Se sigue la cadena desde el inicio (no por el orden de inserción, que EF puede alterar en un lote)
            var porAnterior = filas.GroupBy(f => f.PrevHash).ToDictionary(g => g.Key, g => g.ToList());
            var actual = AuditoriaHash.Genesis(businessId);
            var orden = new List<string>(filas.Count);
            while (porAnterior.TryGetValue(actual, out var siguientes))
            {
                if (siguientes.Count > 1) return new(filas.Count, false, $"La cadena se bifurca después del hash {actual[..12]}….");
                actual = siguientes[0].Hash;
                orden.Add(actual);
            }
            if (orden.Count != filas.Count) return new(filas.Count, false, $"La cadena se corta: {filas.Count - orden.Count} registro(s) no enlazan (se borró o cambió alguno).");

            // T14: cada ancla enviada dice "hasta el registro N la cadena terminaba en este hash"
            foreach (var a in anclas)
            {
                if (a.Count > orden.Count)
                    return new(filas.Count, false, $"Un ancla enviada el {a.SentAt:yyyy-MM-dd HH:mm} UTC certificó {a.Count} registro(s) y hoy hay {orden.Count}: se borraron registros.");
                if (a.Count > 0 && orden[a.Count - 1] != a.LastHash)
                    return new(filas.Count, false, $"El registro {a.Count} no coincide con el ancla enviada el {a.SentAt:yyyy-MM-dd HH:mm} UTC: la cadena se rehízo.");
            }

            if (actual != cabeza.LastHash || cabeza.Count != filas.Count)
                return new(filas.Count, false, "El último registro no coincide con la cabeza de la cadena (se borraron registros del final).");
            return new(filas.Count, true, null);
        }

        // El dueño verifica con el conteo y el hash de un correo de ancla (aunque alguien haya borrado la tabla de anclas)
        public static async Task<ResultadoCadena> VerificarAnclaAsync(AgendaProDbContext db, Guid businessId, int conteo, string hash)
        {
            var externa = new AuditAnchor { BusinessId = businessId, Count = conteo, LastHash = hash.Trim().ToLowerInvariant(), SentAt = DateTime.UtcNow };
            var filas = await db.AuditLogs.AsNoTracking().Where(a => a.BusinessId == businessId).OrderBy(a => a.AuditId).ToListAsync();
            var cabeza = await db.AuditChainHeads.AsNoTracking().FirstOrDefaultAsync(h => h.BusinessId == businessId);
            return Verificar(businessId, filas, cabeza, new[] { externa });
        }
    }
}
