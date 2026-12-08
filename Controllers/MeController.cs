using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using AgendaApp.Middleware;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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
        private readonly IPerfilService _perfil;

        public MeController(AgendaProDbContext context, IPermissionService permissionService, ITenantGuard tenant, IPerfilService perfil)
        {
            _context = context;
            _permissionService = permissionService;
            _tenant = tenant;
            _perfil = perfil;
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
            var interna = user.Business.Status == BusinessStatus.Internal;
            var plan = interna ? null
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
                Phone = user.Phone,
                PhotoUrl = user.PhotoUrl,
                Bio = user.Bio,
                Nickname = user.Nickname,
                PublicTitle = user.PublicTitle,
                MaxConsecutiveServices = user.MaxConsecutiveServices,
                IsWorker = user.IsWorker,
                IsPrincipal = user.Business.OwnerUserId == user.UserId,
                CanEditPublicProfile = user.Role == Roles.Owner || user.Role == Roles.PlatformAdmin || user.Business.TeamEditsPublicProfile,
                TeamWorkPhotos = user.Business.TeamWorkPhotos,
                Permissions = permissions,
                ProtectClientContact = user.Business.ProtectClientContact,
                PausedFrom = user.Business.PausedFrom,
                PlanId = plan?.PlanId,
                PlanName = plan?.Name,
                Stage = interna ? null : user.Business.Stage,
                SetupEndsAt = interna ? null : user.Business.SetupEndsAt,
                TrialDays = user.Business.TrialDays,
                TrialEndsAt = interna ? null : user.Business.TrialEndsAt,
                TrialExpired = !interna && user.Business.PruebaVencida(FechaColombia.Hoy),
                AutoPaused = user.Business.AutoPaused,
                SupportWhatsApp = user.Business.PausedFrom == null && (interna || user.Business.Stage == EtapaEmpresa.Produccion) ? null
                    : await _context.SiteSettings.AsNoTracking().Select(s => s.WhatsApp).FirstOrDefaultAsync()
            });
        }
    
        // PUT api/me — Mi perfil: nombre (si la empresa lo permite), teléfono y correo
        [HttpPut]
        public async Task<IActionResult> Actualizar(ActualizarPerfilDto dto) =>
            Responder(await _perfil.ActualizarAsync(_tenant.UserId, dto));

        // POST api/me/photo — multipart "file" (JPG, PNG o WEBP, máx. 2 MB)
        [HttpPost("photo")]
        [RequestSizeLimit(UserPhotoService.TamanoMaximo + 64 * 1024)]
        public async Task<IActionResult> SubirFoto(IFormFile file)
        {
            var result = await _perfil.SubirFotoAsync(_tenant.UserId, file);
            return result.ErrorType == ServiceErrorType.None ? Ok(new { photoUrl = result.Data }) : Responder(result);
        }

        // DELETE api/me/photo
        [HttpDelete("photo")]
        public async Task<IActionResult> QuitarFoto() =>
            Responder(await _perfil.QuitarFotoAsync(_tenant.UserId));

        // POST api/me/password — con la contraseña actual; cierra las demás sesiones.
        // Mismo límite por IP que el login: con una sesión robada no se puede adivinar la contraseña a la fuerza.
        [HttpPost("password")]
        [EnableRateLimiting(RateLimitPolicies.Acceso)]
        public async Task<IActionResult> CambiarClave(CambiarClaveDto dto) =>
            Responder(await _perfil.CambiarClaveAsync(_tenant.UserId, dto));

        private IActionResult Responder<T>(ServiceResult<T> result) => result.ErrorType switch
        {
            ServiceErrorType.None => NoContent(),
            ServiceErrorType.BadRequest => BadRequest(result.Error),
            ServiceErrorType.NotFound => NotFound(result.Error),
            ServiceErrorType.Conflict => Conflict(result.Error),
            ServiceErrorType.Unauthorized => StatusCode(403, new { message = result.Error }),
            _ => BadRequest(result.Error)
        };
    }
}
