using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface IPerfilService
    {
        Task<bool> PuedeCambiarPerfilPublicoAsync(Guid userId);
        Task<ServiceResult<bool>> ActualizarAsync(Guid userId, ActualizarPerfilDto dto);
        Task<ServiceResult<string>> SubirFotoAsync(Guid userId, IFormFile archivo);
        Task<ServiceResult<bool>> QuitarFotoAsync(Guid userId);
        Task<ServiceResult<bool>> CambiarClaveAsync(Guid userId, CambiarClaveDto dto);
    }

    // Mi perfil: cada persona corrige sus datos, su foto y su contraseña sin pasar por el dueño.
    // El nombre y la foto los ven los clientes: el dueño decide si el equipo los cambia
    // (Businesses.TeamEditsPublicProfile) y recibe un aviso en la campanita cuando alguien lo hace.
    public class PerfilService : IPerfilService
    {
        public const string SinPermisoPublico = "En tu empresa el nombre, la foto y el perfil público los cambia el dueño. Pídeselo en Equipo.";

        private readonly AgendaProDbContext _context;
        private readonly IUserPhotoService _fotos;
        private readonly INotificationService _notify;
        private readonly IPermissionCache _permissionCache;
        private readonly ILogger<PerfilService> _logger;

        public PerfilService(AgendaProDbContext context, IUserPhotoService fotos, INotificationService notify,
            IPermissionCache permissionCache, ILogger<PerfilService> logger)
        {
            _context = context;
            _fotos = fotos;
            _notify = notify;
            _permissionCache = permissionCache;
            _logger = logger;
        }

        public async Task<bool> PuedeCambiarPerfilPublicoAsync(Guid userId)
        {
            var datos = await _context.Users.AsNoTracking()
                .Where(u => u.UserId == userId)
                .Select(u => new { u.Role, u.Business.TeamEditsPublicProfile })
                .FirstOrDefaultAsync();
            return datos != null && (datos.Role == Roles.Owner || datos.Role == Roles.PlatformAdmin || datos.TeamEditsPublicProfile);
        }

        public async Task<ServiceResult<bool>> ActualizarAsync(Guid userId, ActualizarPerfilDto dto)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.Active);
            if (user == null)
                return ServiceResult.NotFound("Usuario no encontrado.");

            var nombre = dto.Name.Trim();
            var cambiaNombre = nombre != user.Name;
            var esPrincipal = await _context.Businesses.AnyAsync(b => b.BusinessId == user.BusinessId && b.OwnerUserId == userId);
            var bio = PerfilPublico.Normalizar(dto.Bio, user.Bio);
            var apodo = PerfilPublico.Normalizar(dto.Nickname, user.Nickname, esApodo: true);
            var etiqueta = esPrincipal ? PerfilPublico.Normalizar(dto.PublicTitle, user.PublicTitle) : user.PublicTitle;
            var cambiaPerfil = bio != user.Bio || apodo != user.Nickname || etiqueta != user.PublicTitle;
            if ((cambiaNombre || cambiaPerfil) && !await PuedeCambiarPerfilPublicoAsync(userId))
                return ServiceResult.Unauthorized(SinPermisoPublico);
            if (PerfilPublico.Validar(bio, apodo, etiqueta) is string errorPerfil)
                return ServiceResult.BadRequest(errorPerfil);

            var email = NombreUsuario.Normalizar(dto.Email);
            if (email != null && !NombreUsuario.CorreoValido(email))
                return ServiceResult.BadRequest("El correo no es válido.");
            if (email == null && user.Username == null)
                return ServiceResult.BadRequest("Entras al panel con tu correo: no lo puedes quitar. Pide al dueño que te asigne un usuario.");
            if (esPrincipal && email == null)
                return ServiceResult.BadRequest("Eres el propietario principal: necesitas un correo para restablecer tu contraseña.");
            if (email != null && await _context.Users.AnyAsync(u => u.Email == email && u.UserId != userId))
                return ServiceResult.Conflict("Ya existe un usuario con ese correo.");

            var anterior = user.Name;
            user.Name = nombre;
            user.Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone.Trim();
            user.Email = email;
            user.Bio = bio;
            user.Nickname = apodo;
            user.PublicTitle = etiqueta;
            if (dto.MaxConsecutiveServices.HasValue) user.MaxConsecutiveServices = dto.MaxConsecutiveServices.Value;

            if (cambiaNombre)
                await AvisarDuenosAsync(user, $"{anterior} cambió su nombre", $"Ahora aparece como «{nombre}» en la página de reservas.");
            else if (cambiaPerfil)
                await AvisarDuenosAsync(user, $"{nombre} cambió su perfil público", "Su descripción o su apodo en la página de reservas.");

            await _context.SaveChangesAsync();
            _logger.LogInformation("Perfil propio actualizado: {UserId}. CambiaNombre={CambiaNombre}.", userId, cambiaNombre);
            return ServiceResult.Ok();
        }

        public async Task<ServiceResult<string>> SubirFotoAsync(Guid userId, IFormFile archivo)
        {
            if (!await PuedeCambiarPerfilPublicoAsync(userId))
                return ServiceResult<string>.Unauthorized(SinPermisoPublico);

            var result = await _fotos.SubirAsync(userId, archivo);
            if (result.ErrorType == ServiceErrorType.None)
                await AvisarFotoAsync(userId, "cambió su foto");
            return result;
        }

        public async Task<ServiceResult<bool>> QuitarFotoAsync(Guid userId)
        {
            if (!await PuedeCambiarPerfilPublicoAsync(userId))
                return ServiceResult.Unauthorized(SinPermisoPublico);

            if (!await _fotos.QuitarAsync(userId))
                return ServiceResult.NotFound("No tienes foto.");
            await AvisarFotoAsync(userId, "quitó su foto");
            return ServiceResult.Ok();
        }

        public async Task<ServiceResult<bool>> CambiarClaveAsync(Guid userId, CambiarClaveDto dto)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.Active);
            if (user == null)
                return ServiceResult.NotFound("Usuario no encontrado.");

            if (!BCrypt.Net.BCrypt.Verify(dto.CurrentPassword, user.PasswordHash))
                return ServiceResult.BadRequest("Tu contraseña actual no es correcta.");
            if (dto.CurrentPassword == dto.NewPassword)
                return ServiceResult.BadRequest("La contraseña nueva debe ser distinta de la actual.");

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);

            // Se cierran las demás sesiones (otro celular, otro computador); esta sigue abierta
            var esta = string.IsNullOrEmpty(dto.RefreshToken) ? null : AuthService.HashToken(dto.RefreshToken);
            var otras = await _context.RefreshTokens.Where(r => r.UserId == userId && !r.Revoked && r.Token != esta).ToListAsync();
            otras.ForEach(t => t.Revoked = true);

            await _context.SaveChangesAsync();
            _permissionCache.Invalidate(userId);
            _logger.LogInformation("Contraseña propia cambiada: {UserId}. Sesiones cerradas: {Cerradas}.", userId, otras.Count);
            return ServiceResult.Ok();
        }

        private async Task AvisarFotoAsync(Guid userId, string accion)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId);
            if (user == null) return;
            await AvisarDuenosAsync(user, $"{user.Name} {accion}", "Es la que ven los clientes en la página de reservas.");
            await _context.SaveChangesAsync();
        }

        // Los dueños se enteran de los cambios que ven los clientes (y pueden corregirlos en Equipo)
        private async Task AvisarDuenosAsync(User user, string titulo, string cuerpo)
        {
            if (user.Role == Roles.Owner || user.Role == Roles.PlatformAdmin) return;
            await _notify.NotifyAsync(user.BusinessId, await _notify.OwnersAsync(user.BusinessId),
                NotificationTypes.ProfileChanged, titulo, cuerpo, "equipo", null, user.UserId);
        }
    }
}
