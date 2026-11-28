using AgendaApp.Dtos;
using AgendaApp.Middleware;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AgendaApp.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AvailabilityController : ControllerBase
    {
        private readonly AvailabilityService _availabilityService;

        public AvailabilityController(AvailabilityService availabilityService)
        {
            _availabilityService = availabilityService;
        }

        // GET /api/availability?userId={guid}&serviceId={guid?}&startDate={date}&endDate={date}&excludeAppointmentId={guid?}
        // Público: el cliente sin cuenta necesita consultar disponibilidad antes de agendar (igual que ServicesController.GetServices)
        [HttpGet]
        [AllowAnonymous]
        [EnableRateLimiting(RateLimitPolicies.PublicoLectura)]
        public async Task<ActionResult<AvailabilityResponseDto>> GetAvailability(
            [FromQuery] Guid userId,
            [FromQuery] Guid? serviceId,
            [FromQuery] DateTime startDate,
            [FromQuery] DateTime endDate,
            [FromQuery] Guid? excludeAppointmentId)
        {
            // Sin sesión = cliente: se aplican antelación mínima y días hacia adelante
            var publico = User.Identity?.IsAuthenticated != true;
            var result = await _availabilityService.GetAvailableSlotsAsync(userId, serviceId, startDate, endDate, publico, excludeAppointmentId);

            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                _ => Ok(result.Data)
            };
        }

        // GET /api/availability/service?businessId=&serviceId=&date=&excludeAppointmentId= (el turno que se reprograma no se cuenta como ocupado)
        // Quién presta el servicio y a qué horas puede empezar ese día (reserva con "cualquiera")
        [HttpGet("service")]
        [AllowAnonymous]
        [EnableRateLimiting(RateLimitPolicies.PublicoLectura)]
        public async Task<ActionResult<List<StaffAvailabilityDto>>> GetServiceAvailability(
            [FromQuery] Guid businessId, [FromQuery] Guid? serviceId, [FromQuery] DateTime date, [FromQuery] Guid? excludeAppointmentId,
            [FromQuery] string? serviceIds, [FromQuery] Guid? clientId, [FromQuery] int? durationMin)
        {
            var publico = User.Identity?.IsAuthenticated != true;
            // serviceIds=a,b,c: servicios seguidos con la misma persona (bloque continuo, máx. 4)
            List<Guid>? bloque = null;
            if (!string.IsNullOrWhiteSpace(serviceIds))
            {
                bloque = new List<Guid>();
                foreach (var parte in serviceIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (Guid.TryParse(parte, out var g)) bloque.Add(g);
                    else return BadRequest("serviceIds no es válido.");
                if (bloque.Count > AppointmentService.MaxServiciosSeguidos)
                    return BadRequest($"Se pueden reservar hasta {AppointmentService.MaxServiciosSeguidos} servicios seguidos.");
                if (bloque.Distinct().Count() != bloque.Count)
                    return BadRequest("Un servicio está repetido.");
            }
            var principal = bloque?.FirstOrDefault() ?? serviceId;
            if (principal == null) return BadRequest("Falta el servicio.");
            // durationMin solo con sesión, un servicio y sin reprogramar: ajustar el tiempo al agendar desde el panel
            int? ajustada = null;
            if (durationMin is int pedida && !publico && bloque == null && excludeAppointmentId == null)
            {
                var delServicio = await _availabilityService.DuracionServicioAsync(businessId, principal.Value);
                if (delServicio == null) return NotFound("El servicio no existe o está desactivado.");
                if (AppointmentService.MotivoDuracionInvalida(pedida, delServicio.Value) is { } motivo) return BadRequest(motivo);
                ajustada = pedida;
            }
            // clientId solo con sesión (panel): sus turnos con la misma persona no exigen el margen
            var result = await _availabilityService.GetServiceAvailabilityAsync(businessId, principal.Value, date, publico, excludeAppointmentId,
                bloque, publico ? null : clientId, ajustada);
            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                _ => Ok(result.Data)
            };
        }
    }
}
