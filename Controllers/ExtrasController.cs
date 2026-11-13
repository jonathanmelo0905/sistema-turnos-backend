using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using AgendaApp.Services.Contabilidad;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Adicionales: el catálogo lo gestiona quien tiene services.manage; en el turno los agrega quien puede cobrarlo
    // (quien atiende, el dueño, collaborators.manage o accounting.manage).
    [ApiController]
    [Authorize]
    public class ExtrasController : ControllerBase
    {
        private readonly IAdicionalesService _adicionales;
        private readonly ITenantGuard _tenant;

        public ExtrasController(IAdicionalesService adicionales, ITenantGuard tenant)
        {
            _adicionales = adicionales;
            _tenant = tenant;
        }

        private Guid B => _tenant.BusinessId;
        private Guid U => _tenant.UserId;
        private Task<bool> PuedeGestionarConta() => _tenant.HasPermissionAsync(PermissionCodes.AccountingManage);

        private ActionResult Responder<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => StatusCode(StatusCodes.Status403Forbidden, new { message = r.Error }),
            _ => BadRequest(r.Error)
        };

        // ── Catálogo (todo el equipo lo lee; se gestiona con services.manage)

        [HttpGet("api/extras")]
        public async Task<ActionResult> Listar() => Ok(await _adicionales.ListarAsync(B));

        [HttpPost("api/extras")]
        [Authorize(Policy = PermissionCodes.ServicesManage)]
        public async Task<ActionResult> Crear([FromBody] ExtraGuardarDto dto) =>
            Responder(await _adicionales.GuardarAsync(B, null, dto));

        [HttpPut("api/extras/{id:guid}")]
        [Authorize(Policy = PermissionCodes.ServicesManage)]
        public async Task<ActionResult> Editar(Guid id, [FromBody] ExtraGuardarDto dto) =>
            Responder(await _adicionales.GuardarAsync(B, id, dto));

        [HttpDelete("api/extras/{id:guid}")]
        [Authorize(Policy = PermissionCodes.ServicesManage)]
        public async Task<ActionResult> Desactivar(Guid id) =>
            Responder(await _adicionales.DesactivarAsync(B, id));

        // ── En el turno

        [HttpGet("api/appointments/{id:guid}/extras")]
        public async Task<ActionResult> DelTurno(Guid id) =>
            Responder(await _adicionales.DelTurnoAsync(B, id, U, await PuedeGestionarConta()));

        [HttpPost("api/appointments/{id:guid}/extras")]
        public async Task<ActionResult> Agregar(Guid id, [FromBody] AdicionalAgregarDto dto) =>
            Responder(await _adicionales.AgregarAsync(B, id, U, await PuedeGestionarConta(), dto));

        [HttpPut("api/appointments/{id:guid}/extras/{lineId:guid}")]
        public async Task<ActionResult> Ajustar(Guid id, Guid lineId, [FromBody] AdicionalAjustarDto dto) =>
            Responder(await _adicionales.AjustarAsync(B, id, lineId, U, await PuedeGestionarConta(), dto));

        [HttpPost("api/appointments/{id:guid}/extras/{lineId:guid}/remove")]
        public async Task<ActionResult> Quitar(Guid id, Guid lineId) =>
            Responder(await _adicionales.QuitarAsync(B, id, lineId, U, await PuedeGestionarConta()));
    }
}
