using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using AgendaApp.Services.Promociones;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Promociones de la empresa del usuario (P2, docs/PROMOCIONES.md). Administrarlas exige "promotions.manage"
    // (el dueño siempre); revisar un código (check) lo puede cualquiera del equipo, para agendar.
    [ApiController]
    [Route("api/promotions")]
    [Authorize]
    public class PromotionsController : ControllerBase
    {
        private readonly IPromocionesService _promos;
        private readonly ITenantGuard _tenant;

        public PromotionsController(IPromocionesService promos, ITenantGuard tenant)
        {
            _promos = promos;
            _tenant = tenant;
        }

        [HttpGet, Authorize(Policy = PermissionCodes.PromotionsManage)]
        public async Task<ActionResult<List<PromotionDto>>> List() => Ok(await _promos.ListAsync(_tenant.BusinessId));

        [HttpGet("{id:guid}"), Authorize(Policy = PermissionCodes.PromotionsManage)]
        public async Task<ActionResult<PromotionDto>> Get(Guid id)
        {
            var p = await _promos.GetAsync(_tenant.BusinessId, id);
            return p == null ? NotFound("Promoción no encontrada.") : Ok(p);
        }

        // Usos de la promoción, del más reciente al más viejo (paginado)
        [HttpGet("{id:guid}/redemptions"), Authorize(Policy = PermissionCodes.PromotionsManage)]
        public async Task<ActionResult<PromotionRedemptionsPageDto>> Redemptions(Guid id, [FromQuery] int page = 1, [FromQuery] int size = 20) =>
            Ok(await _promos.RedemptionsAsync(_tenant.BusinessId, id, page, size));

        [HttpPost, Authorize(Policy = PermissionCodes.PromotionsManage)]
        public async Task<ActionResult<PromotionDto>> Create([FromBody] PromotionSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _promos.CreateAsync(_tenant.BusinessId, _tenant.UserId, dto));
        }

        [HttpPut("{id:guid}"), Authorize(Policy = PermissionCodes.PromotionsManage)]
        public async Task<ActionResult<PromotionDto>> Update(Guid id, [FromBody] PromotionSaveDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _promos.UpdateAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // Solo sin usos; una promoción usada se desactiva
        [HttpDelete("{id:guid}"), Authorize(Policy = PermissionCodes.PromotionsManage)]
        public async Task<ActionResult> Delete(Guid id)
        {
            var r = await _promos.DeleteAsync(_tenant.BusinessId, id, _tenant.UserId);
            return r.ErrorType switch
            {
                ServiceErrorType.None => NoContent(),
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                _ => BadRequest(r.Error)
            };
        }

        // Revisar un código para un servicio, hora y cliente (al agendar desde el panel)
        [HttpPost("check")]
        public async Task<ActionResult<PromotionCheckResultDto>> Check([FromBody] PromotionCheckDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            // El cliente solo se usa para contar sus usos y sus turnos; el filtro global por empresa ya limita esas consultas
            return Ok(await _promos.CheckAsync(_tenant.BusinessId, PromotionChannels.Panel, dto, dto.ClientId));
        }

        private ActionResult<T> Map<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            _ => BadRequest(r.Error)
        };
    }
}
