using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Fotos de trabajo (docs/GALERIAS.md):
    //   «Su trabajo» de una persona: api/users/{userId}/work-photos — la persona misma (según Businesses.TeamWorkPhotos)
    //     o el dueño / quien tenga workphotos.manage (a un dueño solo lo gestiona otro dueño).
    //   Galería de la empresa: api/businesses/{businessId}/gallery — business.edit, como Mi página web.
    //   Revisión: api/work-photos/pending, …/{photoId}/review y …/summary — workphotos.manage.
    [ApiController]
    [Route("api")]
    [Authorize]
    public class FotosTrabajoController : ControllerBase
    {
        private const long LimitePedido = FotosTrabajoService.ArchivoMaximo + 64 * 1024;

        private readonly IFotosTrabajoService _fotos;
        private readonly ITenantGuard _tenant;

        public FotosTrabajoController(IFotosTrabajoService fotos, ITenantGuard tenant)
        {
            _fotos = fotos;
            _tenant = tenant;
        }

        // ------------------------------------------------------------ «Su trabajo» de una persona
        [HttpGet("users/{userId:guid}/work-photos")]
        public async Task<IActionResult> Persona(Guid userId)
        {
            if (await ActorPersonaAsync(userId) is not { } a) return Forbid();
            return Responder(await _fotos.GaleriaAsync(_tenant.BusinessId, userId, a));
        }

        [HttpPost("users/{userId:guid}/work-photos")]
        [RequestSizeLimit(LimitePedido)]
        public async Task<IActionResult> SubirPersona(Guid userId, IFormFile file, [FromForm] FotoTrabajoSubirDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (await ActorPersonaAsync(userId) is not { } a) return Forbid();
            return Responder(await _fotos.SubirAsync(_tenant.BusinessId, userId, file, dto, a));
        }

        [HttpPut("users/{userId:guid}/work-photos/{photoId:guid}")]
        public async Task<IActionResult> EditarPersona(Guid userId, Guid photoId, [FromBody] FotoTrabajoEditarDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (await ActorPersonaAsync(userId) is not { } a) return Forbid();
            return Responder(await _fotos.EditarAsync(_tenant.BusinessId, userId, photoId, dto, a));
        }

        [HttpPut("users/{userId:guid}/work-photos/order")]
        public async Task<IActionResult> OrdenarPersona(Guid userId, [FromBody] FotoTrabajoOrdenDto dto)
        {
            if (await ActorPersonaAsync(userId) is not { } a) return Forbid();
            return Responder(await _fotos.OrdenarAsync(_tenant.BusinessId, userId, dto.PhotoIds, a), sinContenido: true);
        }

        [HttpDelete("users/{userId:guid}/work-photos/{photoId:guid}")]
        public async Task<IActionResult> BorrarPersona(Guid userId, Guid photoId)
        {
            if (await ActorPersonaAsync(userId) is not { } a) return Forbid();
            return Responder(await _fotos.BorrarAsync(_tenant.BusinessId, userId, photoId, a), sinContenido: true);
        }

        // ------------------------------------------------------------ Galería de la empresa
        [HttpGet("businesses/{businessId:guid}/gallery")]
        [Authorize(Policy = PermissionCodes.BusinessEdit)]
        public async Task<IActionResult> Empresa(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Responder(await _fotos.GaleriaAsync(businessId, null, ActorEmpresa()));
        }

        [HttpPost("businesses/{businessId:guid}/gallery")]
        [Authorize(Policy = PermissionCodes.BusinessEdit)]
        [RequestSizeLimit(LimitePedido)]
        public async Task<IActionResult> SubirEmpresa(Guid businessId, IFormFile file, [FromForm] FotoTrabajoSubirDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Responder(await _fotos.SubirAsync(businessId, null, file, dto, ActorEmpresa()));
        }

        // Fotos del equipo que ya salen en la galería (solo lectura, por persona): «Ver las de mi equipo»
        [HttpGet("businesses/{businessId:guid}/gallery/team")]
        [Authorize(Policy = PermissionCodes.BusinessEdit)]
        public async Task<IActionResult> EquipoEnGaleria(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Ok(await _fotos.GaleriaEquipoAsync(businessId));
        }

        [HttpPut("businesses/{businessId:guid}/gallery/{photoId:guid}")]
        [Authorize(Policy = PermissionCodes.BusinessEdit)]
        public async Task<IActionResult> EditarEmpresa(Guid businessId, Guid photoId, [FromBody] FotoTrabajoEditarDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Responder(await _fotos.EditarAsync(businessId, null, photoId, dto, ActorEmpresa()));
        }

        [HttpPut("businesses/{businessId:guid}/gallery/order")]
        [Authorize(Policy = PermissionCodes.BusinessEdit)]
        public async Task<IActionResult> OrdenarEmpresa(Guid businessId, [FromBody] FotoTrabajoOrdenDto dto)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Responder(await _fotos.OrdenarAsync(businessId, null, dto.PhotoIds, ActorEmpresa()), sinContenido: true);
        }

        [HttpDelete("businesses/{businessId:guid}/gallery/{photoId:guid}")]
        [Authorize(Policy = PermissionCodes.BusinessEdit)]
        public async Task<IActionResult> BorrarEmpresa(Guid businessId, Guid photoId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Responder(await _fotos.BorrarAsync(businessId, null, photoId, ActorEmpresa()), sinContenido: true);
        }

        // ------------------------------------------------------------ Revisión (con «Con aprobación»)
        [HttpGet("work-photos/pending")]
        [Authorize(Policy = PermissionCodes.WorkPhotosManage)]
        public async Task<IActionResult> Pendientes() => Ok(await _fotos.PendientesAsync(_tenant.BusinessId));

        [HttpGet("work-photos/summary")]
        [Authorize(Policy = PermissionCodes.WorkPhotosManage)]
        public async Task<IActionResult> Resumen() => Ok(await _fotos.ResumenAsync(_tenant.BusinessId));

        [HttpPost("work-photos/{photoId:guid}/review")]
        [Authorize(Policy = PermissionCodes.WorkPhotosManage)]
        public async Task<IActionResult> Revisar(Guid photoId, [FromBody] FotoTrabajoRevisarDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _fotos.RevisarAsync(_tenant.BusinessId, photoId, dto, new ActorFotos(_tenant.UserId, true, false, _tenant.IsOwner)), sinContenido: true);
        }

        // ------------------------------------------------------------
        // null = no puede ni ver esa galería (ni es la suya ni la gestiona, o es de otra empresa)
        private async Task<ActorFotos?> ActorPersonaAsync(Guid userId)
        {
            if (!await _tenant.UserInBusinessAsync(userId)) return null;
            var propia = userId == _tenant.UserId;
            var gestiona = await _tenant.HasPermissionAsync(PermissionCodes.WorkPhotosManage) && !await _tenant.EsDuenoAjenoAsync(userId);
            return propia || gestiona ? new ActorFotos(_tenant.UserId, gestiona, propia, _tenant.IsOwner) : null;
        }

        private ActorFotos ActorEmpresa() => new(_tenant.UserId, true, false, _tenant.IsOwner);

        private IActionResult Responder<T>(ServiceResult<T> r, bool sinContenido = false) => r.ErrorType switch
        {
            ServiceErrorType.BadRequest => BadRequest(r.Error),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => StatusCode(403, new { message = r.Error }),
            _ => sinContenido ? NoContent() : Ok(r.Data)
        };
    }
}
