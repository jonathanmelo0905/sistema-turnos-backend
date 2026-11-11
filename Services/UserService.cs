using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class UserService : IUserService
    {
        private readonly AgendaProDbContext _context;
        private readonly IPermissionCache _permissionCache;
        private readonly ILogger<UserService> _logger;

        public UserService(AgendaProDbContext context, IPermissionCache permissionCache, ILogger<UserService> logger)
        {
            _context = context;
            _permissionCache = permissionCache;
            _logger = logger;
        }

        public async Task<List<UserResponseDto>> GetUsersByBusinessAsync(Guid businessId)
        {
            return await _context.Users
                .Where(u => u.BusinessId == businessId)
                .OrderBy(u => u.Name)
                .Select(u => new UserResponseDto
                {
                    UserId = u.UserId,
                    BusinessId = u.BusinessId,
                    Name = u.Name,
                    Username = u.Username,
                    Email = u.Email,
                    Phone = u.Phone,
                    PhotoUrl = u.PhotoUrl,
                    Role = u.Role,
                    Active = u.Active,
                    IsPrincipal = u.Business.OwnerUserId == u.UserId,
                    CreatedAt = u.CreatedAt
                })
                .ToListAsync();
        }

        public async Task<UserResponseDto?> GetUserAsync(Guid id)
        {
            var user = await _context.Users.Include(u => u.Business).FirstOrDefaultAsync(u => u.UserId == id);
            return user == null ? null : ToDto(user);
        }

        public async Task<ServiceResult<UserResponseDto>> CreateUserAsync(CreateUserDto dto)
        {
            if (!Roles.IsValid(dto.Role))
                return ServiceResult<UserResponseDto>.BadRequest($"Role inválido. Valores permitidos: {string.Join(", ", Roles.All)}.");

            // El panel siempre pide el usuario; la API también acepta solo correo (scripts y semillas anteriores)
            var username = NombreUsuario.Normalizar(dto.Username);
            var email = NombreUsuario.Normalizar(dto.Email);
            if (username == null && email == null)
                return ServiceResult<UserResponseDto>.BadRequest("Escribe el usuario con el que esta persona entrará al panel.");
            var invalido = await ValidarAccesoAsync(username, email, null);
            if (invalido != null)
                return invalido.Value.conflicto
                    ? ServiceResult<UserResponseDto>.Conflict(invalido.Value.mensaje)
                    : ServiceResult<UserResponseDto>.BadRequest(invalido.Value.mensaje);

            var user = new User
            {
                UserId = Guid.NewGuid(),
                BusinessId = dto.BusinessId,
                Name = dto.Name.Trim(),
                Username = username,
                Email = email,
                Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone.Trim(),
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
                Role = dto.Role,
                Active = true,
                CreatedAt = DateTime.UtcNow
            };

            _context.Users.Add(user);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Usuario {UserId} creado para el negocio {BusinessId} con rol {Role}.", user.UserId, user.BusinessId, user.Role);

            return ServiceResult<UserResponseDto>.Ok(ToDto(user));
        }

        public async Task<ServiceResult<bool>> UpdateUserAsync(Guid id, UpdateUserDto dto)
        {
            if (!Roles.IsValid(dto.Role))
                return ServiceResult.BadRequest($"Role inválido. Valores permitidos: {string.Join(", ", Roles.All)}.");

            if (!string.IsNullOrEmpty(dto.NewPassword) && dto.NewPassword.Length < 6)
                return ServiceResult.BadRequest("La contraseña debe tener al menos 6 caracteres.");

            var user = await _context.Users.FindAsync(id);
            if (user == null)
                return ServiceResult.NotFound("Usuario no encontrado.");

            var username = dto.Username == null ? user.Username : NombreUsuario.Normalizar(dto.Username);
            var email = dto.Email == null ? user.Email : NombreUsuario.Normalizar(dto.Email);
            if (username == null && email == null)
                return ServiceResult.BadRequest("Debe quedar un usuario o un correo para entrar al panel.");
            var esPrincipal = await _context.Businesses.AnyAsync(b => b.BusinessId == user.BusinessId && b.OwnerUserId == id);
            if (esPrincipal && email == null)
                return ServiceResult.BadRequest("El propietario principal necesita un correo: con él se restablece su contraseña.");
            var invalido = await ValidarAccesoAsync(username, email, id);
            if (invalido != null)
                return invalido.Value.conflicto ? ServiceResult.Conflict(invalido.Value.mensaje) : ServiceResult.BadRequest(invalido.Value.mensaje);

            var roleChanged = user.Role != dto.Role;
            var deactivated = user.Active && !dto.Active;

            user.Name = dto.Name.Trim();
            user.Username = username;
            user.Email = email;
            user.Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone.Trim();
            user.Role = dto.Role;
            user.Active = dto.Active;

            var passwordChanged = !string.IsNullOrEmpty(dto.NewPassword);
            if (passwordChanged)
                user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);

            // Al desactivar o cambiar la contraseña se cierran sus sesiones abiertas
            if (deactivated || passwordChanged)
                await RevokeSessionsAsync(id);

            await _context.SaveChangesAsync();

            // Rol, activo o contraseña pueden haber cambiado: se invalida la caché de permisos y de
            // sesión para que SesionVigente lo vea en la siguiente petición del usuario.
            _permissionCache.Invalidate(id);

            _logger.LogInformation("Usuario {UserId} actualizado. RoleChanged={RoleChanged} Active={Active}.", id, roleChanged, dto.Active);
            return ServiceResult.Ok();
        }

        // Borrado lógico: conserva el historial de turnos del colaborador.
        public async Task<bool> DeleteUserAsync(Guid id)
        {
            var user = await _context.Users.FindAsync(id);
            if (user == null)
                return false;

            user.Active = false;
            await RevokeSessionsAsync(id);
            await _context.SaveChangesAsync();
            _permissionCache.Invalidate(id);

            _logger.LogInformation("Usuario {UserId} desactivado.", id);
            return true;
        }

        // Formato del usuario y del correo, y que no los tenga otra persona (en todo el sistema).
        private async Task<(string mensaje, bool conflicto)?> ValidarAccesoAsync(string? username, string? email, Guid? excepto)
        {
            if (username != null && NombreUsuario.Validar(username) is string error)
                return (error, false);
            if (email != null && !NombreUsuario.CorreoValido(email))
                return ("El correo no es válido.", false);
            if (username != null && await _context.Users.AnyAsync(u => u.Username == username && u.UserId != excepto))
                return ($"El usuario \"{username}\" ya está en uso. Prueba con otro.", true);
            if (email != null && await _context.Users.AnyAsync(u => u.Email == email && u.UserId != excepto))
                return ("Ya existe un usuario con ese correo.", true);
            return null;
        }

        private async Task RevokeSessionsAsync(Guid userId)
        {
            var tokens = await _context.RefreshTokens.Where(r => r.UserId == userId && !r.Revoked).ToListAsync();
            tokens.ForEach(t => t.Revoked = true);
        }

        private static UserResponseDto ToDto(User user) => new()
        {
            UserId = user.UserId,
            BusinessId = user.BusinessId,
            Name = user.Name,
            Username = user.Username,
            Email = user.Email,
            Phone = user.Phone,
            PhotoUrl = user.PhotoUrl,
            Role = user.Role,
            Active = user.Active,
            IsPrincipal = user.Business != null && user.Business.OwnerUserId == user.UserId,
            CreatedAt = user.CreatedAt
        };
    }
}
