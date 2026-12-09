using System.Security.Cryptography;
using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Todo lo que ve y hace el cliente final sin iniciar sesión.
    public interface IPublicService
    {
        Task<PromotionCheckResultDto?> PromoCheckAsync(string slug, PromotionCheckDto dto);
        Task<PublicBusinessDto?> GetBusinessAsync(string slug);
        Task<PublicStaffDetailDto?> StaffDetailAsync(string slug, Guid userId);
        Task<ServiceResult<PublicBookResultDto>> BookAsync(string slug, string? accessToken, PublicBookDto dto);
        Task<ServiceResult<ExperienciaOpcionesDto>> ExperienciaOpcionesAsync(string slug, ExperienciaOpcionesRequestDto dto);
        Task<ServiceResult<ExperienciaOpcionesDto>> CompartidaOpcionesAsync(string slug, CompartidaOpcionesRequestDto dto);
        Task<PublicContactHintResultDto> ContactHintAsync(string slug, string email);
        Task<ServiceResult<PublicMyAppointmentsDto>> MyAppointmentsAsync(string slug, string accessToken);
        Task<ServiceResult<PublicInsightsDto>> InsightsAsync(string slug, string accessToken);
        Task<ServiceResult<PublicMyAppointmentsDto>> LookupAsync(string slug, PublicLookupDto dto);
        Task<string?> RequestAccessCodeAsync(string slug, string contact);
        Task<ServiceResult<PublicMyAppointmentsDto>> VerifyAccessCodeAsync(string slug, PublicAccessVerifyDto dto);
        Task<ServiceResult<PublicMyAppointmentsDto>> AccessWithLinkAsync(string slug, string token);
        Task<ServiceResult<PublicMyAppointmentsDto>> AccessWithPasswordAsync(string slug, PublicAccessPasswordDto dto);
        Task<ServiceResult<bool>> SetPasswordAsync(string slug, string accessToken, string password);
        Task<ServiceResult<PublicAppointmentDto>> CancelAsync(string slug, string accessToken, Guid appointmentId, PublicCancelDto dto);
        Task<ServiceResult<PublicAppointmentDto>> RescheduleAsync(string slug, string accessToken, Guid appointmentId, PublicRescheduleDto dto);
        Task<ServiceResult<PublicAppointmentDto>> ReviewAsync(string slug, string accessToken, Guid appointmentId, PublicReviewCreateDto dto);
        Task LogoutAsync(string accessToken);
    }

    public class PublicService : IPublicService
    {
        private readonly AgendaProDbContext _context;
        private readonly IAppointmentService _appointments;
        private readonly AvailabilityService _availability;
        private readonly ILogger<PublicService> _logger;
        private readonly INotificationService _notify;
        private readonly IValleyService _valley;
        private readonly ICorreoCitasService _correos;
        private readonly INotificadorCitas _avisos;

        private readonly IEnlaceAccesoCliente _acceso;
        private readonly AgendaApp.Services.Promociones.IPromocionesService _promos;
        private readonly IPublicacionesService _publicaciones;
        private readonly AgendaApp.Services.Contabilidad.IPeriodosCerrados _periodos;

        // Un día dentro de un cierre contable no recibe turnos (REGLAS-CONTABLES §10): al cliente no se le muestra el cierre
        private const string DiaCerrado = "Ese día ya no recibe reservas en línea. Elige otra fecha.";

        public PublicService(AgendaProDbContext context, IAppointmentService appointments, AvailabilityService availability, ILogger<PublicService> logger, INotificationService notify, IValleyService valley, ICorreoCitasService correos, INotificadorCitas avisos, IEnlaceAccesoCliente acceso, AgendaApp.Services.Promociones.IPromocionesService promos, IPublicacionesService publicaciones, AgendaApp.Services.Contabilidad.IPeriodosCerrados periodos)
        {
            _publicaciones = publicaciones;
            _periodos = periodos;
            _acceso = acceso;
            _promos = promos;
            _context = context;
            _appointments = appointments;
            _availability = availability;
            _logger = logger;
            _notify = notify;
            _valley = valley;
            _avisos = avisos;
            _correos = correos;
        }

        public async Task<PublicBusinessDto?> GetBusinessAsync(string slug)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return null;
            // Prueba gratis terminada sin pago: la página no se muestra (solo nombre y logo para el aviso)
            if (b.PruebaVencida(FechaColombia.Hoy))
                return new PublicBusinessDto
                {
                    BusinessId = b.BusinessId, Slug = b.Slug!, Name = b.Name, LogoUrl = b.LogoUrl,
                    Unavailable = true, BookingPaused = true,
                    Theme = PublicThemeDto.De(b.BrandOnWeb, b.BrandPrimary, b.BrandSecondary, b.BrandAccent)
                };
            var pausada = b.EstaPausada(DateTime.UtcNow);

            var services = await _context.Services.AsNoTracking()
                .Where(s => s.BusinessId == b.BusinessId && s.Active)
                .OrderBy(s => s.Name)
                .Select(s => new PublicServiceDto
                {
                    ServiceId = s.ServiceId,
                    Name = s.Name,
                    Description = s.Description,
                    DurationMin = s.DurationMin,
                    // A cotizar (§5.4): el precio base no sale a la web
                    Price = s.QuoteOnly ? null : s.Price,
                    QuoteOnly = s.QuoteOnly,
                    AllowedShifts = s.AllowedShifts,
                    // Efectivo (ServiceAudience.Efectivo): el del servicio o, si sigue a su categoría (null), el de ella
                    Audience = s.Audience == ServiceAudience.All ? null
                        : s.Audience ?? (s.Category != null && s.Category.Active ? s.Category.Audience : null),
                    AlsoCategoryIds = s.AlsoCategories.Where(x => x.Category.Active && x.CategoryId != s.CategoryId).Select(x => x.CategoryId).ToList(),
                    CategoryId = s.Category != null && s.Category.Active ? s.CategoryId : null,
                    AllowsSimultaneous = s.AllowsSimultaneous,
                    StaffIds = s.UserServices.Where(us => us.User.Active && us.User.IsWorker && us.User.ShowOnWeb).Select(us => us.UserId).ToList()
                })
                .ToListAsync();

            var staff = await EquipoWeb(b.BusinessId)
                .OrderBy(u => u.Name)
                .Select(u => new PublicStaffDto
                {
                    UserId = u.UserId,
                    Name = u.Name,
                    PhotoUrl = u.PhotoUrl,
                    ServiceIds = u.UserServices.Where(us => us.Service.Active).Select(us => us.ServiceId).ToList(),
                    Nickname = u.Nickname,
                    Bio = u.Bio,
                    IsOwner = u.UserId == b.OwnerUserId,
                    OwnerTitle = u.UserId == b.OwnerUserId ? u.PublicTitle : null,
                    MaxConsecutive = u.MaxConsecutiveServices
                })
                .ToListAsync();
            // Calificaciones por persona (una sola consulta) y el orden que eligió el dueño (Mi página web → Orden)
            var porPersona = await NotasPorPersonaAsync(_context, b.BusinessId);
            var fotosPorPersona = await FotosTrabajoService.ConteoPublicoAsync(_context, b.BusinessId);
            foreach (var s in staff)
            {
                if (porPersona.TryGetValue(s.UserId, out var cal)) { s.RatingCount = cal.Count; s.RatingAverage = cal.Average; }
                if (fotosPorPersona.TryGetValue(s.UserId, out var nFotos)) s.WorkPhotoCount = nFotos;
            }
            staff = PaginaService.OrdenarEquipo(staff, PaginaService.Leer(b.PageJson));

            var categories = await _context.Categories.AsNoTracking()
                // Con algún servicio activo como principal o como "también aparece en"
                .Where(c => c.BusinessId == b.BusinessId && c.Active && (c.Services.Any(s => s.Active)
                    || _context.ServiceExtraCategories.Any(x => x.CategoryId == c.CategoryId && x.Service.Active)))
                .OrderBy(c => c.Name)
                .Select(c => new PublicCategoryDto { CategoryId = c.CategoryId, Name = c.Name, Audience = c.Audience })
                .ToListAsync();

            var schedule = await _context.BusinessSchedules.AsNoTracking()
                .Where(s => s.BusinessId == b.BusinessId)
                .OrderBy(s => s.DayOfWeek)
                .Select(s => new BusinessScheduleDayDto { DayOfWeek = s.DayOfWeek, IsOpen = s.IsOpen, OpenTime = s.OpenTime, CloseTime = s.CloseTime })
                .ToListAsync();

            var visibles = _context.Reviews.AsNoTracking().Where(r => r.BusinessId == b.BusinessId && !r.Hidden);
            var ratingCount = await visibles.CountAsync();
            var ratingAvg = ratingCount > 0 ? await visibles.AverageAsync(r => r.Rating) : 0;
            var ultimas = await visibles.OrderByDescending(r => r.Comment != null).ThenByDescending(r => r.CreatedAt).Take(6)
                .Select(r => new PublicReviewDto
                {
                    Rating = r.Rating,
                    Comment = r.Comment,
                    ClientName = r.Client.Name ?? "Cliente",
                    ServiceName = r.Appointment.Service.Name,
                    StaffName = r.Appointment.User.Name,
                    CreatedAt = r.CreatedAt,
                    Reply = r.Reply
                }).ToListAsync();
            // Privacidad: solo el primer nombre del cliente y del profesional
            ultimas.ForEach(r => { r.ClientName = r.ClientName.Split(' ')[0]; r.StaffName = r.StaffName?.Split(' ')[0]; });

            // Horas Valle: solo las franjas con descuento, para la sugerencia y la explicación
            var valle = await _valley.GetStateAsync(b.BusinessId);
            var ventanas = valle.Cells.Where(c => c.IsValley && c.Pct > 0).ToList();
            var valley = valle.Config.Enabled && ventanas.Count > 0
                ? new PublicValleyDto
                {
                    MinOverlapPct = valle.Config.MinOverlapPct,
                    Proportional = valle.Config.Proportional,
                    DiscountMax = ventanas.Max(c => c.Pct),
                    Days = valle.Days,
                    Windows = ventanas
                }
                : null;

            // Solo los festivos que la empresa no atiende (regla general + festivos puntuales)
            var hasta = DateTime.Today.AddDays(b.MaxDaysAhead - 1);
            var festivosCerrados = (await FestivosEmpresa.DelPeriodoAsync(_context, b.BusinessId, DateTime.Today, hasta))
                .Where(f => !f.Abre).Select(f => new HolidayDto { Date = f.Fecha, Name = f.Nombre }).ToList();

            // Fechas especiales (no festivas): las que cierra van con los festivos cerrados; las que abre un día que
            // normalmente no atiende, en OpenDates (el calendario de Reservar las habilita)
            var especiales = await _context.BusinessDateOverrides.AsNoTracking()
                .Where(o => o.BusinessId == b.BusinessId && o.Date >= DateTime.Today && o.Date <= hasta).ToListAsync();
            var abiertosSemana = schedule.Where(d => d.IsOpen).Select(d => d.DayOfWeek).ToHashSet();
            var fechasAbiertas = new List<DateTime>();
            foreach (var o in especiales.Where(o => FestivosColombia.De(o.Date) == null))
            {
                if (!o.Open) festivosCerrados.Add(new HolidayDto { Date = o.Date, Name = string.IsNullOrWhiteSpace(o.Reason) ? "Cerrado" : o.Reason! });
                else if (!abiertosSemana.Contains(DiaEmpresa.DiaSemana(o.Date))) fechasAbiertas.Add(o.Date);
            }
            // Festivo abierto un día que normalmente no atiende (con horario propio): también se habilita
            foreach (var o in especiales.Where(o => o.Open && FestivosColombia.De(o.Date) != null && !abiertosSemana.Contains(DiaEmpresa.DiaSemana(o.Date))))
                fechasAbiertas.Add(o.Date);
            festivosCerrados = festivosCerrados.OrderBy(f => f.Date).ToList();

            return new PublicBusinessDto
            {
                RatingAverage = Math.Round(ratingAvg, 1),
                RatingCount = ratingCount,
                Reviews = ultimas,
                BusinessId = b.BusinessId,
                Slug = b.Slug!,
                Name = b.Name,
                LogoUrl = b.LogoUrl,
                CoverUrl = b.CoverUrl,
                Description = b.Description,
                Address = b.Address,
                Phone = b.Phone,
                Email = b.Email,
                WhatsApp = b.WhatsApp,
                Instagram = b.Instagram,
                Facebook = b.Facebook,
                TikTok = b.TikTok,
                CancelLimitHours = b.CancelLimitHours,
                MaxDaysAhead = b.MaxDaysAhead,
                ClosedHolidays = festivosCerrados,
                OpenDates = fechasAbiertas,
                MinAdvanceMinutes = b.MinAdvanceMinutes,
                Schedule = schedule,
                // Servicio pausado: se muestra la empresa (contacto, horario, reseñas) pero no lo que se reserva
                BookingPaused = pausada,
                // Configuración: la página se ve y reserva, con la franja "Sitio en etapa de configuración"
                SetupMode = b.Stage == EtapaEmpresa.Configuracion,
                Categories = pausada ? new() : categories,
                // Solo servicios que alguien presta
                Services = pausada ? new() : services.Where(s => s.StaffIds.Count > 0).ToList(),
                Staff = pausada ? new() : staff,
                Valley = pausada ? null : valley,
                // Promociones automáticas vigentes para la web (P2)
                Promotions = pausada ? new() : await _promos.PublicAsync(b.BusinessId),
                AskBirthday = b.AskBirthday,
                BirthdayMessage = b.AskBirthday ? b.BirthdayMessage : null,
                ServiceNotice = b.ShowServiceNotice && !string.IsNullOrWhiteSpace(b.ServiceNoticeTitle)
                    ? new PublicServiceNoticeDto { Title = b.ServiceNoticeTitle!, Text = b.ServiceNoticeText }
                    : null,
                Theme = PublicThemeDto.De(b.BrandOnWeb, b.BrandPrimary, b.BrandSecondary, b.BrandAccent),
                Experience = !pausada && PaginaService.Experiencia(b.PageJson) is int maxExp
                    ? new PublicExperienceDto { MaxServices = maxExp, Placements = PaginaService.LugaresCompleta(b.PageJson) } : null,
                Shared = !pausada && PaginaService.ExperienciaCompartida(b.PageJson) is { } comp
                    ? new PublicSharedDto { MaxGuests = comp.MaxAcompanantes, MaxServices = comp.MaxServicios, Placements = comp.Lugares } : null,
                Page = PaginaService.Publica(b.PageJson, await _context.BusinessPhotos.AsNoTracking()
                    .Where(p => p.BusinessId == b.BusinessId).OrderBy(p => p.SortOrder).ThenBy(p => p.CreatedAt)
                    .Select(p => new PaginaFotoDto { PhotoId = p.PhotoId, Url = p.Url }).ToListAsync(),
                    // Fotos de trabajo: la empresa y después el equipo (§9), solo si se ven la galería o los servicios
                    // (sus miniaturas); no se descarga lo que no se muestra
                    await FotosPaginaAsync(b, staff, pausada)),
                // Novedades: solo vigentes y solo si la sección está visible (no se descarga lo que no se muestra)
                Posts = pausada || !SeccionVisible(b.PageJson, PublicacionesService.SeccionClave) ? new()
                    : await _publicaciones.VigentesAsync(b.BusinessId)
            };
        }

        // ---------------------------------------------------------------- Experiencia completa
        private sealed record PersonaExp(Guid UserId, string Name, int MaxConsecutiveServices, List<Guid> ServiceIds);
        private sealed record ValidacionExp(string? Error, int Max, List<Service> Servicios, List<List<Guid>> Candidatas, List<PersonaExp> Equipo);

        // Reglas del paquete (opciones y reserva): la empresa la ofrece, de 2 al máximo, sin repetir, y cada servicio
        // con quien lo presta en la web (o cualquiera). Candidatas = quiénes pueden hacer cada servicio.
        private async Task<ValidacionExp> ValidarExperienciaAsync(Business b, List<ExperienciaItemDto> items)
        {
            ValidacionExp Mal(string e) => new(e, 0, new(), new(), new());
            if (PaginaService.Experiencia(b.PageJson) is not int max) return Mal("Esta empresa no ofrece la experiencia completa.");
            if (items.Count < 2) return Mal("Elige al menos 2 servicios.");
            if (items.Count > max) return Mal($"Puedes combinar hasta {max} servicios.");
            if (items.Select(i => i.ServiceId).Distinct().Count() != items.Count) return Mal("Elegiste un servicio dos veces.");

            var ids = items.Select(i => i.ServiceId).ToList();
            var servicios = await _context.Services.AsNoTracking().Where(s => ids.Contains(s.ServiceId) && s.BusinessId == b.BusinessId && s.Active).ToListAsync();
            if (servicios.Count != ids.Count) return Mal("Uno de los servicios ya no está disponible.");
            servicios = ids.Select(id => servicios.First(s => s.ServiceId == id)).ToList();

            var equipo = (await EquipoWeb(b.BusinessId)
                .Select(u => new { u.UserId, u.Name, u.MaxConsecutiveServices, Servicios = u.UserServices.Where(us => us.Service.Active).Select(us => us.ServiceId).ToList() })
                .ToListAsync())
                .Select(u => new PersonaExp(u.UserId, u.Name, u.MaxConsecutiveServices, u.Servicios)).ToList();
            var candidatas = new List<List<Guid>>();
            for (var i = 0; i < items.Count; i++)
            {
                var s = servicios[i];
                if (items[i].UserId is Guid u)
                {
                    var p = equipo.FirstOrDefault(e => e.UserId == u);
                    if (p == null) return Mal("Esa persona no recibe reservas en línea.");
                    if (!p.ServiceIds.Contains(s.ServiceId)) return Mal($"{p.Name} no hace {s.Name}.");
                    candidatas.Add(new List<Guid> { u });
                }
                else
                {
                    var l = equipo.Where(e => e.ServiceIds.Contains(s.ServiceId)).Select(e => e.UserId).ToList();
                    if (l.Count == 0) return Mal($"Por ahora nadie hace {s.Name} en línea.");
                    candidatas.Add(l);
                }
            }
            // Todo con una sola persona y más servicios de los que hace seguidos: no hay forma de acomodarlo
            if (candidatas.All(c => c.Count == 1) && candidatas.Select(c => c[0]).Distinct().Count() == 1)
            {
                var p = equipo.First(e => e.UserId == candidatas[0][0]);
                if (items.Count > p.MaxConsecutiveServices)
                    return Mal($"{p.Name} hace hasta {p.MaxConsecutiveServices} servicios seguidos con la misma clienta: elige a otra persona para alguno.");
            }
            return new ValidacionExp(null, max, servicios, candidatas, equipo);
        }

        // Itinerarios por día desde dto.From: de a dto.Days días con opciones (los días sin opciones se saltan)
        public async Task<ServiceResult<ExperienciaOpcionesDto>> ExperienciaOpcionesAsync(string slug, ExperienciaOpcionesRequestDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<ExperienciaOpcionesDto>.NotFound("Empresa no encontrada.");
            if (b.ReservasBloqueadas(DateTime.UtcNow, FechaColombia.Hoy)) return ServiceResult<ExperienciaOpcionesDto>.BadRequest(ReservasPausadas);
            var v = await ValidarExperienciaAsync(b, dto.Items);
            if (v.Error != null) return ServiceResult<ExperienciaOpcionesDto>.BadRequest(v.Error);

            var pasos = v.Servicios.Select((s, i) => new Itinerarios.Paso(i, s.DurationMin, v.Candidatas[i])).ToList();
            var personas = v.Candidatas.SelectMany(c => c).Distinct().ToList();
            var maxSeguidos = v.Equipo.Where(e => personas.Contains(e.UserId)).ToDictionary(e => e.UserId, e => e.MaxConsecutiveServices);
            var nombres = v.Equipo.ToDictionary(e => e.UserId, e => e.Name);
            // Las horas van en fila con el intervalo de la web (Automático: el servicio más corto del paquete + margen)
            var duraciones = v.Servicios.Select(s => s.DurationMin).ToList();
            var paso = IntervaloReservas.PasoWeb(b.SlotIntervalMin, duraciones, b.BufferMinutes);
            var masCorto = duraciones.Min();
            var valle = await _valley.GetStateAsync(b.BusinessId);

            var hoy = DateTime.Today;
            var ultimo = hoy.AddDays(Math.Max(1, b.MaxDaysAhead) - 1);
            var dia = dto.From?.Date is DateTime f && f > hoy ? f : hoy;
            var r = new ExperienciaOpcionesDto();
            for (; dia <= ultimo && r.Days.Count < dto.Days; dia = dia.AddDays(1))
            {
                var huecos = new Dictionary<Guid, List<(TimeSpan Start, TimeSpan End)>>();
                foreach (var p in personas)
                {
                    var d = (await _availability.GetAvailableSlotsAsync(p, null, dia, dia, publico: true)).Data?.Days.FirstOrDefault();
                    huecos[p] = d?.Slots.Select(s => (s.Start.TimeOfDay, s.End.Date > dia ? TimeSpan.FromDays(1) : s.End.TimeOfDay)).ToList() ?? new();
                }
                var inicios = personas.SelectMany(p => IntervaloReservas.Inicios(huecos[p], masCorto, paso));
                // Cada servicio empieza en una jornada en que la web lo deja reservar (si no, se prueba otro orden)
                var opciones = Itinerarios.Buscar(pasos, huecos, maxSeguidos, inicios,
                    (i, ini) => JornadasServicio.Permite(v.Servicios[i].AllowedShifts, ini), dto.KeepOrder);
                if (opciones.Count == 0) continue;
                r.Days.Add(new ExperienciaDiaDto
                {
                    Date = dia,
                    Options = opciones.Select(o =>
                    {
                        var steps = o.Tramos.Select(t =>
                        {
                            var s = v.Servicios[t.Indice];
                            var ini = dia + t.Ini;
                            // A cotizar (§5.4): sin Horas Valle y sin mostrar el precio base en la web
                            var pct = s.QuoteOnly ? 0 : _valley.Quote(valle, ini, s.DurationMin)?.Pct ?? 0;
                            return new ExperienciaPasoDto
                            {
                                ServiceId = s.ServiceId, ServiceName = s.Name, UserId = t.Persona, UserName = nombres[t.Persona],
                                Start = ini, End = dia + t.Fin, ListPrice = s.QuoteOnly ? 0 : s.Price, ValleyPct = pct, QuoteOnly = s.QuoteOnly,
                                Price = s.QuoteOnly ? 0 : AgendaApp.Services.Promociones.MotorDescuentos.Calcular(s.Price, pct > 0 ? pct : null).Neto
                            };
                        }).ToList();
                        return new ExperienciaOpcionDto
                        {
                            Start = dia + o.Inicio, End = dia + o.Fin, Reordered = o.Reordenado, Steps = steps,
                            ListTotal = steps.Sum(x => x.ListPrice), Total = steps.Sum(x => x.Price)
                        };
                    }).ToList()
                });
            }
            r.Next = dia <= ultimo ? dia : null;
            return ServiceResult<ExperienciaOpcionesDto>.Ok(r);
        }

        // ---------------------------------------------------------------- Experiencia compartida
        private sealed record ValidacionComp(string? Error, List<List<Service>> Servicios, List<List<List<Guid>>> Candidatas, List<PersonaExp> Equipo);

        // Reglas: la empresa la ofrece; quien reserva y de 1 al máximo de acompañantes; cada persona con 1 al máximo de
        // servicios, sin repetir los suyos (entre personas sí se repiten), cada uno con quien lo presta en la web
        private async Task<ValidacionComp> ValidarCompartidaAsync(Business b, List<List<ExperienciaItemDto>> personas)
        {
            ValidacionComp Mal(string e) => new(e, new(), new(), new());
            if (PaginaService.ExperienciaCompartida(b.PageJson) is not { } comp) return Mal("Esta empresa no ofrece la experiencia compartida.");
            if (personas.Count < 2) return Mal("Agrega al menos a una persona que venga contigo.");
            if (personas.Count > comp.MaxAcompanantes + 1) return Mal($"Puedes venir con hasta {comp.MaxAcompanantes} {(comp.MaxAcompanantes == 1 ? "persona" : "personas")}.");
            if (personas.Any(p => p.Count == 0)) return Mal("Elige al menos un servicio para cada persona.");
            if (personas.Any(p => p.Count > comp.MaxServicios)) return Mal($"Cada persona puede elegir hasta {comp.MaxServicios} {(comp.MaxServicios == 1 ? "servicio" : "servicios")}.");
            if (personas.Any(p => p.Select(i => i.ServiceId).Distinct().Count() != p.Count)) return Mal("Una persona tiene un servicio repetido.");

            var ids = personas.SelectMany(p => p.Select(i => i.ServiceId)).Distinct().ToList();
            var catalogo = await _context.Services.AsNoTracking().Where(s => ids.Contains(s.ServiceId) && s.BusinessId == b.BusinessId && s.Active).ToListAsync();
            if (catalogo.Count != ids.Count) return Mal("Uno de los servicios ya no está disponible.");
            var equipo = (await EquipoWeb(b.BusinessId)
                .Select(u => new { u.UserId, u.Name, u.MaxConsecutiveServices, Servicios = u.UserServices.Where(us => us.Service.Active).Select(us => us.ServiceId).ToList() })
                .ToListAsync())
                .Select(u => new PersonaExp(u.UserId, u.Name, u.MaxConsecutiveServices, u.Servicios)).ToList();

            var servicios = new List<List<Service>>();
            var candidatas = new List<List<List<Guid>>>();
            foreach (var items in personas)
            {
                var sv = items.Select(i => catalogo.First(s => s.ServiceId == i.ServiceId)).ToList();
                var cand = new List<List<Guid>>();
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i].UserId is Guid u)
                    {
                        var p = equipo.FirstOrDefault(e => e.UserId == u);
                        if (p == null) return Mal("Esa persona no recibe reservas en línea.");
                        if (!p.ServiceIds.Contains(sv[i].ServiceId)) return Mal($"{p.Name} no hace {sv[i].Name}.");
                        cand.Add(new List<Guid> { u });
                    }
                    else
                    {
                        var l = equipo.Where(e => e.ServiceIds.Contains(sv[i].ServiceId)).Select(e => e.UserId).ToList();
                        if (l.Count == 0) return Mal($"Por ahora nadie hace {sv[i].Name} en línea.");
                        cand.Add(l);
                    }
                }
                servicios.Add(sv);
                candidatas.Add(cand);
            }
            return new ValidacionComp(null, servicios, candidatas, equipo);
        }

        // Opciones por día: todas empiezan a la misma hora, cada persona con sus servicios seguidos
        public async Task<ServiceResult<ExperienciaOpcionesDto>> CompartidaOpcionesAsync(string slug, CompartidaOpcionesRequestDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<ExperienciaOpcionesDto>.NotFound("Empresa no encontrada.");
            if (b.ReservasBloqueadas(DateTime.UtcNow, FechaColombia.Hoy)) return ServiceResult<ExperienciaOpcionesDto>.BadRequest(ReservasPausadas);
            var v = await ValidarCompartidaAsync(b, dto.People.Select(p => p.Items).ToList());
            if (v.Error != null) return ServiceResult<ExperienciaOpcionesDto>.BadRequest(v.Error);

            var pasos = v.Servicios.Select((sv, p) => (IReadOnlyList<Itinerarios.Paso>)sv.Select((s, i) => new Itinerarios.Paso(i, s.DurationMin, v.Candidatas[p][i])).ToList()).ToList();
            var personas = v.Candidatas.SelectMany(c => c.SelectMany(x => x)).Distinct().ToList();
            var maxSeguidos = v.Equipo.Where(e => personas.Contains(e.UserId)).ToDictionary(e => e.UserId, e => e.MaxConsecutiveServices);
            var nombres = v.Equipo.ToDictionary(e => e.UserId, e => e.Name);
            var duraciones = v.Servicios.SelectMany(s => s.Select(x => x.DurationMin)).ToList();
            var paso = IntervaloReservas.PasoWeb(b.SlotIntervalMin, duraciones, b.BufferMinutes);
            var masCorto = duraciones.Min();
            var valle = await _valley.GetStateAsync(b.BusinessId);

            var hoy = DateTime.Today;
            var ultimo = hoy.AddDays(Math.Max(1, b.MaxDaysAhead) - 1);
            var dia = dto.From?.Date is DateTime f && f > hoy ? f : hoy;
            var r = new ExperienciaOpcionesDto();
            for (; dia <= ultimo && r.Days.Count < dto.Days; dia = dia.AddDays(1))
            {
                var huecos = new Dictionary<Guid, List<(TimeSpan Start, TimeSpan End)>>();
                foreach (var p in personas)
                {
                    var d = (await _availability.GetAvailableSlotsAsync(p, null, dia, dia, publico: true)).Data?.Days.FirstOrDefault();
                    huecos[p] = d?.Slots.Select(s => (s.Start.TimeOfDay, s.End.Date > dia ? TimeSpan.FromDays(1) : s.End.TimeOfDay)).ToList() ?? new();
                }
                var inicios = personas.SelectMany(p => IntervaloReservas.Inicios(huecos[p], masCorto, paso));
                var opciones = ExperienciaCompartida.Buscar(pasos, huecos, maxSeguidos, inicios,
                    (persona, i, ini) => JornadasServicio.Permite(v.Servicios[persona][i].AllowedShifts, ini), dto.KeepOrder);
                if (opciones.Count == 0) continue;
                r.Days.Add(new ExperienciaDiaDto
                {
                    Date = dia,
                    Options = opciones.Select(o =>
                    {
                        var steps = o.Personas.SelectMany((it, slot) => it.Tramos.Select(t =>
                        {
                            var s = v.Servicios[slot][t.Indice];
                            var ini = dia + t.Ini;
                            var pct = s.QuoteOnly ? 0 : _valley.Quote(valle, ini, s.DurationMin)?.Pct ?? 0;
                            return new ExperienciaPasoDto
                            {
                                ServiceId = s.ServiceId, ServiceName = s.Name, UserId = t.Persona, UserName = nombres[t.Persona],
                                Start = ini, End = dia + t.Fin, ListPrice = s.QuoteOnly ? 0 : s.Price, ValleyPct = pct, QuoteOnly = s.QuoteOnly,
                                Price = s.QuoteOnly ? 0 : AgendaApp.Services.Promociones.MotorDescuentos.Calcular(s.Price, pct > 0 ? pct : null).Neto,
                                GuestSlot = slot
                            };
                        })).ToList();
                        return new ExperienciaOpcionDto
                        {
                            Start = dia + o.Inicio, End = dia + o.Fin, Reordered = o.Personas.Any(x => x.Reordenado), Steps = steps,
                            ListTotal = steps.Sum(x => x.ListPrice), Total = steps.Sum(x => x.Price)
                        };
                    }).ToList()
                });
            }
            r.Next = dia <= ultimo ? dia : null;
            return ServiceResult<ExperienciaOpcionesDto>.Ok(r);
        }

        // Quienes salen en la web: activos, que atienden, visibles y con algún servicio activo
        private IQueryable<User> EquipoWeb(Guid businessId) => EquipoWeb(_context, businessId);
        internal static IQueryable<User> EquipoWeb(AgendaProDbContext context, Guid businessId) => context.Users.AsNoTracking()
            .Where(u => u.BusinessId == businessId && u.Active && u.IsWorker && u.ShowOnWeb && u.UserServices.Any(us => us.Service.Active));

        // Nota visible por persona (reseñas no ocultas): cantidad y promedio a un decimal
        internal static async Task<Dictionary<Guid, (int Count, double Average)>> NotasPorPersonaAsync(AgendaProDbContext context, Guid businessId)
        {
            var filas = await context.Reviews.AsNoTracking()
                .Where(r => r.BusinessId == businessId && !r.Hidden)
                .GroupBy(r => r.UserId)
                .Select(g => new { UserId = g.Key, Count = g.Count(), Avg = g.Average(r => (double)r.Rating) })
                .ToListAsync();
            return filas.ToDictionary(x => x.UserId, x => (x.Count, Math.Round(x.Avg, 1)));
        }

        // Ficha de una persona en la web: sus calificaciones y las últimas reseñas visibles (primero las comentadas).
        // null si la empresa no está, está pausada o vencida, o la persona no sale en la web.
        public async Task<PublicStaffDetailDto?> StaffDetailAsync(string slug, Guid userId)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null || b.PruebaVencida(FechaColombia.Hoy) || b.EstaPausada(DateTime.UtcNow)) return null;
            if (!await EquipoWeb(b.BusinessId).AnyAsync(u => u.UserId == userId)) return null;

            var suyas = _context.Reviews.AsNoTracking().Where(r => r.BusinessId == b.BusinessId && r.UserId == userId && !r.Hidden);
            var conteo = await suyas.GroupBy(r => r.Rating).Select(g => new { Rating = g.Key, Count = g.Count() }).ToListAsync();
            var dist = new int[5];
            foreach (var c in conteo) if (c.Rating >= 1 && c.Rating <= 5) dist[c.Rating - 1] = c.Count;
            var total = dist.Sum();

            var ultimas = await suyas.OrderByDescending(r => r.Comment != null).ThenByDescending(r => r.CreatedAt).Take(6)
                .Select(r => new PublicReviewDto
                {
                    Rating = r.Rating,
                    Comment = r.Comment,
                    ClientName = r.Client.Name ?? "Cliente",
                    ServiceName = r.Appointment.Service.Name,
                    CreatedAt = r.CreatedAt,
                    Reply = r.Reply
                }).ToListAsync();
            // Privacidad: solo el primer nombre del cliente
            ultimas.ForEach(r => r.ClientName = r.ClientName.Split(' ')[0]);

            return new PublicStaffDetailDto
            {
                UserId = userId,
                RatingCount = total,
                RatingAverage = total == 0 ? 0 : Math.Round(dist.Select((n, i) => n * (i + 1)).Sum() / (double)total, 1),
                Distribution = dist,
                Reviews = ultimas,
                WorkPhotos = await FotosTrabajoService.PublicasAsync(_context, b.BusinessId, userId, true)
            };
        }

        // Galería pública (GALERIAS.md §9): la de la empresa y después «Su trabajo» de quienes salen en la web, en el
        // orden del equipo. Las del equipo van siempre (las miniaturas de «Servicios» las usan aunque la galería no las
        // muestre); la web filtra la sección con GalleryIncludeTeam.
        private async Task<List<PublicFotoTrabajoDto>?> FotosPaginaAsync(Business b, List<PublicStaffDto> equipo, bool pausada)
        {
            var galeria = SeccionVisible(b.PageJson, FotosTrabajoService.SeccionGaleria);
            var servicios = !pausada && SeccionVisible(b.PageJson, "servicios");
            if (!galeria && !servicios) return null;
            var fotos = await FotosTrabajoService.PublicasAsync(_context, b.BusinessId, null, !pausada);
            fotos.AddRange(await FotosTrabajoService.PublicasEquipoAsync(_context, b.BusinessId,
                equipo.Select(p => (p.UserId, p.Name, p.PhotoUrl)).ToList(), !pausada));
            return fotos;
        }

        private static bool SeccionVisible(string? pageJson, string clave)
        {
            var secciones = PaginaService.Leer(pageJson).Sections;
            return secciones == null || secciones.Contains(clave);
        }

        // Revisar un código promocional antes de reservar (P2). Con el correo, revisa también el límite por cliente
        // y "solo clientes nuevos"; un código inexistente o inactivo responde siempre "Código no válido."
        public async Task<PromotionCheckResultDto?> PromoCheckAsync(string slug, PromotionCheckDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return null;
            if (b.PruebaVencida(FechaColombia.Hoy) || b.EstaPausada(DateTime.UtcNow))
                return new PromotionCheckResultDto { Valid = false, Message = ReservasPausadas };
            Guid? clientId = null;
            var email = dto.Email?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(email))
                clientId = await _context.Clients.Where(c => c.BusinessId == b.BusinessId && c.Email == email)
                    .Select(c => (Guid?)c.ClientId).FirstOrDefaultAsync();
            return await _promos.CheckAsync(b.BusinessId, AgendaApp.Context.PromotionChannels.Web, dto, clientId);
        }

        // Servicio de la empresa pausado: sin reservas ni cambios en línea (cancelar sí se puede)
        public const string ReservasPausadas = "Por ahora este negocio no está recibiendo reservas en línea. Escríbele directamente para agendar.";

        // Cliente bloqueado por el negocio en la pestaña Clientes: el personal sí puede agendarle desde el panel
        public const string ClienteBloqueado = "No es posible reservar en línea. Comunícate con el negocio.";

        private static Task<ServiceResult<List<AppointmentDto>>> Uno(ServiceResult<AppointmentDto> r) => Task.FromResult(r.Success
            ? ServiceResult<List<AppointmentDto>>.Ok(new List<AppointmentDto> { r.Data! })
            : new ServiceResult<List<AppointmentDto>> { Error = r.Error, ErrorType = r.ErrorType, Code = r.Code, Amount = r.Amount });

        public async Task<ServiceResult<PublicBookResultDto>> BookAsync(string slug, string? accessToken, PublicBookDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicBookResultDto>.NotFound("Empresa no encontrada.");
            if (b.ReservasBloqueadas(DateTime.UtcNow, FechaColombia.Hoy)) return ServiceResult<PublicBookResultDto>.BadRequest(ReservasPausadas);

            if (!dto.AcceptTerms)
                return ServiceResult<PublicBookResultDto>.BadRequest("Acepta los términos y la política de privacidad para reservar.");

            // Experiencia compartida: quien reserva (GuestSlot 0) y sus acompañantes, todas a la misma hora
            var compartida = dto.Guests is { Count: > 0 } && dto.Steps is { Count: > 1 }
                ? dto.Steps.OrderBy(x => x.GuestSlot).ThenBy(x => x.Start).ToList() : null;
            if (dto.Guests is { Count: > 0 } && compartida == null)
                return ServiceResult<PublicBookResultDto>.BadRequest("Elige el horario de la experiencia compartida.");
            if (compartida != null)
            {
                dto.Guest = null;
                if (compartida.Select(x => x.GuestSlot).Distinct().Count() != dto.Guests!.Count + 1)
                    return ServiceResult<PublicBookResultDto>.BadRequest("Cada persona necesita al menos un servicio.");
                var v = await ValidarCompartidaAsync(b, compartida.GroupBy(x => x.GuestSlot).OrderBy(g => g.Key)
                    .Select(g => g.Select(x => new ExperienciaItemDto { ServiceId = x.ServiceId, UserId = x.UserId }).ToList()).ToList());
                if (v.Error != null) return ServiceResult<PublicBookResultDto>.BadRequest(v.Error);
                // Nadie más seguido de lo que permite con la misma persona
                foreach (var g in compartida.GroupBy(x => x.GuestSlot))
                {
                    var fila = g.OrderBy(x => x.Start).ToList();
                    for (int i = 0, racha = 1; i < fila.Count; i++)
                    {
                        racha = i > 0 && fila[i].UserId == fila[i - 1].UserId ? racha + 1 : 1;
                        var p = v.Equipo.First(e => e.UserId == fila[i].UserId);
                        if (racha > p.MaxConsecutiveServices)
                            return ServiceResult<PublicBookResultDto>.BadRequest($"{p.Name} hace hasta {p.MaxConsecutiveServices} servicios seguidos. Elige otro horario.");
                    }
                }
                dto.ServiceId = compartida[0].ServiceId;
                dto.UserId = compartida[0].UserId;
                dto.Start = compartida[0].Start;
                dto.ServiceIds = null;
            }

            // Experiencia completa: el itinerario elegido; el primer paso hace de servicio, persona y hora
            var itinerario = compartida == null && dto.Steps is { Count: > 1 } ? dto.Steps.OrderBy(x => x.Start).ToList() : null;
            if (itinerario != null)
            {
                var v = await ValidarExperienciaAsync(b, itinerario.Select(x => new ExperienciaItemDto { ServiceId = x.ServiceId, UserId = x.UserId }).ToList());
                if (v.Error != null) return ServiceResult<PublicBookResultDto>.BadRequest(v.Error);
                // Nadie más seguido de lo que permite con la misma clienta
                for (int i = 0, racha = 1; i < itinerario.Count; i++)
                {
                    racha = i > 0 && itinerario[i].UserId == itinerario[i - 1].UserId ? racha + 1 : 1;
                    var p = v.Equipo.First(e => e.UserId == itinerario[i].UserId);
                    if (racha > p.MaxConsecutiveServices)
                        return ServiceResult<PublicBookResultDto>.BadRequest($"{p.Name} hace hasta {p.MaxConsecutiveServices} servicios seguidos. Elige otro horario.");
                }
                dto.ServiceId = itinerario[0].ServiceId;
                dto.UserId = itinerario[0].UserId;
                dto.Start = itinerario[0].Start;
                dto.ServiceIds = null;
            }
            // Cumpleaños: solo si la empresa lo pide; si no, se ignora lo que llegue
            var pideCumple = b.AskBirthday && (dto.Client.BirthDay != null || dto.Client.BirthMonth != null);
            if (pideCumple && !Cumpleanos.EsValido(dto.Client.BirthDay, dto.Client.BirthMonth))
                return ServiceResult<PublicBookResultDto>.BadRequest(Cumpleanos.Invalido);
            // En la web se piden los dos (cuenta fácil): WhatsApp para avisos y correo para entrar sin contraseña
            var digits = Telefonos.Digitos(dto.Client.Phone);
            var correo = dto.Client.Email?.Trim().ToLowerInvariant() ?? "";
            if (!NombreUsuario.CorreoValido(correo))
                return ServiceResult<PublicBookResultDto>.BadRequest("Escribe tu correo: ahí te llega la confirmación y con él vuelves a entrar, sin contraseña.");
            if (dto.Start < DateTime.Now.AddMinutes(b.MinAdvanceMinutes))
                return ServiceResult<PublicBookResultDto>.BadRequest($"Esta empresa recibe reservas con al menos {TextoAntelacion(b.MinAdvanceMinutes)} de anticipación. Elige una hora más adelante.");
            if (dto.Start.Date > DateTime.Today.AddDays(b.MaxDaysAhead - 1))
                return ServiceResult<PublicBookResultDto>.BadRequest($"Solo se puede reservar hasta {b.MaxDaysAhead} días adelante.");

            // Quién reserva. La cuenta es el correo. Sin sesión, un correo que ya existe en la empresa reserva
            // para ese cliente sin código, pero sin abrir sesión (con solo saber un correo no se ven los turnos
            // de otra persona); entrar es opcional y se ofrece al final (CanSignIn). Con el código, sí se abre.
            // El WhatsApp puede repetirse entre personas (alguien que reserva para un familiar).
            var nombre = dto.Client.Name?.Trim() ?? "";
            var email = correo;
            var propio = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            string? sesionNueva = null;          // token abierto aquí con el código (se entrega una sola vez)
            Guid? clienteSinAcceso = null;       // cliente anterior solo con WhatsApp: se reserva sin abrir sesión
            Client? sinVerificar = null;         // correo ya registrado y sin código: se reserva sin abrir sesión
            var nuevoConEseWhatsApp = false;     // otra persona con un WhatsApp ya registrado: cliente nuevo

            var delCorreo = await _context.Clients.Where(c => c.BusinessId == b.BusinessId && c.Email == email)
                .OrderBy(c => c.CreatedAt).ToListAsync();

            // "Usar mi WhatsApp registrado": el cliente solo vio los 4 últimos dígitos (contact-hint)
            var duenoCorreo = propio ?? delCorreo.FirstOrDefault();
            var tel = dto.UsePhoneOnFile && !string.IsNullOrEmpty(duenoCorreo?.Phone) ? duenoCorreo!.Phone! : digits;
            if (!Telefonos.Valido(tel))
                return ServiceResult<PublicBookResultDto>.BadRequest("Escribe tu WhatsApp (10 dígitos) para avisarte si cambia algo de tu cita.");

            if (propio != null)
            {
                if (delCorreo.Any(c => c.ClientId != propio.ClientId))
                    return ServiceResult<PublicBookResultDto>.BadRequest(
                        "Ese correo ya es de otra persona en este negocio. Usa el tuyo, o toca \"No soy yo\" para entrar con ese correo.");
            }
            else if (delCorreo.Count > 0 && string.IsNullOrWhiteSpace(dto.AccessCode))
            {
                sinVerificar = delCorreo[0];
                if (sinVerificar.Blocked) return ServiceResult<PublicBookResultDto>.BadRequest(ClienteBloqueado);
            }
            else if (delCorreo.Count > 0)
            {
                var (verificado, error) = await VerificarCodigoAsync(delCorreo, dto.AccessCode);
                if (verificado == null) return ServiceResult<PublicBookResultDto>.Unauthorized(error!);
                propio = verificado;
                sesionNueva = NuevaSesion(propio.ClientId);
                await _context.SaveChangesAsync();
            }
            else
            {
                var delWhatsApp = await _context.Clients.Where(c => c.BusinessId == b.BusinessId && c.Phone == tel)
                    .OrderBy(c => c.CreatedAt).ToListAsync();
                var sinCorreo = delWhatsApp.FirstOrDefault(c => c.Email == null);
                if (sinCorreo != null)
                {
                    // Cliente del mostrador o anterior a la cuenta fácil: el correo escrito no se le asigna
                    // desde la web (sería tomarse la cuenta de otro con solo saber su número)
                    if (sinCorreo.Blocked) return ServiceResult<PublicBookResultDto>.BadRequest(ClienteBloqueado);
                    clienteSinAcceso = sinCorreo.ClientId;
                }
                else nuevoConEseWhatsApp = delWhatsApp.Count > 0;
            }

            if (propio?.Blocked == true)
                return ServiceResult<PublicBookResultDto>.BadRequest(ClienteBloqueado);
            // El correo es la llave: con un correo ya registrado (sin código) se conserva el nombre guardado
            if (sinVerificar == null && nombre.Length < 2)
                return ServiceResult<PublicBookResultDto>.BadRequest("Escribe tu nombre.");

            if (propio != null)
            {
                var difiere = !MismoNombre(propio.Name, nombre) || propio.Phone != tel || propio.Email != email;
                if (difiere && dto.UpdateMyData == null)
                    return ServiceResult<PublicBookResultDto>.Ok(new PublicBookResultDto
                    {
                        Requires = "ConfirmarDatos",
                        Saved = new PublicClientDto { Name = propio.Name ?? "", Phone = propio.Phone, Email = propio.Email },
                        AccessToken = sesionNueva,
                        ClientName = propio.Name ?? "",
                        HasPassword = propio.PasswordHash != null
                    });
                if (difiere && dto.UpdateMyData == true)
                {
                    propio.Name = nombre;
                    propio.Phone = tel;
                    propio.Email = email;
                    await _context.SaveChangesAsync();
                }
            }

            // Una persona oculta en la web no recibe reservas en línea (sí desde el panel)
            if (dto.UserId is Guid elegido && !await _context.Users.AnyAsync(u => u.UserId == elegido && u.BusinessId == b.BusinessId && u.ShowOnWeb))
                return ServiceResult<PublicBookResultDto>.BadRequest("Esta persona no recibe reservas en línea. Elige otra o reserva con cualquier profesional.");

            if (await _periodos.CierreEnAsync(b.BusinessId, dto.Start) != null)
                return ServiceResult<PublicBookResultDto>.Conflict(DiaCerrado);

            // Servicios seguidos con la misma persona: el primero es ServiceId
            var bloque = dto.ServiceIds is { Count: > 1 } ? dto.ServiceIds : null;
            if (bloque != null)
            {
                if (bloque[0] != dto.ServiceId) bloque = bloque.Prepend(dto.ServiceId).Distinct().ToList();
                if (bloque.Count > AppointmentService.MaxServiciosSeguidos)
                    return ServiceResult<PublicBookResultDto>.BadRequest($"Puedes reservar hasta {AppointmentService.MaxServiciosSeguidos} servicios seguidos.");
                if (bloque.Distinct().Count() != bloque.Count)
                    return ServiceResult<PublicBookResultDto>.BadRequest("Elegiste un servicio dos veces.");
            }

            // "Cualquiera": quien tenga libre esa hora y menos turnos ese día
            var userId = dto.UserId;
            if (userId == null && itinerario == null && compartida == null)
            {
                // Con servicios seguidos, solo quien los presta todos y tiene el bloque completo libre
                var opciones = await _availability.GetServiceAvailabilityAsync(b.BusinessId, dto.ServiceId, dto.Start.Date, publico: true, bloque: bloque);
                var libres = opciones.Data?.Where(p => p.Starts.Any(s => s == dto.Start)).Select(p => p.UserId).ToList() ?? new();
                if (libres.Count == 0) return ServiceResult<PublicBookResultDto>.Conflict(bloque != null
                    ? "Ya no hay espacio para todos los servicios seguidos a esa hora. Elige otra."
                    : "Esa hora ya no está disponible. Elige otra.");

                var dia = dto.Start.Date;
                userId = await _context.Users.Where(u => libres.Contains(u.UserId))
                    .OrderBy(u => u.Appointments.Count(a => a.DateTimeStart >= dia && a.DateTimeStart < dia.AddDays(1) && !AppointmentFreeStatus.All.Contains(a.Status)))
                    .Select(u => (Guid?)u.UserId)
                    .FirstAsync();
            }

            // Con sesión (o código) se usa ese cliente; el anterior sin correo, sin sesión; si no, se crea.
            // Si el WhatsApp ya es de otra persona, se crea solo con el correo y después se le pone el WhatsApp
            // (ResolveClientAsync reutilizaría al dueño de ese número).
            var clientId = propio?.ClientId ?? clienteSinAcceso ?? sinVerificar?.ClientId;
            var clienteNuevo = clientId == null;

            var reserva = new AppointmentBookDto
            {
                ClientId = clientId,
                NewClient = clientId == null ? new NewClientDto { Name = nombre, Phone = nuevoConEseWhatsApp ? null : tel, Email = email } : null,
                UserId = userId.Value,
                ServiceId = dto.ServiceId,
                Start = dto.Start,
                Notes = dto.Notes,
                PromoCode = dto.PromoCode,
                Guest = dto.Guest
            };
            var result = compartida != null
                ? await _appointments.BookSharedAsync(b.BusinessId, null, "Web", reserva,
                    compartida.Select(x => new AppointmentService.PasoReserva(x.ServiceId, x.UserId, x.Start, x.GuestSlot)).ToList(), dto.Guests!)
                : itinerario != null
                ? await _appointments.BookItineraryAsync(b.BusinessId, null, "Web", reserva,
                    itinerario.Select(x => new AppointmentService.PasoReserva(x.ServiceId, x.UserId, x.Start)).ToList())
                : bloque != null
                ? await _appointments.BookSequenceAsync(b.BusinessId, null, "Web", reserva, bloque)
                : await Uno(await _appointments.BookAsync(b.BusinessId, null, "Web", reserva));

            if (!result.Success)
                return result.ErrorType switch
                {
                    // Ya tiene un turno que no se combina con este: la web ofrece reservarlo a nombre de quien viene con ella
                    ServiceErrorType.Conflict when result.Code == AppointmentService.MismaPersona && dto.Guest == null && compartida == null =>
                        ServiceResult<PublicBookResultDto>.Conflict(AppointmentService.EsTresALaVez(result.Error)
                            ? "Ya tienes 2 servicios a esa hora. Si este es para alguien que viene contigo, resérvalo a su nombre."
                            : "Ya tienes un turno a esa hora. Si este es para alguien que viene contigo, resérvalo a su nombre.", AppointmentService.MismaPersona, 0),
                    ServiceErrorType.Conflict when result.Code == AppointmentService.MismaPersona && dto.Guest != null =>
                        ServiceResult<PublicBookResultDto>.Conflict($"{dto.Guest.Name} ya tiene un turno a esa hora que no se puede combinar con este. Elige otra hora."),
                    ServiceErrorType.Conflict when compartida != null =>
                        ServiceResult<PublicBookResultDto>.Conflict("Ese horario de tu experiencia compartida acaba de ocuparse. Elige otro."),
                    ServiceErrorType.Conflict when AppointmentService.EsTresALaVez(result.Error) =>
                        ServiceResult<PublicBookResultDto>.Conflict("Ya tienes 2 servicios a esa hora: solo se pueden 2 al mismo tiempo. Elige otra hora."),
                    ServiceErrorType.Conflict when AppointmentService.EsClienteOcupado(result.Error) =>
                        ServiceResult<PublicBookResultDto>.Conflict("Ya tienes un turno a esa hora que no se puede combinar con este servicio. Elige otra hora."),
                    ServiceErrorType.Conflict when itinerario != null =>
                        ServiceResult<PublicBookResultDto>.Conflict("Ese horario de tu experiencia acaba de ocuparse. Elige otro."),
                    ServiceErrorType.Conflict => ServiceResult<PublicBookResultDto>.Conflict(bloque != null
                        ? "Ya no hay espacio para todos los servicios seguidos a esa hora. Elige otra."
                        : "Esa hora acaba de ser tomada. Elige otra."),
                    ServiceErrorType.NotFound => ServiceResult<PublicBookResultDto>.NotFound(result.Error!),
                    _ => ServiceResult<PublicBookResultDto>.BadRequest(result.Error!)
                };

            var client = await _context.Clients.FirstAsync(c => c.ClientId == result.Data![0].ClientId);
            if (nuevoConEseWhatsApp) client.Phone = tel;

            // Correo registrado sin código y otro WhatsApp: se actualiza (decisión del usuario) y el correo de
            // confirmación, que llega al dueño del correo, lo avisa. El nombre guardado se conserva.
            string? aviso = null;
            // Correo registrado sin código: lo que la persona cambie (WhatsApp, nombre, cumpleaños) se actualiza y el
            // correo de confirmación, que llega al dueño del correo, lo avisa. Nombre vacío = se conserva el guardado.
            var cambios = new List<string>();
            if (sinVerificar != null && client.Phone != tel)
            {
                var habia = client.Phone != null;
                client.Phone = tel;
                if (habia) cambios.Add($"tu WhatsApp a {PistaCelular(tel)}");
            }
            if (sinVerificar != null && nombre.Length >= 2 && !MismoNombre(client.Name, nombre))
            {
                client.Name = nombre;
                cambios.Add("tu nombre");
            }
            if (sinVerificar != null && pideCumple && client.BirthMonth != null
                && (client.BirthDay != dto.Client.BirthDay || client.BirthMonth != dto.Client.BirthMonth))
                cambios.Add("tu cumpleaños");
            if (cambios.Count > 0)
                aviso = $"Actualizamos {UnirConY(cambios)}. Si no fuiste tú, avísale a {b.Name}.";

            // Contraseña opcional: solo en un cliente creado aquí o ya verificado (sesión o código) sin contraseña
            if (!string.IsNullOrEmpty(dto.Password) && (clienteNuevo || (propio != null && client.PasswordHash == null)))
                client.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password);

            // Con sesión se conserva el mismo token; con código, el que se abrió; sin acceso o sin verificar,
            // ninguno; si no, se abre una sesión nueva en este navegador
            var token = sesionNueva ?? (propio != null ? accessToken!.Trim()
                : clienteSinAcceso != null || sinVerificar != null ? null : NuevaSesion(client.ClientId));
            client.CreatedAt ??= DateTime.UtcNow;
            client.TermsAcceptedAt = DateTime.UtcNow;
            // Consentimiento de WhatsApp: se guarda antes de los avisos de abajo, que ya lo tienen en cuenta
            if (dto.WhatsAppOptIn)
            {
                client.WhatsAppOptIn = true;
                client.WhatsAppOptInAt = DateTime.UtcNow;
                client.WhatsAppOptOutAt = null;
            }
            // Cumpleaños: se pone si no tenía; si ya tenía, lo cambia quien entró (sesión o código) o quien reserva
            // con su correo registrado (se avisa arriba). Un cliente reconocido solo por el WhatsApp no lo cambia.
            if (pideCumple && (client.BirthMonth == null || clienteNuevo || propio != null || sinVerificar != null))
            {
                client.BirthDay = dto.Client.BirthDay;
                client.BirthMonth = dto.Client.BirthMonth;
            }
            await _context.SaveChangesAsync();

            var ids = result.Data!.Select(x => x.AppointmentId).ToList();
            _logger.LogInformation("Reserva web {Id} ({N} servicio/s) en {Slug} para cliente {ClientId}.", ids[0], ids.Count, slug, client.ClientId);

            // Un solo correo, también con servicios seguidos
            await _avisos.EnviarVariosAsync(ids, aviso);
            var hechos = (await LoadAsync(b.BusinessId, b.CancelLimitHours, x => ids.Contains(x.AppointmentId)))
                .OrderBy(x => ids.IndexOf(x.AppointmentId)).ToList();
            return ServiceResult<PublicBookResultDto>.Ok(new PublicBookResultDto
            {
                Appointment = hechos[0], Appointments = hechos, AccessToken = token, ClientName = client.Name ?? "",
                HasPassword = token != null && client.PasswordHash != null, NoAccess = token == null,
                CanSignIn = sinVerificar != null, CodeSentTo = sinVerificar != null ? Enmascarar(email) : null
            });
        }

        // Pista al salir del campo correo: si ya tiene reservas aquí y los 4 últimos dígitos de su WhatsApp.
        // Nunca el número completo ni el nombre. Un cliente bloqueado no se reconoce (al reservar ve el aviso).
        public async Task<PublicContactHintResultDto> ContactHintAsync(string slug, string email)
        {
            var b = await FindBusinessAsync(slug);
            var correo = email.Trim().ToLowerInvariant();
            if (b == null || !NombreUsuario.CorreoValido(correo)) return new PublicContactHintResultDto();
            var c = await _context.Clients.Where(x => x.BusinessId == b.BusinessId && x.Email == correo && !x.Blocked)
                .OrderBy(x => x.CreatedAt).Select(x => new { x.Phone, x.Name, x.BirthDay, x.BirthMonth }).FirstOrDefaultAsync();
            return c == null ? new PublicContactHintResultDto()
                : new PublicContactHintResultDto { Known = true, PhoneHint = string.IsNullOrEmpty(c.Phone) ? null : PistaCelular(c.Phone),
                    // Decisión del usuario: con el correo se rellenan nombre y cumpleaños (comodidad sobre privacidad)
                    Name = c.Name, BirthDay = c.BirthDay, BirthMonth = c.BirthMonth, HasBirthday = c.BirthMonth != null };
        }

        // ••• ••• 4567
        private static string PistaCelular(string tel) => "••• ••• " + (tel.Length > 4 ? tel[^4..] : tel);

        public async Task<ServiceResult<PublicMyAppointmentsDto>> MyAppointmentsAsync(string slug, string accessToken)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicMyAppointmentsDto>.NotFound("Empresa no encontrada.");

            var client = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            if (client == null) return ServiceResult<PublicMyAppointmentsDto>.Unauthorized(SesionVencida);

            return ServiceResult<PublicMyAppointmentsDto>.Ok(await BuildMyAsync(b, client, accessToken.Trim()));
        }

        public async Task<ServiceResult<PublicMyAppointmentsDto>> LookupAsync(string slug, PublicLookupDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicMyAppointmentsDto>.NotFound("Empresa no encontrada.");

            var contacto = dto.Contact.Trim().ToLowerInvariant();
            var digitos = Telefonos.Digitos(contacto);
            var codigo = dto.Code.Trim().ToLowerInvariant();

            // Comparación exacta del correo o del celular normalizado (antes bastaba con que lo contuviera)
            var candidatos = await ClientesPorContactoAsync(b.BusinessId, contacto, digitos, soloConClave: false);

            var ahora = DateTime.UtcNow;
            if (candidatos.Any(c => c.LookupBlockedUntil > ahora))
                return ServiceResult<PublicMyAppointmentsDto>.Unauthorized(PausaLookup);

            foreach (var c in candidatos)
            {
                var ids = await _context.Appointments.Where(a => a.ClientId == c.ClientId).Select(a => a.AppointmentId).ToListAsync();
                if (codigo.Length < 6 || !ids.Any(id => id.ToString("N").StartsWith(codigo))) continue;

                c.LookupAttempts = 0;
                c.LookupBlockedUntil = null;
                var token = NuevaSesion(c.ClientId);
                await _context.SaveChangesAsync();
                return ServiceResult<PublicMyAppointmentsDto>.Ok(await BuildMyAsync(b, c, token));
            }

            // Fallo: cuenta un intento en cada cliente con ese contacto; al 5.º, pausa de 15 min
            var pausado = false;
            foreach (var c in candidatos)
            {
                c.LookupAttempts++;
                if (c.LookupAttempts >= IntentosLookup)
                {
                    c.LookupAttempts = 0;
                    c.LookupBlockedUntil = ahora.AddMinutes(MinutosPausaLookup);
                    pausado = true;
                }
            }
            if (candidatos.Count > 0) await _context.SaveChangesAsync();

            return ServiceResult<PublicMyAppointmentsDto>.Unauthorized(pausado
                ? PausaLookup
                : "No encontramos reservas con esos datos. Revisa el código que te dimos al reservar.");
        }

        private const int IntentosLookup = 5;
        private const int MinutosPausaLookup = 15;
        private const string PausaLookup = "Hiciste demasiados intentos. Espera 15 minutos o entra con un código que te enviamos al correo.";

        private const int MinutosCodigo = 10;
        private const int IntentosCodigo = 5;

        // Contact = correo o WhatsApp. Con WhatsApp el código va al correo de cada cliente con ese número.
        // Devuelve el correo enmascarado (o null si no hay a dónde enviarlo); el controlador no lo revela
        // cuando se pidió por correo, para no confirmar quién es cliente.
        public async Task<string?> RequestAccessCodeAsync(string slug, string contact)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return null;
            var contacto = contact.Trim().ToLowerInvariant();
            var clientes = (await ClientesPorContactoAsync(b.BusinessId, contacto, Telefonos.Digitos(contacto), soloConClave: false))
                .Where(c => c.Email != null).ToList();
            if (clientes.Count == 0) { _logger.LogInformation("Código de acceso pedido para un contacto sin cliente con correo en {Slug}.", slug); return null; }

            foreach (var c in clientes) await EnviarCodigoAsync(b, c);
            return string.Join(" o ", clientes.Select(c => Enmascarar(c.Email!)).Distinct());
        }

        public async Task<ServiceResult<PublicMyAppointmentsDto>> VerifyAccessCodeAsync(string slug, PublicAccessVerifyDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicMyAppointmentsDto>.NotFound("Empresa no encontrada.");

            var contacto = (dto.Contact ?? dto.Email ?? "").Trim().ToLowerInvariant();
            var candidatos = await ClientesPorContactoAsync(b.BusinessId, contacto, Telefonos.Digitos(contacto), soloConClave: false);
            var (client, error) = await VerificarCodigoAsync(candidatos, dto.Code);
            if (client == null) return ServiceResult<PublicMyAppointmentsDto>.Unauthorized(error!);

            var token = NuevaSesion(client.ClientId);
            await _context.SaveChangesAsync();
            return ServiceResult<PublicMyAppointmentsDto>.Ok(await BuildMyAsync(b, client, token));
        }

        // Enlace de acceso (correos y WhatsApp del negocio): abre una sesión nueva en este navegador
        public async Task<ServiceResult<PublicMyAppointmentsDto>> AccessWithLinkAsync(string slug, string token)
        {
            const string Vencido = "Este enlace ya venció o no es válido. Entra con tu correo o pídele uno nuevo al negocio.";
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicMyAppointmentsDto>.NotFound("Empresa no encontrada.");
            var clientId = _acceso.Validar(token);
            var client = clientId == null ? null
                : await _context.Clients.FirstOrDefaultAsync(c => c.ClientId == clientId && c.BusinessId == b.BusinessId);
            if (client == null) return ServiceResult<PublicMyAppointmentsDto>.Unauthorized(Vencido);

            var sesion = NuevaSesion(client.ClientId);
            await _context.SaveChangesAsync();
            _logger.LogInformation("Cliente {ClientId} entró con enlace de acceso en {Slug}.", client.ClientId, slug);
            return ServiceResult<PublicMyAppointmentsDto>.Ok(await BuildMyAsync(b, client, sesion));
        }

        // Genera y envía un código nuevo al correo del cliente (como máximo uno por minuto)
        private async Task EnviarCodigoAsync(Business b, Client client)
        {
            var ahora = DateTime.UtcNow;
            if (client.Email == null) return;
            if (client.AccessCodeExpiresAt.HasValue && client.AccessCodeExpiresAt.Value > ahora.AddMinutes(MinutosCodigo - 1)) return;

            var codigo = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            client.AccessCodeHash = HashCodigo(client.ClientId, codigo);
            client.AccessCodeExpiresAt = ahora.AddMinutes(MinutosCodigo);
            client.AccessCodeAttempts = 0;
            await _context.SaveChangesAsync();

            await _correos.EnviarCodigoAccesoAsync(b, client, codigo, MinutosCodigo);
        }

        // Busca entre los candidatos el que tiene ese código vigente. Un fallo cuenta un intento en cada
        // candidato con código; al 5.º el código deja de servir. Si sale bien, el código se borra.
        private async Task<(Client? Client, string? Error)> VerificarCodigoAsync(List<Client> candidatos, string? code)
        {
            const string Invalido = "El código no es válido o ya venció. Pide uno nuevo.";
            var ahora = DateTime.UtcNow;
            var vigentes = candidatos.Where(c => c.AccessCodeHash != null && c.AccessCodeExpiresAt > ahora && c.AccessCodeAttempts < IntentosCodigo).ToList();
            var limpio = (code ?? "").Trim();
            if (vigentes.Count == 0 || limpio.Length != 6 || !limpio.All(char.IsDigit))
                return (null, vigentes.Count == 0 ? Invalido : "El código tiene 6 números.");

            foreach (var c in vigentes)
            {
                var esperado = Convert.FromHexString(c.AccessCodeHash!);
                var recibido = Convert.FromHexString(HashCodigo(c.ClientId, limpio));
                if (!CryptographicOperations.FixedTimeEquals(esperado, recibido)) continue;
                c.AccessCodeHash = null;
                c.AccessCodeExpiresAt = null;
                c.AccessCodeAttempts = 0;
                await _context.SaveChangesAsync();
                return (c, null);
            }

            foreach (var c in vigentes) c.AccessCodeAttempts++;
            await _context.SaveChangesAsync();
            var quedan = IntentosCodigo - vigentes.Max(c => c.AccessCodeAttempts);
            return (null, quedan > 0 ? $"Código incorrecto. Te quedan {quedan} intento(s)." : "Superaste los intentos. Pide un código nuevo.");
        }

        // j***@gmail.com
        private static string Enmascarar(string correo)
        {
            var at = correo.IndexOf('@');
            return at <= 0 ? "tu correo" : correo[0] + "***" + correo[at..];
        }

        public async Task<ServiceResult<PublicMyAppointmentsDto>> AccessWithPasswordAsync(string slug, PublicAccessPasswordDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicMyAppointmentsDto>.NotFound("Empresa no encontrada.");

            var contacto = dto.Contact.Trim().ToLowerInvariant();
            var candidatos = await ClientesPorContactoAsync(b.BusinessId, contacto, Telefonos.Digitos(contacto), soloConClave: true);

            var client = candidatos.FirstOrDefault(c => BCrypt.Net.BCrypt.Verify(dto.Password, c.PasswordHash));
            if (client == null)
                return ServiceResult<PublicMyAppointmentsDto>.Unauthorized("Correo, celular o contraseña incorrectos.");

            var token = NuevaSesion(client.ClientId);
            await _context.SaveChangesAsync();
            return ServiceResult<PublicMyAppointmentsDto>.Ok(await BuildMyAsync(b, client, token));
        }

        // Crear o cambiar la contraseña con la sesión del navegador (AccessToken)
        public async Task<ServiceResult<bool>> SetPasswordAsync(string slug, string accessToken, string password)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<bool>.NotFound("Empresa no encontrada.");

            var client = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            if (client == null) return ServiceResult<bool>.Unauthorized(SesionVencida);

            client.PasswordHash = BCrypt.Net.BCrypt.HashPassword(password);
            await _context.SaveChangesAsync();
            return ServiceResult<bool>.Ok(true);
        }

        // Compara nombres sin importar mayúsculas ni espacios de más
        // "a", "a y b", "a, b y c"
        private static string UnirConY(List<string> partes) =>
            partes.Count == 1 ? partes[0] : string.Join(", ", partes.Take(partes.Count - 1)) + " y " + partes[^1];

        private static bool MismoNombre(string? a, string b) =>
            string.Equals(string.Join(' ', (a ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                string.Join(' ', b.Split(' ', StringSplitOptions.RemoveEmptyEntries)), StringComparison.OrdinalIgnoreCase);

        private static string HashCodigo(Guid clientId, string codigo) =>
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{clientId:N}:{codigo}")));

        public async Task<ServiceResult<PublicAppointmentDto>> CancelAsync(string slug, string accessToken, Guid appointmentId, PublicCancelDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicAppointmentDto>.NotFound("Empresa no encontrada.");

            var a = await _context.Appointments.Include(x => x.Client)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == b.BusinessId);
            var sesion = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            if (sesion == null) return ServiceResult<PublicAppointmentDto>.Unauthorized(SesionVencida);
            if (a == null || a.ClientId != sesion.ClientId)
                return ServiceResult<PublicAppointmentDto>.NotFound("Turno no encontrado.");

            if (a.Status != AppointmentStatus.Pending && a.Status != AppointmentStatus.Confirmed && a.Status != AppointmentStatus.PendingOutOfHours)
                return ServiceResult<PublicAppointmentDto>.BadRequest("Este turno ya no se puede cancelar.");
            if (a.DateTimeStart < DateTime.Now.AddHours(b.CancelLimitHours))
                return ServiceResult<PublicAppointmentDto>.BadRequest($"Solo puedes cancelar en línea hasta {b.CancelLimitHours} h antes. Escríbele a la empresa.");

            var nota = "Cancelado por el cliente" + (string.IsNullOrWhiteSpace(dto.Reason) ? "." : $": {dto.Reason.Trim()}");
            var r = await _appointments.ChangeStatusAsync(b.BusinessId, appointmentId, Guid.Empty, new AppointmentStatusDto { Status = AppointmentStatus.Cancelled, Note = nota });
            if (!r.Success) return ServiceResult<PublicAppointmentDto>.BadRequest(r.Error!);

            return ServiceResult<PublicAppointmentDto>.Ok((await LoadAsync(b.BusinessId, b.CancelLimitHours, x => x.AppointmentId == appointmentId)).First());
        }

        // Otra hora con la misma persona: reglas de la reserva sin sesión y el límite de cancelación
        public async Task<ServiceResult<PublicAppointmentDto>> RescheduleAsync(string slug, string accessToken, Guid appointmentId, PublicRescheduleDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicAppointmentDto>.NotFound("Empresa no encontrada.");
            if (b.ReservasBloqueadas(DateTime.UtcNow, FechaColombia.Hoy))
                return ServiceResult<PublicAppointmentDto>.BadRequest("Por ahora este negocio no está recibiendo cambios en línea. Escríbele directamente para mover tu cita.");

            var a = await _context.Appointments.AsNoTracking().Include(x => x.Client)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == b.BusinessId);
            var sesion = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            if (sesion == null) return ServiceResult<PublicAppointmentDto>.Unauthorized(SesionVencida);
            if (a == null || a.ClientId != sesion.ClientId)
                return ServiceResult<PublicAppointmentDto>.NotFound("Turno no encontrado.");
            if (sesion.Blocked)
                return ServiceResult<PublicAppointmentDto>.BadRequest(ClienteBloqueado);

            if (a.Status != AppointmentStatus.Pending && a.Status != AppointmentStatus.Confirmed && a.Status != AppointmentStatus.PendingOutOfHours)
                return ServiceResult<PublicAppointmentDto>.BadRequest("Este turno ya no se puede reprogramar.");
            if (a.DateTimeStart < DateTime.Now.AddHours(b.CancelLimitHours))
                return ServiceResult<PublicAppointmentDto>.BadRequest($"Solo puedes reprogramar en línea hasta {b.CancelLimitHours} h antes. Escríbele a la empresa.");
            if (dto.Start == a.DateTimeStart)
                return ServiceResult<PublicAppointmentDto>.BadRequest("Elige una hora distinta a la actual.");
            if (dto.Start < DateTime.Now.AddMinutes(b.MinAdvanceMinutes))
                return ServiceResult<PublicAppointmentDto>.BadRequest($"Esta empresa recibe reservas con al menos {TextoAntelacion(b.MinAdvanceMinutes)} de anticipación. Elige una hora más adelante.");
            if (dto.Start.Date > DateTime.Today.AddDays(b.MaxDaysAhead - 1))
                return ServiceResult<PublicAppointmentDto>.BadRequest($"Solo se puede reservar hasta {b.MaxDaysAhead} días adelante.");

            if (await _periodos.CierreEnAsync(b.BusinessId, a.DateTimeStart) != null)
                return ServiceResult<PublicAppointmentDto>.BadRequest("Este turno ya no se puede cambiar en línea. Escríbele a la empresa.");
            if (await _periodos.CierreEnAsync(b.BusinessId, dto.Start) != null)
                return ServiceResult<PublicAppointmentDto>.Conflict(DiaCerrado);

            var r = await _appointments.RescheduleAsync(b.BusinessId, appointmentId, Guid.Empty,
                new AppointmentRescheduleDto { Start = dto.Start, Note = "Reprogramado por el cliente." });
            if (!r.Success)
                return r.ErrorType == ServiceErrorType.Conflict
                    ? ServiceResult<PublicAppointmentDto>.Conflict(AppointmentService.EsClienteOcupado(r.Error)
                        ? "Ya tienes un turno a esa hora que no se puede combinar con este servicio. Elige otra hora."
                        : "Esa hora acaba de ser tomada. Elige otra.")
                    : ServiceResult<PublicAppointmentDto>.BadRequest(r.Error!);

            _logger.LogInformation("Turno {Id} reprogramado por el cliente en {Slug}.", appointmentId, slug);
            return ServiceResult<PublicAppointmentDto>.Ok((await LoadAsync(b.BusinessId, b.CancelLimitHours, x => x.AppointmentId == appointmentId)).First());
        }

        public async Task<ServiceResult<PublicAppointmentDto>> ReviewAsync(string slug, string accessToken, Guid appointmentId, PublicReviewCreateDto dto)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicAppointmentDto>.NotFound("Empresa no encontrada.");

            var a = await _context.Appointments.Include(x => x.Client)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == b.BusinessId);
            var sesion = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            if (sesion == null) return ServiceResult<PublicAppointmentDto>.Unauthorized(SesionVencida);
            if (a == null || a.ClientId != sesion.ClientId)
                return ServiceResult<PublicAppointmentDto>.NotFound("Turno no encontrado.");
            if (a.Status != AppointmentStatus.Completed)
                return ServiceResult<PublicAppointmentDto>.BadRequest("Solo puedes calificar una atención que ya se realizó.");
            if (await _context.Reviews.AnyAsync(r => r.AppointmentId == appointmentId))
                return ServiceResult<PublicAppointmentDto>.Conflict("Ya calificaste esta atención. ¡Gracias!");

            _context.Reviews.Add(new Review
            {
                ReviewId = Guid.NewGuid(),
                BusinessId = b.BusinessId,
                AppointmentId = appointmentId,
                ClientId = a.ClientId,
                UserId = a.UserId,
                ServiceId = a.serviceId,
                Rating = dto.Rating,
                Comment = string.IsNullOrWhiteSpace(dto.Comment) ? null : dto.Comment.Trim(),
                CreatedAt = DateTime.UtcNow
            });
            await _notifyReview(b.BusinessId, a, dto.Rating);
            await _context.SaveChangesAsync();

            return ServiceResult<PublicAppointmentDto>.Ok((await LoadAsync(b.BusinessId, b.CancelLimitHours, x => x.AppointmentId == appointmentId)).First());
        }

        private async Task _notifyReview(Guid businessId, Appointment a, int rating)
        {
            var estrellas = new string('★', rating) + new string('☆', 5 - rating);
            await _notify.NotifyAsync(businessId, (await _notify.OwnersAsync(businessId)).Append(a.UserId), NotificationTypes.NewReview,
                $"Nueva reseña {estrellas}", $"{a.Client.Name} calificó su visita.", "resenas", a.AppointmentId);
        }

        // ---------------------------------------------------------------- Auxiliares

        private Task<Business?> FindBusinessAsync(string slug) =>
            _context.Businesses.AsNoTracking().FirstOrDefaultAsync(b => b.Slug == slug.ToLower() && b.Status == BusinessStatus.Approved && b.IsPublished);

        private async Task<PublicMyAppointmentsDto> BuildMyAsync(Business b, Client client, string accessToken)
        {
            var clientId = client.ClientId;
            var todos = await LoadAsync(b.BusinessId, b.CancelLimitHours, a => a.ClientId == clientId);

            var ahora = DateTime.Now;
            var abiertos = new[] { AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.PendingOutOfHours, AppointmentStatus.InProgress };

            return new PublicMyAppointmentsDto
            {
                ClientName = client.Name ?? "",
                AccessToken = accessToken,
                Email = client.Email,
                Phone = client.Phone,
                HasPassword = client.PasswordHash != null,
                Upcoming = todos.Where(a => a.End >= ahora && abiertos.Contains(a.Status)).OrderBy(a => a.Start).ToList(),
                Past = todos.Where(a => !(a.End >= ahora && abiertos.Contains(a.Status))).OrderByDescending(a => a.Start).Take(20).ToList(),
                Suggestion = await SuggestAsync(b.BusinessId, client.ClientId)
            };
        }

        private static string TextoAntelacion(int min) => min switch
        {
            >= 1440 when min % 1440 == 0 => min == 1440 ? "1 día" : $"{min / 1440} días",
            >= 60 => min == 60 ? "1 hora" : $"{min / 60.0:0.#} horas",
            _ => $"{min} minutos"
        };

        // "¿Repetir con la misma persona?": último servicio atendido y el próximo hueco libre
        // ── "Para ti": próximo turno, retoque a tiempo, profesional favorito y calificación pendiente ──
        private const int DiasRetoqueSinHistorial = 28, MargenRetoque = 3, VisitasFavorito = 2, DiasParaCalificar = 30;

        public async Task<ServiceResult<PublicInsightsDto>> InsightsAsync(string slug, string accessToken)
        {
            var b = await FindBusinessAsync(slug);
            if (b == null) return ServiceResult<PublicInsightsDto>.NotFound("Empresa no encontrada.");
            var client = await ClienteDeSesionAsync(b.BusinessId, accessToken);
            if (client == null) return ServiceResult<PublicInsightsDto>.Unauthorized(SesionVencida);

            var ahora = DateTime.Now;
            var hist = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == b.BusinessId && a.ClientId == client.ClientId)
                .Select(a => new
                {
                    a.AppointmentId, a.Status, a.DateTimeStart, a.serviceId, a.UserId,
                    ServiceName = a.Service.Name, ServiceActive = a.Service.Active,
                    StaffName = a.User.Name, StaffActive = a.User.Active && a.User.ShowOnWeb, a.User.PhotoUrl,
                    Presta = a.User.UserServices.Any(us => us.ServiceId == a.serviceId),
                    Calificado = _context.Reviews.Any(r => r.AppointmentId == a.AppointmentId)
                })
                .ToListAsync();

            var dto = new PublicInsightsDto { FirstName = (client.Name ?? "").Trim().Split(' ')[0] };

            var abiertos = new[] { AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.PendingOutOfHours };
            var proximo = hist.Where(a => abiertos.Contains(a.Status) && a.DateTimeStart >= ahora).OrderBy(a => a.DateTimeStart).FirstOrDefault();
            if (proximo != null)
                dto.Next = new PublicInsightNextDto
                {
                    AppointmentId = proximo.AppointmentId, Start = proximo.DateTimeStart,
                    ServiceName = proximo.ServiceName, StaffName = proximo.StaffName, Status = proximo.Status
                };

            // Bloqueado por el negocio: solo su próximo turno, nada que lo invite a reservar
            if (client.Blocked) return ServiceResult<PublicInsightsDto>.Ok(dto);

            var atendidos = hist.Where(a => a.Status == AppointmentStatus.Completed).OrderByDescending(a => a.DateTimeStart).ToList();

            // Retoque: cada cuánto viene por ese servicio (mediana entre visitas; con una sola, 28 días)
            if (dto.Next == null)
            {
                var ultimo = atendidos.FirstOrDefault(a => a.ServiceActive && a.StaffActive && a.Presta);
                if (ultimo != null)
                {
                    var fechas = atendidos.Where(a => a.serviceId == ultimo.serviceId)
                        .Select(a => a.DateTimeStart.Date).Distinct().OrderBy(d => d).ToList();
                    var intervalos = fechas.Zip(fechas.Skip(1), (x, y) => (y - x).Days).Where(d => d > 0).OrderBy(d => d).ToList();
                    var tipico = intervalos.Count == 0 ? DiasRetoqueSinHistorial : intervalos[intervalos.Count / 2];
                    var dias = (DateTime.Today - ultimo.DateTimeStart.Date).Days;
                    if (dias >= tipico - MargenRetoque)
                    {
                        var huecos = await _availability.GetAvailableSlotsAsync(ultimo.UserId, ultimo.serviceId, DateTime.Today, DateTime.Today.AddDays(13), publico: true);
                        var siguiente = huecos.Data?.Days.SelectMany(d => d.Starts).OrderBy(s => s).FirstOrDefault();
                        dto.Retouch = new PublicInsightRetouchDto
                        {
                            ServiceId = ultimo.serviceId, ServiceName = ultimo.ServiceName, UserId = ultimo.UserId,
                            StaffName = ultimo.StaffName, LastVisit = ultimo.DateTimeStart, TypicalDays = tipico, DaysSince = dias,
                            NextSlot = siguiente == default(DateTime) ? null : siguiente
                        };
                    }
                }
            }

            // Favorito: con quien más visitas atendidas tiene (mínimo 2); no se repite si ya es el del retoque.
            // Sale aunque tenga un turno próximo: puede querer agendar otro con su profesional de confianza.
            var fav = atendidos.Where(a => a.StaffActive).GroupBy(a => a.UserId)
                .Select(g => new { UserId = g.Key, Visitas = g.Count(), g.First().StaffName, g.First().PhotoUrl,
                    Servicio = g.Where(a => a.ServiceActive && a.Presta).GroupBy(a => a.serviceId)
                        .OrderByDescending(s => s.Count()).Select(s => s.First()).FirstOrDefault() })
                .Where(f => f.Visitas >= VisitasFavorito && f.Servicio != null)
                .OrderByDescending(f => f.Visitas).FirstOrDefault();
            if (fav != null && dto.Retouch?.UserId != fav.UserId)
            {
                var huecos = await _availability.GetAvailableSlotsAsync(fav.UserId, fav.Servicio!.serviceId, DateTime.Today, DateTime.Today.AddDays(6), publico: true);
                var inicios = huecos.Data?.Days.SelectMany(d => d.Starts).OrderBy(s => s).ToList() ?? new();
                dto.Favorite = new PublicInsightFavoriteDto
                {
                    UserId = fav.UserId, StaffName = fav.StaffName, PhotoUrl = fav.PhotoUrl, Visits = fav.Visitas,
                    ServiceId = fav.Servicio.serviceId, ServiceName = fav.Servicio.ServiceName,
                    TodaySlot = inicios.Where(s => s.Date == DateTime.Today).Select(s => (DateTime?)s).FirstOrDefault(),
                    NextSlot = inicios.Select(s => (DateTime?)s).FirstOrDefault()
                };
            }

            // Calificar: su última visita atendida sin reseña en los últimos 30 días
            var sinResena = atendidos.FirstOrDefault(a => !a.Calificado && a.DateTimeStart >= ahora.AddDays(-DiasParaCalificar));
            if (sinResena != null)
                dto.Review = new PublicInsightReviewDto
                {
                    AppointmentId = sinResena.AppointmentId, ServiceName = sinResena.ServiceName,
                    StaffName = sinResena.StaffName, Date = sinResena.DateTimeStart
                };

            return ServiceResult<PublicInsightsDto>.Ok(dto);
        }

        private async Task<PublicSuggestionDto?> SuggestAsync(Guid businessId, Guid clientId)
        {
            var ultimo = await _context.Appointments.AsNoTracking()
                .Where(a => a.ClientId == clientId && a.Status == AppointmentStatus.Completed
                    && a.Service.Active && a.User.Active && a.User.ShowOnWeb
                    && a.User.UserServices.Any(us => us.ServiceId == a.serviceId))
                .OrderByDescending(a => a.DateTimeStart)
                .Select(a => new { a.serviceId, ServiceName = a.Service.Name, a.UserId, StaffName = a.User.Name })
                .FirstOrDefaultAsync();
            if (ultimo == null) return null;

            var huecos = await _availability.GetAvailableSlotsAsync(ultimo.UserId, ultimo.serviceId, DateTime.Today, DateTime.Today.AddDays(13), publico: true);
            var proximo = huecos.Data?.Days.SelectMany(d => d.Starts).OrderBy(s => s).FirstOrDefault();

            return new PublicSuggestionDto
            {
                ServiceId = ultimo.serviceId,
                ServiceName = ultimo.ServiceName,
                UserId = ultimo.UserId,
                StaffName = ultimo.StaffName,
                NextSlot = proximo == default(DateTime) ? null : proximo
            };
        }

        private async Task<List<PublicAppointmentDto>> LoadAsync(Guid businessId, int cancelLimitHours,
            System.Linq.Expressions.Expression<Func<Appointment, bool>> filtro)
        {
            var limite = DateTime.Now.AddHours(cancelLimitHours);
            var lista = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId)
                .Where(filtro)
                .Select(a => new PublicAppointmentDto
                {
                    AppointmentId = a.AppointmentId,
                    Code = "",
                    Status = a.Status,
                    Start = a.DateTimeStart,
                    End = a.DateTimeEnd,
                    ServiceId = a.serviceId,
                    ServiceName = a.Service.Name,
                    Price = a.IsQuoted && a.QuotedAt == null ? null : a.Price,
                    ListPrice = a.IsQuoted && a.QuotedAt == null ? null : a.ListPrice,
                    ValleyDiscountPct = a.ValleyDiscountPct,
                    IsQuoted = a.IsQuoted,
                    GuestName = a.GuestName,
                    GuestRelation = a.GuestRelation,
                    BundleKind = a.BundleKind,
                    // Promoción del turno (P3): nombre y descuento de su línea vigente
                    PromotionName = _context.AppointmentDiscounts.Where(d => d.AppointmentId == a.AppointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Promotion)
                        .Select(d => _context.Promotions.Where(p => p.PromotionId == d.PromotionId).Select(p => p.Name).FirstOrDefault()).FirstOrDefault(),
                    PromotionDiscount = _context.AppointmentDiscounts.Where(d => d.AppointmentId == a.AppointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Promotion)
                        .Select(d => (decimal?)d.Amount).FirstOrDefault(),
                    UserId = a.UserId,
                    StaffName = a.User.Name,
                    CancelReason = a.CancelReason,
                    CanCancel = (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.PendingOutOfHours)
                        && a.DateTimeStart >= limite,
                    CanReschedule = (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.PendingOutOfHours)
                        && a.DateTimeStart >= limite,
                    MyRating = _context.Reviews.Where(r => r.AppointmentId == a.AppointmentId).Select(r => (int?)r.Rating).FirstOrDefault(),
                    CanReview = a.Status == AppointmentStatus.Completed && !_context.Reviews.Any(r => r.AppointmentId == a.AppointmentId)
                })
                .ToListAsync();
            lista.ForEach(a => a.Code = Code(a.AppointmentId));
            return lista;
        }

        public static string Code(Guid id) => id.ToString("N")[..6].ToUpperInvariant();

        // ---------------------------------------------------------------- Sesión del cliente (Fase 9 T8)

        private const int DiasSesion = 90;
        private const string SesionVencida = "Tu sesión se cerró o venció. Vuelve a entrar a tus turnos.";

        // Abre una sesión (se guarda con el siguiente SaveChanges) y devuelve el token, que solo se entrega esta vez
        private string NuevaSesion(Guid clientId)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var ahora = DateTime.UtcNow;
            _context.ClientSessions.Add(new ClientSession
            {
                ClientSessionId = Guid.NewGuid(), ClientId = clientId, TokenHash = HashToken(token),
                CreatedAt = ahora, LastUsedAt = ahora, ExpiresAt = ahora.AddDays(DiasSesion)
            });
            return token;
        }

        // Cliente de la sesión vigente en esta empresa, o null. Usarla la renueva (como mucho una escritura por hora).
        private async Task<Client?> ClienteDeSesionAsync(Guid businessId, string? token)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 128) return null;
            var hash = HashToken(token.Trim());
            var ahora = DateTime.UtcNow;
            var sesion = await _context.ClientSessions.Include(x => x.Client)
                .FirstOrDefaultAsync(x => x.TokenHash == hash && x.ExpiresAt > ahora && x.Client.BusinessId == businessId);
            if (sesion == null) return null;

            if (sesion.LastUsedAt < ahora.AddHours(-1))
            {
                sesion.LastUsedAt = ahora;
                sesion.ExpiresAt = ahora.AddDays(DiasSesion);
                await _context.SaveChangesAsync();
            }
            return sesion.Client;
        }

        // "No soy yo": borra la sesión de este navegador (y de paso las vencidas del mismo cliente)
        public async Task LogoutAsync(string accessToken)
        {
            if (string.IsNullOrWhiteSpace(accessToken) || accessToken.Length > 128) return;
            var hash = HashToken(accessToken.Trim());
            var sesion = await _context.ClientSessions.FirstOrDefaultAsync(x => x.TokenHash == hash);
            if (sesion == null) return;
            var ahora = DateTime.UtcNow;
            var borrar = await _context.ClientSessions
                .Where(x => x.ClientSessionId == sesion.ClientSessionId || (x.ClientId == sesion.ClientId && x.ExpiresAt <= ahora))
                .ToListAsync();
            _context.ClientSessions.RemoveRange(borrar);
            await _context.SaveChangesAsync();
        }

        private static string HashToken(string token) =>
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

        // Clientes de la empresa con ese correo exacto o ese celular exacto (normalizado con Telefonos)
        private async Task<List<Client>> ClientesPorContactoAsync(Guid businessId, string contacto, string digitos, bool soloConClave)
        {
            var esCorreo = contacto.Contains('@');
            if (!esCorreo && !Telefonos.Valido(digitos)) return new();
            var q = _context.Clients.Where(c => c.BusinessId == businessId &&
                (esCorreo ? c.Email == contacto : c.Phone == digitos));
            if (soloConClave) q = q.Where(c => c.PasswordHash != null);
            return await q.ToListAsync();
        }
    }
}
