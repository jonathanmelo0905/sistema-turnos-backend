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
        private readonly ICuposService _cupos;

        private readonly ISchedulesService _jornadas;

        public UserService(AgendaProDbContext context, IPermissionCache permissionCache, ILogger<UserService> logger, ICuposService cupos, ISchedulesService jornadas)
        {
            _jornadas = jornadas;
            _cupos = cupos;
            _context = context;
            _permissionCache = permissionCache;
            _logger = logger;
        }

        public async Task<List<UserResponseDto>> GetUsersByBusinessAsync(Guid businessId)
        {
            var usuarios = await _context.Users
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
                    Bio = u.Bio,
                    Nickname = u.Nickname,
                    PublicTitle = u.PublicTitle,
                    MaxConsecutiveServices = u.MaxConsecutiveServices,
                    Role = u.Role,
                    Active = u.Active,
                    IsPrincipal = u.Business.OwnerUserId == u.UserId,
                    IsWorker = u.IsWorker,
                    ShowOnWeb = u.ShowOnWeb,
                    FollowsBusinessSchedule = u.FollowsBusinessSchedule,
                    CreatedAt = u.CreatedAt
                })
                .ToListAsync();

            // Posición de cada persona en el orden del equipo de la web (Mi página web › Orden): la agenda
            // de Turnos muestra las columnas en ese orden. La lista sigue por nombre (es el desempate).
            var pageJson = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)
                .Select(b => b.PageJson).FirstOrDefaultAsync();
            var notas = await PublicService.NotasPorPersonaAsync(_context, businessId);
            var personas = usuarios.Select(u => new PaginaPersonaDto
            {
                UserId = u.UserId, Name = u.Name, IsOwner = u.IsPrincipal,
                RatingCount = notas.TryGetValue(u.UserId, out var n) ? n.Count : 0,
                RatingAverage = notas.TryGetValue(u.UserId, out var m) ? m.Average : 0
            }).ToList();
            var orden = PaginaService.OrdenarEquipo(personas, PaginaService.Leer(pageJson));
            var posicion = orden.Select((p, i) => (p.UserId, i)).ToDictionary(x => x.UserId, x => x.i);
            foreach (var u in usuarios) u.WebOrder = posicion[u.UserId];
            return usuarios;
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

            var bio = PerfilPublico.Normalizar(dto.Bio, null);
            var apodo = PerfilPublico.Normalizar(dto.Nickname, null, esApodo: true);
            if (PerfilPublico.Validar(bio, apodo, null) is string errorPerfil)
                return ServiceResult<UserResponseDto>.BadRequest(errorPerfil);

            // Se puede crear de más, pero sin cupo en el plan queda desactivado
            var sinCupo = await _cupos.SinCupoAsync(dto.BusinessId, dto.IsWorker);

            var user = new User
            {
                UserId = Guid.NewGuid(),
                BusinessId = dto.BusinessId,
                Name = dto.Name.Trim(),
                Username = username,
                Email = email,
                Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone.Trim(),
                Bio = bio,
                Nickname = apodo,
                MaxConsecutiveServices = dto.MaxConsecutiveServices ?? 2,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
                Role = dto.Role,
                IsWorker = dto.IsWorker,
                // Por defecto quien atiende sigue el horario de la empresa (solo elige su almuerzo)
                FollowsBusinessSchedule = dto.FollowsBusinessSchedule ?? dto.IsWorker,
                Active = sinCupo == null,
                CreatedAt = DateTime.UtcNow
            };

            _context.Users.Add(user);
            await PermisosDeRolAsync(user, null);
            await _context.SaveChangesAsync();
            if (user.FollowsBusinessSchedule)
            {
                await _jornadas.SincronizarConEmpresaAsync(new[] { user.UserId }, user.BusinessId);
                await _context.SaveChangesAsync();
            }

            _logger.LogInformation("Usuario {UserId} creado para el negocio {BusinessId} con rol {Role}.", user.UserId, user.BusinessId, user.Role);

            var creado = ToDto(user);
            if (sinCupo != null) creado.InactiveReason = $"Quedó desactivado. {sinCupo}";
            return ServiceResult<UserResponseDto>.Ok(creado);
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

            // La etiqueta de la tarjeta solo es del propietario principal (a los demás se les ignora)
            var bio = PerfilPublico.Normalizar(dto.Bio, user.Bio);
            var apodo = PerfilPublico.Normalizar(dto.Nickname, user.Nickname, esApodo: true);
            var etiqueta = esPrincipal ? PerfilPublico.Normalizar(dto.PublicTitle, user.PublicTitle) : user.PublicTitle;
            if (PerfilPublico.Validar(bio, apodo, etiqueta) is string errorPerfil)
                return ServiceResult.BadRequest(errorPerfil);

            var roleChanged = user.Role != dto.Role;
            var deactivated = user.Active && !dto.Active;

            // No se desactiva a quien tiene turnos abiertos: primero se ceden, reprograman o terminan
            if (deactivated && await TurnosAbiertosAsync(id) is int abiertos && abiertos > 0)
                return ServiceResult.Conflict(MensajeTurnosAbiertos(user.Name, abiertos));

            // Activar a alguien o cambiarle el tipo estando activo ocupa un cupo del plan
            var esTrabajador = dto.IsWorker ?? user.IsWorker;
            if (dto.Active && (!user.Active || esTrabajador != user.IsWorker)
                && await _cupos.SinCupoAsync(user.BusinessId, esTrabajador, id) is string sinCupo)
                return ServiceResult.Conflict(sinCupo);

            // Pasa a administrativo: deja de atender, así que se le quitan los servicios (sale de reservas)
            if (user.IsWorker && !esTrabajador)
                _context.UserServices.RemoveRange(_context.UserServices.Where(us => us.UserId == id));
            user.IsWorker = esTrabajador;

            user.Name = dto.Name.Trim();
            user.Username = username;
            user.Email = email;
            user.Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone.Trim();
            user.Bio = bio;
            user.Nickname = apodo;
            user.PublicTitle = etiqueta;
            if (dto.MaxConsecutiveServices.HasValue) user.MaxConsecutiveServices = dto.MaxConsecutiveServices.Value;
            var rolAnterior = user.Role;
            user.Role = dto.Role;
            user.Active = dto.Active;
            await PermisosDeRolAsync(user, rolAnterior);
            if (dto.ShowOnWeb.HasValue) user.ShowOnWeb = dto.ShowOnWeb.Value;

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

        // Permisos que trae el rol: al quedar como Encargado se le agregan los que le falten de PorDefectoEncargado (el dueño
        // puede quitarle alguno después); al pasar de Encargado a Colaborador se le quitan los de gestión. Quien los otorga en
        // el registro es el propietario principal (o la misma persona si la empresa aún no tiene). No guarda: lo hace quien llama.
        private async Task PermisosDeRolAsync(User user, string? rolAnterior)
        {
            if (rolAnterior == user.Role) return;
            if (user.Role == Roles.Encargado)
            {
                var codigos = PermissionCodes.PorDefectoEncargado.ToList();
                var ids = await _context.Permissions.Where(p => codigos.Contains(p.Code)).Select(p => p.PermissionId).ToListAsync();
                var tiene = await _context.UserPermissions.Where(up => up.UserId == user.UserId).Select(up => up.PermissionId).ToListAsync();
                var otorga = await _context.Businesses.Where(b => b.BusinessId == user.BusinessId).Select(b => b.OwnerUserId).FirstOrDefaultAsync() ?? user.UserId;
                foreach (var id in ids.Except(tiene))
                    _context.UserPermissions.Add(new UserPermission { UserId = user.UserId, PermissionId = id, GrantedAt = DateTime.UtcNow, GrantedByUserId = otorga });
            }
            else if (rolAnterior == Roles.Encargado && user.Role == Roles.Colaborador)
            {
                var codigos = PermissionCodes.GestionEncargado.ToList();
                _context.UserPermissions.RemoveRange(_context.UserPermissions
                    .Where(up => up.UserId == user.UserId && codigos.Contains(up.Permission.Code)));
            }
        }

        // Borrado lógico: conserva el historial de turnos del colaborador.
        public async Task<bool> DeleteUserAsync(Guid id)
        {
            var user = await _context.Users.FindAsync(id);
            if (user == null)
                return false;

            if (await TurnosAbiertosAsync(id) > 0) return false;
            user.Active = false;
            await RevokeSessionsAsync(id);
            await _context.SaveChangesAsync();
            _permissionCache.Invalidate(id);

            _logger.LogInformation("Usuario {UserId} desactivado.", id);
            return true;
        }

        // Pendientes, confirmados, en atención o fuera de horario por aprobar, de cualquier fecha
        public Task<int> TurnosAbiertosAsync(Guid userId) =>
            _context.Appointments.CountAsync(a => a.UserId == userId && (a.Status == AppointmentStatus.Pending
                || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.InProgress
                || a.Status == AppointmentStatus.PendingOutOfHours));

        public static string MensajeTurnosAbiertos(string nombre, int abiertos) =>
            $"{nombre.Split(' ')[0]} tiene {abiertos} {(abiertos == 1 ? "turno abierto" : "turnos abiertos")}. "
            + "Cédelos a otra persona, reprográmalos o termínalos antes de desactivarlo: lo que ya atendió se conserva.";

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
            Bio = user.Bio,
            Nickname = user.Nickname,
            PublicTitle = user.PublicTitle,
            MaxConsecutiveServices = user.MaxConsecutiveServices,
            Role = user.Role,
            Active = user.Active,
            IsPrincipal = user.Business != null && user.Business.OwnerUserId == user.UserId,
            IsWorker = user.IsWorker,
            ShowOnWeb = user.ShowOnWeb,
            FollowsBusinessSchedule = user.FollowsBusinessSchedule,
            CreatedAt = user.CreatedAt
        };
    }
}
