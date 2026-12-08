using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class BusinessService : IBusinessService
    {
        private readonly AgendaProDbContext _context;
        private readonly ILogger<BusinessService> _logger;
        // Dirección del front de clientes (App:ClienteUrl), para mostrar "Dirección de tu página"
        private readonly string _clienteUrl;

        public BusinessService(AgendaProDbContext context, ILogger<BusinessService> logger, IConfiguration config)
        {
            _context = context;
            _logger = logger;
            _clienteUrl = (config["App:ClienteUrl"] ?? "http://localhost:4400").TrimEnd('/');
        }

        public async Task<ServiceResult<BusinessResponseDto>> GetBusinessAsync(Guid businessId)
        {
            var business = await _context.Businesses
                .Include(b => b.Users)
                .FirstOrDefaultAsync(b => b.BusinessId == businessId);

            if (business == null)
            {
                _logger.LogWarning("Negocio no encontrado: {BusinessId}", businessId);
                return ServiceResult<BusinessResponseDto>.NotFound("Negocio no encontrado.");
            }

            return ServiceResult<BusinessResponseDto>.Ok(ToDto(business));
        }

        public async Task<ServiceResult<BusinessSetupDto>> GetSetupAsync(Guid businessId)
        {
            var b = await _context.Businesses.AsNoTracking().FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null)
                return ServiceResult<BusinessSetupDto>.NotFound("No encontramos la empresa.");

            return ServiceResult<BusinessSetupDto>.Ok(new BusinessSetupDto
            {
                Datos = (!string.IsNullOrWhiteSpace(b.Phone) || !string.IsNullOrWhiteSpace(b.WhatsApp))
                    && !string.IsNullOrWhiteSpace(b.Address) && !string.IsNullOrWhiteSpace(b.Description),
                Imagenes = b.LogoUrl != null && b.CoverUrl != null,
                Horario = await _context.BusinessSchedules.AnyAsync(s => s.BusinessId == businessId && s.IsOpen),
                Categorias = await _context.Categories.AnyAsync(c => c.BusinessId == businessId && c.Active),
                Servicios = await _context.Services.AnyAsync(s => s.BusinessId == businessId && s.Active),
                Equipo = await _context.UserServices.AnyAsync(us => us.User.BusinessId == businessId && us.User.Active && us.User.IsWorker && us.User.ShowOnWeb && us.Service.Active),
                Publicada = b.IsPublished
            });
        }

        // El dueño decide si la empresa sale en la web pública (directorio y página de reservas)
        public async Task<ServiceResult<BusinessResponseDto>> SetVisibilityAsync(Guid businessId, bool published)
        {
            var business = await _context.Businesses.FirstOrDefaultAsync(b => b.BusinessId == businessId);
            if (business == null)
                return ServiceResult<BusinessResponseDto>.NotFound("No encontramos la empresa.");
            if (published && string.IsNullOrWhiteSpace(business.Slug))
                return ServiceResult<BusinessResponseDto>.BadRequest("Define la dirección de tu página antes de publicarla.");

            business.IsPublished = published;
            await _context.SaveChangesAsync();
            return await GetBusinessAsync(businessId);
        }

        public async Task<ServiceResult<BusinessResponseDto>> UpdateBusinessAsync(Guid businessId, BusinessUpdateDto dto)
        {
            var business = await _context.Businesses
                .Include(b => b.Users)
                .FirstOrDefaultAsync(b => b.BusinessId == businessId);

            if (business == null)
                return ServiceResult<BusinessResponseDto>.NotFound("Negocio no encontrado.");

            if (await _context.Businesses.AnyAsync(b => b.Email == dto.Email && b.BusinessId != businessId))
                return ServiceResult<BusinessResponseDto>.Conflict("Ya existe otra empresa con ese correo.");

            if (dto.SlotIntervalMin is int intervalo && !IntervaloReservas.Permitidos.Contains(intervalo))
                return ServiceResult<BusinessResponseDto>.BadRequest("El intervalo de horas debe ser Automático, 15, 30 o 60 minutos.");
            if (dto.TeamWorkPhotos is int modoFotos && !TeamWorkPhotosModes.Valido(modoFotos))
                return ServiceResult<BusinessResponseDto>.BadRequest("Elige quién publica las fotos del trabajo del equipo.");

            business.Name = dto.Name.Trim();
            business.Email = dto.Email.Trim();
            business.Phone = Clean(dto.Phone);
            business.Address = Clean(dto.Address);
            business.Description = Clean(dto.Description);
            business.WhatsApp = Clean(dto.WhatsApp);
            business.Instagram = Clean(dto.Instagram);
            business.Facebook = Clean(dto.Facebook);
            business.TikTok = Clean(dto.TikTok);
            business.AllowOutOfHoursBooking = dto.AllowOutOfHoursBooking;
            business.CollaboratorApprovesOutOfHours = dto.CollaboratorApprovesOutOfHours;
            business.CancelLimitHours = dto.CancelLimitHours;
            business.MinAdvanceMinutes = dto.MinAdvanceMinutes;
            business.BufferMinutes = dto.BufferMinutes;
            business.MaxDaysAhead = dto.MaxDaysAhead;
            if (dto.SlotIntervalMin.HasValue) business.SlotIntervalMin = dto.SlotIntervalMin.Value;
            business.ValleyOnReschedule = dto.ValleyOnReschedule;
            if (dto.AutoReminder24h.HasValue) business.AutoReminder24h = dto.AutoReminder24h.Value;
            if (dto.AutoReminder2h.HasValue) business.AutoReminder2h = dto.AutoReminder2h.Value;
            if (dto.TeamEditsPublicProfile.HasValue) business.TeamEditsPublicProfile = dto.TeamEditsPublicProfile.Value;
            if (dto.TeamWorkPhotos.HasValue) business.TeamWorkPhotos = dto.TeamWorkPhotos.Value;
            if (dto.ProtectClientContact.HasValue) business.ProtectClientContact = dto.ProtectClientContact.Value;
            if (dto.AskBirthday.HasValue)
            {
                business.AskBirthday = dto.AskBirthday.Value;
                business.BirthdayMessage = Clean(dto.BirthdayMessage);
            }
            if (dto.BrandPrimary != null) business.BrandPrimary = ColoresMarca.Normalizar(dto.BrandPrimary);
            if (dto.BrandSecondary != null) business.BrandSecondary = ColoresMarca.Normalizar(dto.BrandSecondary);
            if (dto.BrandAccent != null) business.BrandAccent = ColoresMarca.Normalizar(dto.BrandAccent);
            if (dto.BrandOnWeb.HasValue) business.BrandOnWeb = dto.BrandOnWeb.Value;
            if (dto.ShowServiceNotice.HasValue)
            {
                var titulo = Clean(dto.ServiceNoticeTitle);
                if (dto.ShowServiceNotice.Value && titulo == null)
                    return ServiceResult<BusinessResponseDto>.BadRequest("Escribe el título del aviso de servicios o desactívalo.");
                business.ShowServiceNotice = dto.ShowServiceNotice.Value;
                business.ServiceNoticeTitle = titulo;
                business.ServiceNoticeText = Clean(dto.ServiceNoticeText);
            }

            // La dirección pública es fija: se asigna al registrar la empresa y ya no se cambia
            // (los clientes la tienen guardada y compartida). Solo se acepta si aún no tiene una.
            if (string.IsNullOrWhiteSpace(business.Slug) && !string.IsNullOrWhiteSpace(dto.Slug))
            {
                var slug = SlugHelper.Normalize(dto.Slug);
                if (SlugHelper.EsReservado(slug))
                    return ServiceResult<BusinessResponseDto>.Conflict("Esa dirección está reservada por la plataforma. Prueba con otra.");
                if (await _context.Businesses.AnyAsync(b => b.Slug == slug && b.BusinessId != businessId))
                    return ServiceResult<BusinessResponseDto>.Conflict("Esa dirección ya la usa otra empresa. Prueba con otra.");
                business.Slug = slug;
            }

            await _context.SaveChangesAsync();
            _logger.LogInformation("Perfil del negocio {BusinessId} actualizado.", businessId);

            return ServiceResult<BusinessResponseDto>.Ok(ToDto(business));
        }

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private BusinessResponseDto ToDto(Business business) => new()
        {
            BusinessId = business.BusinessId,
            ClientUrl = _clienteUrl,
            Name = business.Name,
            Email = business.Email,
            Phone = business.Phone,
            LogoUrl = business.LogoUrl,
            IsPublished = business.IsPublished,
            CoverUrl = business.CoverUrl,
            Address = business.Address,
            Description = business.Description,
            WhatsApp = business.WhatsApp,
            Instagram = business.Instagram,
            Facebook = business.Facebook,
            TikTok = business.TikTok,
            AllowOutOfHoursBooking = business.AllowOutOfHoursBooking,
            CollaboratorApprovesOutOfHours = business.CollaboratorApprovesOutOfHours,
            OwnerUserId = business.OwnerUserId,
            Slug = business.Slug,
            CancelLimitHours = business.CancelLimitHours,
            MinAdvanceMinutes = business.MinAdvanceMinutes,
            BufferMinutes = business.BufferMinutes,
            MaxDaysAhead = business.MaxDaysAhead,
            SlotIntervalMin = business.SlotIntervalMin,
            ValleyOnReschedule = business.ValleyOnReschedule,
            AutoReminder24h = business.AutoReminder24h,
            AutoReminder2h = business.AutoReminder2h,
            TeamEditsPublicProfile = business.TeamEditsPublicProfile,
            TeamWorkPhotos = business.TeamWorkPhotos,
            ProtectClientContact = business.ProtectClientContact,
            BrandPrimary = business.BrandPrimary,
            BrandSecondary = business.BrandSecondary,
            BrandAccent = business.BrandAccent,
            BrandOnWeb = business.BrandOnWeb,
            AskBirthday = business.AskBirthday,
            BirthdayMessage = business.BirthdayMessage,
            ShowServiceNotice = business.ShowServiceNotice,
            ServiceNoticeTitle = business.ServiceNoticeTitle,
            ServiceNoticeText = business.ServiceNoticeText,
            PlanId = business.PlanId,
            CreatedAt = business.CreatedAt,
            Users = business.Users.Select(u => new UserResponseDto
            {
                IsPrincipal = business.OwnerUserId == u.UserId,
                UserId = u.UserId,
                Name = u.Name,
                Username = u.Username,
                Email = u.Email,
                Phone = u.Phone,
                PhotoUrl = u.PhotoUrl,
                BusinessId = business.BusinessId,
                Role = u.Role,
                Active = u.Active,
                IsWorker = u.IsWorker,
                CreatedAt = u.CreatedAt,
            }).ToList()
        };
    }
}
