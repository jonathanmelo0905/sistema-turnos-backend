using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Controllers
{
    // Clientes de la empresa del token.
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ClientsController : ControllerBase
    {
        private readonly IClientService _clientService;
        private readonly ITenantGuard _tenant;
        private readonly AgendaProDbContext _context;
        private readonly IEnlaceAccesoCliente _acceso;

        public ClientsController(IClientService clientService, ITenantGuard tenant, AgendaProDbContext context, IEnlaceAccesoCliente acceso)
        {
            _acceso = acceso;
            _clientService = clientService;
            _tenant = tenant;
            _context = context;
        }

        // Quien no gestiona el equipo ve solo los clientes que ha atendido (alguno de sus turnos), y en la ficha solo su
        // historial con él. null = ve todos (dueño, Encargado o quien tenga collaborators.manage)
        private async Task<Guid?> SoloDeAsync() =>
            await _tenant.HasPermissionAsync(PermissionCodes.CollaboratorsManage) ? null : _tenant.UserId;

        private async Task<bool> FueraDeAlcanceAsync(Guid clientId) =>
            await SoloDeAsync() is Guid yo
            && !await _context.Appointments.AnyAsync(a => a.ClientId == clientId && a.BusinessId == _tenant.BusinessId && a.UserId == yo);

        private ObjectResult SinAlcance() =>
            StatusCode(StatusCodes.Status403Forbidden, new { message = "Solo puedes ver los clientes que has atendido." });

        [HttpGet]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult<IEnumerable<ClientsDto>>> Get()
        {
            var todos = await _clientService.GetClientsAsync(_tenant.BusinessId);
            if (await SoloDeAsync() is not Guid yo) return Ok(todos);
            var suyos = (await _context.Appointments.AsNoTracking().Where(a => a.BusinessId == _tenant.BusinessId && a.UserId == yo)
                .Select(a => a.ClientId).Distinct().ToListAsync()).ToHashSet();
            return Ok(todos.Where(x => suyos.Contains(x.ClientId)));
        }

        // ── Pestaña Clientes (clients.contacts.view; el Owner lo tiene implícito) ──

        // GET /api/clients/list?q=&segment=&staffId=&sort=&page=&size=
        [HttpGet("list")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult<ClientesListaDto>> List([FromQuery] ClientesFiltroDto filtro) =>
            Ok(await _clientService.ListarAsync(_tenant.BusinessId, filtro, await SoloDeAsync()));

        // GET /api/clients/birthdays?days=7 — Inicio: quién cumple años hoy o en los próximos días
        [HttpGet("birthdays")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult<List<ClienteCumpleDto>>> Birthdays([FromQuery] int days = 7) =>
            Ok(await _clientService.CumpleanosAsync(_tenant.BusinessId, days, await SoloDeAsync()));

        // GET /api/clients/{id}/detail — ficha: datos, cifras, historial y reseñas
        [HttpGet("{clientId:guid}/detail")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult<ClienteDetalleDto>> Detail(Guid clientId)
        {
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            var d = await _clientService.DetalleAsync(_tenant.BusinessId, clientId, await SoloDeAsync());
            return d == null ? NotFound("No se encontró el cliente.") : Ok(d);
        }

        // POST /api/clients/{id}/block { reason } — no podrá reservar ni reprogramar por la web
        [HttpPost("{clientId:guid}/block")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult> Block(Guid clientId, [FromBody] BloquearClienteDto dto)
        {
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            var r = await _clientService.BloquearAsync(_tenant.BusinessId, clientId, true, dto?.Reason);
            return r.ErrorType == ServiceErrorType.NotFound ? NotFound(r.Error) : NoContent();
        }

        [HttpDelete("{clientId:guid}/block")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult> Unblock(Guid clientId)
        {
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            var r = await _clientService.BloquearAsync(_tenant.BusinessId, clientId, false, null);
            return r.ErrorType == ServiceErrorType.NotFound ? NotFound(r.Error) : NoContent();
        }

        // PUT /api/clients/{id}/whatsapp { optIn } — el cliente autoriza (o no) los avisos de sus citas por WhatsApp.
        // Para las citas que se crean desde el panel, que no pasan por la casilla de Reservar.
        [HttpPut("{clientId:guid}/whatsapp")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult> WhatsApp(Guid clientId, [FromBody] ConsentimientoWhatsAppDto dto)
        {
            if (dto == null) return BadRequest("Indica si el cliente autoriza WhatsApp.");
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            var r = await _clientService.ConsentimientoWhatsAppAsync(_tenant.BusinessId, clientId, dto.OptIn);
            return r.ErrorType == ServiceErrorType.NotFound ? NotFound(r.Error) : NoContent();
        }

        // POST /api/clients/{id}/access-link — enlace para que el cliente entre a "Mis turnos" sin escribir
        // nada (vale 48 h). El panel lo manda por WhatsApp asistido: sirve para clientes sin correo.
        [HttpPost("{clientId:guid}/access-link")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult<EnlaceAccesoDto>> AccessLink(Guid clientId)
        {
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            var c = await _context.Clients.AsNoTracking()
                .Where(x => x.ClientId == clientId && x.BusinessId == _tenant.BusinessId)
                .Select(x => new { x.Name, x.Phone, x.Blocked, x.Business.Slug, Empresa = x.Business.Name })
                .FirstOrDefaultAsync();
            if (c == null) return NotFound("No se encontró el cliente.");
            if (string.IsNullOrWhiteSpace(c.Slug)) return BadRequest("La empresa aún no tiene dirección pública.");

            var vence = DateTime.UtcNow + EnlaceAccesoCliente.Vigencia;
            return Ok(new EnlaceAccesoDto
            {
                Url = _acceso.Url(c.Slug, clientId, vence),
                ExpiresAt = vence,
                ClientName = c.Name,
                Phone = c.Phone,
                Business = c.Empresa,
                Blocked = c.Blocked
            });
        }

        // GET /api/clients/search?q= — para reservar en mostrador (todo el personal).
        // Sin el permiso de contactos, el teléfono y el correo se muestran enmascarados (y el turno que
        // se reserve con ese ClientId tampoco los revela: ContactoCliente). Por teléfono se busca con
        // al menos 7 dígitos, para que no sirva de oráculo de qué números son clientes.
        [HttpGet("search")]
        public async Task<ActionResult<List<ClientSearchDto>>> Search([FromQuery] string? q)
        {
            var texto = (q ?? "").Trim();
            if (texto.Length < 2) return Ok(new List<ClientSearchDto>());

            var veContactos = await _tenant.HasPermissionAsync(PermissionCodes.ClientsContactsView);
            var digitos = Telefonos.Digitos(texto);

            var lista = await _context.Clients.AsNoTracking()
                .Where(c => c.BusinessId == _tenant.BusinessId &&
                    ((c.Name != null && c.Name.Contains(texto)) ||
                     (digitos.Length >= 7 && c.Phone != null && c.Phone.Contains(digitos)) ||
                     (c.Email != null && c.Email.Contains(texto))))
                .OrderBy(c => c.Name)
                .Take(8)
                .Select(c => new ClientSearchDto
                {
                    ClientId = c.ClientId,
                    Name = c.Name,
                    Phone = c.Phone,
                    Email = c.Email,
                    Visits = c.Appointments.Count(a => a.Status == AppointmentStatus.Completed),
                    LastVisit = c.Appointments.Where(a => a.Status == AppointmentStatus.Completed).Max(a => (DateTime?)a.DateTimeStart),
                    Blocked = c.Blocked
                })
                .ToListAsync();

            if (!veContactos)
                foreach (var c in lista)
                {
                    c.Phone = ContactoCliente.Enmascarar(c.Phone);
                    c.Email = ContactoCliente.Enmascarar(c.Email);
                }

            return Ok(lista);
        }

        [HttpGet("{clientId:guid}")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult<ClientsDto>> GetClient(Guid clientId)
        {
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            var client = await _clientService.GetClientAsync(clientId);
            if (client == null || !await _context.Clients.AnyAsync(c => c.ClientId == clientId && c.BusinessId == _tenant.BusinessId))
                return NotFound("No se encontró el cliente.");
            return Ok(client);
        }

        [HttpPost]
        public async Task<ActionResult> CreateClient([FromBody] CreateClientDto client)
        {
            if (client == null) return BadRequest("La información del cliente es requerida.");
            client.BusinessId = _tenant.BusinessId;

            var result = await _clientService.CreateClientAsync(client);
            return result.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.Conflict => Conflict(result.Error),
                _ => Ok(result.Data)
            };
        }

        [HttpPut("{clientId:guid}")]
        [Authorize(Policy = "clients.contacts.view")]
        public async Task<ActionResult> UpdateClient(Guid clientId, [FromBody] UpdateClientDto client)
        {
            if (client == null) return BadRequest("La información del cliente es requerida.");
            if (await FueraDeAlcanceAsync(clientId)) return SinAlcance();
            client.BusinessId = _tenant.BusinessId;

            var result = await _clientService.UpdateClientAsync(clientId, client);
            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.Conflict => Conflict(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                _ => Ok(new { message = "Cliente actualizado correctamente.", clientId })
            };
        }

    }
}
