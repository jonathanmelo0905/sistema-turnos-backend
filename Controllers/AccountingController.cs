using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using AgendaApp.Services.Contabilidad;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Contabilidad (docs/CONTABILIDAD.md). Ver: accounting.view o accounting.manage. Gestionar: accounting.manage.
    // Anular un cierre: solo el dueño. Cobrar un turno: quien lo atiende, quien gestiona el equipo o la contabilidad.
    // "Mis pagos" (me/payslips): cada persona ve solo sus comprobantes, sin permiso.
    [ApiController]
    [Route("api/accounting")]
    [Authorize]
    public class AccountingController : ControllerBase
    {
        private readonly IContabilidadService _conta;
        private readonly ICierresService _cierres;
        private readonly ITenantGuard _tenant;

        public AccountingController(IContabilidadService conta, ICierresService cierres, ITenantGuard tenant)
        {
            _conta = conta;
            _cierres = cierres;
            _tenant = tenant;
        }

        private Guid B => _tenant.BusinessId;
        private Guid U => _tenant.UserId;

        private Task<bool> PuedeGestionar() => _tenant.HasPermissionAsync(PermissionCodes.AccountingManage);
        private async Task<bool> PuedeVer() =>
            await _tenant.HasPermissionAsync(PermissionCodes.AccountingView) || await PuedeGestionar();

        private ObjectResult Prohibido(string mensaje) => StatusCode(StatusCodes.Status403Forbidden, new { message = mensaje });
        private ObjectResult SinVer() => Prohibido("No tienes permiso para ver la contabilidad. Pídeselo al dueño en Equipo › Permisos.");
        private ObjectResult SinGestionar() => Prohibido("No tienes permiso para gestionar la contabilidad. Pídeselo al dueño en Equipo › Permisos.");

        private ActionResult Responder<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => Prohibido(r.Error!),
            _ => BadRequest(r.Error)
        };

        private static (DateTime From, DateTime To) Rango(DateTime? from, DateTime? to)
        {
            var hoy = FechaColombia.Hoy;
            var desde = (from ?? new DateTime(hoy.Year, hoy.Month, 1)).Date;
            var hasta = (to ?? hoy).Date;
            return hasta < desde ? (hasta, desde) : (desde, hasta);
        }

        // ── Ajustes y permisos

        [HttpGet("settings")]
        public async Task<ActionResult> GetSettings()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(new
            {
                settings = await _conta.AjustesAsync(B),
                canManage = await PuedeGestionar(),
                canVoidClosures = _tenant.IsOwner,
                methods = PaymentMethods.Todos,
                today = FechaColombia.Hoy
            });
        }

        [HttpPut("settings")]
        public async Task<ActionResult> PutSettings([FromBody] AjustesContablesDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            await _conta.GuardarAjustesAsync(B, dto);
            return Ok(await _conta.AjustesAsync(B));
        }

        // ── Resumen

        [HttpGet("summary")]
        public async Task<ActionResult<ResumenContableDto>> Summary([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var (d, h) = Rango(from, to);
            return Ok(await _cierres.ResumenAsync(B, d, h));
        }

        // ── Cobros de un turno (los ve todo el equipo que ve el turno)

        [HttpGet("appointments/{id:guid}/payments")]
        public async Task<ActionResult> AppointmentPayments(Guid id) =>
            Responder(await _conta.CobrosTurnoAsync(B, id, U, await PuedeGestionar()));

        [HttpPost("appointments/{id:guid}/payments")]
        public async Task<ActionResult> Charge(Guid id, [FromBody] CobroCrearDto dto) =>
            Responder(await _conta.CobrarAsync(B, id, U, await PuedeGestionar(), dto));

        [HttpPost("payments/{id:guid}/void")]
        public async Task<ActionResult> VoidPayment(Guid id, [FromBody] AnularDto dto) =>
            Responder(await _conta.AnularCobroAsync(B, id, U, await PuedeGestionar(), dto.Reason));

        // ── Gastos

        [HttpGet("expense-categories")]
        public async Task<ActionResult> Categories()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.CategoriasAsync(B));
        }

        [HttpPost("expense-categories")]
        public async Task<ActionResult> CreateCategory([FromBody] CategoriaGastoGuardarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarCategoriaAsync(B, null, dto));
        }

        [HttpPut("expense-categories/{id:guid}")]
        public async Task<ActionResult> UpdateCategory(Guid id, [FromBody] CategoriaGastoGuardarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarCategoriaAsync(B, id, dto));
        }

        [HttpGet("expenses")]
        public async Task<ActionResult> Expenses([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var (d, h) = Rango(from, to);
            if ((h - d).TotalDays > 366) d = h.AddDays(-366);
            return Ok(await _conta.GastosAsync(B, d, h));
        }

        [HttpPost("expenses")]
        public async Task<ActionResult> CreateExpense([FromBody] GastoGuardarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarGastoAsync(B, null, U, dto));
        }

        [HttpPut("expenses/{id:guid}")]
        public async Task<ActionResult> UpdateExpense(Guid id, [FromBody] GastoGuardarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarGastoAsync(B, id, U, dto));
        }

        [HttpPost("expenses/{id:guid}/void")]
        public async Task<ActionResult> VoidExpense(Guid id, [FromBody] AnularDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.AnularGastoAsync(B, id, U, dto.Reason));
        }

        // ── Caja

        [HttpGet("cash/{date}")]
        public async Task<ActionResult> CashDay(DateTime date)
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.CajaAsync(B, date));
        }

        [HttpPost("cash/{date}/close")]
        public async Task<ActionResult> CloseCash(DateTime date, [FromBody] CajaCerrarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.CuadrarCajaAsync(B, date, U, dto));
        }

        [HttpGet("cash")]
        public async Task<ActionResult> CashHistory([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var (d, h) = Rango(from ?? FechaColombia.Hoy.AddDays(-30), to);
            return Ok(await _conta.CuadresAsync(B, d, h));
        }

        // ── Pago al equipo

        [HttpGet("workers")]
        public async Task<ActionResult> Workers()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.TrabajadoresAsync(B));
        }

        [HttpGet("workers/{id:guid}/pay-profile")]
        public async Task<ActionResult> PayProfile(Guid id)
        {
            if (!await PuedeVer()) return SinVer();
            return Responder(await _conta.PerfilAsync(B, id));
        }

        [HttpPut("workers/{id:guid}/pay-profile")]
        public async Task<ActionResult> SavePayProfile(Guid id, [FromBody] EsquemaPagoDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarPerfilAsync(B, id, U, _tenant.IsOwner, dto));
        }

        [HttpPost("workers/{id:guid}/simulate")]
        public async Task<ActionResult> Simulate(Guid id, [FromBody] SimularDto dto)
        {
            if (!await PuedeVer()) return SinVer();
            return Responder(await _conta.SimularAsync(B, id, dto));
        }

        [HttpGet("advances")]
        public async Task<ActionResult> Advances([FromQuery] Guid? userId)
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.AnticiposAsync(B, userId));
        }

        [HttpPost("workers/{id:guid}/advances")]
        public async Task<ActionResult> CreateAdvance(Guid id, [FromBody] AnticipoCrearDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.CrearAnticipoAsync(B, id, U, dto));
        }

        [HttpPost("advances/{id:guid}/void")]
        public async Task<ActionResult> VoidAdvance(Guid id, [FromBody] AnularDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.AnularAnticipoAsync(B, id, dto.Reason));
        }

        // ── Cierres

        [HttpGet("closures")]
        public async Task<ActionResult> Closures()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _cierres.ListarAsync(B));
        }

        [HttpPost("closures/preview")]
        public async Task<ActionResult> Preview([FromBody] CierrePedidoDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _cierres.VistaPreviaAsync(B, dto));
        }

        [HttpPost("closures")]
        public async Task<ActionResult> CreateClosure([FromBody] CierrePedidoDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _cierres.CrearAsync(B, U, dto));
        }

        [HttpGet("closures/{id:guid}")]
        public async Task<ActionResult> Closure(Guid id)
        {
            if (!await PuedeVer()) return SinVer();
            var c = await _cierres.DetalleAsync(B, id);
            return c == null ? NotFound("Cierre no encontrado.") : Ok(c);
        }

        [HttpPost("closures/{id:guid}/void")]
        public async Task<ActionResult> VoidClosure(Guid id, [FromBody] AnularCierreDto dto)
        {
            if (!_tenant.IsOwner) return Prohibido("Solo el dueño puede anular un cierre.");
            return Responder(await _cierres.AnularAsync(B, id, U, dto));
        }

        [HttpGet("payslips/{id:guid}")]
        public async Task<ActionResult> Payslip(Guid id)
        {
            if (!await PuedeVer()) return SinVer();
            var c = await _cierres.ComprobanteAsync(B, id, null);
            return c == null ? NotFound("Comprobante no encontrado.") : Ok(c);
        }

        // ── Mis pagos

        [HttpGet("me/payslips")]
        public async Task<ActionResult> MyPayslips() => Ok(await _cierres.ComprobantesAsync(B, U));

        [HttpGet("me/payslips/{id:guid}")]
        public async Task<ActionResult> MyPayslip(Guid id)
        {
            var c = await _cierres.ComprobanteAsync(B, id, U);
            return c == null ? NotFound("Comprobante no encontrado.") : Ok(c);
        }
    }
}
