using System.Net;
using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Página web de la plataforma: lo que ve el público (GET api/public/site, formulario de contacto)
    // y lo que edita el operador (textos, planes, preguntas frecuentes, solicitudes y logos que salen).
    public interface ISitioService
    {
        Task<PublicSiteDto> PublicoAsync();
        Task<ServiceResult<bool>> ContactoAsync(PublicContactDto dto);

        Task<PlatformSiteDto> SitioAsync();
        Task<ServiceResult<PlatformSiteDto>> GuardarSitioAsync(PlatformSiteSaveDto dto);

        Task<List<PlanWebDto>> PlanesAsync();
        Task<ServiceResult<PlanWebDto>> CrearPlanAsync(PlanSaveDto dto);
        Task<ServiceResult<PlanWebDto>> EditarPlanAsync(int planId, PlanSaveDto dto);
        Task<ServiceResult<PlanWebDto>> DesactivarPlanAsync(int planId);

        Task<List<AddonDto>> ComplementosAsync();
        Task<ServiceResult<AddonDto>> GuardarComplementoAsync(int? addonId, AddonSaveDto dto);
        Task<ServiceResult<bool>> BorrarComplementoAsync(int addonId);

        Task<ContactRequestListDto> SolicitudesAsync(string? status);
        Task<ServiceResult<ContactRequestDto>> ActualizarSolicitudAsync(Guid id, ContactRequestUpdateDto dto);

        Task<ServiceResult<bool>> MostrarEnWebAsync(Guid businessId, bool show);
    }

    public class SitioService : ISitioService
    {
        private const int PlanBase = 1;
        private const int MaxCaracteristicas = 12;

        private readonly AgendaProDbContext _context;
        private readonly IEmailService _email;
        private readonly IConfiguration _config;
        private readonly ILogger<SitioService> _logger;

        public SitioService(AgendaProDbContext context, IEmailService email, IConfiguration config, ILogger<SitioService> logger)
        {
            _context = context;
            _email = email;
            _config = config;
            _logger = logger;
        }

        // ---------- Público ----------

        public async Task<PublicSiteDto> PublicoAsync()
        {
            var planes = await _context.Plans.AsNoTracking()
                .Where(p => p.IsPublic && p.Active)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Price)
                .ToListAsync();

            var faqs = await _context.SiteFaqs.AsNoTracking()
                .Where(f => f.Active)
                .OrderBy(f => f.SortOrder).ThenBy(f => f.FaqId)
                .ToListAsync();

            var complementos = await _context.SiteAddons.AsNoTracking()
                .Where(a => a.Active)
                .OrderBy(a => a.SortOrder).ThenBy(a => a.AddonId)
                .ToListAsync();

            var vitrina = await _context.Businesses.AsNoTracking()
                .Where(b => b.ShowOnLanding && b.Status == BusinessStatus.Approved && b.IsPublished && b.Slug != null && b.LogoUrl != null)
                .OrderBy(b => b.Name)
                .Select(b => new PublicShowcaseDto { Name = b.Name, LogoUrl = b.LogoUrl!, Slug = b.Slug! })
                .ToListAsync();

            return new PublicSiteDto
            {
                Settings = await AjustesAsync(),
                Plans = planes.Select(p => APlan(p, 0)).ToList(),
                Faqs = faqs.Select(AFaq).ToList(),
                Addons = complementos.Select(AComplemento).ToList(),
                Showcase = vitrina,
                AdminUrl = (_config["App:AdminUrl"] ?? "http://localhost:4200").TrimEnd('/')
            };
        }

        public async Task<ServiceResult<bool>> ContactoAsync(PublicContactDto dto)
        {
            // Robot: se responde como si todo hubiera salido bien y no se guarda nada
            if (!string.IsNullOrWhiteSpace(dto.Website))
            {
                _logger.LogInformation("Solicitud de contacto descartada (campo trampa).");
                return ServiceResult.Ok();
            }
            if (!dto.AcceptPrivacy)
                return ServiceResult.BadRequest("Acepta la política de privacidad para enviar la solicitud.");

            var telefono = SoloDigitos(dto.Phone);
            var correo = Limpio(dto.Email)?.ToLowerInvariant();
            if (telefono == null && correo == null)
                return ServiceResult.BadRequest("Déjanos un celular o un correo para poder responderte.");
            if (telefono != null && (telefono.Length < 7 || telefono.Length > 15))
                return ServiceResult.BadRequest("El celular no es válido.");

            int? planId = null;
            string? planNombre = null;
            if (dto.PlanId is int pid)
            {
                planNombre = await _context.Plans.Where(p => p.PlanId == pid && p.Active).Select(p => p.Name).FirstOrDefaultAsync();
                if (planNombre != null) planId = pid;
            }

            int? addonId = null;
            string? addonNombre = null;
            if (dto.AddonId is int aid)
            {
                addonNombre = await _context.SiteAddons.Where(a => a.AddonId == aid && a.Active).Select(a => a.Name).FirstOrDefaultAsync();
                if (addonNombre != null) addonId = aid;
            }

            var s = new ContactRequest
            {
                Name = dto.Name.Trim(),
                BusinessName = Limpio(dto.BusinessName),
                BusinessType = Limpio(dto.BusinessType),
                Phone = telefono,
                Email = correo,
                City = Limpio(dto.City),
                PlanId = planId,
                AddonId = addonId,
                Message = Limpio(dto.Message),
                Status = ContactRequestStatus.New,
                CreatedAt = DateTime.UtcNow
            };
            _context.ContactRequests.Add(s);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Nueva solicitud de contacto {Id}.", s.ContactRequestId);

            await AvisarAsync(s, planNombre, addonNombre);
            return ServiceResult.Ok();
        }

        // ---------- Operador: textos y preguntas ----------

        public async Task<PlatformSiteDto> SitioAsync() => new()
        {
            ClientUrl = (_config["App:ClienteUrl"] ?? "http://localhost:4400").TrimEnd('/'),
            Settings = await AjustesAsync(),
            Faqs = (await _context.SiteFaqs.AsNoTracking().OrderBy(f => f.SortOrder).ThenBy(f => f.FaqId).ToListAsync())
                .Select(AFaq).ToList()
        };

        public async Task<ServiceResult<PlatformSiteDto>> GuardarSitioAsync(PlatformSiteSaveDto dto)
        {
            var a = await _context.SiteSettings.FirstOrDefaultAsync(x => x.Id == 1);
            if (a == null)
            {
                a = new SiteSettings { Id = 1, HeroTitle = "" };
                _context.SiteSettings.Add(a);
            }
            var d = dto.Settings;
            a.BrandName = d.BrandName.Trim();
            a.HeroTitle = d.HeroTitle.Trim();
            a.HeroSubtitle = Limpio(d.HeroSubtitle);
            a.CtaText = Limpio(d.CtaText);
            a.AboutText = Limpio(d.AboutText);
            a.WhatsApp = SoloDigitos(d.WhatsApp);
            a.Email = Limpio(d.Email)?.ToLowerInvariant();
            a.City = Limpio(d.City);
            a.Instagram = Limpio(d.Instagram);
            a.Facebook = Limpio(d.Facebook);
            a.TikTok = Limpio(d.TikTok);
            a.UpdatedAt = DateTime.UtcNow;

            // Las preguntas se reemplazan completas, en el orden recibido
            var actuales = await _context.SiteFaqs.ToListAsync();
            _context.SiteFaqs.RemoveRange(actuales);
            var orden = 1;
            foreach (var f in dto.Faqs)
                _context.SiteFaqs.Add(new SiteFaq { Question = f.Question.Trim(), Answer = f.Answer.Trim(), SortOrder = orden++, Active = f.Active });

            await _context.SaveChangesAsync();
            _logger.LogInformation("Contenido de la página web actualizado.");
            return ServiceResult<PlatformSiteDto>.Ok(await SitioAsync());
        }

        // ---------- Operador: planes ----------

        public async Task<List<PlanWebDto>> PlanesAsync()
        {
            var conteo = await _context.Businesses.AsNoTracking()
                .Where(b => b.Status != BusinessStatus.Internal)
                .GroupBy(b => b.PlanId).Select(g => new { g.Key, N = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.N);
            var planes = await _context.Plans.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.PlanId).ToListAsync();
            return planes.Select(p => APlan(p, conteo.GetValueOrDefault(p.PlanId))).ToList();
        }

        public async Task<ServiceResult<PlanWebDto>> CrearPlanAsync(PlanSaveDto dto)
        {
            if (await NombreRepetidoAsync(dto.Name, null))
                return ServiceResult<PlanWebDto>.Conflict("Ya existe un plan con ese nombre.");

            var p = new Plan();
            Copiar(dto, p);
            _context.Plans.Add(p);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Plan {PlanId} creado.", p.PlanId);
            return ServiceResult<PlanWebDto>.Ok(await UnPlanAsync(p.PlanId));
        }

        public async Task<ServiceResult<PlanWebDto>> EditarPlanAsync(int planId, PlanSaveDto dto)
        {
            var p = await _context.Plans.FirstOrDefaultAsync(x => x.PlanId == planId);
            if (p == null) return ServiceResult<PlanWebDto>.NotFound("No encontramos el plan.");
            if (planId == PlanBase && !dto.Active)
                return ServiceResult<PlanWebDto>.BadRequest("El plan base no se puede desactivar: es el de respaldo (operador y empresas creadas por scripts).");
            if (await NombreRepetidoAsync(dto.Name, planId))
                return ServiceResult<PlanWebDto>.Conflict("Ya existe un plan con ese nombre.");

            Copiar(dto, p);
            await _context.SaveChangesAsync();
            return ServiceResult<PlanWebDto>.Ok(await UnPlanAsync(planId));
        }

        // No se borra: las empresas que lo tienen lo conservan, pero deja de ofrecerse
        public async Task<ServiceResult<PlanWebDto>> DesactivarPlanAsync(int planId)
        {
            var p = await _context.Plans.FirstOrDefaultAsync(x => x.PlanId == planId);
            if (p == null) return ServiceResult<PlanWebDto>.NotFound("No encontramos el plan.");
            if (planId == PlanBase)
                return ServiceResult<PlanWebDto>.BadRequest("El plan base no se puede desactivar: es el de respaldo (operador y empresas creadas por scripts).");
            p.Active = false;
            p.IsPublic = false;
            await _context.SaveChangesAsync();
            return ServiceResult<PlanWebDto>.Ok(await UnPlanAsync(planId));
        }

        // ---------- Operador: complementos ----------

        public async Task<List<AddonDto>> ComplementosAsync() =>
            (await _context.SiteAddons.AsNoTracking().OrderBy(a => a.SortOrder).ThenBy(a => a.AddonId).ToListAsync())
                .Select(AComplemento).ToList();

        public async Task<ServiceResult<AddonDto>> GuardarComplementoAsync(int? addonId, AddonSaveDto dto)
        {
            if (!AddonStatus.EsValido(dto.Status))
                return ServiceResult<AddonDto>.BadRequest("El estado no es válido.");
            var nombre = dto.Name.Trim();
            if (await _context.SiteAddons.AnyAsync(a => a.Name == nombre && a.AddonId != addonId))
                return ServiceResult<AddonDto>.Conflict("Ya existe un complemento con ese nombre.");

            SiteAddon? a;
            if (addonId is int id)
            {
                a = await _context.SiteAddons.FirstOrDefaultAsync(x => x.AddonId == id);
                if (a == null) return ServiceResult<AddonDto>.NotFound("No encontramos el complemento.");
            }
            else
            {
                a = new SiteAddon();
                _context.SiteAddons.Add(a);
            }
            a.Name = nombre;
            a.Description = Limpio(dto.Description);
            a.Icon = dto.Icon.Trim();
            a.Status = dto.Status;
            a.PriceText = Limpio(dto.PriceText);
            a.SortOrder = dto.SortOrder;
            a.Active = dto.Active;
            await _context.SaveChangesAsync();
            return ServiceResult<AddonDto>.Ok(AComplemento(a));
        }

        // Las solicitudes que lo mencionaban quedan sin complemento (FK SetNull)
        public async Task<ServiceResult<bool>> BorrarComplementoAsync(int addonId)
        {
            var a = await _context.SiteAddons.FirstOrDefaultAsync(x => x.AddonId == addonId);
            if (a == null) return ServiceResult.NotFound("No encontramos el complemento.");
            _context.SiteAddons.Remove(a);
            await _context.SaveChangesAsync();
            return ServiceResult.Ok();
        }

        private static AddonDto AComplemento(SiteAddon a) => new()
        {
            AddonId = a.AddonId,
            Name = a.Name,
            Description = a.Description,
            Icon = a.Icon,
            Status = a.Status,
            PriceText = a.PriceText,
            SortOrder = a.SortOrder,
            Active = a.Active
        };

        // ---------- Operador: solicitudes ----------

        public async Task<ContactRequestListDto> SolicitudesAsync(string? status)
        {
            var conteo = await _context.ContactRequests.AsNoTracking()
                .GroupBy(c => c.Status).Select(g => new { g.Key, N = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.N);

            var q = _context.ContactRequests.AsNoTracking();
            if (ContactRequestStatus.EsValido(status)) q = q.Where(c => c.Status == status);
            var items = await Proyectar(q).OrderByDescending(c => c.CreatedAt).Take(300).ToListAsync();

            return new ContactRequestListDto
            {
                Items = items,
                New = conteo.GetValueOrDefault(ContactRequestStatus.New),
                Contacted = conteo.GetValueOrDefault(ContactRequestStatus.Contacted),
                Closed = conteo.GetValueOrDefault(ContactRequestStatus.Closed)
            };
        }

        public async Task<ServiceResult<ContactRequestDto>> ActualizarSolicitudAsync(Guid id, ContactRequestUpdateDto dto)
        {
            if (!ContactRequestStatus.EsValido(dto.Status))
                return ServiceResult<ContactRequestDto>.BadRequest("El estado no es válido.");
            var s = await _context.ContactRequests.FirstOrDefaultAsync(c => c.ContactRequestId == id);
            if (s == null) return ServiceResult<ContactRequestDto>.NotFound("No encontramos la solicitud.");
            s.Status = dto.Status;
            s.OperatorNotes = Limpio(dto.OperatorNotes);
            s.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return ServiceResult<ContactRequestDto>.Ok(await Proyectar(_context.ContactRequests.AsNoTracking().Where(c => c.ContactRequestId == id)).FirstAsync());
        }

        // ---------- Operador: logos en la web ----------

        public async Task<ServiceResult<bool>> MostrarEnWebAsync(Guid businessId, bool show)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId && x.Status != BusinessStatus.Internal);
            if (b == null) return ServiceResult.NotFound("No encontramos la empresa.");
            if (show && b.LogoUrl == null)
                return ServiceResult.BadRequest("La empresa aún no tiene logo: el dueño lo sube desde Mi empresa.");
            b.ShowOnLanding = show;
            await _context.SaveChangesAsync();
            return ServiceResult.Ok();
        }

        // ---------- Auxiliares ----------

        private async Task<SiteSettingsDto> AjustesAsync()
        {
            var a = await _context.SiteSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1);
            if (a == null)
                return new SiteSettingsDto { BrandName = "Azuenda", HeroTitle = "Tu agenda llena, sin llamadas ni mensajes perdidos" };
            return new SiteSettingsDto
            {
                BrandName = a.BrandName,
                HeroTitle = a.HeroTitle,
                HeroSubtitle = a.HeroSubtitle,
                CtaText = a.CtaText,
                AboutText = a.AboutText,
                WhatsApp = a.WhatsApp,
                Email = a.Email,
                City = a.City,
                Instagram = a.Instagram,
                Facebook = a.Facebook,
                TikTok = a.TikTok,
                UpdatedAt = a.UpdatedAt
            };
        }

        private Task<bool> NombreRepetidoAsync(string nombre, int? planId)
        {
            var n = nombre.Trim();
            return _context.Plans.AnyAsync(p => p.Name == n && p.PlanId != planId);
        }

        private static void Copiar(PlanSaveDto dto, Plan p)
        {
            p.Name = dto.Name.Trim();
            p.Description = Limpio(dto.Description);
            p.Price = dto.Price;
            p.PriceYearly = dto.PriceYearly is > 0 ? dto.PriceYearly : null;
            var lista = (dto.Features ?? new()).Select(f => f?.Trim() ?? "").Where(f => f.Length > 0)
                .Select(f => f.Length > 120 ? f[..120] : f).Take(MaxCaracteristicas).ToList();
            p.Features = JsonSerializer.Serialize(lista);
            p.CtaText = Limpio(dto.CtaText);
            p.Highlighted = dto.Highlighted;
            p.SortOrder = dto.SortOrder;
            p.Active = dto.Active;
            p.IsPublic = dto.Active && dto.IsPublic;
            p.MaxUsers = dto.MaxUsers;
            p.MaxStaff = dto.MaxStaff;
            p.MaxAppointments = dto.MaxAppointments;
            p.TrialDays = dto.TrialDays;
        }

        private async Task<PlanWebDto> UnPlanAsync(int planId)
        {
            var p = await _context.Plans.AsNoTracking().FirstAsync(x => x.PlanId == planId);
            var n = await _context.Businesses.CountAsync(b => b.PlanId == planId && b.Status != BusinessStatus.Internal);
            return APlan(p, n);
        }

        private static PlanWebDto APlan(Plan p, int empresas) => new()
        {
            PlanId = p.PlanId,
            Name = p.Name,
            Description = p.Description,
            Price = p.Price,
            PriceYearly = p.PriceYearly,
            Features = LeerLista(p.Features),
            CtaText = p.CtaText,
            Highlighted = p.Highlighted,
            SortOrder = p.SortOrder,
            IsPublic = p.IsPublic,
            Active = p.Active,
            MaxUsers = p.MaxUsers,
            MaxStaff = p.MaxStaff,
            MaxAppointments = p.MaxAppointments,
            TrialDays = p.TrialDays,
            BusinessesCount = empresas
        };

        private static SiteFaqDto AFaq(SiteFaq f) => new()
        {
            FaqId = f.FaqId,
            Question = f.Question,
            Answer = f.Answer,
            SortOrder = f.SortOrder,
            Active = f.Active
        };

        private static IQueryable<ContactRequestDto> Proyectar(IQueryable<ContactRequest> q) => q.Select(c => new ContactRequestDto
        {
            ContactRequestId = c.ContactRequestId,
            Name = c.Name,
            BusinessName = c.BusinessName,
            BusinessType = c.BusinessType,
            Phone = c.Phone,
            Email = c.Email,
            City = c.City,
            PlanId = c.PlanId,
            PlanName = c.Plan != null ? c.Plan.Name : null,
            AddonId = c.AddonId,
            AddonName = c.Addon != null ? c.Addon.Name : null,
            Message = c.Message,
            Status = c.Status,
            OperatorNotes = c.OperatorNotes,
            CreatedAt = c.CreatedAt,
            UpdatedAt = c.UpdatedAt
        });

        private static List<string> LeerLista(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
            catch (JsonException) { return new(); }
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        private static string? SoloDigitos(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var d = new string(s.Where(char.IsDigit).ToArray());
            return d.Length == 0 ? null : d;
        }

        // Correo al operador con la solicitud y acuse al solicitante; nunca interrumpe la operación
        private async Task AvisarAsync(ContactRequest s, string? plan, string? complemento)
        {
            static string H(string? x) => WebUtility.HtmlEncode(x ?? "");
            var ajustes = await AjustesAsync();
            var marca = ajustes.BrandName;
            string Caja(string titulo, string cuerpo) =>
                "<div style=\"font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;padding:28px;color:#0f172a\">" +
                $"<h2 style=\"margin:0 0 12px;color:#4f46e5\">{titulo}</h2>{cuerpo}" +
                $"<p style=\"margin:24px 0 0;font-size:12px;color:#64748b\">{H(marca)} · agenda en línea para negocios de servicios</p></div>";
            static string Fila(string k, string? v) => string.IsNullOrWhiteSpace(v) ? "" :
                $"<tr><td style=\"padding:4px 12px 4px 0;color:#64748b\">{k}</td><td style=\"padding:4px 0\">{H(v)}</td></tr>";

            var operador = _config["Plataforma:CorreoOperador"] ?? ajustes.Email ?? _config["Smtp:From"];
            if (!string.IsNullOrWhiteSpace(operador))
            {
                try
                {
                    var tabla = "<table style=\"border-collapse:collapse;font-size:14px\">" +
                        Fila("Nombre", s.Name) + Fila("Negocio", s.BusinessName) + Fila("Tipo", s.BusinessType) +
                        Fila("Celular", s.Phone) + Fila("Correo", s.Email) + Fila("Ciudad", s.City) + Fila("Plan", plan) + Fila("Complemento", complemento) + "</table>";
                    var mensaje = s.Message != null ? $"<p style=\"margin-top:14px;white-space:pre-line\">{H(s.Message)}</p>" : "";
                    await _email.SendAsync(operador, $"Nueva solicitud de información: {s.BusinessName ?? s.Name}",
                        Caja("Nueva solicitud desde la web", tabla + mensaje + "<p>Atiéndela desde el panel de plataforma, en Solicitudes.</p>"),
                        replyTo: s.Email, remitente: EmailSenders.Plataforma);
                }
                catch (Exception ex) { _logger.LogError(ex, "No se pudo avisar al operador de la solicitud {Id}.", s.ContactRequestId); }
            }

            if (s.Email != null)
            {
                try
                {
                    var nombre = s.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    var negocio = s.BusinessName != null ? $" para <strong>{H(s.BusinessName)}</strong>" : "";
                    var via = s.Phone != null ? " por WhatsApp o" : "";
                    await _email.SendAsync(s.Email, $"Recibimos tu solicitud · {marca}", Caja("¡Gracias por escribirnos!",
                        $"<p>Hola {H(nombre)}, recibimos tu solicitud{negocio}.</p><p>Te contactaremos muy pronto{via} por este correo para contarte cómo empezar.</p>"),
                        fromName: marca, replyTo: operador, remitente: EmailSenders.Plataforma);
                }
                catch (Exception ex) { _logger.LogError(ex, "No se pudo enviar el acuse de la solicitud {Id}.", s.ContactRequestId); }
            }
        }
    }
}
