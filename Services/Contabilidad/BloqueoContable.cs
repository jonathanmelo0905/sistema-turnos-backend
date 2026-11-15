using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AgendaApp.Services.Contabilidad
{
    // Protocolo común de bloqueo (docs/REGLAS-CONTABLES.md §10.1; auditoría AZ-017 y AZ-018).
    // Toda operación con dinero o con fecha lo sigue, siempre en este orden (así no hay interbloqueos):
    //   1. abrir la transacción
    //   2. bloquear la empresa (SELECT … FROM Businesses … FOR UPDATE)
    //   3. volver a revisar el periodo cerrado, ya con el bloqueo tomado
    //   4. bloquear la sesión de caja (CajaAbiertaAsync / SesionAsync) y comprobar su estado
    //   5. bloquear el registro objetivo (FilaAsync), validar, escribir con la bitácora y confirmar
    // El cierre de periodo, el de caja y cada movimiento toman el mismo bloqueo de empresa: una operación que llega
    // mientras otra cierra espera, y al entrar ve lo que la otra dejó (o el cierre la rechaza, o queda en el acta).
    //
    // Por qué la revisión va después del bloqueo: así ve el cierre que otra transacción confirmó mientras esta esperaba.
    // La transacción es READ COMMITTED (la abra este protocolo o el filtro [Idempotente], que la abre antes y este la
    // reusa): cada lectura ve lo último confirmado. Con REPEATABLE READ la foto se tomaría en la primera lectura normal y
    // una lectura anterior al bloqueo (por ejemplo, validar la categoría de un gasto) dejaría la revisión con datos viejos.
    // Solo las transacciones propias de la agenda (reservar, reprogramar, cambiar servicio) siguen en REPEATABLE READ por
    // sus bloqueos de rango; ellas llaman a EntrarAsync antes de cualquier otra lectura.
    public interface IBloqueoContable
    {
        // Pasos 1–3. Si alguna fecha cae en un periodo cerrado, Error trae el mensaje (responder 409) y no se escribe nada.
        Task<BloqueoContable.Entrada> EntrarAsync(Guid businessId, params (DateTime Fecha, string Que)[] fechas);

        // Paso 3 para fechas que se conocen después de cargar el registro (la fecha del gasto que se anula). Llamar después
        // de EntrarAsync. null si todas están abiertas; si no, el mensaje para responder 409.
        Task<string?> PeriodoAsync(Guid businessId, params (DateTime Fecha, string Que)[] fechas);

        // Paso 4: la caja abierta de la empresa, bloqueada (null si no hay). Sin seguimiento: solo para ligar movimientos.
        Task<CashSession?> CajaAbiertaAsync(Guid businessId);

        // Paso 4 con una sesión concreta (la de un movimiento que se anula): bloqueada, con su estado actual.
        Task<CashSession?> SesionAsync(Guid businessId, Guid cashSessionId);

        // Paso 5: bloquea una fila ("SELECT Id FROM Tabla WHERE Id = {id} FOR UPDATE").
        Task FilaAsync(FormattableString sqlForUpdate);
    }

    public class BloqueoContable : IBloqueoContable
    {
        private readonly AgendaProDbContext _context;
        private readonly IPeriodosCerrados _periodos;

        public BloqueoContable(AgendaProDbContext context, IPeriodosCerrados periodos)
        {
            _context = context;
            _periodos = periodos;
        }

        // La transacción del protocolo. Si ya había una abierta (una operación que llama a otra), no abre otra ni la confirma:
        // la confirma quien la abrió.
        public sealed class Entrada : IAsyncDisposable
        {
            private readonly IDbContextTransaction? _tx;
            internal Entrada(IDbContextTransaction? tx) => _tx = tx;
            public string? Error { get; internal set; }
            public bool Bloqueado => Error != null;
            public Task ConfirmarAsync() => _tx?.CommitAsync() ?? Task.CompletedTask;
            public ValueTask DisposeAsync() => _tx?.DisposeAsync() ?? ValueTask.CompletedTask;
        }

        public async Task<Entrada> EntrarAsync(Guid businessId, params (DateTime Fecha, string Que)[] fechas)
        {
            var propia = _context.Database.CurrentTransaction == null;
            var entrada = new Entrada(propia ? await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted) : null);
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT BusinessId FROM Businesses WHERE BusinessId = {businessId} FOR UPDATE");
            entrada.Error = await PeriodoAsync(businessId, fechas);
            return entrada;
        }

        public async Task<string?> PeriodoAsync(Guid businessId, params (DateTime Fecha, string Que)[] fechas)
        {
            foreach (var (fecha, que) in fechas)
                if (await _periodos.BloqueoAsync(businessId, fecha, que) is { } motivo) return motivo;
            return null;
        }

        public async Task<CashSession?> CajaAbiertaAsync(Guid businessId)
        {
            // ToList sin componer: así el FOR UPDATE va tal cual y no dentro de una subconsulta
            var filas = await _context.CashSessions.FromSqlInterpolated(
                $"SELECT * FROM CashSessions WHERE BusinessId = {businessId} AND Status = {CashSessionStatus.Open} FOR UPDATE")
                .IgnoreQueryFilters().AsNoTracking().ToListAsync();
            return filas.FirstOrDefault();
        }

        public async Task<CashSession?> SesionAsync(Guid businessId, Guid cashSessionId)
        {
            var filas = await _context.CashSessions.FromSqlInterpolated(
                $"SELECT * FROM CashSessions WHERE CashSessionId = {cashSessionId} AND BusinessId = {businessId} FOR UPDATE")
                .IgnoreQueryFilters().AsNoTracking().ToListAsync();
            return filas.FirstOrDefault();
        }

        public Task FilaAsync(FormattableString sqlForUpdate) => _context.Database.ExecuteSqlInterpolatedAsync(sqlForUpdate);
    }
}
