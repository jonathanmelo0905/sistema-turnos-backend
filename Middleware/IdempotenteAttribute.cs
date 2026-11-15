using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Services.Auditoria;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace AgendaApp.Middleware
{
    // [Idempotente] en los POST que crean o mueven dinero (docs/REGLAS-CONTABLES.md §10.2; auditoría AZ-019 y AZ-025).
    // La cabecera Idempotency-Key es obligatoria (400 sin ella). El panel genera una por cada ventana de registro
    // (una por intención del usuario, no por clic) y la repite en los reintentos.
    //
    //  · Todo va en UNA transacción: la reserva de la clave, el movimiento, su bitácora y la respuesta guardada.
    //    Si el servidor cae en cualquier punto, o queda todo o no queda nada: nunca un movimiento sin su clave.
    //  · Misma clave y mismo cuerpo, ya registrada: se devuelve la respuesta guardada sin registrar nada de nuevo.
    //  · Misma clave mientras la primera sigue en curso: la segunda espera a que termine (bloqueo de la fila de la
    //    clave) y devuelve su respuesta; si la primera falló, la segunda se ejecuta.
    //  · Misma clave con otros datos: 409.
    //  · Un error (4xx/5xx) deshace todo, también la clave: se puede corregir y reintentar.
    //  · Límite documentado: la clave dura 48 horas; después, un reintento cuenta como una operación nueva.
    //
    // La transacción es READ COMMITTED: la revisión del periodo y de la caja que hacen los servicios dentro del
    // protocolo de bloqueo (IBloqueoContable, que reusa esta transacción) siempre ve lo último confirmado, aunque
    // antes del bloqueo de empresa haya habido otras lecturas en la misma transacción.
    public class IdempotenteAttribute : TypeFilterAttribute
    {
        public IdempotenteAttribute() : base(typeof(IdempotenteFilter)) { }
    }

    public class IdempotenteFilter : IAsyncActionFilter
    {
        private static readonly TimeSpan Vigencia = TimeSpan.FromHours(48);
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

        private readonly AgendaProDbContext _db;
        private readonly ITenantGuard _tenant;

        public IdempotenteFilter(AgendaProDbContext db, ITenantGuard tenant)
        {
            _db = db;
            _tenant = tenant;
        }

        private static ObjectResult Conflicto(string m) => new(new { message = m, code = "Idempotencia" }) { StatusCode = StatusCodes.Status409Conflict };

        private static IActionResult Respuesta(IdempotencyKey previa, string huella, HttpContext http)
        {
            if (previa.RequestHash != huella)
                return Conflicto("Esa operación ya se registró con otros datos. Cierra la ventana y vuelve a abrirla.");
            http.Response.Headers["Idempotent-Replay"] = "true";
            return new ContentResult { Content = previa.ResponseJson ?? "null", ContentType = "application/json; charset=utf-8", StatusCode = previa.StatusCode };
        }

        private Task<IdempotencyKey?> PreviaAsync(Guid b, string clave) =>
            _db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(x => x.BusinessId == b && x.Key == clave && x.StatusCode > 0);

        public async Task OnActionExecutionAsync(ActionExecutingContext ctx, ActionExecutionDelegate next)
        {
            var clave = ctx.HttpContext.Request.Headers[Auditoria.CabeceraClave].ToString().Trim();
            if (clave.Length == 0)
            {
                ctx.Result = new BadRequestObjectResult(new
                {
                    message = "Falta la clave de la operación. Actualiza la página y vuelve a intentarlo.",
                    code = "Idempotencia"
                });
                return;
            }
            if (clave.Length > 80) { ctx.Result = new BadRequestObjectResult(new { message = "La clave de la operación es demasiado larga." }); return; }

            var b = _tenant.BusinessId;
            var req = ctx.HttpContext.Request;
            var huella = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{req.Method} {req.Path}|{_tenant.UserId}|{JsonSerializer.Serialize(ctx.ActionArguments, Web)}"))).ToLowerInvariant();
            var ahora = DateTime.UtcNow;

            // Ya registrada (fuera de la transacción: aquí no hay que bloquear nada)
            if (await PreviaAsync(b, clave) is { } previa) { ctx.Result = Respuesta(previa, huella, ctx.HttpContext); return; }
            await _db.IdempotencyKeys.Where(x => x.BusinessId == b && x.CreatedAt < ahora - Vigencia).ExecuteDeleteAsync();

            await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            try
            {
                // Reserva: INSERT directo (sin la lectura que EF agrega para la columna autonumérica). Si otra petición con
                // la misma clave está en curso, este INSERT espera a que termine; si ella confirmó, falla por clave repetida.
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO IdempotencyKeys (BusinessId, `Key`, RequestHash, StatusCode, CreatedAt) VALUES ({b}, {clave}, {huella}, 0, {ahora})");
            }
            catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
            {
                await tx.RollbackAsync();
                ctx.Result = await PreviaAsync(b, clave) is { } ya
                    ? Respuesta(ya, huella, ctx.HttpContext)
                    : Conflicto("Esta operación se está registrando. Espera un momento y actualiza.");
                return;
            }

            var hecho = await next();

            int estado = hecho.Exception != null && !hecho.ExceptionHandled ? 500 : hecho.Result switch
            {
                ObjectResult o => o.StatusCode ?? StatusCodes.Status200OK,
                IStatusCodeActionResult s => s.StatusCode ?? StatusCodes.Status200OK,
                _ => StatusCodes.Status200OK
            };
            if (estado is >= 200 and < 300)
            {
                // La respuesta se guarda en la misma transacción que el movimiento, y recién ahí se confirma todo
                var json = hecho.Result is ObjectResult r ? JsonSerializer.Serialize(r.Value, Web) : "null";
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE IdempotencyKeys SET StatusCode = {estado}, ResponseJson = {json} WHERE BusinessId = {b} AND `Key` = {clave}");
                // Prueba de caídas (solo Development): cortar sin responder antes de confirmar deshace todo; después, ya quedó
                if (PuntoDePrueba.Caida == "antes") { ctx.HttpContext.Abort(); return; }
                await tx.CommitAsync();
                if (PuntoDePrueba.Caida == "despues") ctx.HttpContext.Abort();
            }
            else
                await tx.RollbackAsync();
        }
    }
}
