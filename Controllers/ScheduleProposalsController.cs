using AgendaApp.Authorization;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Jornadas que propone el equipo con horario propio: las revisa quien gestiona el equipo
    [ApiController]
    [Route("api/schedule-proposals")]
    [Authorize(Policy = "collaborators.manage")]
    public class ScheduleProposalsController : ControllerBase
    {
        private readonly ISchedulesService _schedules;
        private readonly ITenantGuard _tenant;

        public ScheduleProposalsController(ISchedulesService schedules, ITenantGuard tenant)
        {
            _schedules = schedules;
            _tenant = tenant;
        }

        // GET api/schedule-proposals?pending=true
        [HttpGet]
        public async Task<IActionResult> List([FromQuery] bool pending = true) =>
            Ok(await _schedules.PropuestasAsync(_tenant.BusinessId, null, pending, pending ? 100 : 50));

        // POST api/schedule-proposals/{id}/review { approve, note }
        [HttpPost("{id:guid}/review")]
        public async Task<IActionResult> Review(Guid id, [FromBody] ReviewProposalDto dto)
        {
            var r = await _schedules.RevisarPropuestaAsync(_tenant.BusinessId, id, _tenant.UserId, dto);
            return r.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                _ => Ok(r.Data)
            };
        }
    }
}
