using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class UsersController : ControllerBase
    {
        private readonly IUserService _userService;
        private readonly ITenantGuard _tenant;
        private readonly IUserPhotoService _fotos;
        private readonly AgendaProDbContext _context;
        private readonly ICuposService _cupos;

        public UsersController(IUserService userService, ITenantGuard tenant, IUserPhotoService fotos, AgendaProDbContext context, ICuposService cupos)
        {
            _cupos = cupos;
            _context = context;
            _userService = userService;
            _tenant = tenant;
            _fotos = fotos;
        }

        // GET: api/users — usuarios del negocio del token
        [HttpGet]
        [Authorize(Policy = "collaborators.manage")]
        public async Task<ActionResult<IEnumerable<UserResponseDto>>> GetUsers()
        {
            return Ok(await _userService.GetUsersByBusinessAsync(_tenant.BusinessId));
        }

        // GET: api/users/{id}
        [HttpGet("{id:guid}")]
        [Authorize(Policy = "collaborators.manage")]
        public async Task<ActionResult<UserResponseDto>> GetUser(Guid id)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound();

            var user = await _userService.GetUserAsync(id);
            return user == null ? NotFound() : Ok(user);
        }

        // GET: api/users/cupos — plan de la empresa y personas activas por tipo (Equipo y Mi empresa)
        [HttpGet("cupos")]
        [Authorize]
        public async Task<ActionResult<CuposDto>> GetCupos() => Ok(await _cupos.CuposAsync(_tenant.BusinessId));

        [HttpGet("colaboradores/{businessId:guid}")]
        [Authorize(Policy = "collaborators.manage")]
        public async Task<ActionResult<IEnumerable<UserResponseDto>>> GetUserXBusiness(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            return Ok(await _userService.GetUsersByBusinessAsync(businessId));
        }

        // POST: api/users (solo Owner). El negocio siempre es el del token.
        [HttpPost]
        [Authorize(Roles = "Owner")]
        public async Task<ActionResult<UserResponseDto>> CreateUser(CreateUserDto dto)
        {
            dto.BusinessId = _tenant.BusinessId;
            var result = await _userService.CreateUserAsync(dto);

            return result.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.Conflict => Conflict(result.Error),
                _ => CreatedAtAction(nameof(GetUser), new { id = result.Data!.UserId }, result.Data)
            };
        }

        // PUT: api/users/{id}
        [HttpPut("{id:guid}")]
        [Authorize(Roles = "Owner")]
        public async Task<IActionResult> UpdateUser(Guid id, UpdateUserDto dto)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound("Usuario no encontrado.");

            if (id == _tenant.UserId && (!dto.Active || dto.Role != Context.Roles.Owner))
                return BadRequest("No puedes desactivarte ni quitarte el rol de dueño a ti mismo.");

            // Propietario principal: solo él cambia su contraseña; nadie lo desactiva ni le quita el rol
            if (await EsPrincipalAsync(id) && id != _tenant.UserId)
            {
                if (!dto.Active || dto.Role != Context.Roles.Owner)
                    return BadRequest("Es el propietario principal de la empresa: nadie puede desactivarlo ni quitarle el rol de dueño.");
                if (!string.IsNullOrEmpty(dto.NewPassword))
                    return BadRequest("La contraseña del propietario principal solo la cambia él mismo.");
                var actual = await _userService.GetUserAsync(id);
                if (actual != null && ((dto.Username != null && NombreUsuario.Normalizar(dto.Username) != actual.Username)
                    || (dto.Email != null && NombreUsuario.Normalizar(dto.Email) != actual.Email)))
                    return BadRequest("El usuario y el correo del propietario principal solo los cambia él mismo.");
            }

            var result = await _userService.UpdateUserAsync(id, dto);

            return result.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.Conflict => Conflict(result.Error),
                _ => NoContent()
            };
        }

        // POST: api/users/{id}/photo — multipart "file" (JPG, PNG o WEBP, máx. 2 MB)
        [HttpPost("{id:guid}/photo")]
        [Authorize(Roles = "Owner")]
        [RequestSizeLimit(UserPhotoService.TamanoMaximo + 64 * 1024)]
        public async Task<ActionResult<object>> UploadPhoto(Guid id, IFormFile file)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound("Usuario no encontrado.");

            var result = await _fotos.SubirAsync(id, file);
            return result.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.NotFound => NotFound(result.Error),
                _ => Ok(new { photoUrl = result.Data })
            };
        }

        // DELETE: api/users/{id}/photo
        [HttpDelete("{id:guid}/photo")]
        [Authorize(Roles = "Owner")]
        public async Task<IActionResult> DeletePhoto(Guid id)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound();

            return await _fotos.QuitarAsync(id) ? NoContent() : NotFound();
        }

        // DELETE: api/users/{id} — desactiva (borrado lógico)
        [HttpDelete("{id:guid}")]
        [Authorize(Roles = "Owner")]
        public async Task<IActionResult> DeleteUser(Guid id)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound();

            if (id == _tenant.UserId)
                return BadRequest("No puedes desactivar tu propio usuario.");

            if (await EsPrincipalAsync(id))
                return BadRequest("Es el propietario principal de la empresa: nadie puede desactivarlo.");

            return await _userService.DeleteUserAsync(id) ? NoContent() : NotFound();
        }

        private Task<bool> EsPrincipalAsync(Guid userId) =>
            _context.Businesses.AnyAsync(b => b.BusinessId == _tenant.BusinessId && b.OwnerUserId == userId);
    }
}
