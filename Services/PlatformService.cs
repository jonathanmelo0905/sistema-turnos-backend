using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface IPlatformService
    {
        Task<List<PlatformBusinessDto>> ListAsync(string? status);
        Task<PlatformBusinessDto?> GetAsync(Guid businessId);
        Task<ServiceResult<PlatformBusinessDto>> ApproveAsync(Guid businessId, AprobarEmpresaDto? dto);
        Task<ServiceResult<PlatformBusinessDto>> RejectAsync(Guid businessId, string reason);
        Task<ServiceResult<PlatformBusinessDto>> CambiarPlanAsync(Guid businessId, int planId);
        // Complemento WhatsApp: activa o desactiva los avisos por WhatsApp y fija su valor mensual
        Task<ServiceResult<PlatformBusinessDto>> WhatsAppAsync(Guid businessId, bool activo, decimal precio);
        Task<ServiceResult<PlatformBusinessDto>> PausarAsync(Guid businessId, int diasGracia, string? nota);
        Task<ServiceResult<PlatformBusinessDto>> ReanudarAsync(Guid businessId);
    }

    // Panel de plataforma (T9): el operador aprueba o rechaza las empresas registradas desde /registro
    public class PlatformService : IPlatformService
    {
        private readonly AgendaProDbContext _context;
        private readonly IEmailService _email;
        private readonly IConfiguration _config;
        private readonly ILogger<PlatformService> _logger;
        private readonly IPermissionCache _permissionCache;
        private readonly ICuposService _cupos;
        private readonly ISuscripcionService _suscripcion;

        public PlatformService(AgendaProDbContext context, IEmailService email, IConfiguration config, ILogger<PlatformService> logger, IPermissionCache permissionCache, ICuposService cupos, ISuscripcionService suscripcion)
        {
            _suscripcion = suscripcion;
            _cupos = cupos;
            _permissionCache = permissionCache;
            _context = context;
            _email = email;
            _config = config;
            _logger = logger;
        }

        public async Task<List<PlatformBusinessDto>> ListAsync(string? status)
        {
            var q = _context.Businesses.AsNoTracking()
                .Where(b => b.Status == BusinessStatus.Pending || b.Status == BusinessStatus.Approved || b.Status == BusinessStatus.Rejected);
            if (BusinessStatus.EsRevisable(status))
                q = q.Where(b => b.Status == status);

            var lista = await Proyectar(q)
                .OrderByDescending(b => b.CreatedAt)
                .ToListAsync();
            lista.ForEach(Completar);
            return lista;
        }

        public async Task<PlatformBusinessDto?> GetAsync(Guid businessId)
        {
            var existe = await _context.Businesses.AnyAsync(b => b.BusinessId == businessId
                && (b.Status == BusinessStatus.Pending || b.Status == BusinessStatus.Approved || b.Status == BusinessStatus.Rejected));
            return existe ? await UnaAsync(businessId) : null;
        }

        public async Task<ServiceResult<PlatformBusinessDto>> ApproveAsync(Guid businessId, AprobarEmpresaDto? aprobar)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PlatformBusinessDto>.NotFound("No encontramos la empresa.");
            if (b.Status == BusinessStatus.Approved)
                return ServiceResult<PlatformBusinessDto>.Conflict("La empresa ya está aprobada.");

            b.Status = BusinessStatus.Approved;
            b.ReviewedAt = DateTime.UtcNow;
            b.RejectionReason = null;
            // Configuración (sin cobro) → prueba gratis opcional → plan; o el plan desde hoy
            await _suscripcion.AprobarAsync(b, aprobar);
            await _context.SaveChangesAsync();
            _permissionCache.InvalidateBusiness(businessId);
            _logger.LogInformation("Empresa {BusinessId} aprobada.", businessId);

            var dto = await UnaAsync(businessId);
            await AvisarDuenoAsync(dto, aprobada: true);
            return ServiceResult<PlatformBusinessDto>.Ok(dto);
        }

        public async Task<ServiceResult<PlatformBusinessDto>> RejectAsync(Guid businessId, string reason)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PlatformBusinessDto>.NotFound("No encontramos la empresa.");
            if (b.Status == BusinessStatus.Rejected)
                return ServiceResult<PlatformBusinessDto>.Conflict("La empresa ya está rechazada.");

            b.Status = BusinessStatus.Rejected;
            b.ReviewedAt = DateTime.UtcNow;
            b.RejectionReason = reason.Trim();
            await _context.SaveChangesAsync();
            // Las peticiones con sesión del equipo dan 401 desde ya (SesionVigente)
            _permissionCache.InvalidateBusiness(businessId);

            // Las sesiones abiertas del personal dejan de renovarse
            await _context.RefreshTokens.Where(r => r.User.BusinessId == businessId && !r.Revoked)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Revoked, true));
            _logger.LogInformation("Empresa {BusinessId} rechazada.", businessId);

            var dto = await UnaAsync(businessId);
            await AvisarDuenoAsync(dto, aprobada: false);
            return ServiceResult<PlatformBusinessDto>.Ok(dto);
        }

        // El operador asigna o cambia el plan; no se puede bajar a uno donde no quepan las personas activas
        public async Task<ServiceResult<PlatformBusinessDto>> CambiarPlanAsync(Guid businessId, int planId)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PlatformBusinessDto>.NotFound("No encontramos la empresa.");
            var plan = await _context.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanId == planId && p.Active);
            if (plan == null)
                return ServiceResult<PlatformBusinessDto>.BadRequest("Ese plan no existe o está desactivado.");
            if (b.PlanId != planId)
            {
                if (await _cupos.NoCabenEnPlanAsync(businessId, plan) is string noCaben)
                    return ServiceResult<PlatformBusinessDto>.Conflict(noCaben);
                var anterior = b.PlanId;
                b.PlanId = planId;
                await _suscripcion.CambioDePlanAsync(b, plan);
                await _context.SaveChangesAsync();
                _logger.LogInformation("Empresa {BusinessId}: plan {Anterior} → {PlanId}.", businessId, anterior, planId);
            }
            return ServiceResult<PlatformBusinessDto>.Ok(await UnaAsync(businessId));
        }

        public async Task<ServiceResult<PlatformBusinessDto>> WhatsAppAsync(Guid businessId, bool activo, decimal precio)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PlatformBusinessDto>.NotFound("No encontramos la empresa.");
            if (precio < 0 || precio != decimal.Truncate(precio))
                return ServiceResult<PlatformBusinessDto>.BadRequest("El valor debe ser en pesos enteros, 0 o más.");
            if (activo && !b.WhatsAppEnabled) b.WhatsAppEnabledAt = DateTime.UtcNow;
            b.WhatsAppEnabled = activo;
            b.WhatsAppPrice = precio;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Empresa {BusinessId}: WhatsApp {Estado} ({Precio}/mes).", businessId, activo ? "activado" : "desactivado", precio);
            return ServiceResult<PlatformBusinessDto>.Ok(await UnaAsync(businessId));
        }

        // Pausa del servicio (p. ej. falta de pago): empieza tras el plazo de gracia; avisa al dueño por correo
        public async Task<ServiceResult<PlatformBusinessDto>> PausarAsync(Guid businessId, int diasGracia, string? nota)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PlatformBusinessDto>.NotFound("No encontramos la empresa.");
            if (b.Status != BusinessStatus.Approved)
                return ServiceResult<PlatformBusinessDto>.BadRequest("Solo se pausa una empresa aprobada.");
            if (b.PausedFrom.HasValue)
                return ServiceResult<PlatformBusinessDto>.Conflict(b.EstaPausada(DateTime.UtcNow)
                    ? "La empresa ya está en pausa." : "La empresa ya tiene una pausa programada.");

            b.PausedFrom = DateTime.UtcNow.AddDays(Math.Clamp(diasGracia, 0, 30));
            b.PauseNote = string.IsNullOrWhiteSpace(nota) ? null : nota.Trim();
            await _context.SaveChangesAsync();
            _logger.LogInformation("Empresa {BusinessId}: pausa desde {Desde:u}.", businessId, b.PausedFrom);

            var dto = await UnaAsync(businessId);
            await AvisarPausaAsync(dto, reanudada: false);
            return ServiceResult<PlatformBusinessDto>.Ok(dto);
        }

        // Quita la pausa (programada o vigente): todo vuelve a funcionar al instante
        public async Task<ServiceResult<PlatformBusinessDto>> ReanudarAsync(Guid businessId)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PlatformBusinessDto>.NotFound("No encontramos la empresa.");
            if (!b.PausedFrom.HasValue)
                return ServiceResult<PlatformBusinessDto>.Conflict("La empresa no tiene pausa.");

            var estabaPausada = b.EstaPausada(DateTime.UtcNow);
            b.PausedFrom = null;
            b.PauseNote = null;
            b.AutoPaused = false;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Empresa {BusinessId}: pausa quitada.", businessId);

            var dto = await UnaAsync(businessId);
            await AvisarPausaAsync(dto, reanudada: true, estabaPausada);
            return ServiceResult<PlatformBusinessDto>.Ok(dto);
        }

        private async Task<PlatformBusinessDto> UnaAsync(Guid businessId)
        {
            var dto = await Proyectar(_context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)).FirstAsync();
            Completar(dto);
            return dto;
        }

        // Estado del cobro (día de Colombia)
        private void Completar(PlatformBusinessDto d)
        {
            var hoy = FechaColombia.Hoy;
            d.PageUrl = d.Slug == null ? null : $"{(_config["App:ClienteUrl"] ?? "http://localhost:4400").TrimEnd('/')}/{d.Slug}";
            d.PaymentStatus = PaymentStatus.De(d.NextPaymentDue, hoy);
            d.DaysToDue = d.NextPaymentDue == null ? null : (d.NextPaymentDue.Value.Date - hoy).Days;
            d.TrialExpired = d.Status == BusinessStatus.Approved && d.Stage == EtapaEmpresa.Prueba && d.TrialEndsAt != null && hoy >= d.TrialEndsAt.Value.Date;
        }

        private IQueryable<PlatformBusinessDto> Proyectar(IQueryable<Business> q)
        {
            var inicioMes = new DateTime(FechaColombia.Hoy.Year, FechaColombia.Hoy.Month, 1);
            var finMes = inicioMes.AddMonths(1);
            return q.Select(b => new PlatformBusinessDto
        {
            BusinessId = b.BusinessId,
            Name = b.Name,
            Email = b.Email,
            Phone = b.Phone,
            Address = b.Address,
            Slug = b.Slug,
            Status = b.Status,
            CreatedAt = b.CreatedAt,
            TermsAcceptedAt = b.TermsAcceptedAt,
            ReviewedAt = b.ReviewedAt,
            RejectionReason = b.RejectionReason,
            OwnerName = b.Users.Where(u => u.Role == Roles.Owner).OrderBy(u => u.CreatedAt).Select(u => u.Name).FirstOrDefault(),
            OwnerEmail = b.Users.Where(u => u.Role == Roles.Owner).OrderBy(u => u.CreatedAt).Select(u => u.Email).FirstOrDefault(),
            OwnerPhone = b.Users.Where(u => u.Role == Roles.Owner).OrderBy(u => u.CreatedAt).Select(u => u.Phone).FirstOrDefault(),
            UsersCount = b.Users.Count(u => u.Active),
            PlanId = b.PlanId,
            PlanName = _context.Plans.Where(p => p.PlanId == b.PlanId).Select(p => p.Name).FirstOrDefault() ?? "",
            Workers = b.Users.Count(u => u.Active && u.IsWorker),
            MaxWorkers = _context.Plans.Where(p => p.PlanId == b.PlanId).Select(p => p.MaxUsers).FirstOrDefault(),
            Staff = b.Users.Count(u => u.Active && !u.IsWorker),
            MaxStaff = _context.Plans.Where(p => p.PlanId == b.PlanId).Select(p => p.MaxStaff).FirstOrDefault(),
            IsPublished = b.IsPublished,
            PausedFrom = b.PausedFrom,
            PauseNote = b.PauseNote,
            BillingCycle = b.BillingCycle,
            PlanStartedAt = b.PlanStartedAt,
            ContractPrice = b.ContractPrice,
            PriceLockedUntil = b.PriceLockedUntil,
            CurrentPlanPrice = _context.Plans.Where(p => p.PlanId == b.PlanId)
                .Select(p => b.BillingCycle == BillingCycles.Yearly ? (p.PriceYearly ?? p.Price * 12) : p.Price).FirstOrDefault(),
            PaidUntil = b.PaidUntil,
            NextPaymentDue = b.Status == BusinessStatus.Approved ? (b.PaidUntil ?? b.PlanStartedAt) : null,
            TotalPaid = _context.SubscriptionPayments.Where(p => p.BusinessId == b.BusinessId && p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0,
            TeamTotal = b.Users.Count(),
            TeamInactive = b.Users.Count(u => !u.Active),
            ClientsCount = b.Clients.Count(),
            AppointmentsThisMonth = b.Appointments.Count(a => a.DateTimeStart >= inicioMes && a.DateTimeStart < finMes && a.Status != AppointmentStatus.Cancelled),
            LastAppointmentAt = b.Appointments.Max(a => (DateTime?)a.CreatedAt),
            ShowOnLanding = b.ShowOnLanding,
            WhatsAppEnabled = b.WhatsAppEnabled,
            WhatsAppPrice = b.WhatsAppPrice,
            WhatsAppEnabledAt = b.WhatsAppEnabledAt,
            HasLogo = b.LogoUrl != null,
            LogoUrl = b.LogoUrl,
            Stage = b.Stage,
            StageChangedAt = b.StageChangedAt,
            SetupEndsAt = b.SetupEndsAt,
            TrialDays = b.TrialDays,
            TrialEndsAt = b.TrialEndsAt,
            TrialRequested = b.TrialRequested,
            PlanTrialDays = _context.Plans.Where(p => p.PlanId == b.PlanId).Select(p => p.TrialDays).FirstOrDefault(),
            AutoPaused = b.AutoPaused
        });
        }

        // Correo al dueño sobre la pausa: tono cordial, con la fecha y cómo resolverlo; nunca interrumpe la operación
        private async Task AvisarPausaAsync(PlatformBusinessDto b, bool reanudada, bool estabaPausada = false)
        {
            if (string.IsNullOrWhiteSpace(b.OwnerEmail)) return;
            static string H(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            var nombre = (b.OwnerName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var adminUrl = (_config["App:AdminUrl"] ?? "http://localhost:4200").TrimEnd('/');
            var zona = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "SA Pacific Standard Time" : "America/Bogota");
            var cultura = new System.Globalization.CultureInfo("es-CO");
            string asunto, titulo, cuerpo;
            if (reanudada)
            {
                asunto = $"{b.Name}: tu servicio está activo";
                titulo = "¡Todo listo!";
                cuerpo = estabaPausada
                    ? $"<p>Hola {H(nombre)}, ya reactivamos el servicio de <strong>{H(b.Name)}</strong>. Tus clientes pueden volver a reservar en línea desde tu página y tu equipo puede agendar desde el panel.</p><p>Gracias por seguir con nosotros.</p>"
                    : $"<p>Hola {H(nombre)}, quedó resuelto: el servicio de <strong>{H(b.Name)}</strong> sigue activo y sin cambios.</p><p>Gracias por seguir con nosotros.</p>";
            }
            else
            {
                var desde = TimeZoneInfo.ConvertTimeFromUtc(b.PausedFrom!.Value, zona);
                var inmediata = b.PausedFrom.Value <= DateTime.UtcNow.AddMinutes(1);
                asunto = inmediata ? $"{b.Name}: servicio en pausa" : $"{b.Name}: tu servicio se pausará el {desde.ToString("d 'de' MMMM", cultura)}";
                titulo = inmediata ? "Tu servicio está en pausa" : "Aviso importante sobre tu servicio";
                cuerpo = (inmediata
                    ? $"<p>Hola {H(nombre)}, pausamos el servicio de <strong>{H(b.Name)}</strong>.</p>"
                    : $"<p>Hola {H(nombre)}, tenemos pendiente el pago del servicio de <strong>{H(b.Name)}</strong>. Si no lo resolvemos antes del <strong>{desde.ToString("dddd d 'de' MMMM, h:mm tt", cultura)}</strong>, el servicio quedará en pausa.</p>")
                    + "<p>Mientras esté en pausa, tus clientes verán tu página, pero no podrán reservar en línea, y en el panel no se podrán agendar turnos nuevos. Tu información, tu equipo y los turnos que ya tienes se conservan.</p>"
                    + "<p>Para resolverlo, responde a este correo o escríbenos por WhatsApp y lo reactivamos de inmediato.</p>"
                    + $"<p style=\"margin:22px 0\"><a href=\"{adminUrl}/iniciar-sesion\" style=\"background:#4f46e5;color:#fff;text-decoration:none;padding:12px 22px;border-radius:10px;font-weight:600\">Ir al panel</a></p>";
            }
            try
            {
                await _email.SendAsync(b.OwnerEmail!, asunto, $"""
                    <div style="font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;padding:28px;color:#0f172a">
                      <h2 style="margin:0 0 12px;color:#4f46e5">{titulo}</h2>
                      {cuerpo}
                      <p style="margin:24px 0 0;font-size:12px;color:#64748b">Azuenda · Agenda en línea para tu negocio</p>
                    </div>
                    """, replyTo: _config["Plataforma:CorreoOperador"], remitente: EmailSenders.Plataforma);
            }
            catch (Exception ex) { _logger.LogError(ex, "No se pudo avisar la pausa de la empresa {BusinessId}.", b.BusinessId); }
        }

        // Correo al dueño con el resultado; nunca interrumpe la operación
        private async Task AvisarDuenoAsync(PlatformBusinessDto b, bool aprobada)
        {
            if (string.IsNullOrWhiteSpace(b.OwnerEmail)) return;
            static string H(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            var nombre = (b.OwnerName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var adminUrl = (_config["App:AdminUrl"] ?? "http://localhost:4200").TrimEnd('/');

            var cultura = new System.Globalization.CultureInfo("es-CO");
            var siguiente = b.TrialDays > 0 ? $"tu prueba gratis de {b.TrialDays} días" : "tu plan";
            var etapa = b.Stage == EtapaEmpresa.Configuracion && b.SetupEndsAt != null
                ? $"<p>Tienes hasta el <strong>{b.SetupEndsAt.Value.ToString("d 'de' MMMM", cultura)}</strong> para configurar tu empresa con calma, sin cobros. Ese día comienza {siguiente}. Si terminas antes, pulsa <strong>Lanzar página</strong> en Mi empresa y empieza de una vez.</p>"
                : b.Stage == EtapaEmpresa.Prueba && b.TrialEndsAt != null
                    ? $"<p>Tu prueba gratis va hasta el <strong>{b.TrialEndsAt.Value.ToString("d 'de' MMMM", cultura)}</strong>.</p>"
                    : "";
            var cuerpo = aprobada
                ? $"""
                  <p>Hola {H(nombre)}, <strong>{H(b.Name)}</strong> ya está aprobada.</p>
                  <p>Entra al panel con <strong>{H(b.OwnerEmail)}</strong> y la contraseña que elegiste para configurar tu horario, servicios y equipo.
                  Tu página queda oculta hasta que la publiques desde <strong>Mi empresa</strong>, así tus clientes no la ven a medio armar.</p>
                  {etapa}
                  <p style="margin:22px 0"><a href="{adminUrl}/login" style="background:#4f46e5;color:#fff;text-decoration:none;padding:12px 22px;border-radius:10px;font-weight:600">Iniciar sesión</a></p>
                  """
                : $"""
                  <p>Hola {H(nombre)}, revisamos la solicitud de <strong>{H(b.Name)}</strong> y por ahora no la pudimos aprobar.</p>
                  <p><strong>Motivo:</strong> {H(b.RejectionReason)}</p>
                  <p>Si crees que es un error o quieres corregir los datos, responde a este correo.</p>
                  """;
            var titulo = aprobada ? "¡Tu empresa está aprobada!" : "Solicitud no aprobada";

            try
            {
                await _email.SendAsync(b.OwnerEmail!, aprobada ? $"{b.Name} ya está aprobada" : $"Sobre la solicitud de {b.Name}", $"""
                    <div style="font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;padding:28px;color:#0f172a">
                      <h2 style="margin:0 0 12px;color:#4f46e5">{titulo}</h2>
                      {cuerpo}
                      <p style="margin:24px 0 0;font-size:12px;color:#64748b">Azuenda · Agenda en línea para tu negocio</p>
                    </div>
                    """, replyTo: _config["Plataforma:CorreoOperador"], remitente: EmailSenders.Plataforma);
            }
            catch (Exception ex) { _logger.LogError(ex, "No se pudo avisar al dueño de la empresa {BusinessId}.", b.BusinessId); }
        }
    }
}
