using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using AgendaApp.Services.Contabilidad;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Controllers
{
    // Caja fuerte T1 (docs/historico/CAJA-FUERTE.md): a quién se le puede entregar efectivo.
    // Ver la lista: quien opera la caja, ve o gestiona la contabilidad. Crear, editar o desactivar personas de confianza y ver
    // una cédula completa: el dueño o quien gestiona la contabilidad. Quien opera la caja también agrega una al entregar
    // (SaveAsTrusted en la entrega).
    [ApiController]
    [Route("api/accounting/recipients")]
    [Authorize]
    public class RecipientsController : ControllerBase
    {
        private readonly IDestinatarios _destinatarios;
        private readonly ITenantGuard _tenant;
        private readonly AgendaProDbContext _db;

        public RecipientsController(IDestinatarios destinatarios, ITenantGuard tenant, AgendaProDbContext db)
        {
            _destinatarios = destinatarios;
            _tenant = tenant;
            _db = db;
        }

        private Guid B => _tenant.BusinessId;
        private Guid U => _tenant.UserId;

        private Task<bool> Gestiona() => _tenant.HasPermissionAsync(PermissionCodes.AccountingManage);
        private async Task<bool> Ve() => await Gestiona() || await _tenant.HasPermissionAsync(PermissionCodes.CashOperate)
                                        || await _tenant.HasPermissionAsync(PermissionCodes.AccountingView);

        private ObjectResult Prohibido(string m) => StatusCode(StatusCodes.Status403Forbidden, new { message = m });

        private ActionResult Responder<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict => Conflict(r.Error),
            _ => BadRequest(r.Error)
        };

        // Equipo (dueños y encargados activos) y personas de confianza activas (con inactive=true, también las desactivadas)
        [HttpGet]
        public async Task<ActionResult> Get([FromQuery] bool inactive = false)
        {
            if (!await Ve()) return Prohibido("No tienes permiso para ver a quién se entrega el efectivo.");
            var equipo = await _db.Users.AsNoTracking()
                .Where(u => u.BusinessId == B && u.Active && (u.Role == Roles.Owner || u.Role == Roles.Encargado))
                .OrderBy(u => u.Role == Roles.Owner ? 0 : 1).ThenBy(u => u.Name)
                .Select(u => new { u.UserId, u.Name, u.Role }).ToListAsync();
            return Ok(new { team = equipo, people = await _destinatarios.ListarAsync(B, inactive), canManage = await Gestiona() });
        }

        [HttpPost]
        public async Task<ActionResult> Create([FromBody] PersonaConfianzaGuardarDto dto)
        {
            if (!await Gestiona()) return Prohibido("Las personas de confianza las administra el dueño o quien gestiona la contabilidad.");
            return Responder(await _destinatarios.GuardarAsync(B, null, U, dto));
        }

        [HttpPut("{id:guid}")]
        public async Task<ActionResult> Update(Guid id, [FromBody] PersonaConfianzaGuardarDto dto)
        {
            if (!await Gestiona()) return Prohibido("Las personas de confianza las administra el dueño o quien gestiona la contabilidad.");
            return Responder(await _destinatarios.GuardarAsync(B, id, U, dto));
        }

        // La cédula completa (queda en la bitácora)
        [HttpPost("{id:guid}/document")]
        public async Task<ActionResult> Reveal(Guid id)
        {
            if (!await Gestiona()) return Prohibido("Solo el dueño o quien gestiona la contabilidad ve la cédula completa.");
            var r = await _destinatarios.RevelarAsync(B, id, U);
            return r.ErrorType == ServiceErrorType.None ? Ok(new { document = r.Data }) : Responder(r);
        }
    }
}
