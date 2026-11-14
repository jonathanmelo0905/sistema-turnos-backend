using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface ISuscripcionService
    {
        // Precio publicado hoy de un plan para un ciclo (anual sin precio propio = 12 meses)
        decimal PrecioDe(Plan plan, string ciclo);
        // Empieza el plan el día "inicio" (por defecto hoy): precio congelado 12 meses y el primer pago vence ese día
        Task ActivarAsync(Business b, DateTime? inicio = null);
        // Al aprobar: días de configuración y prueba planeada, o el plan desde hoy (sin dto = plan desde hoy, sin pausa automática)
        Task AprobarAsync(Business b, AprobarEmpresaDto? dto);
        // Operador: extender o terminar la configuración, poner la prueba o empezar el plan
        Task<ServiceResult<bool>> CambiarEtapaAsync(Guid businessId, EtapaAccionDto dto);
        // Dueño: "Lanzar página" (publica y termina la configuración)
        Task<ServiceResult<bool>> LanzarAsync(Guid businessId);
        // Configuraciones vencidas y pruebas terminadas; lo corre SuscripcionesJob. Devuelve cuántas tocó.
        Task<int> RevisarEtapasAsync(DateTime hoy, CancellationToken ct = default);
        Task<AjustesCuentasDto> AjustesAsync();
        Task<AjustesCuentasDto> GuardarAjustesAsync(AjustesCuentasDto dto);
        // Al cambiar de plan: precio actual del plan nuevo, congelado 12 meses desde hoy
        Task CambioDePlanAsync(Business b, Plan plan);

        Task<List<PagoDto>> PagosAsync(Guid? businessId, DateTime? desde, DateTime? hasta);
        Task<ServiceResult<PagoDto>> RegistrarPagoAsync(Guid businessId, PagoCrearDto dto, Guid? porUsuario);
        Task<ServiceResult<PagoDto>> AnularPagoAsync(Guid paymentId, string motivo);
        Task<ServiceResult<bool>> AjustarAsync(Guid businessId, SuscripcionAjusteDto dto);
        Task<ResumenCobrosDto> ResumenAsync(int? anio);

        // Aniversarios (precio nuevo) y avisos 30 días antes; lo corre SuscripcionesJob. Devuelve cuántas empresas tocó.
        Task<int> RenovarTarifasAsync(DateTime hoy, CancellationToken ct = default);
    }

    public class SuscripcionService : ISuscripcionService
    {
        public const int DiasAvisoPrecio = 30;

        private readonly AgendaProDbContext _context;
        private readonly IEmailService _email;
        private readonly IConfiguration _config;
        private readonly ILogger<SuscripcionService> _logger;

        public SuscripcionService(AgendaProDbContext context, IEmailService email, IConfiguration config, ILogger<SuscripcionService> logger)
        {
            _context = context;
            _email = email;
            _config = config;
            _logger = logger;
        }

        public decimal PrecioDe(Plan plan, string ciclo) =>
            ciclo == BillingCycles.Yearly ? plan.PriceYearly ?? plan.Price * 12 : plan.Price;

        public async Task ActivarAsync(Business b, DateTime? inicio = null)
        {
            var plan = await _context.Plans.AsNoTracking().FirstAsync(p => p.PlanId == b.PlanId);
            var desde = (inicio ?? FechaColombia.Hoy).Date;
            b.PlanStartedAt = desde;
            b.ContractPrice = PrecioDe(plan, b.BillingCycle);
            b.PriceLockedUntil = desde.AddYears(1);
            b.PaidUntil = null;
            b.PriceNoticeSentAt = null;
        }

        // ---------------------------------------------------------------- Etapas

        public async Task<AjustesCuentasDto> AjustesAsync()
        {
            var a = await _context.SiteSettings.AsNoTracking().FirstOrDefaultAsync();
            return new AjustesCuentasDto { SetupDays = a?.SetupDays ?? 7, FirstPaymentGraceDays = a?.FirstPaymentGraceDays ?? 5 };
        }

        public async Task<AjustesCuentasDto> GuardarAjustesAsync(AjustesCuentasDto dto)
        {
            var a = await _context.SiteSettings.FirstOrDefaultAsync();
            if (a != null)
            {
                a.SetupDays = dto.SetupDays;
                a.FirstPaymentGraceDays = dto.FirstPaymentGraceDays;
                a.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
            }
            return await AjustesAsync();
        }

        public async Task AprobarAsync(Business b, AprobarEmpresaDto? dto)
        {
            var hoy = FechaColombia.Hoy;
            b.StageChangedAt = DateTime.UtcNow;
            b.SetupEndsAt = null;
            b.TrialEndsAt = null;
            b.TrialEndedNotified = false;
            if (dto == null || (dto.SetupDays == null && dto.TrialDays == null && !dto.StartNow))
            {
                // Comportamiento anterior (scripts y llamadas sin cuerpo o con {}): el plan empieza hoy, sin pausa automática
                b.Stage = EtapaEmpresa.Produccion;
                b.TrialDays = 0;
                await ActivarAsync(b, hoy);
                return;
            }
            var ajustes = await AjustesAsync();
            if (dto.StartNow)
            {
                b.TrialDays = 0;
                await IniciarProduccionAsync(b, hoy, ajustes.FirstPaymentGraceDays);
                return;
            }
            var plan = await _context.Plans.AsNoTracking().FirstAsync(p => p.PlanId == b.PlanId);
            b.TrialDays = Math.Clamp(dto.TrialDays ?? (b.TrialRequested ? plan.TrialDays : 0), 0, EtapaEmpresa.MaxDiasPrueba);
            var dias = Math.Clamp(dto.SetupDays ?? ajustes.SetupDays, 0, EtapaEmpresa.MaxDiasConfiguracion);
            b.Stage = EtapaEmpresa.Configuracion;
            b.PlanStartedAt = null;
            b.ContractPrice = null;
            b.PriceLockedUntil = null;
            b.PaidUntil = null;
            b.SetupEndsAt = hoy.AddDays(dias);
            if (dias == 0) await IniciarSiguienteEtapaAsync(b, hoy, ajustes.FirstPaymentGraceDays);
        }

        // Fin de la configuración: prueba gratis si hay días planeados; si no, empieza el plan
        private async Task IniciarSiguienteEtapaAsync(Business b, DateTime hoy, int diasGracia)
        {
            if (b.SetupEndsAt == null || b.SetupEndsAt > hoy) b.SetupEndsAt = hoy;
            if (b.TrialDays > 0) await IniciarPruebaAsync(b, hoy, b.TrialDays);
            else await IniciarProduccionAsync(b, hoy, diasGracia);
        }

        // Prueba gratis: el plan (y el primer pago) empieza el día en que termina
        private async Task IniciarPruebaAsync(Business b, DateTime hoy, int dias)
        {
            b.Stage = EtapaEmpresa.Prueba;
            b.StageChangedAt = DateTime.UtcNow;
            b.TrialDays = dias;
            b.TrialEndsAt = hoy.AddDays(dias);
            b.TrialEndedNotified = false;
            await ActivarAsync(b, b.TrialEndsAt);
            await AvisarEtapaAsync(b, "prueba", 0);
        }

        // Empieza el plan hoy. Sin el primer pago, programa la pausa automática tras los días de gracia
        private async Task IniciarProduccionAsync(Business b, DateTime hoy, int diasGracia)
        {
            if (b.Stage == EtapaEmpresa.Prueba && b.TrialEndsAt > hoy) b.TrialEndsAt = hoy;
            if (b.Stage == EtapaEmpresa.Configuracion && (b.SetupEndsAt == null || b.SetupEndsAt > hoy)) b.SetupEndsAt = hoy;
            b.Stage = EtapaEmpresa.Produccion;
            b.StageChangedAt = DateTime.UtcNow;
            if (b.PaidUntil == null) await ActivarAsync(b, hoy);
            var sinPago = b.PaidUntil == null || b.PaidUntil.Value.Date <= hoy;
            var gracia = Math.Max(1, diasGracia);
            if (sinPago && b.PausedFrom == null)
            {
                b.PausedFrom = DateTime.UtcNow.AddDays(gracia);
                b.PauseNote = "Primer pago pendiente (pausa automática).";
                b.AutoPaused = true;
            }
            await AvisarEtapaAsync(b, "plan", sinPago ? gracia : 0);
        }

        public async Task<ServiceResult<bool>> CambiarEtapaAsync(Guid businessId, EtapaAccionDto dto)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult.NotFound("No encontramos la empresa.");
            if (b.Status != BusinessStatus.Approved)
                return ServiceResult.BadRequest("Primero aprueba la empresa.");
            var hoy = FechaColombia.Hoy;
            var gracia = (await AjustesAsync()).FirstPaymentGraceDays;
            switch (dto.Action)
            {
                case EtapaAccionDto.ExtenderConfiguracion when b.Stage == EtapaEmpresa.Configuracion:
                    if (dto.Days < 1 || dto.Days > EtapaEmpresa.MaxDiasConfiguracion)
                        return ServiceResult.BadRequest($"La configuración debe ser de 1 a {EtapaEmpresa.MaxDiasConfiguracion} días.");
                    b.SetupEndsAt = hoy.AddDays(dto.Days);
                    break;
                case EtapaAccionDto.TerminarConfiguracion when b.Stage == EtapaEmpresa.Configuracion:
                    await IniciarSiguienteEtapaAsync(b, hoy, gracia);
                    break;
                case EtapaAccionDto.Prueba when b.Stage == EtapaEmpresa.Configuracion:
                    // En configuración solo se planea: empieza al terminarla
                    if (dto.Days < 0 || dto.Days > EtapaEmpresa.MaxDiasPrueba)
                        return ServiceResult.BadRequest($"La prueba debe ser de 0 a {EtapaEmpresa.MaxDiasPrueba} días.");
                    b.TrialDays = dto.Days;
                    break;
                case EtapaAccionDto.Prueba when b.Stage == EtapaEmpresa.Prueba:
                    // Extiende o recorta desde hoy (0 = termina hoy)
                    if (dto.Days < 0 || dto.Days > EtapaEmpresa.MaxDiasPrueba)
                        return ServiceResult.BadRequest($"La prueba debe ser de 0 a {EtapaEmpresa.MaxDiasPrueba} días.");
                    b.TrialEndsAt = hoy.AddDays(dto.Days);
                    b.TrialEndedNotified = false;
                    if (b.PaidUntil == null) await ActivarAsync(b, b.TrialEndsAt);
                    break;
                case EtapaAccionDto.EmpezarPlan when b.Stage is EtapaEmpresa.Configuracion or EtapaEmpresa.Prueba:
                    await IniciarProduccionAsync(b, hoy, gracia);
                    break;
                default:
                    return ServiceResult.Conflict(b.Stage == EtapaEmpresa.Produccion
                        ? "La empresa ya tiene el plan en curso."
                        : "Ese cambio no aplica en la etapa actual.");
            }
            await _context.SaveChangesAsync();
            _logger.LogInformation("Empresa {BusinessId}: etapa {Accion} → {Etapa}.", businessId, dto.Action, b.Stage);
            return ServiceResult.Ok();
        }

        public async Task<ServiceResult<bool>> LanzarAsync(Guid businessId)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null) return ServiceResult.NotFound("No encontramos la empresa.");
            if (b.Status != BusinessStatus.Approved || b.Stage != EtapaEmpresa.Configuracion)
                return ServiceResult.Conflict("Tu página ya está lanzada.");
            if (string.IsNullOrWhiteSpace(b.Slug))
                return ServiceResult.BadRequest("Antes de lanzar, guarda la dirección de tu página en Mi empresa.");
            b.IsPublished = true;
            await IniciarSiguienteEtapaAsync(b, FechaColombia.Hoy, (await AjustesAsync()).FirstPaymentGraceDays);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Empresa {BusinessId}: página lanzada por el dueño ({Etapa}).", businessId, b.Stage);
            return ServiceResult.Ok();
        }

        public async Task<int> RevisarEtapasAsync(DateTime hoy, CancellationToken ct = default)
        {
            hoy = hoy.Date;
            var empresas = await _context.Businesses
                .Where(b => b.Status == BusinessStatus.Approved
                    && ((b.Stage == EtapaEmpresa.Configuracion && b.SetupEndsAt != null && b.SetupEndsAt <= hoy)
                        || (b.Stage == EtapaEmpresa.Prueba && b.TrialEndsAt != null && b.TrialEndsAt <= hoy && !b.TrialEndedNotified)))
                .ToListAsync(ct);
            if (empresas.Count == 0) return 0;
            var gracia = (await AjustesAsync()).FirstPaymentGraceDays;
            foreach (var b in empresas)
            {
                if (b.Stage == EtapaEmpresa.Configuracion) await IniciarSiguienteEtapaAsync(b, hoy, gracia);
                else
                {
                    b.TrialEndedNotified = true;
                    await AvisarEtapaAsync(b, "prueba-vencida", 0);
                }
            }
            await _context.SaveChangesAsync(ct);
            return empresas.Count;
        }

        // Correo al dueño en cada cambio de etapa; nunca interrumpe la operación
        private async Task AvisarEtapaAsync(Business b, string tipo, int diasGracia)
        {
            var dueno = await _context.Users.AsNoTracking().Where(u => u.UserId == b.OwnerUserId).Select(u => new { u.Name, u.Email }).FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(dueno?.Email)) return;
            static string H(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            var cultura = new System.Globalization.CultureInfo("es-CO");
            var nombre = (dueno.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var adminUrl = (_config["App:AdminUrl"] ?? "http://localhost:4200").TrimEnd('/');
            string F(DateTime? d) => d?.ToString("d 'de' MMMM", cultura) ?? "";
            string asunto, titulo, cuerpo;
            switch (tipo)
            {
                case "prueba":
                    asunto = $"{b.Name}: comenzó tu prueba gratis";
                    titulo = "¡Comenzó tu prueba gratis!";
                    cuerpo = $"<p>Hola {H(nombre)}, <strong>{H(b.Name)}</strong> ya está en marcha. Tu prueba gratis de <strong>{b.TrialDays} días</strong> va hasta el <strong>{F(b.TrialEndsAt)}</strong>.</p>"
                        + "<p>Ese día comienza tu plan. Para seguir sin interrupciones, gestiona el primer pago antes de esa fecha: si la prueba termina sin el pago, tu página deja de verse y no se reciben reservas nuevas.</p>";
                    break;
                case "prueba-vencida":
                    asunto = $"{b.Name}: terminó tu prueba gratis";
                    titulo = "Terminó tu prueba gratis";
                    cuerpo = $"<p>Hola {H(nombre)}, la prueba gratis de <strong>{H(b.Name)}</strong> terminó el {F(b.TrialEndsAt)}.</p>"
                        + "<p>Mientras registramos tu primer pago, tu página no se muestra a los clientes y no se pueden agendar turnos nuevos. Tu información y los turnos que ya tienes se conservan.</p>"
                        + "<p>Responde a este correo o escríbenos por WhatsApp y la activamos de inmediato.</p>";
                    break;
                default:
                    asunto = $"{b.Name}: comenzó tu plan";
                    titulo = "¡Tu página está en producción!";
                    cuerpo = $"<p>Hola {H(nombre)}, desde hoy corre el plan de <strong>{H(b.Name)}</strong>.</p>"
                        + (diasGracia > 0
                            ? $"<p>Por favor gestiona el pago de tu primer periodo. Si ya lo hiciste, omite este mensaje. Si no, en <strong>{diasGracia} días</strong> tu cuenta quedará en pausa: tus clientes no podrán reservar en línea hasta que se registre el pago.</p>"
                            : "<p>Gracias por confiar en nosotros.</p>");
                    break;
            }
            var boton = $"<p style=\"margin:22px 0\"><a href=\"{adminUrl}/login\" style=\"background:#4f46e5;color:#fff;text-decoration:none;padding:12px 22px;border-radius:10px;font-weight:600\">Ir al panel</a></p>";
            try
            {
                await _email.SendAsync(dueno.Email!, asunto, $"""
                    <div style="font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;padding:28px;color:#0f172a">
                      <h2 style="margin:0 0 12px;color:#4f46e5">{titulo}</h2>
                      {cuerpo}
                      {boton}
                      <p style="margin:24px 0 0;font-size:12px;color:#64748b">Azuenda · Agenda en línea para tu negocio</p>
                    </div>
                    """, replyTo: _config["Plataforma:CorreoOperador"], remitente: EmailSenders.Plataforma);
            }
            catch (Exception ex) { _logger.LogError(ex, "No se pudo avisar la etapa a la empresa {BusinessId}.", b.BusinessId); }
        }

        public Task CambioDePlanAsync(Business b, Plan plan)
        {
            // Una empresa aún sin aprobar no tiene suscripción: la activa la aprobación
            if (b.PlanStartedAt == null) return Task.CompletedTask;
            b.ContractPrice = PrecioDe(plan, b.BillingCycle);
            b.PriceLockedUntil = FechaColombia.Hoy.AddYears(1);
            b.PriceNoticeSentAt = null;
            return Task.CompletedTask;
        }

        // ---------------------------------------------------------------- Pagos

        public async Task<List<PagoDto>> PagosAsync(Guid? businessId, DateTime? desde, DateTime? hasta)
        {
            var q = _context.SubscriptionPayments.AsNoTracking().AsQueryable();
            if (businessId != null) q = q.Where(p => p.BusinessId == businessId);
            if (desde != null) q = q.Where(p => p.PaidAt >= desde.Value.Date);
            if (hasta != null) q = q.Where(p => p.PaidAt < hasta.Value.Date.AddDays(1));
            return await q.OrderByDescending(p => p.PaidAt).ThenByDescending(p => p.CreatedAt)
                .Select(p => new PagoDto
                {
                    PaymentId = p.PaymentId,
                    BusinessId = p.BusinessId,
                    BusinessName = p.Business.Name,
                    Amount = p.Amount,
                    PaidAt = p.PaidAt,
                    PeriodFrom = p.PeriodFrom,
                    PeriodTo = p.PeriodTo,
                    PlanName = p.PlanName,
                    Cycle = p.Cycle,
                    Method = p.Method,
                    Reference = p.Reference,
                    Note = p.Note,
                    RecordedByName = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
                    CreatedAt = p.CreatedAt,
                    VoidedAt = p.VoidedAt,
                    VoidReason = p.VoidReason
                })
                .ToListAsync();
        }

        public async Task<ServiceResult<PagoDto>> RegistrarPagoAsync(Guid businessId, PagoCrearDto dto, Guid? porUsuario)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult<PagoDto>.NotFound("No encontramos la empresa.");
            if (b.Status != BusinessStatus.Approved || b.PlanStartedAt == null)
                return ServiceResult<PagoDto>.BadRequest("La empresa aún no tiene un plan activo: apruébala primero.");
            var metodo = PaymentMethods.Todos.FirstOrDefault(m => string.Equals(m, dto.Method?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (metodo == null)
                return ServiceResult<PagoDto>.BadRequest($"Medio de pago no válido. Opciones: {string.Join(", ", PaymentMethods.Todos)}.");
            var hoy = FechaColombia.Hoy;
            var pagadoEl = (dto.PaidAt ?? hoy).Date;
            if (pagadoEl > hoy)
                return ServiceResult<PagoDto>.BadRequest("La fecha del pago no puede ser futura.");

            var plan = await _context.Plans.AsNoTracking().Where(p => p.PlanId == b.PlanId).Select(p => p.Name).FirstAsync();
            var desde = (b.PaidUntil ?? b.PlanStartedAt.Value).Date;
            var hasta = BillingCycles.Sumar(desde, b.BillingCycle, dto.Periods);
            var pago = new SubscriptionPayment
            {
                PaymentId = Guid.NewGuid(),
                BusinessId = businessId,
                Amount = dto.Amount,
                PaidAt = pagadoEl,
                PeriodFrom = desde,
                PeriodTo = hasta,
                PlanName = plan,
                Cycle = b.BillingCycle,
                Method = metodo,
                Reference = Limpio(dto.Reference),
                Note = Limpio(dto.Note),
                RecordedByUserId = porUsuario,
                CreatedAt = DateTime.UtcNow
            };
            _context.SubscriptionPayments.Add(pago);
            b.PaidUntil = hasta;
            // El primer pago de una prueba la pasa a producción; un pago quita la pausa automática del primer pago
            if (b.Stage == EtapaEmpresa.Prueba)
            {
                b.Stage = EtapaEmpresa.Produccion;
                b.StageChangedAt = DateTime.UtcNow;
            }
            if (b.AutoPaused && hasta > hoy)
            {
                b.PausedFrom = null;
                b.PauseNote = null;
                b.AutoPaused = false;
            }
            await _context.SaveChangesAsync();
            _logger.LogInformation("Pago {PaymentId} de {BusinessId}: {Monto} cubre {Desde:d}–{Hasta:d}.", pago.PaymentId, businessId, dto.Amount, desde, hasta);
            return ServiceResult<PagoDto>.Ok((await PagosAsync(businessId, null, null)).First(p => p.PaymentId == pago.PaymentId));
        }

        // Solo el último pago vigente: así la fecha "pagado hasta" vuelve atrás sin dejar huecos
        public async Task<ServiceResult<PagoDto>> AnularPagoAsync(Guid paymentId, string motivo)
        {
            var pago = await _context.SubscriptionPayments.FirstOrDefaultAsync(p => p.PaymentId == paymentId);
            if (pago == null) return ServiceResult<PagoDto>.NotFound("No encontramos el pago.");
            if (pago.VoidedAt != null) return ServiceResult<PagoDto>.Conflict("El pago ya está anulado.");
            var ultimo = await _context.SubscriptionPayments
                .Where(p => p.BusinessId == pago.BusinessId && p.VoidedAt == null)
                .OrderByDescending(p => p.PeriodTo).ThenByDescending(p => p.CreatedAt)
                .Select(p => p.PaymentId).FirstAsync();
            if (ultimo != paymentId)
                return ServiceResult<PagoDto>.Conflict("Solo se puede anular el último pago de la empresa. Anula primero los posteriores.");

            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == pago.BusinessId);
            pago.VoidedAt = DateTime.UtcNow;
            pago.VoidReason = motivo.Trim();
            // Vuelve al inicio del periodo anulado (o a "nunca ha pagado" si era el primero desde el inicio)
            var anterior = await _context.SubscriptionPayments
                .Where(p => p.BusinessId == pago.BusinessId && p.VoidedAt == null && p.PaymentId != paymentId)
                .AnyAsync();
            b.PaidUntil = anterior || pago.PeriodFrom.Date != b.PlanStartedAt?.Date ? pago.PeriodFrom : null;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Pago {PaymentId} anulado.", paymentId);
            return ServiceResult<PagoDto>.Ok((await PagosAsync(pago.BusinessId, null, null)).First(p => p.PaymentId == paymentId));
        }

        public async Task<ServiceResult<bool>> AjustarAsync(Guid businessId, SuscripcionAjusteDto dto)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null || !BusinessStatus.EsRevisable(b.Status))
                return ServiceResult.NotFound("No encontramos la empresa.");
            if (b.Status != BusinessStatus.Approved)
                return ServiceResult.BadRequest("La empresa aún no tiene un plan activo: apruébala primero.");
            if (!BillingCycles.EsValido(dto.BillingCycle))
                return ServiceResult.BadRequest("El ciclo debe ser mensual o anual.");
            if (dto.PaidUntil != null && dto.PaidUntil.Value.Date < dto.PlanStartedAt.Date)
                return ServiceResult.BadRequest("\"Pagado hasta\" no puede ser anterior al inicio del plan.");
            if (dto.PriceLockedUntil.Date <= dto.PlanStartedAt.Date)
                return ServiceResult.BadRequest("El precio fijo debe terminar después del inicio del plan.");

            if (b.PriceLockedUntil?.Date != dto.PriceLockedUntil.Date || b.ContractPrice != dto.ContractPrice) b.PriceNoticeSentAt = null;
            b.BillingCycle = dto.BillingCycle;
            b.PlanStartedAt = dto.PlanStartedAt.Date;
            b.PaidUntil = dto.PaidUntil?.Date;
            b.ContractPrice = dto.ContractPrice;
            b.PriceLockedUntil = dto.PriceLockedUntil.Date;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Suscripción de {BusinessId} ajustada por el operador.", businessId);
            return ServiceResult.Ok();
        }

        // ---------------------------------------------------------------- Tablero

        public async Task<ResumenCobrosDto> ResumenAsync(int? anio)
        {
            var hoy = FechaColombia.Hoy;
            var year = anio ?? hoy.Year;
            var inicioMes = new DateTime(hoy.Year, hoy.Month, 1);
            var pagos = _context.SubscriptionPayments.AsNoTracking().Where(p => p.VoidedAt == null);

            var delAnio = await pagos.Where(p => p.PaidAt.Year == year)
                .GroupBy(p => p.PaidAt.Month).Select(g => new { Mes = g.Key, Total = g.Sum(p => p.Amount) })
                .ToListAsync();
            var porMes = Enumerable.Range(1, 12).Select(m => delAnio.FirstOrDefault(x => x.Mes == m)?.Total ?? 0).ToList();

            var empresas = await _context.Businesses.AsNoTracking()
                .Where(b => b.Status == BusinessStatus.Approved && b.PlanStartedAt != null)
                .Select(b => new
                {
                    b.BusinessId, b.Name, b.BillingCycle, b.ContractPrice, b.PaidUntil, b.PlanStartedAt, b.PausedFrom, b.Stage,
                    PlanName = _context.Plans.Where(p => p.PlanId == b.PlanId).Select(p => p.Name).FirstOrDefault(),
                    OwnerName = b.Users.Where(u => u.UserId == b.OwnerUserId).Select(u => u.Name).FirstOrDefault(),
                    OwnerPhone = b.Users.Where(u => u.UserId == b.OwnerUserId).Select(u => u.Phone).FirstOrDefault() ?? b.Phone
                })
                .ToListAsync();

            var ahoraUtc = DateTime.UtcNow;
            var r = new ResumenCobrosDto
            {
                Year = year,
                CobradoMes = await pagos.Where(p => p.PaidAt >= inicioMes && p.PaidAt < inicioMes.AddMonths(1)).SumAsync(p => (decimal?)p.Amount) ?? 0,
                CobradoMesAnterior = await pagos.Where(p => p.PaidAt >= inicioMes.AddMonths(-1) && p.PaidAt < inicioMes).SumAsync(p => (decimal?)p.Amount) ?? 0,
                CobradoAnio = porMes.Sum(),
                PorMes = porMes,
                IngresoMensual = Math.Round(empresas.Where(e => e.Stage != EtapaEmpresa.Prueba && !(e.PausedFrom != null && e.PausedFrom <= ahoraUtc))
                    .Sum(e => (e.ContractPrice ?? 0) / (e.BillingCycle == BillingCycles.Yearly ? 12 : 1)), 0)
            };
            foreach (var e in empresas)
            {
                var due = (e.PaidUntil ?? e.PlanStartedAt!.Value).Date;
                var estado = PaymentStatus.De(due, hoy)!;
                if (estado == PaymentStatus.AlDia) r.AlDia++;
                else if (estado == PaymentStatus.PorVencer) r.PorVencer++;
                else r.Vencidas++;
                if (due <= hoy.AddDays(30))
                {
                    r.PorCobrar30 += e.ContractPrice ?? 0;
                    r.Pendientes.Add(new CobroPendienteDto
                    {
                        BusinessId = e.BusinessId, Name = e.Name, PlanName = e.PlanName ?? "", BillingCycle = e.BillingCycle,
                        Amount = e.ContractPrice ?? 0, Due = due, Status = estado, Days = (due - hoy).Days,
                        Paused = e.PausedFrom != null && e.PausedFrom <= ahoraUtc, OwnerName = e.OwnerName, OwnerPhone = e.OwnerPhone, Stage = e.Stage
                    });
                }
            }
            r.Pendientes = r.Pendientes.OrderBy(p => p.Due).ThenBy(p => p.Name).ToList();
            return r;
        }

        // ---------------------------------------------------------------- Aniversarios

        public async Task<int> RenovarTarifasAsync(DateTime hoy, CancellationToken ct = default)
        {
            hoy = hoy.Date;
            var limiteAviso = hoy.AddDays(DiasAvisoPrecio);
            var empresas = await _context.Businesses
                .Where(b => b.Status == BusinessStatus.Approved && b.PriceLockedUntil != null
                    && (b.PriceLockedUntil <= hoy || (b.PriceLockedUntil <= limiteAviso && b.PriceNoticeSentAt == null)))
                .ToListAsync(ct);
            if (empresas.Count == 0) return 0;
            var planes = await _context.Plans.AsNoTracking().ToDictionaryAsync(p => p.PlanId, ct);

            foreach (var b in empresas)
            {
                if (!planes.TryGetValue(b.PlanId, out var plan)) continue;
                var nuevo = PrecioDe(plan, b.BillingCycle);
                if (b.PriceLockedUntil <= hoy)
                {
                    // Aniversario: el precio pasa al publicado hoy y queda fijo otro año
                    var anterior = b.ContractPrice;
                    while (b.PriceLockedUntil <= hoy) b.PriceLockedUntil = b.PriceLockedUntil.Value.AddYears(1);
                    b.ContractPrice = nuevo;
                    b.PriceNoticeSentAt = null;
                    _logger.LogInformation("Empresa {BusinessId}: aniversario, precio {Antes} → {Nuevo}.", b.BusinessId, anterior, nuevo);
                    if (anterior != nuevo) await AvisarPrecioAsync(b, plan, nuevo, aplicado: true);
                }
                else if (b.ContractPrice != nuevo)
                {
                    await AvisarPrecioAsync(b, plan, nuevo, aplicado: false);
                    b.PriceNoticeSentAt = DateTime.UtcNow;
                }
                else b.PriceNoticeSentAt = DateTime.UtcNow;   // mismo precio: nada que avisar este año
            }
            await _context.SaveChangesAsync(ct);
            return empresas.Count;
        }

        private async Task AvisarPrecioAsync(Business b, Plan plan, decimal nuevo, bool aplicado)
        {
            var dueno = await _context.Users.AsNoTracking().Where(u => u.UserId == b.OwnerUserId).Select(u => new { u.Name, u.Email }).FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(dueno?.Email)) return;
            static string H(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            var cultura = new System.Globalization.CultureInfo("es-CO");
            var nombre = (dueno.Name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var periodo = b.BillingCycle == BillingCycles.Yearly ? "al año" : "al mes";
            var precio = nuevo.ToString("C0", cultura);
            var desde = (aplicado ? b.PriceLockedUntil!.Value.AddYears(-1) : b.PriceLockedUntil!.Value).ToString("d 'de' MMMM 'de' yyyy", cultura);
            var cuerpo = aplicado
                ? $"<p>Hola {H(nombre)}, se cumplió un año más de <strong>{H(b.Name)}</strong> con nosotros. ¡Gracias!</p><p>Desde el {desde}, tu plan <strong>{H(plan.Name)}</strong> queda en <strong>{precio} {periodo}</strong>, el precio publicado hoy, y se mantiene fijo durante los próximos 12 meses.</p>"
                : $"<p>Hola {H(nombre)}, te contamos con tiempo: el {desde} se cumple un año más de <strong>{H(b.Name)}</strong> con nosotros y, como dicen los términos, tu plan <strong>{H(plan.Name)}</strong> pasa al precio publicado en ese momento: <strong>{precio} {periodo}</strong>. Ese precio se mantiene fijo durante los 12 meses siguientes.</p><p>Si tienes dudas o quieres cambiar de plan, responde a este correo.</p>";
            try
            {
                await _email.SendAsync(dueno.Email!, aplicado ? $"{b.Name}: tu plan se renovó" : $"{b.Name}: el precio de tu plan cambia el {desde}", $"""
                    <div style="font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;padding:28px;color:#0f172a">
                      <h2 style="margin:0 0 12px;color:#4f46e5">{(aplicado ? "Tu plan se renovó" : "Aviso sobre el precio de tu plan")}</h2>
                      {cuerpo}
                      <p style="margin:24px 0 0;font-size:12px;color:#64748b">Azuenda · Agenda en línea para tu negocio</p>
                    </div>
                    """, replyTo: _config["Plataforma:CorreoOperador"], remitente: EmailSenders.Plataforma);
            }
            catch (Exception ex) { _logger.LogError(ex, "No se pudo avisar el precio a la empresa {BusinessId}.", b.BusinessId); }
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    // Etapas (configuración y prueba), aniversarios de precio y avisos: al arrancar y cada hora
    public class SuscripcionesJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<SuscripcionesJob> _log;

        public SuscripcionesJob(IServiceScopeFactory scopes, ILogger<SuscripcionesJob> log)
        {
            _scopes = scopes;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<ISuscripcionService>();
                    var etapas = await svc.RevisarEtapasAsync(FechaColombia.Hoy, stoppingToken);
                    if (etapas > 0) _log.LogInformation("Etapas: {N} empresas cambiaron de etapa o terminaron la prueba.", etapas);
                    var n = await svc.RenovarTarifasAsync(FechaColombia.Hoy, stoppingToken);
                    if (n > 0) _log.LogInformation("Suscripciones: {N} empresas con aniversario o aviso de precio.", n);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló la revisión de suscripciones."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
