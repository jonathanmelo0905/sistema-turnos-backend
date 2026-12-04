using Microsoft.EntityFrameworkCore;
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
    // Contabilidad (docs/CONTABILIDAD.md). Ver: accounting.view o accounting.manage. Gestionar: accounting.manage.
    // Registrar gastos: accounting.manage o expenses.register (este, solo de hoy y corrige solo los suyos de hoy).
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
        private readonly AgendaApp.Services.Auditoria.IAuditoria _audit;
        private readonly AgendaProDbContext _db;
        private readonly INominaService _nomina;

        public AccountingController(IContabilidadService conta, ICierresService cierres, ITenantGuard tenant,
            AgendaApp.Services.Auditoria.IAuditoria audit, AgendaProDbContext db, INominaService nomina)
        {
            _nomina = nomina;
            _conta = conta;
            _cierres = cierres;
            _tenant = tenant;
            _audit = audit;
            _db = db;
        }

        private Guid B => _tenant.BusinessId;
        private Guid U => _tenant.UserId;

        private Task<bool> PuedeGestionar() => _tenant.HasPermissionAsync(PermissionCodes.AccountingManage);
        private async Task<bool> PuedeVer() =>
            await _tenant.HasPermissionAsync(PermissionCodes.AccountingView) || await PuedeGestionar();

        private ObjectResult Prohibido(string mensaje) => StatusCode(StatusCodes.Status403Forbidden, new { message = mensaje });
        private ObjectResult SinVer() => Prohibido("No tienes permiso para ver la contabilidad. Pídeselo al dueño en Equipo › Permisos.");
        private Task<bool> RegistraGastos() => _tenant.HasPermissionAsync(PermissionCodes.ExpensesRegister);
        private ObjectResult SinGastos() => Prohibido("No tienes permiso para registrar gastos. Pídeselo al dueño en Equipo › Permisos.");
        private ObjectResult SinGestionar() => Prohibido("No tienes permiso para gestionar la contabilidad. Pídeselo al dueño en Equipo › Permisos.");

        private ActionResult Responder<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict when r.Code != null => Conflict(new { message = r.Error, code = r.Code, amount = r.Amount }),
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
            // Quien solo opera la caja (cash.operate) o solo registra gastos (expenses.register) entra a Contabilidad, pero solo
            // a la pestaña Caja o Gastos
            var ver = await PuedeVer();
            var gestiona = await PuedeGestionar();
            var operaCaja = await _tenant.HasPermissionAsync(PermissionCodes.CashOperate);
            var registraGastos = await RegistraGastos();
            if (!ver && !operaCaja && !registraGastos) return SinVer();
            return Ok(new
            {
                settings = await _conta.AjustesAsync(B),
                canView = ver,
                canManage = gestiona,
                canOperateCash = gestiona || operaCaja,
                canRegisterExpenses = gestiona || registraGastos,
                canVoidClosures = _tenant.IsOwner,
                methods = PaymentMethods.Todos,
                today = FechaColombia.Hoy,
                // Periodos cerrados vigentes: el panel no ofrece esas fechas para gastos, anticipos ni cierres nuevos
                closedRanges = (await _cierres.ListarAsync(B)).Where(c => c.VoidedAt == null && c.ReplacedByClosureId == null)
                    .Select(c => new { c.Code, c.From, c.To }).OrderBy(c => c.From).ToList()
            });
        }

        [HttpPut("settings")]
        public async Task<ActionResult> PutSettings([FromBody] AjustesContablesDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            await _conta.GuardarAjustesAsync(B, U, dto);
            return Ok(await _conta.AjustesAsync(B));
        }

        // ── Resumen

        // Caja fuerte T4: "¿Dónde está el dinero?" (resultado del periodo, efectivo y medios digitales). Ver la contabilidad.
        [HttpGet("money-flow")]
        public async Task<ActionResult<FlujoDineroDto>> MoneyFlow([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromServices] IFlujoDinero flujo)
        {
            if (!await PuedeVer()) return SinVer();
            var (d, h) = Rango(from, to);
            if ((h - d).TotalDays > 366) d = h.AddDays(-366);
            return Ok(await flujo.CalcularAsync(B, d, h));
        }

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
            Responder(await _conta.CobrosTurnoAsync(B, id, U, await PuedeGestionar(), await PuedeVer()));

        [HttpPost("appointments/{id:guid}/payments"), Idempotente]
        public async Task<ActionResult> Charge(Guid id, [FromBody] CobroCrearDto dto) =>
            Responder(await _conta.CobrarAsync(B, id, U, await PuedeGestionar(), dto));

        // §5.4: fijar el valor de un servicio a cotizar (lo hace quien puede cobrar)
        [HttpPost("appointments/{id:guid}/quote")]
        public async Task<ActionResult> Quote(Guid id, [FromBody] CotizacionDto dto) =>
            Responder(await _conta.FijarCotizacionAsync(B, id, U, await PuedeGestionar(), dto));

        // §5.5: cobro menor al valor del servicio (descuento manual con motivo; lo hace quien puede cobrar)
        [HttpPost("appointments/{id:guid}/discount")]
        public async Task<ActionResult> ManualDiscount(Guid id, [FromBody] DescuentoManualDto dto) =>
            Responder(await _conta.DescuentoManualAsync(B, id, U, await PuedeGestionar(), dto));

        [HttpPost("appointments/{id:guid}/discount/remove")]
        public async Task<ActionResult> RemoveManualDiscount(Guid id, [FromBody] QuitarDescuentoDto dto) =>
            Responder(await _conta.QuitarDescuentoManualAsync(B, id, U, await PuedeGestionar(), dto));

        // T7: pendiente, cortesía o no pagó (o quitar la decisión con status null)
        [HttpPost("appointments/{id:guid}/charge-status")]
        public async Task<ActionResult> ChargeStatus(Guid id, [FromBody] EstadoCobroDto dto) =>
            Responder(await _conta.DecidirCobroAsync(B, id, U, await PuedeGestionar(), await _tenant.HasPermissionAsync(PermissionCodes.CashOperate), dto));

        // T7: servicios finalizados con saldo (por cobrar a clientes), por rango o por cliente
        [HttpGet("receivables")]
        public async Task<ActionResult> Receivables([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? clientId)
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.ConSaldoAsync(B, from, to, clientId, false));
        }

        // T10: documentos de ajuste de ingreso y gasto (ver: quien ve la contabilidad; crear y anular: quien la gestiona)
        [HttpGet("adjustments")]
        public async Task<ActionResult> Adjustments([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? sourceId,
            [FromServices] IAjustesService ajustes)
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await ajustes.ListarAsync(B, from, to, sourceId));
        }

        [HttpPost("adjustments"), Idempotente]
        public async Task<ActionResult> CreateAdjustment([FromBody] AjusteCrearDto dto, [FromServices] IAjustesService ajustes)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await ajustes.CrearAsync(B, U, _tenant.IsOwner, dto));
        }

        [HttpPost("adjustments/{id:guid}/void")]
        public async Task<ActionResult> VoidAdjustment(Guid id, [FromBody] AnularDto dto, [FromServices] IAjustesService ajustes)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await ajustes.AnularAsync(B, id, U, dto.Reason));
        }

        // T8: cobros sin caja por regularizar y pasar uno a la caja abierta (quien gestiona la contabilidad)
        [HttpGet("without-cash")]
        public async Task<ActionResult> WithoutCash()
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.SinCajaAsync(B));
        }

        [HttpPost("payments/{id:guid}/assign-session")]
        public async Task<ActionResult> AssignSession(Guid id, [FromBody] EstadoCobroDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            var r = await _conta.PasarACajaAsync(B, id, U, dto.Note ?? "");
            return r.ErrorType switch
            {
                ServiceErrorType.None => Ok(r.Data),
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                _ => BadRequest(r.Error)
            };
        }

        [HttpPost("payments/{id:guid}/void")]
        public async Task<ActionResult> VoidPayment(Guid id, [FromBody] AnularDto dto) =>
            Responder(await _conta.AnularCobroAsync(B, id, U, await PuedeGestionar(), dto.Reason));

        // ── Gastos

        [HttpGet("expense-categories")]
        public async Task<ActionResult> Categories()
        {
            if (!await PuedeVer() && !await RegistraGastos()) return SinVer();
            return Ok(await _conta.CategoriasAsync(B));
        }

        [HttpPost("expense-categories"), Idempotente]
        public async Task<ActionResult> CreateCategory([FromBody] CategoriaGastoGuardarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarCategoriaAsync(B, null, U, dto));
        }

        [HttpPut("expense-categories/{id:guid}")]
        public async Task<ActionResult> UpdateCategory(Guid id, [FromBody] CategoriaGastoGuardarDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.GuardarCategoriaAsync(B, id, U, dto));
        }

        [HttpGet("expenses")]
        public async Task<ActionResult> Expenses([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            // Con ver la contabilidad, todos; con solo registrar gastos, los que registró él
            var ver = await PuedeVer();
            if (!ver && !await RegistraGastos()) return SinVer();
            var (d, h) = Rango(from, to);
            if ((h - d).TotalDays > 366) d = h.AddDays(-366);
            var lista = await _conta.GastosAsync(B, d, h, ver ? null : U);
            foreach (var g in lista) g.Mine = g.RecordedByUserId == U;
            return Ok(lista);
        }

        // Quien solo registra gastos (expenses.register, sin accounting.manage): fecha de hoy y, al editar o anular, solo
        // los que registró él mismo y de hoy. Devuelve el error o null si puede seguir.
        private async Task<ActionResult?> ReglaGastoPropioAsync(Guid? id, DateTime? fecha)
        {
            if (await PuedeGestionar()) return null;
            if (!await RegistraGastos()) return SinGastos();
            var hoy = FechaColombia.Hoy;
            if (fecha != null && fecha.Value.Date != hoy)
                return BadRequest("Solo puedes registrar gastos con la fecha de hoy. Uno de otro día lo registra quien gestiona la contabilidad.");
            if (id == null) return null;
            var e = await _db.Expenses.AsNoTracking().Where(x => x.ExpenseId == id && x.BusinessId == B)
                .Select(x => new { x.RecordedByUserId, x.Date }).FirstOrDefaultAsync();
            if (e == null) return NotFound("Gasto no encontrado.");
            if (e.RecordedByUserId != U || e.Date.Date != hoy)
                return Prohibido("Solo puedes corregir o anular los gastos que registraste hoy. Los demás los corrige quien gestiona la contabilidad.");
            return null;
        }

        private ActionResult ResponderGasto(ServiceResult<GastoDto> r)
        {
            if (r.Data != null) r.Data.Mine = r.Data.RecordedByUserId == U;
            return Responder(r);
        }

        [HttpPost("expenses"), Idempotente]
        public async Task<ActionResult> CreateExpense([FromBody] GastoGuardarDto dto)
        {
            if (await ReglaGastoPropioAsync(null, dto.Date) is { } no) return no;
            return ResponderGasto(await _conta.GuardarGastoAsync(B, null, U, dto));
        }

        [HttpPut("expenses/{id:guid}")]
        public async Task<ActionResult> UpdateExpense(Guid id, [FromBody] GastoGuardarDto dto)
        {
            if (await ReglaGastoPropioAsync(id, dto.Date) is { } no) return no;
            return ResponderGasto(await _conta.GuardarGastoAsync(B, id, U, dto));
        }

        [HttpPost("expenses/{id:guid}/void")]
        public async Task<ActionResult> VoidExpense(Guid id, [FromBody] AnularDto dto)
        {
            if (await ReglaGastoPropioAsync(id, null) is { } no) return no;
            return ResponderGasto(await _conta.AnularGastoAsync(B, id, U, dto.Reason));
        }

        // ── Caja

        [HttpGet("cash/{date}")]
        public async Task<ActionResult> CashDay(DateTime date)
        {
            if (!await PuedeVer()) return SinVer();
            return Ok(await _conta.CajaAsync(B, date));
        }

        [HttpPost("cash/{date}/close"), Idempotente]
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

        // Libro de propinas por persona (T6)
        [HttpGet("tips")]
        public async Task<ActionResult> Tips([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var (d, h) = Rango(from ?? new DateTime(FechaColombia.Hoy.Year, FechaColombia.Hoy.Month, 1), to);
            return Ok(await _conta.LibroPropinasAsync(B, d, h));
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

        // T14: ver el documento y la cuenta completos exige gestionar la contabilidad y queda en la bitácora
        [HttpPost("workers/{id:guid}/personal-data")]
        public async Task<ActionResult> RevealPersonalData(Guid id)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.RevelarDatosAsync(B, U, id, null));
        }

        [HttpPost("payslips/{id:guid}/personal-data")]
        public async Task<ActionResult> RevealPayslipPersonalData(Guid id)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.RevelarDatosAsync(B, U, null, id));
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

        [HttpPost("workers/{id:guid}/advances"), Idempotente]
        public async Task<ActionResult> CreateAdvance(Guid id, [FromBody] AnticipoCrearDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.CrearAnticipoAsync(B, id, U, dto));
        }

        [HttpPost("advances/{id:guid}/void")]
        public async Task<ActionResult> VoidAdvance(Guid id, [FromBody] AnularDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _conta.AnularAnticipoAsync(B, id, U, dto.Reason));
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

        // T12: un descuento lleva su tipo, la autorización del trabajador y, si es multa, la pone el dueño
        private string? DescuentosInvalidos(IEnumerable<AjusteDto> ajustes) =>
            ajustes.Select(a => DeductionKinds.Validar(a.Type, a.Kind, a.Group, a.WorkerConsent, a.ConsentNote, _tenant.IsOwner)).FirstOrDefault(e => e != null);

        [HttpPost("closures"), Idempotente]
        public async Task<ActionResult> CreateClosure([FromBody] CierrePedidoDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            if (DescuentosInvalidos(dto.Adjustments) is { } malo) return BadRequest(malo);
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

        // ── Bitácora financiera (dueño o quien gestiona la contabilidad)

        [HttpGet("audit")]
        public async Task<ActionResult> Audit([FromQuery] string? entity, [FromQuery] Guid? entityId, [FromQuery] DateTime? from,
            [FromQuery] DateTime? to, [FromQuery] Guid? userId, [FromQuery] int take = 200)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            // from/to son días de Colombia; la bitácora guarda la hora en UTC
            DateTime? Utc(DateTime? d) => d == null ? null : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(d.Value.Date, DateTimeKind.Unspecified), FechaColombia.Zona);
            return Ok(await _audit.ListarAsync(B, string.IsNullOrWhiteSpace(entity) ? null : entity.Trim(), entityId,
                Utc(from), Utc(to?.AddDays(1)), userId, take));
        }

        [HttpGet("audit/verify")]
        public async Task<ActionResult> VerifyAudit()
        {
            if (!await PuedeGestionar()) return SinGestionar();
            var r = await AgendaApp.Services.Auditoria.Auditoria.VerificarAsync(_db, B);
            return Ok(new VerificacionAuditoriaDto { Records = r.Filas, Intact = r.Integra, Problem = r.Problema });
        }

        // T16 (REGLAS-CONTABLES §11): exportación para el contador (ZIP con 12 CSV, diccionario, guía y manifiesto).
        // Trae la bitácora: solo quien gestiona la contabilidad. Queda registrada con el hash del manifiesto.
        [HttpGet("export")]
        public async Task<ActionResult> Export([FromQuery] DateTime from, [FromQuery] DateTime to,
            [FromServices] AgendaApp.Services.Contabilidad.IExportacionContable exportacion)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            if (from == default || to == default) return BadRequest("Elige el periodo (desde y hasta).");
            var (zip, nombre, hash) = await exportacion.GenerarAsync(B, U, from, to);
            Response.Headers["X-Manifest-Sha256"] = hash;
            Response.Headers.AccessControlExposeHeaders = "Content-Disposition, X-Manifest-Sha256";
            return File(zip, "application/zip", nombre);
        }

        // T14: el dueño compara la cadena con el conteo y el hash de un correo de ancla
        [HttpPost("audit/verify-anchor")]
        public async Task<ActionResult> VerifyAnchor([FromBody] VerificarAnclaDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            if (dto.Count < 1 || string.IsNullOrWhiteSpace(dto.Hash) || dto.Hash.Trim().Length != 64)
                return BadRequest("Escribe el número de registros y el hash de 64 caracteres del correo.");
            var r = await AgendaApp.Services.Auditoria.Auditoria.VerificarAnclaAsync(_db, B, dto.Count, dto.Hash);
            return Ok(new VerificacionAuditoriaDto { Records = r.Filas, Intact = r.Integra, Problem = r.Problema });
        }

        // T14: anclas enviadas (las últimas 30)
        [HttpGet("audit/anchors")]
        public async Task<ActionResult> AuditAnchors()
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Ok(await _db.AuditAnchors.AsNoTracking().Where(a => a.BusinessId == B).OrderByDescending(a => a.AnchorId).Take(30)
                .Select(a => new { a.SentAt, a.Count, a.LastHash, a.SentTo }).ToListAsync());
        }

        // Solo desarrollo: envía ya las anclas pendientes (en producción las manda AnclaAuditoriaJob)
        [HttpPost("audit/anchors/run")]
        public async Task<ActionResult> RunAnchors([FromServices] IWebHostEnvironment env, [FromServices] AgendaApp.Services.Auditoria.IAnclaAuditoria anclas)
        {
            if (!env.IsDevelopment()) return NotFound();
            if (!await PuedeGestionar()) return SinGestionar();
            return Ok(new { sent = await anclas.EnviarAsync(B, forzar: true) });
        }

        // ── Ajustes posteriores y cierre rectificativo (F5)

        [HttpPost("closures/{id:guid}/adjustments"), Idempotente]
        public async Task<ActionResult> CreateAdjustment(Guid id, [FromBody] AjustePosteriorCrearDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            if (DeductionKinds.Validar(dto.Type, dto.Kind, dto.Group, dto.WorkerConsent, dto.ConsentNote, _tenant.IsOwner) is { } malo) return BadRequest(malo);
            return Responder(await _cierres.CrearAjusteAsync(B, id, U, dto));
        }

        [HttpPost("closure-adjustments/{id:guid}/void")]
        public async Task<ActionResult> VoidAdjustment(Guid id, [FromBody] AnularDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _cierres.AnularAjusteAsync(B, id, U, dto.Reason));
        }

        [HttpPost("closures/{id:guid}/replace/preview")]
        public async Task<ActionResult> ReplacePreview(Guid id, [FromBody] CierrePedidoDto dto)
        {
            if (!_tenant.IsOwner) return Prohibido("Solo el dueño rectifica un cierre.");
            return Responder(await _cierres.VistaPreviaReemplazoAsync(B, id, dto.Adjustments));
        }

        [HttpPost("closures/{id:guid}/replace"), Idempotente]
        public async Task<ActionResult> Replace(Guid id, [FromBody] ReemplazarCierreDto dto)
        {
            if (!_tenant.IsOwner) return Prohibido("Solo el dueño rectifica un cierre.");
            if (DescuentosInvalidos(dto.Adjustments) is { } malo) return BadRequest(malo);
            return Responder(await _cierres.ReemplazarAsync(B, id, U, dto));
        }

        // ── Pagos de nómina y estado de cuenta (F4)

        [HttpPost("payslips/{id:guid}/payouts"), Idempotente]
        public async Task<ActionResult> CreatePayout(Guid id, [FromBody] PagoNominaCrearDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _nomina.RegistrarAsync(B, id, U, dto));
        }

        [HttpPost("payouts/{id:guid}/void")]
        public async Task<ActionResult> VoidPayout(Guid id, [FromBody] AnularDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _nomina.AnularAsync(B, id, U, dto.Reason));
        }

        [HttpPost("closures/{id:guid}/mark-paid"), Idempotente]
        public async Task<ActionResult> MarkPaid(Guid id, [FromBody] MarcarPagadasDto dto)
        {
            if (!await PuedeGestionar()) return SinGestionar();
            return Responder(await _nomina.MarcarPagadasAsync(B, id, U, dto));
        }

        [HttpGet("workers/{id:guid}/statement")]
        public async Task<ActionResult> Statement(Guid id, [FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            if (!await PuedeVer()) return SinVer();
            var (d, h) = Rango(from, to);
            return Responder(await _nomina.EstadoCuentaAsync(B, id, d, h));
        }

        // Cada persona ve su propio estado de cuenta (decisión del usuario: solo lo suyo)
        [HttpGet("me/statement")]
        public async Task<ActionResult> MyStatement([FromQuery] DateTime? from, [FromQuery] DateTime? to)
        {
            var (d, h) = Rango(from, to);
            return Responder(await _nomina.EstadoCuentaAsync(B, U, d, h));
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
