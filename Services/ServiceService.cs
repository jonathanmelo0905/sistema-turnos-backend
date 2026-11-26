using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;
using ServiceEntity = AgendaApp.Context.Service;
using UserServiceEntity = AgendaApp.Context.UserService;

namespace AgendaApp.Services
{
    public class ServiceService : IServiceService
    {
        private readonly AgendaProDbContext _context;
        private readonly ILogger<ServiceService> _logger;

        private const string SinWhatsApp =
            "Para usar «Precio a cotizar» primero agrega el WhatsApp de tu empresa en Contacto: el botón Cotizar lleva a ese número.";

        public ServiceService(AgendaProDbContext context, ILogger<ServiceService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<List<ServiceResponseDto>> GetServicesAsync(Guid businessId)
        {
            return await _context.Services
                .Where(s => s.BusinessId == businessId)
                .OrderBy(s => s.Name)
                .Select(s => new ServiceResponseDto
                {
                    ServiceId = s.ServiceId,
                    BusinessId = s.BusinessId,
                    Name = s.Name,
                    Description = s.Description,
                    DurationMin = s.DurationMin,
                    Price = s.Price,
                    Active = s.Active,
                    CategoryId = s.CategoryId,
                    CategoryName = s.Category != null ? s.Category.Name : null,
                    AllowsSimultaneous = s.AllowsSimultaneous,
                    QuoteOnly = s.QuoteOnly,
                    Audience = s.Audience,
                    AlsoCategoryIds = s.AlsoCategories.Select(x => x.CategoryId).ToList()
                })
                .ToListAsync();
        }

        public async Task<ServiceResult<ServiceResponseDto>> CreateServiceAsync(ServiceCreateDto dto)
        {
            var business = await _context.Businesses
                .Where(b => b.BusinessId == dto.BusinessId)
                .Select(b => new { b.WhatsApp })
                .FirstOrDefaultAsync();
            if (business == null)
                return ServiceResult<ServiceResponseDto>.NotFound("El negocio especificado no existe.");
            if (dto.QuoteOnly && string.IsNullOrWhiteSpace(business.WhatsApp))
                return ServiceResult<ServiceResponseDto>.BadRequest(SinWhatsApp);
            if (!ServiceAudience.Normalizar(dto.Audience, out var audiencia))
                return ServiceResult<ServiceResponseDto>.BadRequest(ServiceAudience.Invalido);

            var service = new ServiceEntity
            {
                ServiceId = Guid.NewGuid(),
                BusinessId = dto.BusinessId,
                Name = dto.Name.Trim(),
                Description = dto.Description,
                DurationMin = dto.DurationMin,
                Price = dto.Price,
                CategoryId = dto.CategoryId,
                AllowsSimultaneous = dto.AllowsSimultaneous,
                QuoteOnly = dto.QuoteOnly,
                Audience = audiencia,
                Active = true,
                AlsoCategories = (dto.CategoryId == null ? new List<Guid>() : dto.AlsoCategoryIds ?? new())
                    .Distinct().Select(c => new ServiceExtraCategory { CategoryId = c }).ToList()
            };

            // Trabajadores elegidos en la misma modal: se guardan con el servicio (todo o nada)
            var userIds = dto.UserIds ?? [];
            if (userIds.Count > 0)
            {
                var personas = await _context.Users
                    .Where(u => userIds.Contains(u.UserId) && u.BusinessId == dto.BusinessId)
                    .Select(u => new { u.UserId, u.Name, u.Active, u.IsWorker })
                    .ToListAsync();
                if (personas.Count != userIds.Count)
                    return ServiceResult<ServiceResponseDto>.BadRequest("Una de las personas elegidas no pertenece a tu empresa.");
                var noAtiende = personas.FirstOrDefault(p => !p.Active || !p.IsWorker);
                if (noAtiende != null)
                    return ServiceResult<ServiceResponseDto>.BadRequest(noAtiende.Active
                        ? $"{noAtiende.Name} es administrativa: márcala como trabajador en Equipo para asignarle servicios."
                        : $"{noAtiende.Name} está inactiva: actívala en Equipo para asignarle servicios.");
            }

            _context.Services.Add(service);
            foreach (var userId in userIds)
                _context.UserServices.Add(new UserServiceEntity { UserId = userId, ServiceId = service.ServiceId });
            await _context.SaveChangesAsync();

            _logger.LogInformation("Servicio {ServiceId} creado para negocio {BusinessId}; asignado a {Asignados} persona(s).",
                service.ServiceId, service.BusinessId, userIds.Count);

            return ServiceResult<ServiceResponseDto>.Ok(await ToDtoAsync(service));
        }

        public async Task<ServiceResult<ServiceResponseDto>> UpdateServiceAsync(Guid id, ServiceUpdateDto dto)
        {
            var service = await _context.Services.FindAsync(id);
            if (service == null)
                return ServiceResult<ServiceResponseDto>.NotFound("Servicio no encontrado.");

            service.Name = dto.Name.Trim();
            service.Description = dto.Description;
            service.DurationMin = dto.DurationMin;
            service.Price = dto.Price;
            service.Active = dto.Active;
            service.CategoryId = dto.CategoryId;
            if (dto.AllowsSimultaneous.HasValue) service.AllowsSimultaneous = dto.AllowsSimultaneous.Value;
            if (dto.QuoteOnly == true && !service.QuoteOnly)
            {
                var whatsApp = await _context.Businesses
                    .Where(b => b.BusinessId == service.BusinessId)
                    .Select(b => b.WhatsApp)
                    .FirstOrDefaultAsync();
                if (string.IsNullOrWhiteSpace(whatsApp))
                    return ServiceResult<ServiceResponseDto>.BadRequest(SinWhatsApp);
            }
            if (dto.QuoteOnly.HasValue) service.QuoteOnly = dto.QuoteOnly.Value;
            if (dto.Audience != null)
            {
                if (!ServiceAudience.Normalizar(dto.Audience, out var audiencia))
                    return ServiceResult<ServiceResponseDto>.BadRequest(ServiceAudience.Invalido);
                service.Audience = audiencia;
            }
            // "También aparece en": se reemplazan (sin categoría principal no hay otras)
            var actuales = await _context.ServiceExtraCategories.Where(x => x.ServiceId == id).ToListAsync();
            if (dto.AlsoCategoryIds != null || service.CategoryId == null)
            {
                var nuevas = service.CategoryId == null ? new List<Guid>() : (dto.AlsoCategoryIds ?? new()).Distinct().Where(c => c != service.CategoryId).ToList();
                _context.ServiceExtraCategories.RemoveRange(actuales.Where(x => !nuevas.Contains(x.CategoryId)));
                foreach (var c in nuevas.Where(c => actuales.All(x => x.CategoryId != c)))
                    _context.ServiceExtraCategories.Add(new ServiceExtraCategory { ServiceId = id, CategoryId = c });
            }
            else
                // La principal cambió a una que estaba entre las otras: deja de estar repetida
                _context.ServiceExtraCategories.RemoveRange(actuales.Where(x => x.CategoryId == service.CategoryId));

            await _context.SaveChangesAsync();

            _logger.LogInformation("Servicio {ServiceId} actualizado.", id);

            return ServiceResult<ServiceResponseDto>.Ok(await ToDtoAsync(service));
        }

        public async Task<ServiceResult<bool>> DeactivateServiceAsync(Guid id)
        {
            var service = await _context.Services.FindAsync(id);
            if (service == null)
                return ServiceResult.NotFound("Servicio no encontrado.");

            service.Active = false;
            await _context.SaveChangesAsync();

            _logger.LogInformation("Servicio {ServiceId} desactivado.", id);
            return ServiceResult.Ok();
        }

        private async Task<ServiceResponseDto> ToDtoAsync(ServiceEntity service)
        {
            var categoryName = service.CategoryId == null
                ? null
                : await _context.Categories
                    .Where(c => c.CategoryId == service.CategoryId)
                    .Select(c => c.Name)
                    .FirstOrDefaultAsync();

            return new ServiceResponseDto
            {
                ServiceId = service.ServiceId,
                BusinessId = service.BusinessId,
                Name = service.Name,
                Description = service.Description,
                DurationMin = service.DurationMin,
                Price = service.Price,
                Active = service.Active,
                CategoryId = service.CategoryId,
                CategoryName = categoryName,
                AllowsSimultaneous = service.AllowsSimultaneous,
                QuoteOnly = service.QuoteOnly,
                Audience = service.Audience,
                AlsoCategoryIds = await _context.ServiceExtraCategories.Where(x => x.ServiceId == service.ServiceId).Select(x => x.CategoryId).ToListAsync()
            };
        }
    }
}
