using AgendaApp.Authorization;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Publicaciones del negocio (sección "Novedades" de su página). Mismo permiso que "Mi página web".
    // La empresa sale del token (IsOwnBusiness) y cada consulta del servicio filtra además por BusinessId.
    [ApiController]
    [Route("api/businesses/{businessId:guid}/posts")]
    [Authorize(Policy = "business.edit")]
    public class PublicacionesController : ControllerBase
    {
        private readonly IPublicacionesService _publicaciones;
        private readonly ITenantGuard _tenant;

        public PublicacionesController(IPublicacionesService publicaciones, ITenantGuard tenant)
        {
            _publicaciones = publicaciones;
            _tenant = tenant;
        }

        private ActionResult Resultado(ServiceResult<PublicacionDto> r) => r.ErrorType switch
        {
            ServiceErrorType.BadRequest => BadRequest(r.Error),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            _ => Ok(r.Data)
        };

        [HttpGet]
        public async Task<ActionResult<PublicacionesListaDto>> List(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var l = await _publicaciones.ListarAsync(businessId);
            return l == null ? NotFound() : Ok(l);
        }

        [HttpGet("{postId:guid}")]
        public async Task<ActionResult<PublicacionDto>> Get(Guid businessId, Guid postId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var p = await _publicaciones.ObtenerAsync(businessId, postId);
            return p == null ? NotFound() : Ok(p);
        }

        [HttpPost]
        public async Task<ActionResult> Create(Guid businessId, [FromBody] PublicacionGuardarDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Resultado(await _publicaciones.CrearAsync(businessId, dto));
        }

        [HttpPut("{postId:guid}")]
        public async Task<ActionResult> Update(Guid businessId, Guid postId, [FromBody] PublicacionGuardarDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Resultado(await _publicaciones.EditarAsync(businessId, postId, dto));
        }

        // PATCH .../posts/{id}/status { action: "publicar" | "retirar" }
        [HttpPatch("{postId:guid}/status")]
        public async Task<ActionResult> ChangeStatus(Guid businessId, Guid postId, [FromBody] PublicacionEstadoDto dto)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Resultado(await _publicaciones.CambiarEstadoAsync(businessId, postId, dto.Action));
        }

        [HttpPost("{postId:guid}/duplicate")]
        public async Task<ActionResult> Duplicate(Guid businessId, Guid postId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Resultado(await _publicaciones.DuplicarAsync(businessId, postId));
        }

        [HttpDelete("{postId:guid}")]
        public async Task<IActionResult> Delete(Guid businessId, Guid postId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return await _publicaciones.EliminarAsync(businessId, postId) ? NoContent() : NotFound();
        }

        // POST .../posts/{id}/image — multipart "file" (JPG, PNG o WEBP; el panel la achica a WEBP; máximo 1 MB)
        [HttpPost("{postId:guid}/image")]
        [RequestSizeLimit(PublicacionesService.ImagenMaxima + 64 * 1024)]
        public async Task<ActionResult> UploadImage(Guid businessId, Guid postId, IFormFile file)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Resultado(await _publicaciones.SubirImagenAsync(businessId, postId, file));
        }

        [HttpDelete("{postId:guid}/image")]
        public async Task<ActionResult> DeleteImage(Guid businessId, Guid postId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return Resultado(await _publicaciones.QuitarImagenAsync(businessId, postId));
        }
    }
}
