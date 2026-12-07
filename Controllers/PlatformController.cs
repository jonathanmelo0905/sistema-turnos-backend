using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Panel de plataforma: solo el operador (rol PlatformAdmin, policy "platform")
    [ApiController]
    [Route("api/platform")]
    [Authorize(Policy = "platform")]
    public class PlatformController : ControllerBase
    {
        private readonly IPlatformService _platform;
        private readonly IPasswordResetService _reset;
        private readonly IColaCorreosService _correos;
        private readonly ISuscripcionService _suscripcion;
        private readonly AgendaApp.Authorization.ITenantGuard _tenant;
        private readonly IWebHostEnvironment _env;

        public PlatformController(IPlatformService platform, IPasswordResetService reset, IColaCorreosService correos,
            ISuscripcionService suscripcion, AgendaApp.Authorization.ITenantGuard tenant, IWebHostEnvironment env)
        {
            _suscripcion = suscripcion;
            _tenant = tenant;
            _env = env;
            _platform = platform;
            _reset = reset;
            _correos = correos;
        }

        // GET: api/platform/emails?status=Pending|Sent|Failed: contadores de la cola y los últimos 30 correos
        [HttpGet("emails")]
        public async Task<ActionResult<ColaCorreosDto>> Emails([FromQuery] string? status) =>
            Ok(await _correos.ResumenAsync(status));

        // Vuelve a encolar los fallidos (tras arreglar el envío)
        [HttpPost("emails/retry-failed")]
        public async Task<ActionResult<ReintentarCorreosDto>> RetryFailed() =>
            Ok(new ReintentarCorreosDto { Requeued = await _correos.ReintentarFallidosAsync() });

        // GET: api/platform/whatsapp?status=Pending|Sent|DryRun|Skipped|Failed: modo actual (sin el token), conteo
        // y los últimos 50 avisos de WhatsApp con su motivo (para ver en pruebas por qué no salió uno)
        [HttpGet("whatsapp")]
        public async Task<ActionResult<AgendaApp.Services.WhatsApp.ColaWhatsAppDto>> WhatsApp(
            [FromQuery] string? status, [FromServices] AgendaApp.Services.WhatsApp.IColaWhatsAppService cola) =>
            Ok(await cola.ResumenAsync(status));

        // GET: api/platform/businesses?status=Pending|Approved|Rejected (sin status: todas)
        [HttpGet("businesses")]
        public async Task<ActionResult<List<PlatformBusinessDto>>> List([FromQuery] string? status) =>
            Ok(await _platform.ListAsync(status));

        [HttpGet("businesses/{businessId:guid}")]
        public async Task<ActionResult<PlatformBusinessDto>> Una(Guid businessId) =>
            await _platform.GetAsync(businessId) is { } b ? Ok(b) : NotFound("No encontramos la empresa.");

        // Cuerpo opcional { setupDays, trialDays, startNow }; sin cuerpo (o vacío), el plan empieza hoy (como antes)
        [HttpPost("businesses/{businessId:guid}/approve")]
        public async Task<ActionResult<PlatformBusinessDto>> Approve(Guid businessId,
            [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] AprobarEmpresaDto? dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _platform.ApproveAsync(businessId, dto));
        }

        // Etapa: extendSetup | endSetup | setTrial | startPlan (409 si no aplica en la etapa actual)
        [HttpPost("businesses/{businessId:guid}/stage")]
        public async Task<ActionResult<PlatformBusinessDto>> Etapa(Guid businessId, [FromBody] EtapaAccionDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var r = await _suscripcion.CambiarEtapaAsync(businessId, dto);
            if (r.ErrorType == ServiceErrorType.NotFound) return NotFound(r.Error);
            if (r.ErrorType == ServiceErrorType.BadRequest) return BadRequest(r.Error);
            if (r.ErrorType == ServiceErrorType.Conflict) return Conflict(r.Error);
            return Ok(await _platform.GetAsync(businessId));
        }

        // Reglas de las cuentas nuevas: días de configuración y días para el primer pago
        [HttpGet("account-settings")]
        public async Task<ActionResult<AjustesCuentasDto>> Ajustes() => Ok(await _suscripcion.AjustesAsync());

        [HttpPut("account-settings")]
        public async Task<ActionResult<AjustesCuentasDto>> GuardarAjustes([FromBody] AjustesCuentasDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Ok(await _suscripcion.GuardarAjustesAsync(dto));
        }

        [HttpPost("businesses/{businessId:guid}/reject")]
        public async Task<ActionResult<PlatformBusinessDto>> Reject(Guid businessId, [FromBody] PlatformRejectDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _platform.RejectAsync(businessId, dto.Reason));
        }

        // Asigna o cambia el plan de la empresa (409 si sus personas activas no caben en el nuevo)
        [HttpPut("businesses/{businessId:guid}/plan")]
        public async Task<ActionResult<PlatformBusinessDto>> CambiarPlan(Guid businessId, [FromBody] PlatformPlanDto dto) =>
            Responder(await _platform.CambiarPlanAsync(businessId, dto.PlanId));

        // Complemento WhatsApp: { enabled, price } (avisos de citas al equipo por WhatsApp; el valor aún no entra al cobro)
        [HttpPut("businesses/{businessId:guid}/whatsapp")]
        public async Task<ActionResult<PlatformBusinessDto>> WhatsAppEmpresa(Guid businessId, [FromBody] PlatformWhatsAppDto dto) =>
            Responder(await _platform.WhatsAppAsync(businessId, dto.Enabled, dto.Price));

        // Pausa el servicio tras un plazo de gracia (por defecto 2 días) y avisa al dueño por correo
        [HttpPost("businesses/{businessId:guid}/pause")]
        public async Task<ActionResult<PlatformBusinessDto>> Pausar(Guid businessId, [FromBody] PlatformPauseDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _platform.PausarAsync(businessId, dto.GraceDays, dto.Note));
        }

        // Quita la pausa (programada o vigente)
        [HttpPost("businesses/{businessId:guid}/resume")]
        public async Task<ActionResult<PlatformBusinessDto>> Reanudar(Guid businessId) =>
            Responder(await _platform.ReanudarAsync(businessId));

        // ---- Suscripciones y pagos ----

        // GET: api/platform/billing/summary?year= — tablero de cobros
        [HttpGet("billing/summary")]
        public async Task<ActionResult<ResumenCobrosDto>> Resumen([FromQuery] int? year) => Ok(await _suscripcion.ResumenAsync(year));

        // GET: api/platform/payments?from=&to=&businessId= — contabilidad (incluye anulados)
        [HttpGet("payments")]
        public async Task<ActionResult<List<PagoDto>>> Pagos([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? businessId) =>
            Ok(await _suscripcion.PagosAsync(businessId, from, to));

        [HttpGet("businesses/{businessId:guid}/payments")]
        public async Task<ActionResult<List<PagoDto>>> PagosDe(Guid businessId) => Ok(await _suscripcion.PagosAsync(businessId, null, null));

        // Confirma un pago: cubre los periodos indicados y corre el próximo pago
        [HttpPost("businesses/{businessId:guid}/payments")]
        public async Task<ActionResult<PagoDto>> RegistrarPago(Guid businessId, [FromBody] PagoCrearDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var r = await _suscripcion.RegistrarPagoAsync(businessId, dto, _tenant.UserId);
            return r.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                _ => Ok(r.Data)
            };
        }

        // Anula (no borra) el último pago vigente de la empresa
        [HttpPost("payments/{paymentId:guid}/void")]
        public async Task<ActionResult<PagoDto>> AnularPago(Guid paymentId, [FromBody] PagoAnularDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var r = await _suscripcion.AnularPagoAsync(paymentId, dto.Reason);
            return r.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                _ => Ok(r.Data)
            };
        }

        // Corrige la suscripción (ciclo, inicio, pagado hasta, precio y hasta cuándo es fijo)
        [HttpPut("businesses/{businessId:guid}/subscription")]
        public async Task<ActionResult<PlatformBusinessDto>> Ajustar(Guid businessId, [FromBody] SuscripcionAjusteDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var r = await _suscripcion.AjustarAsync(businessId, dto);
            if (r.ErrorType == ServiceErrorType.NotFound) return NotFound(r.Error);
            if (r.ErrorType == ServiceErrorType.BadRequest) return BadRequest(r.Error);
            return Ok(await _platform.GetAsync(businessId));
        }

        // POST: api/platform/billing/run?today=AAAA-MM-DD — solo Development: corre los aniversarios con otra fecha (pruebas)
        [HttpPost("billing/run")]
        public async Task<ActionResult<object>> CorrerAniversarios([FromQuery] DateTime? today)
        {
            if (!_env.IsDevelopment()) return NotFound();
            var hoy = today ?? FechaColombia.Hoy;
            var stages = await _suscripcion.RevisarEtapasAsync(hoy);
            return Ok(new { updated = await _suscripcion.RenovarTarifasAsync(hoy), stages });
        }

        // Soporte: envía al dueño el enlace para restablecer su contraseña (24 h, un solo uso)
        [HttpPost("businesses/{businessId:guid}/owner-password-reset")]
        public async Task<ActionResult<PasswordResetSentDto>> OwnerPasswordReset(Guid businessId)
        {
            var r = await _reset.SendToOwnerAsync(businessId);
            return r.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                _ => Ok(r.Data)
            };
        }

        private ActionResult<PlatformBusinessDto> Responder(ServiceResult<PlatformBusinessDto> r) => r.ErrorType switch
        {
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.BadRequest => BadRequest(r.Error),
            _ => Ok(r.Data)
        };
    }
}
