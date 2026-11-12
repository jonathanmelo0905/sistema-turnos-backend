using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Controllers
{
    // Sesión actual: el front la usa para armar el menú según los permisos efectivos.
    [ApiController]
    [Route("api/me")]
    [Authorize]
    public class MeController : ControllerBase
    {
        private readonly AgendaProDbContext _context;
        private readonly IPermissionService _permissionService;
        private readonly ITenantGuard _tenant;

        public MeController(AgendaProDbContext context, IPermissionService permissionService, ITenantGuard tenant)
        {
            _context = context;
            _permissionService = permissionService;
            _tenant = tenant;
        }

        [HttpGet]
        public async Task<ActionResult<MeDto>> Get()
        {
            var user = await _context.Users
                .Include(u => u.Business)
                .FirstOrDefaultAsync(u => u.UserId == _tenant.UserId && u.Active);

            if (user == null)
                return Unauthorized();

            var permissions = user.Role == Roles.Owner
                ? PermissionCodes.Catalog.Keys.ToList()
                : (await _permissionService.GetGrantedCodesAsync(user.UserId)).ToList();

            // Plan de la empresa (etiqueta en el menú lateral); el operador vive en la empresa interna, sin plan
            var plan = user.Business.Status == BusinessStatus.Internal ? null
                : await _context.Plans.AsNoTracking()
                    .Where(p => p.PlanId == user.Business.PlanId)
                    .Select(p => new { p.PlanId, p.Name })
                    .FirstOrDefaultAsync();

            return Ok(new MeDto
            {
                UserId = user.UserId,
                BusinessId = user.BusinessId,
                BusinessName = user.Business.Name,
                Name = user.Name,
                Username = user.Username,
                Email = user.Email,
                Role = user.Role,
                Permissions = permissions,
                PausedFrom = user.Business.PausedFrom,
                PlanId = plan?.PlanId,
                PlanName = plan?.Name,
                SupportWhatsApp = user.Business.PausedFrom == null ? null
                    : await _context.SiteSettings.AsNoTracking().Select(s => s.WhatsApp).FirstOrDefaultAsync()
            });
        }
    }
}
