using AgendaApp.Authorization;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // GET /api/stats?from=&to=&userId= — requiere "Ver estadísticas" (el dueño siempre)
    [ApiController]
    [Route("api/stats")]
    [Authorize(Policy = "stats.view")]
    public class StatsController : ControllerBase
    {
        private readonly IStatsService _stats;
        private readonly ITenantGuard _tenant;

        public StatsController(IStatsService stats, ITenantGuard tenant)
        {
            _stats = stats;
            _tenant = tenant;
        }

        [HttpGet]
        public async Task<ActionResult<StatsDto>> Get([FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? userId)
        {
            // Quien no gestiona el equipo ve solo sus propios números, pida lo que pida
            var soloSuyos = !await _tenant.HasPermissionAsync(AgendaApp.Context.PermissionCodes.CollaboratorsManage);
            if (soloSuyos) userId = _tenant.UserId;
            if (userId.HasValue && !await _tenant.UserInBusinessAsync(userId.Value)) return NotFound();
            var hasta = to ?? DateTime.Today;
            var desde = from ?? hasta.AddDays(-29);
            // Un día (desde = hasta) o un rango de hasta 366 días
            if (desde.Date > hasta.Date) return BadRequest("La fecha inicial no puede ser posterior a la final.");
            if ((hasta.Date - desde.Date).TotalDays + 1 > 366) return BadRequest("Elige un periodo de hasta 366 días.");
            var r = await _stats.GetAsync(_tenant.BusinessId, desde, hasta, userId);
            r.ScopedToUser = soloSuyos;
            return Ok(r);
        }
    }
}
