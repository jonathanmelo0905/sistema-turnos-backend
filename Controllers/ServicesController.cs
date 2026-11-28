using AgendaApp.Authorization;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ServicesController : ControllerBase
    {
        private readonly IServiceService _serviceService;
        private readonly ITenantGuard _tenant;

        public ServicesController(IServiceService serviceService, ITenantGuard tenant)
        {
            _serviceService = serviceService;
            _tenant = tenant;
        }

        // Público: catálogo visible para clientes finales sin login (solo activos).
        // El personal del propio negocio ve también los inactivos.
        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetServices([FromQuery] Guid businessId)
        {
            var services = await _serviceService.GetServicesAsync(businessId);
            if (!_tenant.IsOwnBusiness(businessId))
                services = services.Where(s => s.Active).ToList();
            return Ok(services);
        }

        [HttpPost]
        [Authorize(Policy = "services.manage")]
        public async Task<IActionResult> CreateService([FromBody] ServiceCreateDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            dto.BusinessId = _tenant.BusinessId;
            if (dto.CategoryId != null && !await _tenant.CategoryInBusinessAsync(dto.CategoryId.Value))
                return BadRequest("La categoría no pertenece a tu empresa.");
            if (await OtrasCategoriasInvalidas(dto.CategoryId, dto.AlsoCategoryIds) is { } malas) return BadRequest(malas);

            // Asignarlo de una vez: mismas reglas que UserServicesController (gestionar a esa persona)
            dto.UserIds = dto.UserIds?.Distinct().ToList();
            foreach (var userId in dto.UserIds ?? [])
            {
                if (!await _tenant.UserInBusinessAsync(userId))
                    return BadRequest("Una de las personas elegidas no pertenece a tu empresa.");
                if (await _tenant.EsDuenoAjenoAsync(userId))
                    return StatusCode(403, new { message = "Los servicios del dueño solo los cambia un dueño." });
                if (!await _tenant.CanManageUserAsync(userId))
                    return StatusCode(403, new { message = "No tienes permiso para asignar servicios a otras personas del equipo." });
            }

            var result = await _serviceService.CreateServiceAsync(dto, _tenant.UserId);

            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                _ => CreatedAtAction(nameof(GetServices), new { businessId = dto.BusinessId }, result.Data)
            };
        }

        [HttpPut("{id:guid}")]
        [Authorize(Policy = "services.manage")]
        public async Task<IActionResult> UpdateService(Guid id, [FromBody] ServiceUpdateDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            if (!await _tenant.ServiceInBusinessAsync(id))
                return NotFound("Servicio no encontrado.");

            if (dto.CategoryId != null && !await _tenant.CategoryInBusinessAsync(dto.CategoryId.Value))
                return BadRequest("La categoría no pertenece a tu empresa.");
            if (await OtrasCategoriasInvalidas(dto.CategoryId, dto.AlsoCategoryIds) is { } malas) return BadRequest(malas);

            var result = await _serviceService.UpdateServiceAsync(id, dto, _tenant.UserId);

            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                _ => Ok(result.Data)
            };
        }

        // "También aparece en": de la empresa, distintas de la principal y solo si hay una principal
        private async Task<string?> OtrasCategoriasInvalidas(Guid? principal, List<Guid>? otras)
        {
            if (otras == null || otras.Count == 0) return null;
            if (principal == null) return "Elige primero la categoría principal del servicio.";
            if (otras.Contains(principal.Value)) return "La categoría principal no va también en «También mostrar en».";
            foreach (var c in otras.Distinct())
                if (!await _tenant.CategoryInBusinessAsync(c)) return "Una de las categorías no pertenece a tu empresa.";
            return null;
        }

        [HttpDelete("{id:guid}")]
        [Authorize(Policy = "services.manage")]
        public async Task<IActionResult> DeactivateService(Guid id)
        {
            if (!await _tenant.ServiceInBusinessAsync(id))
                return NotFound("Servicio no encontrado.");

            var result = await _serviceService.DeactivateServiceAsync(id, _tenant.UserId);

            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                _ => Ok(new { message = "Servicio desactivado correctamente." })
            };
        }
    }
}
