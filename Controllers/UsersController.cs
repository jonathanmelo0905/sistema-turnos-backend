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
        private readonly IAppointmentService _appointments;
        private readonly AvailabilityService _availability;

        public UsersController(IUserService userService, ITenantGuard tenant, IUserPhotoService fotos, AgendaProDbContext context, ICuposService cupos,
            IAppointmentService appointments, AvailabilityService availability)
        {
            _appointments = appointments;
            _availability = availability;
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

        // GET: api/users/contact-handlers — quiénes pueden ver el contacto de los clientes y avisarles
        // (dueños activos y quienes tienen clients.contacts.view). Lo usa el aviso "Contacto protegido".
        [HttpGet("contact-handlers")]
        [Authorize]
        public async Task<ActionResult<List<ContactHandlerDto>>> GetContactHandlers()
        {
            var lista = await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == _tenant.BusinessId && u.Active && u.Role != Roles.PlatformAdmin
                    && (u.Role == Roles.Owner || u.UserPermissions.Any(p => p.Permission.Code == PermissionCodes.ClientsContactsView)))
                .OrderBy(u => u.Role == Roles.Owner ? 0 : 1).ThenBy(u => u.Name)
                .Select(u => new ContactHandlerDto { UserId = u.UserId, Name = u.Name, PhotoUrl = u.PhotoUrl, Role = u.Role })
                .ToListAsync();
            return Ok(lista);
        }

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

            if (await _userService.TurnosAbiertosAsync(id) is int abiertos && abiertos > 0)
            {
                var nombre = await _context.Users.Where(u => u.UserId == id).Select(u => u.Name).FirstAsync();
                return Conflict(AgendaApp.Services.UserService.MensajeTurnosAbiertos(nombre, abiertos));
            }

            return await _userService.DeleteUserAsync(id) ? NoContent() : NotFound();
        }

        // GET: api/users/{id}/open-appointments — turnos abiertos (lo que impide desactivarlo)
        [HttpGet("{id:guid}/open-appointments")]
        [Authorize(Policy = "collaborators.manage")]
        public async Task<ActionResult<List<OpenAppointmentDto>>> GetOpenAppointments(Guid id)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound();
            return Ok(await AbiertosAsync(id));
        }

        // POST: api/users/{id}/transfer-open { toUserId? } — cede a otra persona, a la misma hora, los turnos
        // abiertos que todavía no pasaron. Sin toUserId, a quien esté libre y preste el servicio (el de menos turnos
        // ese día). Los que ya pasaron o están en atención no se ceden: hay que cerrarlos desde el detalle.
        [HttpPost("{id:guid}/transfer-open")]
        [Authorize(Policy = "collaborators.manage")]
        public async Task<ActionResult<TransferOpenResultDto>> TransferOpen(Guid id, [FromBody] TransferOpenDto dto)
        {
            if (!await _tenant.UserInBusinessAsync(id))
                return NotFound();
            if (!await _tenant.CanManageUserAsync(id))
                return StatusCode(403, new { message = "Los turnos del dueño solo los gestiona un dueño." });
            if (dto.ToUserId == id)
                return BadRequest("Elige a otra persona.");
            if (dto.ToUserId is Guid destino && !await _context.Users.AnyAsync(u => u.UserId == destino
                    && u.BusinessId == _tenant.BusinessId && u.Active && u.IsWorker))
                return BadRequest("Esa persona no existe, está inactiva o no atiende clientes.");

            var nombre = await _context.Users.Where(u => u.UserId == id).Select(u => u.Name).FirstAsync();
            var candidatos = await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == _tenant.BusinessId && u.Active && u.IsWorker && u.UserId != id
                    && (dto.ToUserId == null || u.UserId == dto.ToUserId))
                .Select(u => new { u.UserId, u.Name, Servicios = u.UserServices.Select(s => s.ServiceId).ToList() })
                .ToListAsync();

            var resultado = new TransferOpenResultDto();
            foreach (var t in await AbiertosAsync(id))
            {
                if (t.MustClose)
                {
                    resultado.Failed.Add(new TransferFailDto
                    {
                        AppointmentId = t.AppointmentId,
                        Reason = t.Status == AppointmentStatus.InProgress
                            ? "Está en atención: finalízalo desde el detalle."
                            : "Ya pasó: márcalo como atendido, no asistió o cancélalo desde el detalle."
                    });
                    continue;
                }

                var conServicio = candidatos.Where(c => c.Servicios.Contains(t.ServiceId)).ToList();
                if (conServicio.Count == 0)
                {
                    var quien = candidatos.FirstOrDefault()?.Name.Split(' ')[0] ?? "Esa persona";
                    resultado.Failed.Add(new TransferFailDto
                    {
                        AppointmentId = t.AppointmentId,
                        Reason = dto.ToUserId != null ? $"{quien} no presta {t.ServiceName}." : $"Nadie más presta {t.ServiceName}."
                    });
                    continue;
                }

                // Menos turnos ese día primero
                var dia = t.DateTimeStart.Date;
                var ids = conServicio.Select(c => c.UserId).ToList();
                var carga = await _context.Appointments.AsNoTracking()
                    .Where(a => ids.Contains(a.UserId) && a.DateTimeStart >= dia && a.DateTimeStart < dia.AddDays(1)
                        && a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.RejectedOutOfHours)
                    .GroupBy(a => a.UserId).Select(g => new { g.Key, N = g.Count() })
                    .ToDictionaryAsync(x => x.Key, x => x.N);

                string? motivo = null;
                var cedido = false;
                foreach (var c in conServicio.OrderBy(c => carga.GetValueOrDefault(c.UserId)))
                {
                    var libre = await _availability.IsUserAvailable(c.UserId, t.DateTimeStart, t.DateTimeEnd, t.ServiceId, t.AppointmentId);
                    if (!libre.Status)
                    {
                        motivo = $"{c.Name.Split(' ')[0]} no está libre a esa hora.";
                        continue;
                    }
                    var r = await _appointments.RescheduleAsync(_tenant.BusinessId, t.AppointmentId, _tenant.UserId, new AppointmentRescheduleDto
                    {
                        Start = t.DateTimeStart,
                        UserId = c.UserId,
                        Note = $"Cedido al desactivar a {nombre}"
                    });
                    if (r.Success) { cedido = true; break; }
                    motivo = r.Error;
                }
                if (cedido) resultado.Transferred++;
                else resultado.Failed.Add(new TransferFailDto { AppointmentId = t.AppointmentId, Reason = motivo ?? "No se pudo ceder." });
            }
            return Ok(resultado);
        }

        // PUT: api/users/{id}/web { showOnWeb } — sale o no en la página web (sigue activo en el panel)
        [HttpPut("{id:guid}/web")]
        [Authorize(Policy = "collaborators.manage")]
        public async Task<IActionResult> SetShowOnWeb(Guid id, [FromBody] ShowOnWebDto dto)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == id && u.BusinessId == _tenant.BusinessId);
            if (user == null) return NotFound();
            if (!await _tenant.CanManageUserAsync(id))
                return StatusCode(403, new { message = "Al dueño solo lo gestiona otro dueño." });
            user.ShowOnWeb = dto.ShowOnWeb;
            await _context.SaveChangesAsync();
            return NoContent();
        }

        private async Task<List<OpenAppointmentDto>> AbiertosAsync(Guid userId)
        {
            var ahora = DateTime.Now;
            var lista = await _context.Appointments.AsNoTracking()
                .Where(a => a.UserId == userId && a.BusinessId == _tenant.BusinessId && (a.Status == AppointmentStatus.Pending
                    || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.InProgress
                    || a.Status == AppointmentStatus.PendingOutOfHours))
                .OrderBy(a => a.DateTimeStart)
                .Select(a => new OpenAppointmentDto
                {
                    AppointmentId = a.AppointmentId,
                    DateTimeStart = a.DateTimeStart,
                    DateTimeEnd = a.DateTimeEnd,
                    Status = a.Status,
                    ClientName = a.Client.Name,
                    ServiceId = a.serviceId,
                    ServiceName = a.Service.Name
                }).ToListAsync();
            lista.ForEach(a => a.MustClose = a.Status == AppointmentStatus.InProgress || a.DateTimeStart <= ahora);
            return lista;
        }

        private Task<bool> EsPrincipalAsync(Guid userId) =>
            _context.Businesses.AnyAsync(b => b.BusinessId == _tenant.BusinessId && b.OwnerUserId == userId);
    }
}
