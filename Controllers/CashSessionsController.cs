using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Middleware;
using AgendaApp.Services;
using AgendaApp.Services.Contabilidad;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Sesiones de caja (docs/FINANZAS.md, F3). Ver: quien ve la contabilidad o opera la caja.
    // Operar (abrir, relevar, movimientos y cerrar): dueño, "Operar caja" (cash.operate) o "Gestionar contabilidad".
    [ApiController]
    [Route("api/accounting/cash-sessions")]
    [Authorize]
    public class CashSessionsController : ControllerBase
    {
        private readonly ICajaService _caja;
        private readonly ITenantGuard _tenant;

        public CashSessionsController(ICajaService caja, ITenantGuard tenant)
        {
            _caja = caja;
            _tenant = tenant;
        }

        private Guid B => _tenant.BusinessId;
        private Guid U => _tenant.UserId;

        private async Task<bool> PuedeOperar() =>
            await _tenant.HasPermissionAsync(PermissionCodes.CashOperate) || await _tenant.HasPermissionAsync(PermissionCodes.AccountingManage);
        private async Task<bool> PuedeVer() =>
            await PuedeOperar() || await _tenant.HasPermissionAsync(PermissionCodes.AccountingView);

        private ObjectResult Prohibido(string m) => StatusCode(StatusCodes.Status403Forbidden, new { message = m });
        private ObjectResult SinVer() => Prohibido("No tienes permiso para ver la caja. Pídeselo al dueño en Equipo › Permisos.");
        private ObjectResult SinOperar() => Prohibido("No tienes permiso para operar la caja. Pídele al dueño el permiso \"Operar la caja\".");

        private ActionResult Responder<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict when r.Code != null => Conflict(new { message = r.Error, code = r.Code, amount = r.Amount }),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => Prohibido(r.Error!),
            _ => BadRequest(r.Error)
        };

        // ── Caja fuerte T2: responsable con entrega y aceptación
        [HttpGet("safe/custody")]
        public async Task<ActionResult> Custody()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _caja.CustodiaAsync(B, U, _tenant.IsOwner, await PuedeOperar()));
        }

        [HttpPost("safe/custody/offer"), Idempotente]
        public async Task<ActionResult> OfferCustody([FromBody] OfrecerCustodiaDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.OfrecerCustodiaAsync(B, U, _tenant.IsOwner, dto));
        }

        [HttpPost("safe/custody/{id:guid}/accept")]
        public async Task<ActionResult> AcceptCustody(Guid id, [FromBody] DecidirCustodiaDto? dto) =>
            Responder(await _caja.DecidirCustodiaAsync(B, id, U, _tenant.IsOwner, SafeCustodyStatus.Accepted, dto?.Note));

        [HttpPost("safe/custody/{id:guid}/reject")]
        public async Task<ActionResult> RejectCustody(Guid id, [FromBody] DecidirCustodiaDto? dto) =>
            Responder(await _caja.DecidirCustodiaAsync(B, id, U, _tenant.IsOwner, SafeCustodyStatus.Rejected, dto?.Note));

        [HttpPost("safe/custody/{id:guid}/cancel")]
        public async Task<ActionResult> CancelCustody(Guid id, [FromBody] DecidirCustodiaDto? dto) =>
            Responder(await _caja.DecidirCustodiaAsync(B, id, U, _tenant.IsOwner, SafeCustodyStatus.Cancelled, dto?.Note));

        [HttpGet("current")]
        public async Task<ActionResult> Current()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _caja.EstadoAsync(B, await PuedeOperar(), _tenant.IsOwner));
        }

        [HttpGet]
        public async Task<ActionResult> List([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var hasta = (to ?? FechaColombia.Hoy).Date;
            var desde = (from ?? hasta.AddDays(-30)).Date;
            if ((hasta - desde).TotalDays > 366) desde = hasta.AddDays(-366);
            return Ok(await _caja.ListarAsync(B, desde, hasta));
        }

        [HttpGet("{id:guid}")]
        public async Task<ActionResult> Detail(Guid id)
        {
            if (!await PuedeVer()) return SinVer();
            var s = await _caja.DetalleAsync(B, id);
            return s == null ? NotFound("Caja no encontrada.") : Ok(s);
        }

        [HttpPost("open"), Idempotente]
        public async Task<ActionResult> Open([FromBody] AbrirCajaDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.AbrirAsync(B, U, dto, _tenant.IsOwner));
        }

        [HttpPost("{id:guid}/handover"), Idempotente]
        public async Task<ActionResult> Handover(Guid id, [FromBody] RelevoCajaDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.RelevarAsync(B, id, U, dto));
        }

        [HttpPost("{id:guid}/movements"), Idempotente]
        public async Task<ActionResult> Movement(Guid id, [FromBody] MovimientoCajaDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.MovimientoAsync(B, id, U, dto));
        }

        [HttpPost("{id:guid}/movements/{movementId:guid}/void")]
        public async Task<ActionResult> VoidMovement(Guid id, Guid movementId, [FromBody] AnularDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.AnularMovimientoAsync(B, id, movementId, U, dto.Reason));
        }

        // T8: modo contingencia (solo el dueño; vence al abrir la caja o a las 24 h)
        [HttpPost("contingency")]
        public async Task<ActionResult> StartContingency([FromBody] EncenderContingenciaDto dto) =>
            Responder(await _caja.EncenderContingenciaAsync(B, U, _tenant.IsOwner, dto.Reason));

        [HttpPost("contingency/end")]
        public async Task<ActionResult> EndContingency() =>
            Responder(await _caja.TerminarContingenciaAsync(B, U, _tenant.IsOwner));

        // T7: servicios finalizados del día de la caja sin cobro y sin decisión (no dejan cerrarla)
        [HttpGet("{id:guid}/unpaid")]
        public async Task<ActionResult> Unpaid(Guid id)
        {
            if (!await PuedeVer()) return SinVer();
            var s = await _caja.DetalleAsync(B, id);
            if (s == null) return NotFound("Caja no encontrada.");
            return Ok(await _caja.ConSaldoAsync(B, s.BusinessDate, s.BusinessDate, null, true));
        }

        [HttpPost("{id:guid}/close"), Idempotente]
        public async Task<ActionResult> Close(Guid id, [FromBody] CerrarCajaDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.CerrarAsync(B, id, U, dto));
        }

        // Caja fuerte y pendiente de consignar (T5). Rutas fuera de una sesión: api/accounting/cash-sessions/safe
        [HttpGet("safe")]
        public async Task<ActionResult> Safe([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var hasta = (to ?? FechaColombia.Hoy).Date;
            var desde = (from ?? hasta.AddDays(-30)).Date;
            if ((hasta - desde).TotalDays > 366) desde = hasta.AddDays(-366);
            return Ok(await _caja.CajaFuerteAsync(B, desde, hasta, await PuedeOperar(), U, _tenant.IsOwner));
        }

        [HttpPost("safe/deposits"), Idempotente]
        public async Task<ActionResult> Deposit([FromBody] ConsignacionDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.ConsignarAsync(B, U, dto, _tenant.IsOwner));
        }

        [HttpPost("safe/deposits/{id:guid}/void")]
        public async Task<ActionResult> VoidDeposit(Guid id, [FromBody] AnularDto dto)
        {
            if (!await PuedeOperar()) return SinOperar();
            return Responder(await _caja.AnularConsignacionAsync(B, id, U, dto.Reason));
        }
    }
}
