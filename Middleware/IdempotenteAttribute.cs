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

namespace AgendaApp.Middleware
{
    // [Idempotente] en los POST financieros (docs/FINANZAS.md, F1). Si la petición trae la cabecera
    // Idempotency-Key (el panel genera una por cada ventana abierta):
    //  · la primera vez se ejecuta y, si sale bien (2xx), se guarda la respuesta;
    //  · si llega otra vez con el mismo cuerpo (doble clic, reintento de la red) se devuelve la respuesta guardada
    //    sin registrar nada de nuevo;
    //  · la misma clave con otros datos, o mientras la primera sigue en curso, responde 409.
    // Sin la cabecera todo funciona como antes. Un error (4xx/5xx) libera la clave para poder corregir y reintentar.
    public class IdempotenteAttribute : TypeFilterAttribute
    {
        public IdempotenteAttribute() : base(typeof(IdempotenteFilter)) { }
    }

    public class IdempotenteFilter : IAsyncActionFilter
    {
        private static readonly TimeSpan Vigencia = TimeSpan.FromHours(48);
        private static readonly TimeSpan EnCursoMaximo = TimeSpan.FromMinutes(5);
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

        private readonly AgendaProDbContext _db;
        private readonly ITenantGuard _tenant;

        public IdempotenteFilter(AgendaProDbContext db, ITenantGuard tenant)
        {
            _db = db;
            _tenant = tenant;
        }

        private static ObjectResult Conflicto(string m) => new(new { message = m, code = "Idempotencia" }) { StatusCode = StatusCodes.Status409Conflict };

        public async Task OnActionExecutionAsync(ActionExecutingContext ctx, ActionExecutionDelegate next)
        {
            var clave = ctx.HttpContext.Request.Headers[Auditoria.CabeceraClave].ToString().Trim();
            if (clave.Length == 0) { await next(); return; }
            if (clave.Length > 80) { ctx.Result = new BadRequestObjectResult(new { message = "La clave de la operación es demasiado larga." }); return; }

            var b = _tenant.BusinessId;
            var req = ctx.HttpContext.Request;
            var huella = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"{req.Method} {req.Path}|{_tenant.UserId}|{JsonSerializer.Serialize(ctx.ActionArguments, Web)}"))).ToLowerInvariant();
            var ahora = DateTime.UtcNow;

            var previa = await _db.IdempotencyKeys.AsNoTracking().FirstOrDefaultAsync(x => x.BusinessId == b && x.Key == clave);
            if (previa != null && previa.StatusCode == 0 && previa.CreatedAt < ahora - EnCursoMaximo)
            {
                // Quedó "en curso" por una caída: se libera
                await _db.IdempotencyKeys.Where(x => x.Id == previa.Id).ExecuteDeleteAsync();
                previa = null;
            }
            if (previa != null)
            {
                if (previa.RequestHash != huella)
                    ctx.Result = Conflicto("Esa operación ya se registró con otros datos. Cierra la ventana y vuelve a abrirla.");
                else if (previa.StatusCode == 0)
                    ctx.Result = Conflicto("Esta operación se está registrando. Espera un momento y actualiza.");
                else
                {
                    ctx.HttpContext.Response.Headers["Idempotent-Replay"] = "true";
                    ctx.Result = new ContentResult { Content = previa.ResponseJson ?? "null", ContentType = "application/json; charset=utf-8", StatusCode = previa.StatusCode };
                }
                return;
            }

            var fila = new IdempotencyKey { BusinessId = b, Key = clave, RequestHash = huella, StatusCode = 0, CreatedAt = ahora };
            try
            {
                _db.IdempotencyKeys.Add(fila);
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Otra petición con la misma clave entró justo antes
                ctx.Result = Conflicto("Esta operación se está registrando. Espera un momento y actualiza.");
                return;
            }
            finally
            {
                _db.Entry(fila).State = EntityState.Detached;
            }
            var limite = ahora - Vigencia;
            await _db.IdempotencyKeys.Where(x => x.BusinessId == b && x.CreatedAt < limite).ExecuteDeleteAsync();

            var hecho = await next();

            int? estado = hecho.Exception != null && !hecho.ExceptionHandled ? 500 : hecho.Result switch
            {
                ObjectResult o => o.StatusCode ?? StatusCodes.Status200OK,
                IStatusCodeActionResult s => s.StatusCode ?? StatusCodes.Status200OK,
                _ => StatusCodes.Status200OK
            };
            if (estado is >= 200 and < 300)
            {
                var json = hecho.Result is ObjectResult r ? JsonSerializer.Serialize(r.Value, Web) : "null";
                await _db.IdempotencyKeys.Where(x => x.Id == fila.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.StatusCode, estado.Value).SetProperty(x => x.ResponseJson, json));
            }
            else
                await _db.IdempotencyKeys.Where(x => x.Id == fila.Id).ExecuteDeleteAsync();
        }
    }
}
