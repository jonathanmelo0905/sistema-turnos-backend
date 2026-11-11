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

        public PlatformController(IPlatformService platform, IPasswordResetService reset, IColaCorreosService correos)
        {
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

        // GET: api/platform/businesses?status=Pending|Approved|Rejected (sin status: todas)
        [HttpGet("businesses")]
        public async Task<ActionResult<List<PlatformBusinessDto>>> List([FromQuery] string? status) =>
            Ok(await _platform.ListAsync(status));

        [HttpPost("businesses/{businessId:guid}/approve")]
        public async Task<ActionResult<PlatformBusinessDto>> Approve(Guid businessId) =>
            Responder(await _platform.ApproveAsync(businessId));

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
