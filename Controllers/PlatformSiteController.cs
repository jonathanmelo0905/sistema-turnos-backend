using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Página web de la plataforma, vista del operador: textos, preguntas frecuentes, planes,
    // solicitudes de contacto y qué logos salen en la web.
    [ApiController]
    [Route("api/platform")]
    [Authorize(Policy = "platform")]
    public class PlatformSiteController : ControllerBase
    {
        private readonly ISitioService _sitio;

        public PlatformSiteController(ISitioService sitio) => _sitio = sitio;

        [HttpGet("site")]
        public async Task<ActionResult<PlatformSiteDto>> Site() => Ok(await _sitio.SitioAsync());

        [HttpPut("site")]
        public async Task<ActionResult<PlatformSiteDto>> SaveSite([FromBody] PlatformSiteSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.GuardarSitioAsync(dto));
        }

        [HttpGet("plans")]
        public async Task<ActionResult<List<PlanWebDto>>> Plans() => Ok(await _sitio.PlanesAsync());

        [HttpPost("plans")]
        public async Task<ActionResult<PlanWebDto>> CreatePlan([FromBody] PlanSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.CrearPlanAsync(dto));
        }

        [HttpPut("plans/{planId:int}")]
        public async Task<ActionResult<PlanWebDto>> UpdatePlan(int planId, [FromBody] PlanSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.EditarPlanAsync(planId, dto));
        }

        // Desactiva (no borra): las empresas que lo tienen lo conservan
        [HttpDelete("plans/{planId:int}")]
        public async Task<ActionResult<PlanWebDto>> DeactivatePlan(int planId) => Map(await _sitio.DesactivarPlanAsync(planId));

        [HttpGet("addons")]
        public async Task<ActionResult<List<AddonDto>>> Addons() => Ok(await _sitio.ComplementosAsync());

        [HttpPost("addons")]
        public async Task<ActionResult<AddonDto>> CreateAddon([FromBody] AddonSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.GuardarComplementoAsync(null, dto));
        }

        [HttpPut("addons/{addonId:int}")]
        public async Task<ActionResult<AddonDto>> UpdateAddon(int addonId, [FromBody] AddonSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.GuardarComplementoAsync(addonId, dto));
        }

        [HttpDelete("addons/{addonId:int}")]
        public async Task<ActionResult<bool>> DeleteAddon(int addonId) => Map(await _sitio.BorrarComplementoAsync(addonId));

        // GET: api/platform/contact-requests?status=New|Contacted|Closed (sin status: todas)
        [HttpGet("contact-requests")]
        public async Task<ActionResult<ContactRequestListDto>> ContactRequests([FromQuery] string? status) =>
            Ok(await _sitio.SolicitudesAsync(status));

        [HttpPut("contact-requests/{id:guid}")]
        public async Task<ActionResult<ContactRequestDto>> UpdateContactRequest(Guid id, [FromBody] ContactRequestUpdateDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.ActualizarSolicitudAsync(id, dto));
        }

        // Logo de la empresa en "Empresas que confían en nosotros"
        [HttpPut("businesses/{businessId:guid}/showcase")]
        public async Task<ActionResult<bool>> Showcase(Guid businessId, [FromBody] PlatformShowcaseDto dto) =>
            Map(await _sitio.MostrarEnWebAsync(businessId, dto.Show));

        private ActionResult<T> Map<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.BadRequest => BadRequest(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            _ => Ok(r.Data)
        };
    }
}
