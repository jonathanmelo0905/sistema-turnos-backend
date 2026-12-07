using AgendaApp.Services.Promociones;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Contabilidad;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public partial class AppointmentService : IAppointmentService
    {
        private const int MaxRangeDays = 62;

        private readonly AgendaProDbContext _context;
        private readonly AvailabilityService _availabilityService;
        private readonly ILogger<AppointmentService> _logger;
        private readonly INotificationService _notify;
        private readonly IValleyService _valley;
        private readonly INotificadorCitas _correos;
        private readonly IPeriodosCerrados _periodos;

        // Protocolo de bloqueo contable (REGLAS-CONTABLES §10.1): todo lo que cambia la producción de un periodo
        // (reservar, completar, cancelar, reprogramar, cambiar servicio, aprobar) toma el mismo candado de empresa que los cierres
        private readonly IBloqueoContable _bloqueo;
        private readonly IPromocionesService _promos;
        private readonly AgendaApp.Services.Auditoria.IAuditoria _audit;

        public AppointmentService(AgendaProDbContext context, AvailabilityService availabilityService, ILogger<AppointmentService> logger, INotificationService notify, IValleyService valley, INotificadorCitas correos, IPeriodosCerrados periodos, IBloqueoContable bloqueo, IPromocionesService promos, AgendaApp.Services.Auditoria.IAuditoria audit)
        {
            _bloqueo = bloqueo;
            _promos = promos;
            _periodos = periodos;
            _context = context;
            _availabilityService = availabilityService;
            _logger = logger;
            _notify = notify;
            _valley = valley;
            _correos = correos;
            _audit = audit;
        }

        // ---------------------------------------------------------------- Consultas

        public async Task<List<AppointmentDto>> ListAsync(Guid businessId, DateTime from, DateTime to, Guid? userId, string? status)
        {
            from = from.Date;
            to = to.Date.AddDays(1);
            if ((to - from).TotalDays > MaxRangeDays) to = from.AddDays(MaxRangeDays);

            var query = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.DateTimeStart < to && a.DateTimeEnd > from);

            if (userId.HasValue) query = query.Where(a => a.UserId == userId.Value);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(a => a.Status == status);

            return await query.OrderBy(a => a.DateTimeStart).Select(Projection()).ToListAsync();
        }

        // Días con turnos activos (sin cancelados ni rechazados) y cuántos, por la fecha de inicio
        public async Task<List<AppointmentDayCountDto>> CountByDayAsync(Guid businessId, DateTime from, DateTime to, Guid? userId)
        {
            from = from.Date;
            var hasta = to.Date.AddDays(1);
            var query = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.DateTimeStart >= from && a.DateTimeStart < hasta
                    && a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.RejectedOutOfHours);
            if (userId.HasValue) query = query.Where(a => a.UserId == userId.Value);

            return await query.GroupBy(a => a.DateTimeStart.Date)
                .Select(g => new AppointmentDayCountDto { Date = g.Key, Count = g.Count() })
                .OrderBy(d => d.Date)
                .ToListAsync();
        }

        public async Task<AppointmentDetailDto?> GetDetailAsync(Guid businessId, Guid id)
        {
            var a = await _context.Appointments.AsNoTracking()
                .Where(x => x.AppointmentId == id && x.BusinessId == businessId)
                .Select(Projection())
                .FirstOrDefaultAsync();
            if (a == null) return null;

            var history = await _context.AppointmentHistory.AsNoTracking()
                .Where(h => h.AppointmentId == id)
                .OrderBy(h => h.At)
                .Select(h => new AppointmentHistoryDto
                {
                    Action = h.Action,
                    FromStatus = h.FromStatus,
                    ToStatus = h.ToStatus,
                    At = h.At,
                    Note = h.Note,
                    ByName = _context.Users.Where(u => u.UserId == h.ByUserId).Select(u => u.Name).FirstOrDefault()
                })
                .ToListAsync();

            var visits = await _context.Appointments.CountAsync(x =>
                x.ClientId == a.ClientId && x.Status == AppointmentStatus.Completed);

            var discounts = await _context.AppointmentDiscounts.AsNoTracking()
                .Where(d => d.AppointmentId == id && d.VoidedAt == null)
                .OrderBy(d => d.CreatedAt)
                .Select(d => new AppointmentDiscountDto
                {
                    Origin = d.Origin, PromotionId = d.PromotionId, Pct = d.Pct, Amount = d.Amount, BusinessAbsorbs = d.BusinessAbsorbs,
                    PromotionName = _context.Promotions.Where(p => p.PromotionId == d.PromotionId).Select(p => p.Name).FirstOrDefault(),
                    PromotionCode = _context.Promotions.Where(p => p.PromotionId == d.PromotionId).Select(p => p.Code).FirstOrDefault()
                })
                .ToListAsync();

            var paquete = a.BundleId == null ? new List<AppointmentBundleItemDto>() : await _context.Appointments.AsNoTracking()
                .Where(x => x.BundleId == a.BundleId && x.BusinessId == businessId)
                .OrderBy(x => x.GuestSlot).ThenBy(x => x.BundleIndex).ThenBy(x => x.DateTimeStart)
                .Select(x => new AppointmentBundleItemDto
                {
                    AppointmentId = x.AppointmentId, Index = x.BundleIndex, ServiceName = x.Service.Name, UserName = x.User.Name,
                    DateTimeStart = x.DateTimeStart, DateTimeEnd = x.DateTimeEnd, Status = x.Status,
                    GuestName = x.GuestName, GuestSlot = x.GuestSlot
                })
                .ToListAsync();

            var detail = new AppointmentDetailDto { History = history, ClientVisits = visits, Discounts = discounts, BundleItems = paquete };
            foreach (var p in typeof(AppointmentDto).GetProperties()) p.SetValue(detail, p.GetValue(a));
            return detail;
        }

        // ---------------------------------------------------------------- Reservar

        // actualizarContacto: si el "cliente nuevo" coincide con uno existente, se le actualiza el teléfono
        // o el correo. Desde el panel solo con clients.contacts.view (si no, cualquiera podría cambiarle
        // el número a un cliente y quedarse con sus avisos).
        // expres: turno exprés (cliente que llega sin reserva). Solo hoy, admite una hora que ya pasó y fuera de
        // la jornada, el cliente puede ir solo con el nombre, queda Confirmado y no manda correo. Los choques
        // con otro turno, las ausencias aprobadas y los periodos cerrados siguen bloqueando.
        // yaFinalizo (solo exprés, con al menos el 80 % del servicio transcurrido): queda Finalizado de una vez,
        // con inicio en su hora y fin en la hora de fin o ahora (lo que sea antes), listo para cobrar.
        public async Task<ServiceResult<AppointmentDto>> BookAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, bool actualizarContacto = true, bool expres = false, bool yaFinalizo = false)
        {
            var r = await ReservarAsync(businessId, byUserId, source, dto, new List<PasoReserva> { new(dto.ServiceId, dto.UserId, dto.Start) }, actualizarContacto, expres, yaFinalizo);
            return r.Success ? ServiceResult<AppointmentDto>.Ok(r.Data![0]) : Error<AppointmentDto, List<AppointmentDto>>(r);
        }

        public const int MaxServiciosSeguidos = 4;

        // Servicios seguidos con la misma persona: un turno por servicio, uno tras otro desde dto.Start (sin margen
        // entre ellos), todos o ninguno (una sola transacción). Cada turno conserva su precio, Horas Valle y
        // promoción, y se cancela o reprograma por separado. Una sola confirmación por correo con todos.
        public async Task<ServiceResult<List<AppointmentDto>>> BookSequenceAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<Guid> serviceIds, bool actualizarContacto = true)
        {
            if (serviceIds.Count == 0) return ServiceResult<List<AppointmentDto>>.BadRequest("Elige al menos un servicio.");
            if (serviceIds.Count > MaxServiciosSeguidos)
                return ServiceResult<List<AppointmentDto>>.BadRequest($"Se pueden reservar hasta {MaxServiciosSeguidos} servicios seguidos.");
            if (serviceIds.Distinct().Count() != serviceIds.Count)
                return ServiceResult<List<AppointmentDto>>.BadRequest("Un servicio está repetido.");
            return await ReservarAsync(businessId, byUserId, source, dto, serviceIds.Select(id => new PasoReserva(id, dto.UserId, null)).ToList(), actualizarContacto, false, false);
        }

        // Experiencia completa: un turno por paso, cada uno con su persona y su hora, seguidos (cada paso empieza
        // cuando termina el anterior). Todo o nada, igual que los servicios seguidos.
        public async Task<ServiceResult<List<AppointmentDto>>> BookItineraryAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<PasoReserva> pasos, bool actualizarContacto = true)
        {
            if (pasos.Count < 2) return ServiceResult<List<AppointmentDto>>.BadRequest("Una experiencia tiene al menos 2 servicios.");
            if (pasos.Select(x => x.ServiceId).Distinct().Count() != pasos.Count)
                return ServiceResult<List<AppointmentDto>>.BadRequest("Un servicio está repetido.");
            if (pasos.Any(x => x.Start == null)) return ServiceResult<List<AppointmentDto>>.BadRequest("Falta la hora de un servicio.");
            return await ReservarAsync(businessId, byUserId, source, dto, pasos, actualizarContacto, false, false, itinerario: true);
        }

        // Experiencia compartida (web): la titular (GuestSlot 0) y sus acompañantes (1..n, en acompanantes[slot-1]),
        // cada persona con uno o varios servicios seguidos y todas empezando a la misma hora. Todo o nada.
        public async Task<ServiceResult<List<AppointmentDto>>> BookSharedAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<PasoReserva> pasos, List<GuestDto> acompanantes, bool actualizarContacto = true)
        {
            if (acompanantes.Count is < 1 or > Acompanantes.MaxAcompanantes)
                return ServiceResult<List<AppointmentDto>>.BadRequest($"Una experiencia compartida es contigo y de 1 a {Acompanantes.MaxAcompanantes} personas más.");
            foreach (var g in acompanantes)
                if (Acompanantes.Validar(g) is { } e) return ServiceResult<List<AppointmentDto>>.BadRequest(e);
            if (acompanantes.Select(g => Acompanantes.Clave(g.Name)).Distinct().Count() != acompanantes.Count)
                return ServiceResult<List<AppointmentDto>>.BadRequest("Dos acompañantes tienen el mismo nombre: escribe un nombre distinto para cada uno.");
            if (pasos.Any(x => x.Start == null)) return ServiceResult<List<AppointmentDto>>.BadRequest("Falta la hora de un servicio.");
            if (pasos.Any(x => x.GuestSlot < 0 || x.GuestSlot > acompanantes.Count))
                return ServiceResult<List<AppointmentDto>>.BadRequest("Un servicio no dice para quién es.");
            var porPersona = pasos.GroupBy(x => x.GuestSlot).ToList();
            if (porPersona.Count != acompanantes.Count + 1) return ServiceResult<List<AppointmentDto>>.BadRequest("Cada persona necesita al menos un servicio.");
            if (porPersona.Any(g => g.Select(x => x.ServiceId).Distinct().Count() != g.Count()))
                return ServiceResult<List<AppointmentDto>>.BadRequest("Una persona tiene un servicio repetido.");
            if (porPersona.Select(g => g.Min(x => x.Start)).Distinct().Count() != 1)
                return ServiceResult<List<AppointmentDto>>.BadRequest("En la experiencia compartida todas empiezan a la misma hora.");
            dto.Guest = null;
            var ordenados = pasos.OrderBy(x => x.GuestSlot).ThenBy(x => x.Start).ToList();
            return await ReservarAsync(businessId, byUserId, source, dto, ordenados, actualizarContacto, false, false, itinerario: true, acompanantes: acompanantes);
        }

        // Choque del cliente (no de la profesional): el front ofrece reservarlo a nombre de otra persona
        public const string MismaPersona = "MismaPersona";

        // Encima del almuerzo de la persona (panel, 2026-12-07): 409 con AlmuerzoCruzado; se agenda con OverBreak
        public const string CodigoAlmuerzo = "Almuerzo";

        // ¿El rango cae en el almuerzo que rige ese día para la persona? (el exprés no pasa por la jornada)
        private async Task<AlmuerzoCruzado?> AlmuerzoCruzadoAsync(Guid userId, Guid businessId, DateTime ini, DateTime fin)
        {
            if (await _availabilityService.AlmuerzoDelDiaAsync(userId, businessId, ini.Date) is not { } p) return null;
            var finDia = fin.Date > ini.Date ? TimeSpan.FromHours(24) : fin.TimeOfDay;
            if (!(ini.TimeOfDay < p.Fin && finDia > p.Inicio)) return null;
            var nombre = await _context.Users.Where(u => u.UserId == userId).Select(u => u.Name).FirstAsync();
            return AlmuerzoCruzado.De(nombre, ini.Date, p.Inicio, p.Fin, DateTime.Now);
        }

        private static string TextoSobreAlmuerzo(AlmuerzoCruzado a) =>
            $"Agendado encima del almuerzo de {a.UserName} ({Almuerzo.Hora12(a.BreakStart.TimeOfDay)} a {Almuerzo.Hora12(a.BreakEnd.TimeOfDay)}).";

        // Aviso a quien atiende (si no lo agendó él): en Inicio puede elegir otro rato para almorzar
        private async Task AvisarSobreAlmuerzoAsync(Guid businessId, IEnumerable<Appointment> turnos, string? cliente, Guid? byUserId)
        {
            foreach (var a in turnos.Where(a => a.UserId != byUserId))
                await _notify.NotifyAsync(businessId, new[] { a.UserId }, NotificationTypes.BreakOverlap,
                    "Te agendaron una cita en tu almuerzo",
                    $"{cliente ?? "Un cliente"} · {a.DateTimeStart:h:mm tt}. Si quieres, elige otro rato para almorzar en Inicio.",
                    "inicio", a.AppointmentId, byUserId);
        }

        private static ServiceResult<T> Error<T, U>(ServiceResult<U> r) => new()
        {
            Error = r.Error, ErrorType = r.ErrorType, Code = r.Code, Amount = r.Amount, RetryAfterSeconds = r.RetryAfterSeconds, Detail = r.Detail
        };

        // Un servicio de la reserva: quién lo hace y a qué hora (null = cuando termina el anterior; el primero, dto.Start)
        // GuestSlot: de quién es en una experiencia compartida (0 = titular; 1..n = acompanantes[slot-1])
        public sealed record PasoReserva(Guid ServiceId, Guid UserId, DateTime? Start, int GuestSlot = 0);

        // Reserva de uno o varios servicios seguidos (pasos en orden; dto.ServiceId y dto.UserId se ignoran).
        // itinerario: cada paso trae su hora y deben quedar seguidos (Experiencia completa)
        private async Task<ServiceResult<List<AppointmentDto>>> ReservarAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<PasoReserva> pasos, bool actualizarContacto, bool expres, bool yaFinalizo, bool itinerario = false, List<GuestDto>? acompanantes = null)
        {
            var serviceIds = pasos.Select(x => x.ServiceId).ToList();
            var compartida = acompanantes is { Count: > 0 };
            // Para otra persona (un turno o seguidos): todos los tramos son de ese acompañante
            if (expres) dto.Guest = null;
            if (!compartida && Acompanantes.Validar(dto.Guest) is { } errorGuest) return ServiceResult<List<AppointmentDto>>.BadRequest(errorGuest);
            GuestDto? PersonaDe(PasoReserva p) => compartida ? (p.GuestSlot == 0 ? null : acompanantes![p.GuestSlot - 1]) : dto.Guest;
            if (itinerario) dto.Start = pasos[0].Start!.Value;
            if (expres && dto.Start.Date != FechaColombia.Hoy)
                return ServiceResult<List<AppointmentDto>>.BadRequest("El turno exprés es solo para hoy.");
            var business = await _context.Businesses.AsNoTracking().FirstOrDefaultAsync(b => b.BusinessId == businessId);
            if (business == null) return ServiceResult<List<AppointmentDto>>.NotFound("Negocio no encontrado.");
            if (business.PruebaVencida(FechaColombia.Hoy))
                return ServiceResult<List<AppointmentDto>>.BadRequest("Terminó la prueba gratis: mientras se registra el primer pago no se pueden agendar turnos nuevos. Los turnos que ya tienes siguen igual.");
            if (business.EstaPausada(DateTime.UtcNow))
                return ServiceResult<List<AppointmentDto>>.BadRequest("El servicio de la empresa está en pausa: por ahora no se pueden agendar turnos nuevos. Los turnos que ya tienes siguen igual.");

            // Un periodo cerrado no recibe turnos nuevos (luego no podrían finalizarse ni cobrarse)
            var bloqueoReserva = await _periodos.BloqueoAsync(businessId, dto.Start, "Esa fecha");
            if (bloqueoReserva != null) return ServiceResult<List<AppointmentDto>>.Conflict(bloqueoReserva);

            var encontrados = await _context.Services.AsNoTracking()
                .Where(s => serviceIds.Contains(s.ServiceId) && s.BusinessId == businessId).ToListAsync();
            var servicios = new List<Service>();
            foreach (var id in serviceIds)
            {
                var sv = encontrados.FirstOrDefault(s => s.ServiceId == id);
                if (sv == null) return ServiceResult<List<AppointmentDto>>.NotFound("El servicio no existe en esta empresa.");
                servicios.Add(sv);
            }
            var varios = servicios.Count > 1;

            var personas = pasos.Select(x => x.UserId).Distinct().ToList();
            var staffOk = await _context.Users.CountAsync(u => personas.Contains(u.UserId) && u.BusinessId == businessId && u.Active && u.IsWorker) == personas.Count;
            if (!staffOk) return ServiceResult<List<AppointmentDto>>.NotFound("El colaborador no existe, está inactivo o no atiende clientes.");

            // Cliente existente o nuevo (si el teléfono ya existe en la empresa, se reutiliza)
            // Segundos enteros: Appointments.CreatedAt es datetime sin fracciones en MySQL (tabla heredada)
            // y Clients.CreatedAt es datetime(6); así las dos guardan el mismo valor
            var ahora = DateTime.UtcNow;
            ahora = new DateTime(ahora.Ticks - ahora.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            var clientResult = await ResolveClientAsync(businessId, dto, actualizarContacto, ahora, expres);
            if (!clientResult.Success) return ServiceResult<List<AppointmentDto>>.BadRequest(clientResult.Error!);
            var clientId = clientResult.Data;

            // Duración ajustada al agendar (2026-11-28, solo panel y un servicio): el precio no cambia
            int? ajustada = null;
            if (dto.DurationMin is int pedida && source != "Web" && !expres && !varios && !itinerario && pedida != servicios[0].DurationMin)
            {
                if (MotivoDuracionInvalida(pedida, servicios[0].DurationMin) is { } motivo)
                    return ServiceResult<List<AppointmentDto>>.BadRequest(motivo);
                ajustada = pedida;
            }

            var ahoraLocal = DateTime.Now;
            if (yaFinalizo && (!expres || ahoraLocal < dto.Start.AddMinutes(servicios[0].DurationMin * 0.8)))
                return ServiceResult<List<AppointmentDto>>.BadRequest("Solo se registra como finalizado si ya pasó al menos el 80 % del tiempo del servicio.");

            // Tramos: cada servicio empieza cuando termina el anterior de la misma persona (o a la hora del paso, que
            // debe coincidir). En la compartida cada persona arranca su propia fila a la misma hora.
            var tramos = new List<(Service Servicio, DateTime Ini, DateTime Fin, Guid User)>();
            var finPorPersona = new Dictionary<int, DateTime>();
            for (var i = 0; i < servicios.Count; i++)
            {
                var sv = servicios[i];
                var slot = compartida ? pasos[i].GuestSlot : 0;
                var t = finPorPersona.TryGetValue(slot, out var finAnterior) ? finAnterior : dto.Start;
                if (pasos[i].Start is DateTime inicioPaso)
                {
                    if (finPorPersona.ContainsKey(slot) && inicioPaso != t) return ServiceResult<List<AppointmentDto>>.BadRequest("Los servicios deben quedar seguidos, uno tras otro.");
                    t = inicioPaso;
                }
                var dur = ajustada ?? sv.DurationMin;
                tramos.Add((sv, t, t.AddMinutes(dur), pasos[i].UserId));
                finPorPersona[slot] = t.AddMinutes(dur);
            }
            // Entre tramos del mismo bloque (aún sin guardar): una profesional no atiende a dos personas a la vez
            for (var i = 0; i < tramos.Count; i++)
                for (var j = i + 1; j < tramos.Count; j++)
                    if (tramos[i].User == tramos[j].User && tramos[i].Ini < tramos[j].Fin && tramos[j].Ini < tramos[i].Fin)
                        return ServiceResult<List<AppointmentDto>>.Conflict($"{tramos[j].Servicio.Name} {Rango(tramos[j].Ini, tramos[j].Fin)}: la misma profesional no puede atender a dos personas a la vez.");
            // En varios, el error dice qué tramo falló
            string Tramo((Service Servicio, DateTime Ini, DateTime Fin, Guid User) x, string msg) =>
                varios ? $"{x.Servicio.Name} {Rango(x.Ini, x.Fin)}: {msg}" : msg;

            // Desde la web no cuentan las horas extra de un día en que la empresa no atiende.
            // Entre los turnos del mismo cliente con la misma persona no se exige el margen (servicios seguidos).
            var fueraDeHorario = new List<bool>();
            // Encima del almuerzo de la persona (panel, con confirmación): por tramo, el almuerzo que pisa
            var sobreAlmuerzo = new List<AlmuerzoCruzado?>();
            foreach (var x in tramos)
            {
                var validacion = await _availabilityService.IsUserAvailable(x.User, x.Ini, x.Fin, x.Servicio.ServiceId, publico: source == "Web", expres: expres, clientId: clientId);
                // El exprés no mira la jornada: el almuerzo se revisa aparte
                if (validacion.Status && expres && await AlmuerzoCruzadoAsync(x.User, businessId, x.Ini, x.Fin) is { } almExpres)
                    validacion = new ResultadoService { Status = false, Mensaje = almExpres.Message, Reason = AvailabilityReason.OverlapsBreak, Data = almExpres };
                var outOfHours = false;
                AlmuerzoCruzado? almuerzo = null;
                if (!validacion.Status && validacion.Reason == AvailabilityReason.OverlapsBreak && validacion.Data is AlmuerzoCruzado alm)
                {
                    if (!dto.OverBreak) return ServiceResult<List<AppointmentDto>>.Conflict(Tramo(x, alm.Message), CodigoAlmuerzo, alm);
                    almuerzo = alm;
                }
                else if (!validacion.Status)
                {
                    if (validacion.Reason == AvailabilityReason.OutOfSchedule && business.AllowOutOfHoursBooking && !varios)
                        outOfHours = true;
                    else if (validacion.Reason == AvailabilityReason.OverlapsAppointment)
                        return ServiceResult<List<AppointmentDto>>.Conflict(Tramo(x, await ChoqueColaboradorAsync(x.User, x.Ini, x.Fin, null)));
                    else
                        return ServiceResult<List<AppointmentDto>>.BadRequest(Tramo(x, validacion.Mensaje));
                }
                fueraDeHorario.Add(outOfHours);
                sobreAlmuerzo.Add(almuerzo);
            }

            // 🔒 Sección crítica: el chequeo de solapamiento y el INSERT van en la misma transacción
            // con SELECT ... FOR UPDATE, para que dos reservas simultáneas no tomen el mismo hueco.
            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var b = await _bloqueo.EntrarAsync(businessId, (dto.Start, "Esa fecha")))
                if (b.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<List<AppointmentDto>>.Conflict(b.Error!); }

            var canal = source == "Web" ? PromotionChannels.Web : PromotionChannels.Panel;
            var creados = new List<Appointment>();
            Guid? paquete = varios ? Guid.NewGuid() : null;
            for (var k = 0; k < tramos.Count; k++)
            {
                var (service, start, end, userTramo) = tramos[k];
                var outOfHours = fueraDeHorario[k];
                // Los tramos anteriores de este mismo bloque aún no están guardados: LockConflictsAsync no los ve
                // (van seguidos, no se cruzan con este)
                var persona = PersonaDe(pasos[k]);
                var choque = await ChoqueAsync(userTramo, clientId, persona?.Name, service.ServiceId, start, end, null);
                if (choque.Mensaje != null)
                {
                    await tx.RollbackAsync();
                    return choque.DelCliente
                        ? ServiceResult<List<AppointmentDto>>.Conflict(Tramo(tramos[k], choque.Mensaje), MismaPersona, 0)
                        : ServiceResult<List<AppointmentDto>>.Conflict(Tramo(tramos[k], choque.Mensaje));
                }

                // Horas Valle: el descuento lo calcula siempre el servidor (no se confía en el del cliente).
                // Un servicio a cotizar (REGLAS §5.4) va al precio base, sin Horas Valle ni promociones.
                var valle = outOfHours || service.QuoteOnly ? null : await _valley.QuoteAsync(businessId, start, (int)(end - start).TotalMinutes);

                // Promociones (P2): con código o automáticas del canal, ya con el bloqueo de la empresa tomado.
                // Una por turno (REGLAS §12.1): en servicios seguidos se intenta en cada uno.
                var promo = service.QuoteOnly
                    ? new PromocionesService.Resolucion(new List<MotorDescuentos.Promocion>(), null, null)
                    : await _promos.ResolverAsync(new PromocionesService.Contexto(businessId, clientId, service.ServiceId,
                        service.CategoryId, service.Price, canal, start, dto.PromoCode));
                if (promo.Error != null)
                {
                    // En varios, un código que no aplica a uno de los servicios no frena los demás
                    if (!varios || string.IsNullOrWhiteSpace(dto.PromoCode))
                    {
                        await tx.RollbackAsync();
                        return ServiceResult<List<AppointmentDto>>.BadRequest(Tramo(tramos[k], promo.Error));
                    }
                    promo = await _promos.ResolverAsync(new PromocionesService.Contexto(businessId, clientId, service.ServiceId,
                        service.CategoryId, service.Price, canal, start, null));
                    if (promo.Error != null)
                    {
                        await tx.RollbackAsync();
                        return ServiceResult<List<AppointmentDto>>.BadRequest(Tramo(tramos[k], promo.Error));
                    }
                }
                var precio = MotorDescuentos.Calcular(service.Price, valle?.Pct, promo.Candidatas);

                var appointment = new Appointment
                {
                    AppointmentId = Guid.NewGuid(),
                    BusinessId = businessId,
                    ClientId = clientId,
                    UserId = userTramo,
                    serviceId = service.ServiceId,
                    DateTimeStart = start,
                    DateTimeEnd = end,
                    // Agendado más corto que el servicio: el fin del servicio queda como agendado (se puede volver con
                    // «Ajustar duración», igual que un turno acortado después)
                    ScheduledEnd = ajustada < service.DurationMin ? start.AddMinutes(service.DurationMin) : null,
                    Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                    Source = source,
                    BundleId = paquete,
                    BundleKind = !varios ? null : compartida ? BundleKinds.Compartida : itinerario ? BundleKinds.Experiencia : BundleKinds.Seguidos,
                    BundleIndex = varios ? k + 1 : null,
                    GuestName = persona?.Name,
                    GuestRelation = persona?.Relation,
                    GuestPhone = persona?.Phone,
                    GuestSlot = compartida ? pasos[k].GuestSlot : null,
                    CreatedByUserId = byUserId,
                    IsQuoted = service.QuoteOnly,
                    QuoteBasePrice = service.QuoteOnly ? service.Price : null,
                    Status = yaFinalizo ? AppointmentStatus.Completed : expres ? AppointmentStatus.Confirmed : outOfHours ? AppointmentStatus.PendingOutOfHours : AppointmentStatus.Pending,
                    // Igual que Client.CreatedAt si el cliente se creó aquí (ContactoCliente lo usa)
                    CreatedAt = ahora
                };
                _context.Appointments.Add(appointment);
                creados.Add(appointment);
                DescuentosTurno.AplicarNuevo(_context, appointment, precio, byUserId);
                AddHistory(appointment.AppointmentId, "Created", null, yaFinalizo ? AppointmentStatus.Confirmed : appointment.Status, byUserId,
                    expres ? "Turno exprés (cliente sin reserva)."
                    : outOfHours ? "Fuera del horario del colaborador: requiere aprobación."
                    : compartida ? $"Experiencia compartida ({(persona == null ? "titular" : Acompanantes.Texto(persona.Name, persona.Relation))}, {acompanantes!.Count + 1} personas): {string.Join(" + ", servicios.Select(x => x.Name))}."
                    : varios ? $"{(itinerario ? "Experiencia completa" : "Servicios seguidos")} ({k + 1} de {tramos.Count}): {string.Join(" + ", servicios.Select(x => x.Name))}.{(persona == null ? "" : $" Para {Acompanantes.Texto(persona.Name, persona.Relation)}.")}"
                    : persona != null ? $"Para {Acompanantes.Texto(persona.Name, persona.Relation)}."
                    : null);
                if (sobreAlmuerzo[k] is { } almK)
                    AddHistory(appointment.AppointmentId, "OverBreak", appointment.Status, appointment.Status, byUserId, TextoSobreAlmuerzo(almK));
                if (ajustada is int minAjustados)
                    AddHistory(appointment.AppointmentId, "DurationAdjusted", appointment.Status, appointment.Status, byUserId,
                        $"Agendado con duración ajustada: {TextoMinutos(minAjustados)} (el servicio dura {TextoMinutos(service.DurationMin)}).");
                if (yaFinalizo)
                {
                    // Se prestó antes de registrarlo: inicio en su hora y fin real (sin pasar de ahora)
                    appointment.StartedAt = start;
                    appointment.CompletedAt = end < ahoraLocal ? end : ahoraLocal;
                    AddHistory(appointment.AppointmentId, "Status", AppointmentStatus.Confirmed, AppointmentStatus.InProgress, byUserId, null);
                    AddHistory(appointment.AppointmentId, "Status", AppointmentStatus.InProgress, AppointmentStatus.Completed, byUserId,
                        "Registrado como ya finalizado (turno exprés).");
                }
                if (precio.PromocionAplicada is Guid promoId)
                {
                    // Cupo atómico: si otra reserva tomó el último, esta no entra con la promoción
                    if (!await _promos.TomarCupoAsync(promoId))
                    {
                        await tx.RollbackAsync();
                        return ServiceResult<List<AppointmentDto>>.BadRequest("La promoción se acaba de agotar. Reserva sin el código o elige otra.");
                    }
                    var monto = MontoPromocion(precio);
                    _promos.RegistrarUso(businessId, promoId, appointment.AppointmentId, clientId, monto, canal, byUserId);
                    AddHistory(appointment.AppointmentId, "PromotionApplied", appointment.Status, appointment.Status, byUserId,
                        $"{await NombrePromocionAsync(promoId)} · descuento {monto.ToString("C0", EsCo)}");
                }
            }

            var primero = creados[0];
            var clienteNombre = await _context.Clients.Where(c => c.ClientId == clientId).Select(c => c.Name).FirstOrDefaultAsync();
            var cuando = $"{primero.DateTimeStart:dddd d 'de' MMMM, h:mm tt}";
            var enlace = $"turnos?fecha={primero.DateTimeStart:yyyy-MM-dd}";
            var nombres = string.Join(" + ", servicios.Select(x => x.Name));
            // Para quién: «Ana (Mamá), de Laura» o la compartida con cuántas personas
            if (compartida) clienteNombre = $"{clienteNombre} y {acompanantes!.Count} {(acompanantes.Count == 1 ? "persona más" : "personas más")} (experiencia compartida)";
            else if (dto.Guest != null) clienteNombre = $"{Acompanantes.Texto(dto.Guest.Name, dto.Guest.Relation)}, de {clienteNombre}";
            if (compartida) nombres = string.Join(" + ", servicios.Select(x => x.Name).Distinct());
            if (source == "Web")
                await _notify.NotifyAsync(businessId, (await _notify.OwnersAsync(businessId)).Concat(personas),
                    NotificationTypes.WebBooking, $"Nueva reserva en línea: {clienteNombre}", $"{nombres} · {cuando}", enlace, primero.AppointmentId, byUserId);
            else if (!expres)
                // Agendado desde el panel por otra persona: el profesional se entera (el cliente recibe la confirmación)
                await _notify.NotifyAsync(businessId, personas, NotificationTypes.NewAppointment,
                    $"Nuevo turno: {clienteNombre}", $"{nombres} · {cuando}", enlace, primero.AppointmentId, byUserId);
            await AvisarSobreAlmuerzoAsync(businessId, creados.Where((_, k) => sobreAlmuerzo[k] != null), clienteNombre, byUserId);
            if (fueraDeHorario[0])
                await _notify.NotifyAsync(businessId, (await _notify.WithPermissionAsync(businessId, PermissionCodes.FlexibilityApprove)).Concat(personas),
                    NotificationTypes.OutOfHours, "Turno fuera de horario por aprobar", $"{clienteNombre} · {nombres} · {cuando}", enlace, primero.AppointmentId, byUserId);

            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("{N} turno(s) reservado(s) ({Source}) para {UserId} desde las {Start}.", creados.Count, source, string.Join(",", personas), dto.Start);
            // La reserva web la confirma PublicService, después de completar el correo del cliente
            if (source != "Web" && !expres)
            {
                if (varios) await _correos.EnviarVariosAsync(creados.Select(a => a.AppointmentId).ToList());
                else await _correos.EnviarAsync(primero.AppointmentId, TipoCorreoCita.Confirmacion);
            }
            var lista = new List<AppointmentDto>();
            foreach (var a in creados) lista.Add((await GetDetailAsync(businessId, a.AppointmentId))!);
            return ServiceResult<List<AppointmentDto>>.Ok(lista);
        }

        // Ajustar el tiempo al agendar: de 5 en 5 min, entre 5 min y el doble de lo que dura el servicio
        public static string? MotivoDuracionInvalida(int minutos, int duracionServicio)
        {
            if (minutos < 5 || minutos % 5 != 0) return "La duración va de 5 en 5 minutos.";
            if (minutos > duracionServicio * 2) return $"La duración no puede pasar del doble del servicio ({TextoMinutos(duracionServicio * 2)}).";
            return null;
        }

        // 90 → "1 h 30 min"; 120 → "2 h"; 45 → "45 min"
        public static string TextoMinutos(int min) =>
            min < 60 ? $"{min} min" : min % 60 == 0 ? $"{min / 60} h" : $"{min / 60} h {min % 60} min";

        // Contrato anterior: se respeta el inicio y se recalcula el fin con el servicio
        public Task<ServiceResult<AppointmentDto>> CreateAppointmentAsync(AppointmentCreateDto dto, Guid byUserId) =>
            BookAsync(dto.BusinessId, byUserId, "Mostrador", new AppointmentBookDto
            {
                ClientId = dto.ClientId,
                UserId = dto.UserId,
                ServiceId = dto.serviceId,
                Start = dto.DateTimeStart
            }, actualizarContacto: false);

        // ---------------------------------------------------------------- Reprogramar / ceder

        public async Task<ServiceResult<AppointmentDto>> RescheduleAsync(Guid businessId, Guid id, Guid byUserId, AppointmentRescheduleDto dto)
        {
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            if (AppointmentStatus.IsClosed(a.Status) || a.Status == AppointmentStatus.InProgress)
                return ServiceResult<AppointmentDto>.BadRequest("Este turno ya no se puede reprogramar.");
            var bloqueoR = await _periodos.BloqueoAsync(businessId, a.DateTimeStart)
                           ?? await _periodos.BloqueoAsync(businessId, dto.Start, "La nueva fecha");
            if (bloqueoR != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoR);

            var newUserId = dto.UserId ?? a.UserId;
            if (newUserId != a.UserId)
            {
                var ok = await _context.Users.AnyAsync(u => u.UserId == newUserId && u.BusinessId == businessId && u.Active && u.IsWorker);
                if (!ok) return ServiceResult<AppointmentDto>.NotFound("El colaborador no existe, está inactivo o no atiende clientes.");
            }

            var duration = a.DateTimeEnd - a.DateTimeStart;
            var start = dto.Start;
            var end = start + duration;

            var business = await _context.Businesses.AsNoTracking().FirstAsync(b => b.BusinessId == businessId);
            // Guid.Empty = lo reprograma el cliente desde la web: solo horas dentro del horario
            var porCliente = byUserId == Guid.Empty;
            // Desde el panel, los turnos del mismo cliente con esa persona no exigen el margen (igual que la disponibilidad)
            var validacion = await _availabilityService.IsUserAvailable(newUserId, start, end, a.serviceId, id, publico: porCliente,
                clientId: porCliente ? null : a.ClientId);
            var outOfHours = false;
            // Panel (2026-11-28): un choque con turnos del mismo cliente se resuelve corriéndolos; con otro cliente, se dice cuál
            var corriendo = false;
            if (!validacion.Status && validacion.Reason == AvailabilityReason.OverlapsAppointment && !porCliente)
            {
                var previo = await PlanReprogramarAsync(businessId, a, newUserId, start, end, tracked: false);
                if (!previo.Plan.Ok) return ServiceResult<AppointmentDto>.Conflict(previo.Bloqueo!.Reason, "HoraBloqueada", 0);
                if (previo.Plan.Corridos.Count > 0)
                {
                    if (!dto.ShiftSameClient)
                        return ServiceResult<AppointmentDto>.Conflict(
                            $"Se pisa con {previo.Plan.Corridos.Count} turno(s) del mismo cliente. Elige correrlos para reprogramar a esa hora.", "CorrerTurnos", 0);
                    // El choque es solo con los que se corren (el plan mira todos los turnos de esa persona ese día). El choque es la
                    // última revisión de IsUserAvailable: lo demás (horario, ausencias, pasado) ya pasó.
                    corriendo = true;
                    validacion = new ResultadoService { Status = true, Mensaje = "Disponible corriendo los turnos del mismo cliente.", Reason = AvailabilityReason.Available };
                }
            }
            // Encima del almuerzo de la persona (panel, 2026-12-07): solo con confirmación
            AlmuerzoCruzado? sobreAlmuerzo = null;
            if (!validacion.Status && validacion.Reason == AvailabilityReason.OverlapsBreak && validacion.Data is AlmuerzoCruzado alm && !porCliente)
            {
                if (!dto.OverBreak) return ServiceResult<AppointmentDto>.Conflict(alm.Message, CodigoAlmuerzo, alm);
                sobreAlmuerzo = alm;
                validacion = new ResultadoService { Status = true, Mensaje = alm.Message, Reason = AvailabilityReason.Available };
            }
            if (!validacion.Status)
            {
                if (validacion.Reason == AvailabilityReason.OutOfSchedule && business.AllowOutOfHoursBooking && !porCliente)
                    outOfHours = true;
                else if (validacion.Reason == AvailabilityReason.OverlapsAppointment)
                    return ServiceResult<AppointmentDto>.Conflict(porCliente
                        ? "El colaborador ya tiene un turno en ese horario."
                        : await ChoqueColaboradorAsync(newUserId, start, end, id));
                else if (porCliente)
                    return ServiceResult<AppointmentDto>.BadRequest("Esa hora no está disponible. Elige otra.");
                else
                    return ServiceResult<AppointmentDto>.BadRequest(validacion.Mensaje);
            }

            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var b = await _bloqueo.EntrarAsync(businessId, (a.DateTimeStart, "Ese turno"), (start, "La nueva fecha")))
                if (b.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<AppointmentDto>.Conflict(b.Error!); }

            // Corriendo los del mismo cliente: bajo bloqueo se toman los turnos de esa persona ese día y se recalcula el plan
            var corridos = new List<(Appointment T, CorrimientoTurnos.Corrido C)>();
            if (corriendo)
            {
                var dia = start.Date;
                await _context.Appointments.FromSqlInterpolated($@"
                    SELECT * FROM Appointments WHERE UserId = {newUserId} AND DateTimeStart < {dia.AddDays(1)} AND DateTimeEnd > {dia} FOR UPDATE")
                    .IgnoreQueryFilters().ToListAsync();
                var fresco = await PlanReprogramarAsync(businessId, a, newUserId, start, end, tracked: true);
                if (!fresco.Plan.Ok)
                {
                    await tx.RollbackAsync();
                    return ServiceResult<AppointmentDto>.Conflict(fresco.Bloqueo!.Reason, "HoraBloqueada", 0);
                }
                corridos = fresco.Plan.Corridos.Select(c => (fresco.DelDia.First(x => x.AppointmentId == c.Id), c)).ToList();
            }
            var excluir = corridos.Select(x => x.T.AppointmentId).Append(id).ToList();
            var conflict = await LockConflictsAsync(newUserId, a.ClientId, a.serviceId, start, end, id, excluir: excluir, persona: a.GuestName);
            foreach (var (t, c) in corridos)
                conflict ??= await LockConflictsAsync(newUserId, t.ClientId, t.serviceId, c.Ini, c.Fin, t.AppointmentId, excluir: excluir, persona: t.GuestName);
            if (conflict != null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict(conflict);
            }

            var oldStart = a.DateTimeStart;
            var oldUser = a.UserId;
            var oldStatus = a.Status;
            // Duración ajustada: el fin agendado viaja con el turno (si luego se vuelve a alargar, revalida el hueco)
            if (a.ScheduledEnd.HasValue) a.ScheduledEnd = a.ScheduledEnd.Value + (start - oldStart);
            a.DateTimeStart = start;
            a.DateTimeEnd = end;
            a.UserId = newUserId;
            a.UpdatedAt = DateTime.UtcNow;
            ReiniciarRecordatorios(a);

            // Precio en la nueva hora: con ValleyOnReschedule se recotiza con Horas Valle;
            // si no, se cobra el precio de lista (el descuento valle es solo para reservas nuevas)
            var lista = a.ListPrice ?? a.Price;
            if (lista.HasValue)
            {
                var pct = business.ValleyOnReschedule && !outOfHours && !a.IsQuoted
                    ? (await _valley.QuoteAsync(businessId, start, (int)duration.TotalMinutes))?.Pct
                    : null;
                // La promoción del turno se conserva al reprogramar (decisión 3); solo se pierde si Horas Valle da más
                var promoTurno = await _promos.DelTurnoAsync(id);
                var calculo = MotorDescuentos.Calcular(lista.Value, pct,
                    promoTurno == null ? null : new[] { _promos.AlMotor(promoTurno, conPrecioMinimo: false) });
                await DescuentosTurno.RecalcularAsync(_context, a, calculo, byUserId, "Reprogramado", DiscountOrigins.Valley, DiscountOrigins.Promotion);
                await PromocionTrasRecalcularAsync(a, promoTurno, calculo, byUserId, "Al reprogramar, Horas Valle dio un descuento mayor");
            }
            // Un turno movido vuelve a quedar por confirmar con el cliente
            a.Status = outOfHours ? AppointmentStatus.PendingOutOfHours : AppointmentStatus.Pending;

            var cambio = newUserId != oldUser ? "Reassigned" : "Rescheduled";
            var nota = $"Antes: {oldStart:dd/MM/yyyy HH:mm}" + (string.IsNullOrWhiteSpace(dto.Note) ? "" : $" · {dto.Note.Trim()}")
                + (corridos.Count > 0 ? $" · Se corrieron {corridos.Count} turno(s) del mismo cliente" : "");
            AddHistory(id, cambio, oldStatus, a.Status, byUserId, nota);
            if (sobreAlmuerzo != null)
                AddHistory(id, "OverBreak", a.Status, a.Status, byUserId, TextoSobreAlmuerzo(sobreAlmuerzo));

            // Los turnos del mismo cliente que estorbaban se corren detrás, seguidos (precio y promoción no cambian)
            foreach (var (t, c) in corridos)
            {
                var antes = t.DateTimeStart;
                var estadoAntes = t.Status;
                if (t.ScheduledEnd.HasValue) t.ScheduledEnd = t.ScheduledEnd.Value + (c.Ini - antes);
                t.DateTimeStart = c.Ini;
                t.DateTimeEnd = c.Fin;
                t.UpdatedAt = DateTime.UtcNow;
                ReiniciarRecordatorios(t);
                if (t.Status != AppointmentStatus.PendingOutOfHours) t.Status = AppointmentStatus.Pending;
                t.NeedsContact = true;
                t.ContactReason = "Se corrió la hora (se reprogramó su turno anterior): avísale al cliente.";
                t.ContactedAt = null;
                AddHistory(t.AppointmentId, "Rescheduled", estadoAntes, t.Status, byUserId,
                    $"Corrido {c.Minutos} min por la reprogramación de su turno anterior · Antes: {antes:dd/MM/yyyy HH:mm}");
                var info = await _context.Appointments.Where(x => x.AppointmentId == t.AppointmentId)
                    .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
                await _notify.NotifyAsync(businessId, new[] { newUserId }, NotificationTypes.AppointmentMoved,
                    $"Se corrió la hora de tu turno: {info.Cliente}", $"{info.Servicio} · ahora {c.Ini:h:mm tt} (antes {antes:h:mm tt}) por la reprogramación de su turno anterior",
                    $"turnos?fecha={c.Ini:yyyy-MM-dd}", t.AppointmentId, byUserId);
            }

            if (porCliente)
            {
                // Lo movió el cliente: no hay a quién avisar, pero el negocio debe enterarse
                a.NeedsContact = false;
                var info = await _context.Appointments.Where(x => x.AppointmentId == id)
                    .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
                await _notify.NotifyAsync(businessId, (await _notify.OwnersAsync(businessId)).Append(newUserId), NotificationTypes.ClientRescheduled,
                    $"{info.Cliente} reprogramó su turno", $"{info.Servicio} · ahora {start:dddd d 'de' MMMM, h:mm tt} (antes {oldStart:dddd d, h:mm tt})",
                    $"turnos?fecha={start:yyyy-MM-dd}", id);
            }
            else
            {
                // El cliente tiene que enterarse del cambio
                a.NeedsContact = true;
                a.ContactReason = newUserId != oldUser ? "Ahora lo atiende otra persona: avísale al cliente." : "Cambió la hora: confírmala con el cliente.";
                a.ContactedAt = null;
            }

            if (newUserId != oldUser)
            {
                var info = await _context.Appointments.Where(x => x.AppointmentId == id)
                    .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
                await _notify.NotifyAsync(businessId, new[] { newUserId }, NotificationTypes.Reassigned,
                    $"Te asignaron un turno: {info.Cliente}", $"{info.Servicio} · {start:dddd d 'de' MMMM, h:mm tt}",
                    $"turnos?fecha={start:yyyy-MM-dd}", id, byUserId);
                await _notify.NotifyAsync(businessId, new[] { oldUser }, NotificationTypes.AppointmentMoved,
                    $"Un turno tuyo pasó a otra persona: {info.Cliente}", $"{info.Servicio} · era el {oldStart:dddd d 'de' MMMM, h:mm tt}",
                    $"turnos?fecha={oldStart:yyyy-MM-dd}", id, byUserId);
            }
            else if (!porCliente)
            {
                // Lo movió el equipo: el profesional se entera del cambio de hora (el cliente recibe el correo)
                var info = await _context.Appointments.Where(x => x.AppointmentId == id)
                    .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
                await _notify.NotifyAsync(businessId, new[] { newUserId }, NotificationTypes.AppointmentMoved,
                    $"Cambió la hora de tu turno: {info.Cliente}", $"{info.Servicio} · ahora {start:dddd d 'de' MMMM, h:mm tt} (antes {oldStart:dddd d, h:mm tt})",
                    $"turnos?fecha={start:yyyy-MM-dd}", id, byUserId);
            }

            if (sobreAlmuerzo != null)
                await AvisarSobreAlmuerzoAsync(businessId, new[] { a },
                    await _context.Appointments.Where(x => x.AppointmentId == id).Select(x => x.Client.Name).FirstAsync(), byUserId);

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Turno {Id} {Accion} por {By}.", id, cambio, byUserId);
            await _correos.EnviarAsync(id, TipoCorreoCita.Reprogramacion,
                $"Antes era el {oldStart.ToString("dddd d 'de' MMMM 'a las' h:mm tt", new System.Globalization.CultureInfo("es-CO"))}.");
            foreach (var (t, c) in corridos)
                await _correos.EnviarAsync(t.AppointmentId, TipoCorreoCita.Reprogramacion,
                    $"Antes era a las {c.IniAntes.ToString("h:mm tt", new System.Globalization.CultureInfo("es-CO"))}: se corrió porque cambió la hora de tu turno anterior.");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // ---------------------------------------------------------------- Reprogramar corriendo los del mismo cliente (2026-11-28)

        private sealed record PlanReprogramar(CorrimientoTurnos.Plan Plan, List<Appointment> DelDia, HoraBloqueadaDto? Bloqueo);

        // Plan de reprogramar el turno a esa hora con esa persona: qué turnos del mismo cliente se corren o qué lo impide
        private async Task<PlanReprogramar> PlanReprogramarAsync(Guid businessId, Appointment a, Guid userId, DateTime start, DateTime end, bool tracked)
        {
            var dia = start.Date;
            var q = _context.Appointments.Where(x => x.BusinessId == businessId && x.UserId == userId && x.AppointmentId != a.AppointmentId
                && !AppointmentFreeStatus.All.Contains(x.Status) && x.DateTimeStart < dia.AddDays(1) && x.DateTimeEnd > dia);
            var delDia = tracked ? await q.ToListAsync() : await q.AsNoTracking().ToListAsync();
            var margen = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId).Select(b => b.BufferMinutes).FirstAsync();
            var jornada = await _availabilityService.JornadaAsync(userId, businessId, dia);
            var plan = CorrimientoTurnos.Planear(start, end, a.ClientId, margen,
                delDia.Select(x => new CorrimientoTurnos.Turno(x.AppointmentId, x.DateTimeStart, x.DateTimeEnd, x.ClientId, CorrimientoTurnos.Movible(x.Status))),
                (i, f) => CorrimientoTurnos.Cabe(jornada, i, f));
            HoraBloqueadaDto? bloqueo = null;
            if (!plan.Ok)
            {
                var persona = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.Name).FirstAsync();
                var nombres = await _availabilityService.NombresTurnosAsync(delDia.Select(x => x.AppointmentId).ToList());
                bloqueo = AvailabilityService.Bloqueo(plan, start, dia, jornada, margen, persona, nombres);
            }
            return new PlanReprogramar(plan, delDia, bloqueo);
        }

        // POST appointments/{id}/reschedule/preview: lo que pasaría al reprogramar a esa hora (sin guardar)
        public async Task<ServiceResult<ReschedulePreviewDto>> PreviewRescheduleAsync(Guid businessId, Guid id, ReschedulePreviewRequestDto dto)
        {
            var a = await _context.Appointments.AsNoTracking().FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<ReschedulePreviewDto>.NotFound("Turno no encontrado.");
            if (AppointmentStatus.IsClosed(a.Status) || a.Status == AppointmentStatus.InProgress)
                return ServiceResult<ReschedulePreviewDto>.BadRequest("Este turno ya no se puede reprogramar.");
            var userId = dto.UserId ?? a.UserId;
            var end = dto.Start + (a.DateTimeEnd - a.DateTimeStart);
            var p = await PlanReprogramarAsync(businessId, a, userId, dto.Start, end, tracked: false);
            var r = new ReschedulePreviewDto { Start = dto.Start, End = end, Blocked = p.Bloqueo };
            if (p.Plan.Ok && p.Plan.Corridos.Count > 0)
            {
                var ids = p.Plan.Corridos.Select(c => c.Id).ToList();
                var info = await _context.Appointments.AsNoTracking().Where(x => ids.Contains(x.AppointmentId))
                    .Select(x => new { x.AppointmentId, Cliente = x.Client.Name, Servicio = x.Service.Name, x.Client.Email }).ToDictionaryAsync(x => x.AppointmentId);
                r.Shift = p.Plan.Corridos.Select(c => new ChangeServiceTurnoDto
                {
                    AppointmentId = c.Id, ClientName = info[c.Id].Cliente, ServiceName = info[c.Id].Servicio,
                    OldStart = c.IniAntes, OldEnd = c.FinAntes, NewStart = c.Ini, NewEnd = c.Fin, HasEmail = !string.IsNullOrWhiteSpace(info[c.Id].Email)
                }).ToList();
            }
            return ServiceResult<ReschedulePreviewDto>.Ok(r);
        }

        // ---------------------------------------------------------------- Cambiar solo el profesional

        // Pasa en el local: el cliente llega, su profesional no está y lo atiende otro. Se cambia quién atiende
        // con la misma hora, el mismo estado y el mismo precio. Si el turno es de hoy, se valida como el exprés
        // (admite una hora que ya pasó y fuera de la jornada; las ausencias y los choques sí cuentan).
        private static bool AdmiteCambioProfesional(string status) =>
            status is AppointmentStatus.Pending or AppointmentStatus.Confirmed
                or AppointmentStatus.PendingOutOfHours or AppointmentStatus.InProgress;

        private const string MotivoChoque = "Tiene otro turno a esa hora.";

        // null = puede tomarlo; si no, el motivo. excludeOtro: el turno con que se intercambia (se va de su agenda).
        private async Task<string?> MotivoNoPuedeTomarAsync(Appointment a, Guid userId, Guid? excludeOtro = null)
        {
            var esHoy = a.DateTimeStart.Date == FechaColombia.Hoy;
            var v = await _availabilityService.IsUserAvailable(userId, a.DateTimeStart, a.DateTimeEnd, a.serviceId,
                a.AppointmentId, expres: esHoy, clientId: a.ClientId, excludeAppointmentId2: excludeOtro);
            if (v.Status) return null;
            return v.Reason switch
            {
                AvailabilityReason.OverlapsAppointment => MotivoChoque,
                AvailabilityReason.TimeOff => "Tiene una ausencia a esa hora.",
                AvailabilityReason.ServiceNotProvided => "No presta este servicio.",
                AvailabilityReason.OutOfSchedule => "No trabaja a esa hora.",
                AvailabilityReason.InPast => "Ese horario ya pasó.",
                _ => v.Mensaje
            };
        }

        public async Task<ServiceResult<List<ProfessionalOptionDto>>> ProfessionalOptionsAsync(Guid businessId, Guid id)
        {
            var a = await _context.Appointments.AsNoTracking().FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<List<ProfessionalOptionDto>>.NotFound("Turno no encontrado.");
            if (!AdmiteCambioProfesional(a.Status))
                return ServiceResult<List<ProfessionalOptionDto>>.BadRequest("A este turno ya no se le puede cambiar el profesional.");

            var personas = await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == businessId && u.Active && u.IsWorker && u.UserId != a.UserId
                    && _context.UserServices.Any(us => us.UserId == u.UserId && us.ServiceId == a.serviceId))
                .OrderBy(u => u.Name)
                .Select(u => new { u.UserId, u.Name, u.PhotoUrl })
                .ToListAsync();

            var lista = new List<ProfessionalOptionDto>();
            foreach (var p in personas)
            {
                var motivo = await MotivoNoPuedeTomarAsync(a, p.UserId);
                lista.Add(new ProfessionalOptionDto { UserId = p.UserId, Name = p.Name, PhotoUrl = p.PhotoUrl, Available = motivo == null, Reason = motivo });
            }
            return ServiceResult<List<ProfessionalOptionDto>>.Ok(lista.OrderByDescending(x => x.Available).ThenBy(x => x.Name).ToList());
        }

        public async Task<ServiceResult<AppointmentDto>> ChangeProfessionalAsync(Guid businessId, Guid id, Guid byUserId, ChangeProfessionalDto dto)
        {
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            if (!AdmiteCambioProfesional(a.Status))
                return ServiceResult<AppointmentDto>.BadRequest("A este turno ya no se le puede cambiar el profesional.");
            if (dto.UserId == a.UserId)
                return ServiceResult<AppointmentDto>.BadRequest("El turno ya está con esa persona.");
            var destino = await _context.Users.AsNoTracking()
                .Where(u => u.UserId == dto.UserId && u.BusinessId == businessId && u.Active && u.IsWorker)
                .Select(u => new { u.Name }).FirstOrDefaultAsync();
            if (destino == null) return ServiceResult<AppointmentDto>.NotFound("El colaborador no existe, está inactivo o no atiende clientes.");
            if (!await _context.UserServices.AnyAsync(us => us.UserId == dto.UserId && us.ServiceId == a.serviceId))
                return ServiceResult<AppointmentDto>.BadRequest($"{destino.Name} no presta este servicio.");

            var bloqueoP = await _periodos.BloqueoAsync(businessId, a.DateTimeStart);
            if (bloqueoP != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoP);

            var motivo = await MotivoNoPuedeTomarAsync(a, dto.UserId);
            if (motivo == MotivoChoque)
                return ServiceResult<AppointmentDto>.Conflict(await ChoqueColaboradorAsync(dto.UserId, a.DateTimeStart, a.DateTimeEnd, id));
            if (motivo != null)
                return ServiceResult<AppointmentDto>.BadRequest($"{destino.Name}: {motivo} Para otra hora usa Reprogramar.");

            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var b = await _bloqueo.EntrarAsync(businessId, (a.DateTimeStart, "Ese turno")))
                if (b.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<AppointmentDto>.Conflict(b.Error!); }
            var conflict = await LockConflictsAsync(dto.UserId, a.ClientId, a.serviceId, a.DateTimeStart, a.DateTimeEnd, id, persona: a.GuestName);
            if (conflict != null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict(conflict);
            }

            var anterior = await _context.Users.AsNoTracking().Where(u => u.UserId == a.UserId).Select(u => u.Name).FirstOrDefaultAsync();
            a.UserId = dto.UserId;
            a.UpdatedAt = DateTime.UtcNow;

            var nota = $"Cambio de profesional: antes {anterior ?? "otra persona"}" + (string.IsNullOrWhiteSpace(dto.Note) ? "" : $" · {dto.Note.Trim()}");
            AddHistory(id, "Reassigned", a.Status, a.Status, byUserId, nota);

            // De hoy: el cliente está en el local, no hay a quién avisar. De otro día: debe enterarse.
            var esHoy = a.DateTimeStart.Date == FechaColombia.Hoy;
            if (!esHoy)
            {
                a.NeedsContact = true;
                a.ContactReason = "Ahora lo atiende otra persona: avísale al cliente.";
                a.ContactedAt = null;
            }

            var info = await _context.Appointments.Where(x => x.AppointmentId == id)
                .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
            await _notify.NotifyAsync(businessId, new[] { dto.UserId }, NotificationTypes.Reassigned,
                $"Te asignaron un turno: {info.Cliente}", $"{info.Servicio} · {a.DateTimeStart:dddd d 'de' MMMM, h:mm tt}",
                $"turnos?fecha={a.DateTimeStart:yyyy-MM-dd}", id, byUserId);

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Turno {Id}: cambio de profesional por {By}.", id, byUserId);
            if (!esHoy)
                await _correos.EnviarAsync(id, TipoCorreoCita.Reprogramacion, $"Ahora te atiende {destino.Name}, a la misma hora.");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // ---------------------------------------------------------------- Intercambiar dos turnos (2026-11-28)

        // ¿Puede cada persona tomar el turno de la otra? null = sí; si no, el motivo (con el nombre de quien no puede)
        private async Task<(string? Motivo, bool Choque)> MotivoIntercambioAsync(Appointment a, Appointment b,
            IReadOnlyDictionary<Guid, string> nombres)
        {
            string N(Guid id) => nombres.TryGetValue(id, out var n) ? n : "La otra persona";
            if (!await _context.UserServices.AnyAsync(us => us.UserId == b.UserId && us.ServiceId == a.serviceId))
                return ($"{N(b.UserId)} no presta {await NombreServicioAsync(a.serviceId)}.", false);
            if (!await _context.UserServices.AnyAsync(us => us.UserId == a.UserId && us.ServiceId == b.serviceId))
                return ($"{N(a.UserId)} no presta {await NombreServicioAsync(b.serviceId)}.", false);
            var m1 = await MotivoNoPuedeTomarAsync(a, b.UserId, b.AppointmentId);
            if (m1 != null) return ($"{N(b.UserId)}: {m1}", m1 == MotivoChoque);
            var m2 = await MotivoNoPuedeTomarAsync(b, a.UserId, a.AppointmentId);
            if (m2 != null) return ($"{N(a.UserId)}: {m2}", m2 == MotivoChoque);
            return (null, false);
        }

        private Task<string> NombreServicioAsync(Guid serviceId) =>
            _context.Services.AsNoTracking().Where(s => s.ServiceId == serviceId).Select(s => s.Name).FirstOrDefaultAsync()!;

        // Turnos de otras personas que se cruzan con este (empiezan a la misma hora o se pisan) y si se pueden intercambiar
        public async Task<ServiceResult<List<SwapOptionDto>>> SwapOptionsAsync(Guid businessId, Guid id)
        {
            var a = await _context.Appointments.AsNoTracking().FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<List<SwapOptionDto>>.NotFound("Turno no encontrado.");
            if (!IntercambioTurnos.Admite(a.Status)) return ServiceResult<List<SwapOptionDto>>.BadRequest(IntercambioTurnos.NoAdmite);

            var otros = await _context.Appointments.AsNoTracking()
                .Where(x => x.BusinessId == businessId && x.AppointmentId != id && x.UserId != a.UserId
                    && (x.Status == AppointmentStatus.Pending || x.Status == AppointmentStatus.Confirmed || x.Status == AppointmentStatus.PendingOutOfHours)
                    && (x.DateTimeStart == a.DateTimeStart || (x.DateTimeStart < a.DateTimeEnd && a.DateTimeStart < x.DateTimeEnd)))
                .OrderBy(x => x.DateTimeStart)
                .ToListAsync();
            var personas = otros.Select(x => x.UserId).Append(a.UserId).Distinct().ToList();
            var usuarios = await _context.Users.AsNoTracking().Where(u => personas.Contains(u.UserId))
                .Select(u => new { u.UserId, u.Name, u.PhotoUrl, u.Active, u.IsWorker }).ToListAsync();
            var nombres = usuarios.ToDictionary(u => u.UserId, u => u.Name);
            var ids = otros.Select(x => x.AppointmentId).ToList();
            var info = await _context.Appointments.AsNoTracking().Where(x => ids.Contains(x.AppointmentId))
                .Select(x => new { x.AppointmentId, Cliente = x.Client.Name, Servicio = x.Service.Name }).ToDictionaryAsync(x => x.AppointmentId);

            var lista = new List<SwapOptionDto>();
            foreach (var b in otros)
            {
                var u = usuarios.FirstOrDefault(x => x.UserId == b.UserId);
                if (u == null || !u.Active || !u.IsWorker) continue;
                var (motivo, _) = await MotivoIntercambioAsync(a, b, nombres);
                lista.Add(new SwapOptionDto
                {
                    AppointmentId = b.AppointmentId, UserId = b.UserId, UserName = u.Name, PhotoUrl = u.PhotoUrl,
                    ClientName = info.TryGetValue(b.AppointmentId, out var i) ? i.Cliente : "", ServiceName = i?.Servicio ?? "",
                    Start = b.DateTimeStart, End = b.DateTimeEnd, Status = b.Status, Available = motivo == null, Reason = motivo
                });
            }
            return ServiceResult<List<SwapOptionDto>>.Ok(lista.OrderByDescending(x => x.Available).ThenBy(x => x.Start).ThenBy(x => x.UserName).ToList());
        }

        // Cada turno pasa a la otra persona con su misma hora, servicio, estado y precio. Todo o nada.
        public async Task<ServiceResult<AppointmentDto>> SwapAsync(Guid businessId, Guid id, Guid byUserId, SwapAppointmentsDto dto)
        {
            if (dto.OtherAppointmentId == id) return ServiceResult<AppointmentDto>.BadRequest("Elige otro turno para intercambiar.");
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            var b = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == dto.OtherAppointmentId && x.BusinessId == businessId);
            if (a == null || b == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            if (!IntercambioTurnos.Admite(a.Status) || !IntercambioTurnos.Admite(b.Status))
                return ServiceResult<AppointmentDto>.BadRequest(IntercambioTurnos.NoAdmite);
            if (a.UserId == b.UserId) return ServiceResult<AppointmentDto>.BadRequest("Los dos turnos son de la misma persona.");
            if (!IntercambioTurnos.SeCruzan(a.DateTimeStart, a.DateTimeEnd, b.DateTimeStart, b.DateTimeEnd))
                return ServiceResult<AppointmentDto>.BadRequest(IntercambioTurnos.NoSeCruzan);

            var personas = new[] { a.UserId, b.UserId };
            var usuarios = await _context.Users.AsNoTracking().Where(u => personas.Contains(u.UserId) && u.BusinessId == businessId)
                .Select(u => new { u.UserId, u.Name, u.Active, u.IsWorker }).ToListAsync();
            if (usuarios.Count != 2 || usuarios.Any(u => !u.Active || !u.IsWorker))
                return ServiceResult<AppointmentDto>.BadRequest("Las dos personas deben estar activas y atender clientes.");
            var nombres = usuarios.ToDictionary(u => u.UserId, u => u.Name);

            var bloqueoP = await _periodos.BloqueoAsync(businessId, a.DateTimeStart) ?? await _periodos.BloqueoAsync(businessId, b.DateTimeStart);
            if (bloqueoP != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoP);

            var (motivo, choque) = await MotivoIntercambioAsync(a, b, nombres);
            if (motivo != null)
                return choque ? ServiceResult<AppointmentDto>.Conflict(motivo) : ServiceResult<AppointmentDto>.BadRequest(motivo);

            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var bl = await _bloqueo.EntrarAsync(businessId, (a.DateTimeStart, "Ese turno"), (b.DateTimeStart, "El otro turno")))
                if (bl.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<AppointmentDto>.Conflict(bl.Error!); }
            // Bajo bloqueo: cada persona en el horario del otro turno, sin contar los dos turnos que se intercambian
            var conflict = await LockConflictsAsync(b.UserId, a.ClientId, a.serviceId, a.DateTimeStart, a.DateTimeEnd, a.AppointmentId, b.AppointmentId, persona: a.GuestName)
                ?? await LockConflictsAsync(a.UserId, b.ClientId, b.serviceId, b.DateTimeStart, b.DateTimeEnd, b.AppointmentId, a.AppointmentId, persona: b.GuestName);
            if (conflict != null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict(conflict);
            }
            // Releer bajo bloqueo: otro pudo moverlos o iniciarlos entre tanto
            await _context.Entry(a).ReloadAsync();
            await _context.Entry(b).ReloadAsync();
            if (!IntercambioTurnos.Admite(a.Status) || !IntercambioTurnos.Admite(b.Status) || a.UserId != personas[0] || b.UserId != personas[1])
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict("Uno de los turnos cambió mientras tanto. Vuelve a abrirlo.");
            }

            var info = await _context.Appointments.AsNoTracking().Where(x => x.AppointmentId == a.AppointmentId || x.AppointmentId == b.AppointmentId)
                .Select(x => new { x.AppointmentId, Cliente = x.Client.Name, Servicio = x.Service.Name }).ToDictionaryAsync(x => x.AppointmentId);
            var nota = string.IsNullOrWhiteSpace(dto.Note) ? "" : $" · {dto.Note.Trim()}";
            var ahora = DateTime.UtcNow;
            var cambios = new[] { (T: a, Otro: b), (T: b, Otro: a) };
            var antes = cambios.ToDictionary(c => c.T.AppointmentId, c => c.T.UserId);
            foreach (var (t, otro) in cambios)
            {
                var anterior = antes[t.AppointmentId];
                t.UserId = antes[otro.AppointmentId];
                t.UpdatedAt = ahora;
                AddHistory(t.AppointmentId, "Swapped", t.Status, t.Status, byUserId,
                    $"Intercambio con el turno de {info[otro.AppointmentId].Cliente} ({info[otro.AppointmentId].Servicio}): antes lo atendía {nombres[anterior]}, ahora {nombres[t.UserId]}{nota}");
                if (t.DateTimeStart.Date != FechaColombia.Hoy)
                {
                    t.NeedsContact = true;
                    t.ContactReason = "Ahora lo atiende otra persona (intercambio): avísale al cliente.";
                    t.ContactedAt = null;
                }
                await _notify.NotifyAsync(businessId, new[] { t.UserId }, NotificationTypes.Reassigned,
                    $"Te asignaron un turno (intercambio): {info[t.AppointmentId].Cliente}",
                    $"{info[t.AppointmentId].Servicio} · {t.DateTimeStart:dddd d 'de' MMMM, h:mm tt}",
                    $"turnos?fecha={t.DateTimeStart:yyyy-MM-dd}", t.AppointmentId, byUserId);
            }

            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Turnos {A} y {B} intercambiados por {By}.", a.AppointmentId, b.AppointmentId, byUserId);
            foreach (var (t, _) in cambios)
                if (t.DateTimeStart.Date != FechaColombia.Hoy)
                    await _correos.EnviarAsync(t.AppointmentId, TipoCorreoCita.Reprogramacion, $"Ahora te atiende {nombres[t.UserId]}, a la misma hora.");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // ---------------------------------------------------------------- Ajustar la duración

        // La profesional valoró a la clienta y sabe cuánto tarda: el turno ocupa solo eso y el resto queda libre en la
        // agenda y en la web. El fin agendado queda en ScheduledEnd (como "Terminó antes"); se puede volver a subir
        // hasta él si nadie tomó el hueco. Precio, estado y servicio no cambian.
        public async Task<ServiceResult<AppointmentDto>> AdjustDurationAsync(Guid businessId, Guid id, Guid byUserId, AppointmentDurationDto dto)
        {
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            if (a.Status is not (AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.InProgress))
                return ServiceResult<AppointmentDto>.BadRequest("A este turno ya no se le puede ajustar la duración.");
            if (dto.Minutes % 5 != 0)
                return ServiceResult<AppointmentDto>.BadRequest("La duración va de 5 en 5 minutos.");

            var finOriginal = a.ScheduledEnd ?? a.DateTimeEnd;
            var original = (int)(finOriginal - a.DateTimeStart).TotalMinutes;
            var actual = (int)(a.DateTimeEnd - a.DateTimeStart).TotalMinutes;
            if (dto.Minutes > original)
                return ServiceResult<AppointmentDto>.BadRequest($"Solo se puede acortar: lo agendado es {Duracion(original)}. Para más tiempo usa Cambiar servicio o Reprogramar.");
            if (dto.Minutes == actual)
                return ServiceResult<AppointmentDto>.BadRequest($"El turno ya dura {Duracion(actual)}.");

            var bloqueoP = await _periodos.BloqueoAsync(businessId, a.DateTimeStart);
            if (bloqueoP != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoP);

            var nuevoFin = a.DateTimeStart.AddMinutes(dto.Minutes);
            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var b = await _bloqueo.EntrarAsync(businessId, (a.DateTimeStart, "Ese turno")))
                if (b.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<AppointmentDto>.Conflict(b.Error!); }
            // Alargar (volver hacia lo agendado) solo si nadie tomó el hueco que se había liberado
            if (nuevoFin > a.DateTimeEnd)
            {
                var conflict = await LockConflictsAsync(a.UserId, a.ClientId, a.serviceId, a.DateTimeEnd, nuevoFin, id, persona: a.GuestName);
                if (conflict != null)
                {
                    await tx.RollbackAsync();
                    return ServiceResult<AppointmentDto>.Conflict($"{conflict} No se puede volver a alargar.");
                }
            }

            a.DateTimeEnd = nuevoFin;
            a.ScheduledEnd = dto.Minutes == original ? null : finOriginal;
            a.UpdatedAt = DateTime.UtcNow;

            var nota = dto.Minutes == original
                ? $"Duración devuelta a lo agendado ({Duracion(original)})"
                : $"Duración ajustada a {Duracion(dto.Minutes)} (agendado {Duracion(original)}): libre desde las {nuevoFin.ToString("h:mm tt", EsCo)}";
            if (!string.IsNullOrWhiteSpace(dto.Note)) nota += $" · {dto.Note.Trim()}";
            AddHistory(id, "DurationAdjusted", a.Status, a.Status, byUserId, nota);

            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            _logger.LogInformation("Turno {Id}: duración ajustada a {Min} min por {By}.", id, dto.Minutes, byUserId);
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        private static string Duracion(int min) =>
            min < 60 ? $"{min} min" : min % 60 == 0 ? $"{min / 60} h" : $"{min / 60} h {min % 60}";

        // ---------------------------------------------------------------- Cambiar servicio

        private static readonly System.Globalization.CultureInfo EsCo = new("es-CO");

        private sealed record PlanCambio(Appointment Turno, Service Servicio, ChangeServicePreviewDto Vista, List<(Appointment Turno, DateTime Ini, DateTime Fin)> Corridos);

        // Calcula el cambio sin guardar: nuevo fin, precios, choques y el plan para correr los siguientes
        private async Task<ServiceResult<PlanCambio>> PlanCambioServicioAsync(Guid businessId, Guid id, Guid serviceId)
        {
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<PlanCambio>.NotFound("Turno no encontrado.");
            // Un finalizado se corrige (2026-11-24): sin mover la hora; los demás cerrados no cambian
            var correccion = a.Status == AppointmentStatus.Completed;
            if (AppointmentStatus.IsClosed(a.Status) && !correccion)
                return ServiceResult<PlanCambio>.BadRequest("Este turno ya está cerrado: no se puede cambiar el servicio.");

            var service = await _context.Services.AsNoTracking().FirstOrDefaultAsync(s => s.ServiceId == serviceId && s.BusinessId == businessId);
            if (service == null) return ServiceResult<PlanCambio>.NotFound("El servicio no existe en esta empresa.");
            if (!service.Active) return ServiceResult<PlanCambio>.BadRequest("Ese servicio está desactivado.");
            if (service.ServiceId == a.serviceId) return ServiceResult<PlanCambio>.BadRequest("El turno ya tiene ese servicio.");
            if (!await _context.UserServices.AnyAsync(us => us.UserId == a.UserId && us.ServiceId == serviceId))
                return ServiceResult<PlanCambio>.BadRequest("Quien atiende este turno no presta ese servicio.");

            var margen = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.BufferMinutes).FirstAsync();
            var start = a.DateTimeStart;
            // En un finalizado la hora ya pasó: el fin queda como está y no se pisa ni se corre a nadie
            var newEnd = correccion ? a.DateTimeEnd : start.AddMinutes(service.DurationMin);

            // Los siguientes turnos del mismo colaborador ese día (los que pueden pisarse)
            var finDia = start.Date.AddDays(1);
            var siguientes = correccion ? new List<Appointment>() : await _context.Appointments
                .Include(x => x.Client).Include(x => x.Service)
                .Where(x => x.UserId == a.UserId && x.AppointmentId != id && x.BusinessId == businessId
                    && !AppointmentFreeStatus.All.Contains(x.Status)
                    && x.DateTimeStart >= start && x.DateTimeStart < finDia)
                .OrderBy(x => x.DateTimeStart)
                .ToListAsync();

            ChangeServiceTurnoDto Fila(Appointment t, DateTime ini, DateTime fin, bool fuera) => new()
            {
                AppointmentId = t.AppointmentId,
                ClientName = t.Client.Name ?? "",
                ServiceName = t.Service.Name,
                OldStart = t.DateTimeStart,
                OldEnd = t.DateTimeEnd,
                NewStart = ini,
                NewEnd = fin,
                OutOfSchedule = fuera,
                HasEmail = !string.IsNullOrWhiteSpace(t.Client.Email)
            };

            var vista = new ChangeServicePreviewDto
            {
                ServiceId = service.ServiceId,
                ServiceName = service.Name,
                Start = start,
                NewEnd = newEnd,
                DurationMin = service.DurationMin,
                OldDurationMin = (int)(a.DateTimeEnd - a.DateTimeStart).TotalMinutes,
                ListPrice = service.Price,
                OldPrice = a.Price,
                EndsOutOfSchedule = !correccion && !await _availabilityService.FitsScheduleAsync(a.UserId, businessId, start, newEnd),
                IsCorrection = correccion,
                ChargeStatus = a.ChargeStatus
            };
            if (correccion)
            {
                vista.ExtrasTotal = await AdicionalesVigentesAsync(id);
                vista.OldTotal = a.Price.HasValue ? a.Price.Value + vista.ExtrasTotal : null;
                vista.Payments = await CobrosParaCorreccionAsync(businessId, id);
                vista.Paid = vista.Payments.Sum(p => p.Amount + p.Adjustments);
            }

            foreach (var t in siguientes.Where(t => t.DateTimeStart < newEnd.AddMinutes(margen)))
                vista.Conflicts.Add(Fila(t, t.DateTimeStart, t.DateTimeEnd, false));

            // Correr en cascada: cada turno empieza cuando termina el anterior (más el margen).
            // Uno en curso o cerrado no se mueve: ahí se corta.
            var corridos = new List<(Appointment, DateTime, DateTime)>();
            var cursor = newEnd.AddMinutes(margen);
            foreach (var t in siguientes)
            {
                if (t.DateTimeStart >= cursor) break;
                if (t.Status == AppointmentStatus.InProgress || AppointmentStatus.IsClosed(t.Status)) break;
                var ini = cursor;
                var fin = ini + (t.DateTimeEnd - t.DateTimeStart);
                var fuera = !await _availabilityService.FitsScheduleAsync(a.UserId, businessId, ini, fin);
                corridos.Add((t, ini, fin));
                vista.Shift.Add(Fila(t, ini, fin, fuera));
                cursor = fin.AddMinutes(margen);
            }
            if (vista.Shift.Count > 0)
                vista.ShiftMinutes = (int)(vista.Shift[0].NewStart - vista.Shift[0].OldStart).TotalMinutes;

            // Horas Valle a esa hora: el colaborador elige si la cobra
            if (a.Status != AppointmentStatus.PendingOutOfHours && !service.QuoteOnly)
            {
                var pct = (await _valley.QuoteAsync(businessId, start, service.DurationMin))?.Pct;
                if (pct is > 0)
                {
                    vista.ValleyPct = pct;
                    vista.ValleyPrice = MotorDescuentos.Calcular(service.Price, pct).Neto;
                }
            }

            // Promoción del turno: si sigue con el nuevo servicio y el precio con ella (sin y con Horas Valle)
            var promoTurno = await _promos.DelTurnoAsync(a.AppointmentId);
            if (promoTurno != null)
            {
                vista.PromotionName = promoTurno.Name;
                var sigue = !service.QuoteOnly && PromocionesService.EnAlcance(promoTurno, service.ServiceId, service.CategoryId);
                var sin = sigue ? MotorDescuentos.Calcular(service.Price, null, new[] { _promos.AlMotor(promoTurno) }) : null;
                vista.PromotionKept = sin?.PromocionAplicada != null;
                if (vista.PromotionKept)
                {
                    vista.PromotionPrice = sin!.Neto;
                    if (vista.ValleyPct.HasValue)
                    {
                        var con = MotorDescuentos.Calcular(service.Price, vista.ValleyPct, new[] { _promos.AlMotor(promoTurno) });
                        vista.PromotionValleyPrice = con.Neto;
                        vista.PromotionLosesToValley = con.PromocionAplicada == null;
                    }
                }
            }

            return ServiceResult<PlanCambio>.Ok(new PlanCambio(a, service, vista, corridos));
        }

        public async Task<ServiceResult<ChangeServicePreviewDto>> PreviewChangeServiceAsync(Guid businessId, Guid id, Guid serviceId)
        {
            var plan = await PlanCambioServicioAsync(businessId, id, serviceId);
            return plan.Success
                ? ServiceResult<ChangeServicePreviewDto>.Ok(plan.Data!.Vista)
                : Reenviar<PlanCambio, ChangeServicePreviewDto>(plan);
        }

        public async Task<ServiceResult<AppointmentDto>> ChangeServiceAsync(Guid businessId, Guid id, Guid byUserId, AppointmentChangeServiceDto dto)
        {
            if (dto.Overlap is not (null or "Overlap" or "Shift"))
                return ServiceResult<AppointmentDto>.BadRequest("Opción de solape no válida.");
            if (dto.Notify is not (null or "Email" or "WhatsApp"))
                return ServiceResult<AppointmentDto>.BadRequest("Canal de aviso no válido.");

            var ref0 = await _context.Appointments.AsNoTracking()
                .Where(x => x.AppointmentId == id && x.BusinessId == businessId)
                .Select(x => new { x.UserId, x.DateTimeStart, x.Status }).FirstOrDefaultAsync();
            if (ref0 == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            // Corrección de un finalizado (2026-11-24): comentario obligatorio y segunda confirmación explícita
            var correccion = ref0.Status == AppointmentStatus.Completed;
            var comentario = dto.Note?.Trim();
            if (correccion)
            {
                if (string.IsNullOrEmpty(comentario) || comentario.Length < MinComentarioCorreccion)
                    return ServiceResult<AppointmentDto>.BadRequest($"Explica por qué se corrige el servicio (al menos {MinComentarioCorreccion} caracteres): queda en la bitácora.");
                if (!dto.ConfirmCorrection)
                    return ServiceResult<AppointmentDto>.BadRequest("Confirma la corrección del servicio de un turno finalizado.");
            }
            var bloqueoS = await _periodos.BloqueoAsync(businessId, ref0.DateTimeStart);
            if (bloqueoS != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoS);

            // 🔒 Bloquea los turnos del colaborador ese día y recalcula el plan con datos frescos
            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var b = await _bloqueo.EntrarAsync(businessId, (ref0.DateTimeStart, "Ese turno")))
                if (b.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<AppointmentDto>.Conflict(b.Error!); }
            var diaIni = ref0.DateTimeStart.Date;
            var diaFin = diaIni.AddDays(1);
            await _context.Appointments.FromSqlInterpolated($@"
                SELECT * FROM Appointments
                WHERE UserId = {ref0.UserId} AND DateTimeStart < {diaFin} AND DateTimeEnd > {diaIni}
                FOR UPDATE").IgnoreQueryFilters().AsNoTracking().ToListAsync();

            var planR = await PlanCambioServicioAsync(businessId, id, dto.ServiceId);
            if (!planR.Success)
            {
                await tx.RollbackAsync();
                return Reenviar<PlanCambio, AppointmentDto>(planR);
            }
            var (a, service, vista, corridos) = planR.Data!;
            if (correccion != (a.Status == AppointmentStatus.Completed))
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict("El turno cambió de estado mientras tanto: vuelve a abrirlo.");
            }
            if (correccion && a.ChargeStatus == ChargeStatuses.Courtesy)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict("El turno es una cortesía: quítala primero y luego corrige el servicio.");
            }

            // P5: un regalo promocional ya usado es un descuento fijo sobre este servicio; se anula antes de cambiarlo
            if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == id && d.VoidedAt == null && d.Origin == DiscountOrigins.GiftPromo))
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict("El turno tiene un regalo promocional aplicado: anula ese uso antes de cambiar el servicio.");
            }
            // §5.5: el cobro menor al valor es sobre este servicio; el motor no lo recalcula
            if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == id && d.VoidedAt == null && d.Origin == DiscountOrigins.Manual))
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict("El turno tiene un cobro menor al valor: quítalo en el cobro antes de cambiar el servicio.");
            }

            if (vista.Conflicts.Count > 0 && dto.Overlap == null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict($"El nuevo servicio se pisa con {vista.Conflicts.Count} turno(s). Elige si dejarlos solapados o correrlos.");
            }

            // Turno principal: servicio, fin y precio
            var antes = await _context.Services.Where(s => s.ServiceId == a.serviceId).Select(s => s.Name).FirstOrDefaultAsync();
            var servicioAntes = a.serviceId;
            var precioAntes = a.Price;
            var listaAntes = a.ListPrice;
            var notaAntes = $"Antes: {antes} · {vista.OldDurationMin} min" + (a.Price.HasValue ? $" · {a.Price.Value.ToString("C0", EsCo)}" : "");
            a.serviceId = service.ServiceId;
            a.DateTimeEnd = vista.NewEnd;
            var conValle = dto.ApplyValley && vista.ValleyPct.HasValue;
            // La promoción sigue si el nuevo servicio está en su alcance (y llega a su precio mínimo)
            var promoTurno = await _promos.DelTurnoAsync(id);
            var sigue = promoTurno != null && !service.QuoteOnly && PromocionesService.EnAlcance(promoTurno, service.ServiceId, service.CategoryId);
            // A cotizar (§5.4): el turno toma la marca y el precio base del servicio nuevo
            a.IsQuoted = service.QuoteOnly;
            a.QuoteBasePrice = service.QuoteOnly ? service.Price : null;
            if (service.QuoteOnly) conValle = false;
            var calculo = MotorDescuentos.Calcular(service.Price, conValle ? vista.ValleyPct : null,
                sigue ? new[] { _promos.AlMotor(promoTurno!) } : null);
            await DescuentosTurno.RecalcularAsync(_context, a, calculo, byUserId, correccion ? "Corrección de servicio (turno finalizado)" : "Cambio de servicio",
                DiscountOrigins.Valley, DiscountOrigins.Promotion);
            await PromocionTrasRecalcularAsync(a, promoTurno, calculo, byUserId,
                sigue ? "Con el nuevo servicio la promoción no aplica o Horas Valle da más" : "El nuevo servicio no está en la promoción");
            a.UpdatedAt = DateTime.UtcNow;

            // Lo ya cobrado (con sus ajustes de ingreso) no puede quedar por encima del nuevo total (servicio + adicionales)
            var cobrado = await CobradoConAjustesAsync(id);
            var adicionales = await AdicionalesVigentesAsync(id);
            var nuevoTotal = (a.Price ?? 0) + adicionales;
            if (cobrado > nuevoTotal)
            {
                await tx.RollbackAsync();
                var sobra = cobrado - nuevoTotal;
                var msg = $"Ya se cobraron {cobrado.ToString("C0", EsCo)} y con el nuevo servicio el total sería {nuevoTotal.ToString("C0", EsCo)}: sobran {sobra.ToString("C0", EsCo)}. "
                    + "Anula el cobro que sobra (si su caja sigue abierta) o registra un ajuste de ingreso (si su caja ya cerró) y vuelve a intentarlo.";
                return correccion ? ServiceResult<AppointmentDto>.Conflict(msg, CobroExcede, sobra) : ServiceResult<AppointmentDto>.Conflict(msg);
            }

            var solape = vista.Conflicts.Count == 0 ? ""
                : dto.Overlap == "Shift" ? $" · Se corrieron {corridos.Count} turno(s)"
                : $" · Quedó solapado con {vista.Conflicts.Count} turno(s)";
            if (correccion)
            {
                var totalAntes = (precioAntes ?? 0) + adicionales;
                var saldo = nuevoTotal - cobrado;
                var resumen = $"Servicio corregido (turno finalizado): {antes} → {service.Name} · "
                    + $"precio {(precioAntes.HasValue ? precioAntes.Value.ToString("C0", EsCo) : "sin precio")} → {(a.Price ?? 0).ToString("C0", EsCo)} · "
                    + $"total {totalAntes.ToString("C0", EsCo)} → {nuevoTotal.ToString("C0", EsCo)} · cobrado {cobrado.ToString("C0", EsCo)}"
                    + (saldo > 0 ? $" · queda por cobrar {saldo.ToString("C0", EsCo)}" : "")
                    + (a.ChargeStatus is ChargeStatuses.Pending or ChargeStatuses.Unpaid ? $" · sigue como {(a.ChargeStatus == ChargeStatuses.Pending ? "pendiente de pago" : "no pagó")}" : "");
                AddHistory(id, "ServiceCorrected", a.Status, a.Status, byUserId, $"{resumen} · Motivo: {comentario}");
                // Bitácora contable: cambia la producción del día del servicio (y lo que queda por cobrar)
                _audit.Registrar(businessId, byUserId, AuditEntities.Appointment, id, AuditActions.Correct, nuevoTotal - totalAntes,
                    new { Service = antes, ServiceId = servicioAntes, ListPrice = listaAntes, Price = precioAntes, Extras = adicionales, Total = totalAntes, Paid = cobrado, ServiceDate = a.DateTimeStart },
                    new { Service = service.Name, ServiceId = service.ServiceId, a.ListPrice, a.Price, Extras = adicionales, Total = nuevoTotal, Paid = cobrado, Balance = saldo, ServiceDate = a.DateTimeStart },
                    comentario);
                // Si no lo hizo un dueño, los dueños se enteran
                var duenos = await _notify.OwnersAsync(businessId);
                if (!duenos.Contains(byUserId))
                {
                    var quien = await _context.Users.Where(u => u.UserId == byUserId).Select(u => u.Name).FirstOrDefaultAsync();
                    var cliente = await _context.Clients.Where(c => c.ClientId == a.ClientId).Select(c => c.Name).FirstOrDefaultAsync();
                    await _notify.NotifyAsync(businessId, duenos, NotificationTypes.ServiceCorrected,
                        $"{quien ?? "Alguien"} corrigió un servicio finalizado",
                        $"{cliente}: {antes} → {service.Name} · total {totalAntes.ToString("C0", EsCo)} → {nuevoTotal.ToString("C0", EsCo)}",
                        $"turnos?fecha={a.DateTimeStart:yyyy-MM-dd}", id, byUserId);
                }
                await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            }
            else
                AddHistory(id, "ServiceChanged", a.Status, a.Status, byUserId,
                    notaAntes + solape + (string.IsNullOrWhiteSpace(dto.Note) ? "" : $" · {dto.Note.Trim()}"));

            // Correr los siguientes
            var porCorreo = new List<(Guid Id, DateTime Antes)>();
            if (dto.Overlap == "Shift" && vista.Conflicts.Count > 0)
            {
                for (var i = 0; i < corridos.Count; i++)
                {
                    var (t, ini, fin) = corridos[i];
                    var fila = vista.Shift[i];
                    var oldStart = t.DateTimeStart;
                    var oldStatus = t.Status;
                    var minutos = (int)(ini - oldStart).TotalMinutes;
                    t.DateTimeStart = ini;
                    t.DateTimeEnd = fin;
                    t.UpdatedAt = DateTime.UtcNow;
                    ReiniciarRecordatorios(t);
                    if (t.Status != AppointmentStatus.PendingOutOfHours) t.Status = AppointmentStatus.Pending;
                    AddHistory(t.AppointmentId, "Rescheduled", oldStatus, t.Status, byUserId,
                        $"Corrido {minutos} min por cambio de servicio del turno anterior · Antes: {oldStart:dd/MM/yyyy HH:mm}");
                    await _notify.NotifyAsync(businessId, new[] { t.UserId }, NotificationTypes.AppointmentMoved,
                        "Se corrió la hora de tu turno", $"Ahora a las {ini:h:mm tt} (antes {oldStart:h:mm tt}) por un cambio de servicio del turno anterior",
                        $"turnos?fecha={ini:yyyy-MM-dd}", t.AppointmentId, byUserId);

                    if (dto.Notify == "Email" && fila.HasEmail)
                        porCorreo.Add((t.AppointmentId, oldStart));
                    else
                    {
                        t.NeedsContact = true;
                        t.ContactReason = "Se corrió la hora: avísale al cliente.";
                        t.ContactedAt = null;
                    }
                }
            }

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Turno {Id}: servicio cambiado a {Servicio} por {By} ({Solape}).", id, service.ServiceId, byUserId, dto.Overlap ?? "sin choque");
            foreach (var (cid, antesIni) in porCorreo)
                await _correos.EnviarAsync(cid, TipoCorreoCita.Reprogramacion,
                    $"Antes era el {antesIni.ToString("dddd d 'de' MMMM 'a las' h:mm tt", EsCo)}.");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        public const string CobroExcede = "CobroExcede";
        public const int MinComentarioCorreccion = 15;

        private async Task<decimal> AdicionalesVigentesAsync(Guid id) =>
            await _context.AppointmentExtras.Where(x => x.AppointmentId == id && x.VoidedAt == null)
                .SumAsync(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0;

        // Lo cobrado de un turno: cobros vigentes más sus ajustes de ingreso vigentes (T10; como la base "cobrado")
        private async Task<decimal> CobradoConAjustesAsync(Guid id)
        {
            var cobros = await _context.AppointmentPayments.Where(p => p.AppointmentId == id && p.VoidedAt == null)
                .Select(p => new { p.PaymentId, p.Amount }).ToListAsync();
            if (cobros.Count == 0) return 0;
            var ids = cobros.Select(c => c.PaymentId).ToList();
            var ajustes = await _context.FinancialAdjustments
                .Where(x => x.SourceType == AdjustmentSources.Payment && ids.Contains(x.SourceId) && x.VoidedAt == null)
                .SumAsync(x => (decimal?)x.Amount) ?? 0;
            return cobros.Sum(c => c.Amount) + ajustes;
        }

        // Cobros vigentes del turno para guiar la corrección: cuáles se anulan directo y cuáles van con un ajuste de ingreso
        private async Task<List<ChangeServicePaymentDto>> CobrosParaCorreccionAsync(Guid businessId, Guid id)
        {
            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.AppointmentId == id && p.VoidedAt == null)
                .OrderBy(p => p.CreatedAt).ToListAsync();
            if (cobros.Count == 0) return new();
            var ids = cobros.Select(c => c.PaymentId).ToList();
            var ajustes = await _context.FinancialAdjustments.AsNoTracking()
                .Where(x => x.SourceType == AdjustmentSources.Payment && ids.Contains(x.SourceId) && x.VoidedAt == null)
                .GroupBy(x => x.SourceId).Select(g => new { g.Key, Total = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.Key, x => x.Total);
            var sesiones = cobros.Select(c => c.CashSessionId ?? c.CountedInSessionId).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
            var cajas = await _context.CashSessions.AsNoTracking().Where(x => sesiones.Contains(x.CashSessionId))
                .ToDictionaryAsync(x => x.CashSessionId, x => new { x.Number, x.Status });
            var lista = new List<ChangeServicePaymentDto>();
            foreach (var c in cobros)
            {
                var sid = c.CashSessionId ?? c.CountedInSessionId;
                var caja = sid is Guid g && cajas.TryGetValue(g, out var x) ? x : null;
                var cerrada = caja?.Status == CashSessionStatus.Closed
                    || await _periodos.CierreEnAsync(businessId, c.PaidOn) != null;
                lista.Add(new ChangeServicePaymentDto
                {
                    PaymentId = c.PaymentId, Amount = c.Amount, Adjustments = ajustes.GetValueOrDefault(c.PaymentId),
                    Method = c.Method, PaidOn = c.PaidOn, Locked = cerrada,
                    SessionCode = caja == null ? null : $"CAJ-{caja.Number:0000}"
                });
            }
            return lista;
        }

        private static ServiceResult<TOut> Reenviar<TIn, TOut>(ServiceResult<TIn> r) => r.ErrorType switch
        {
            ServiceErrorType.NotFound => ServiceResult<TOut>.NotFound(r.Error!),
            ServiceErrorType.Conflict => ServiceResult<TOut>.Conflict(r.Error!),
            _ => ServiceResult<TOut>.BadRequest(r.Error!)
        };

        // ---------------------------------------------------------------- Estados

        public async Task<ServiceResult<AppointmentDto>> ChangeStatusAsync(Guid businessId, Guid id, Guid byUserId, AppointmentStatusDto dto)
        {
            // 🔒 Protocolo de bloqueo: completar o cancelar cambia la producción; no se cruza con un cierre del periodo
            await using var bloqueo = await _bloqueo.EntrarAsync(businessId);
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");

            var bloqueoE = await _bloqueo.PeriodoAsync(businessId, (a.DateTimeStart, "Ese turno"));
            if (bloqueoE != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoE);

            var to = dto.Status;
            var now = DateTime.Now;
            // Turno de un día anterior: no se puede iniciar otro día, así que «Lo atendí» lo registra como atendido de una vez
            var registraAtendido = CierreTardio.RegistraAtendido(a.Status, to, a.DateTimeStart, now);
            var atrasado = CierreTardio.EsAtrasado(a.DateTimeStart, now);
            if (!registraAtendido && !AppointmentStatus.CanMove(a.Status, to))
                return ServiceResult<AppointmentDto>.BadRequest($"No se puede pasar un turno de «{a.Status}» a «{to}».");

            if (to == AppointmentStatus.NoShow && now < a.DateTimeStart)
                return ServiceResult<AppointmentDto>.BadRequest("Solo puedes marcar «No asistió» cuando ya pasó la hora del turno.");
            if (to == AppointmentStatus.InProgress && a.DateTimeStart.Date != now.Date)
                return ServiceResult<AppointmentDto>.BadRequest("Solo puedes iniciar turnos del día de hoy.");
            if (to == AppointmentStatus.Cancelled && string.IsNullOrWhiteSpace(dto.Note))
                return ServiceResult<AppointmentDto>.BadRequest("Indica el motivo de la cancelación.");

            var from = a.Status;
            a.Status = to;
            a.UpdatedAt = DateTime.UtcNow;

            var porCliente = byUserId == Guid.Empty;
            // Un turno de otro día que se cancela al ponerse al día: el cliente no tiene nada que saber (ya pasó)
            if (to == AppointmentStatus.Cancelled && !porCliente && atrasado)
                a.NeedsContact = false;
            else if (to == AppointmentStatus.Cancelled && !porCliente)
            {
                a.NeedsContact = true;
                a.ContactReason = "Se canceló el turno: avísale al cliente.";
                a.ContactedAt = null;
            }
            else if (to is AppointmentStatus.Confirmed or AppointmentStatus.InProgress or AppointmentStatus.Completed or AppointmentStatus.NoShow
                     || (to == AppointmentStatus.Cancelled && porCliente))
            {
                // Ya hubo contacto (o el cliente mismo canceló): nada pendiente
                a.NeedsContact = false;
            }

            if (to == AppointmentStatus.Cancelled && porCliente)
            {
                var info = await _context.Appointments.Where(x => x.AppointmentId == id)
                    .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
                await _notify.NotifyAsync(businessId, (await _notify.OwnersAsync(businessId)).Append(a.UserId), NotificationTypes.ClientCancelled,
                    $"{info.Cliente} canceló su turno", $"{info.Servicio} · {a.DateTimeStart:dddd d 'de' MMMM, h:mm tt}. {dto.Note}",
                    $"turnos?fecha={a.DateTimeStart:yyyy-MM-dd}", id);
            }
            else if (to == AppointmentStatus.Cancelled)
            {
                // Lo canceló el equipo: el profesional se entera (el cliente recibe el correo)
                var info = await _context.Appointments.Where(x => x.AppointmentId == id)
                    .Select(x => new { Cliente = x.Client.Name, Servicio = x.Service.Name }).FirstAsync();
                await _notify.NotifyAsync(businessId, new[] { a.UserId }, NotificationTypes.AppointmentCancelled,
                    $"Se canceló tu turno: {info.Cliente}", $"{info.Servicio} · {a.DateTimeStart:dddd d 'de' MMMM, h:mm tt}. {dto.Note}",
                    $"turnos?fecha={a.DateTimeStart:yyyy-MM-dd}", id, byUserId);
            }
            if (to == AppointmentStatus.InProgress) a.StartedAt = now;
            if (to == AppointmentStatus.Completed && atrasado)
            {
                // Cerrado tarde: las horas agendadas (o desde que se inició), no "ahora", que daría una duración de días
                var (inicioReal, finReal) = CierreTardio.Horas(a.StartedAt, a.DateTimeStart, a.DateTimeEnd);
                a.StartedAt = inicioReal;
                a.CompletedAt = finReal;
            }
            else if (to == AppointmentStatus.Completed) a.CompletedAt = now;
            if (to == AppointmentStatus.Cancelled) a.CancelReason = dto.Note!.Trim();

            if (registraAtendido)
            {
                AddHistory(id, "Status", from, AppointmentStatus.InProgress, byUserId, null);
                AddHistory(id, "Status", AppointmentStatus.InProgress, to, byUserId,
                    string.IsNullOrWhiteSpace(dto.Note) ? CierreTardio.NotaAtendido : $"{CierreTardio.NotaAtendido} {dto.Note.Trim()}");
            }
            else
                AddHistory(id, "Status", from, to, byUserId, atrasado && to != AppointmentStatus.InProgress
                    ? (string.IsNullOrWhiteSpace(dto.Note) ? CierreTardio.NotaCerrado : $"{dto.Note.Trim()} ({CierreTardio.NotaCerrado})")
                    : dto.Note);

            // Cuenta como empezado si ya pasó su hora o si se inició antes (el cliente llegó temprano).
            // Terminó antes (o no asistió) y se pidió liberar el resto: el turno ocupa hasta el fin real, redondeado a los
            // próximos 5 min. Disponibilidad, agenda y estadísticas leen DateTimeEnd: el hueco queda libre en todas partes.
            if (dto.FreeRest == true && to is AppointmentStatus.Completed or AppointmentStatus.NoShow
                && a.DateTimeStart.Date == now.Date && (now > a.DateTimeStart || a.StartedAt != null) && now < a.DateTimeEnd)
            {
                var libreDesde = FinAnticipado(now, a.DateTimeStart);
                if (libreDesde < a.DateTimeEnd)
                {
                    // Si ya se había ajustado la duración, se conserva el fin agendado original
                    a.ScheduledEnd ??= a.DateTimeEnd;
                    var minutos = (int)(a.ScheduledEnd.Value - libreDesde).TotalMinutes;
                    a.DateTimeEnd = libreDesde;
                    AddHistory(id, "EndedEarly", to, to, byUserId,
                        $"Terminó {minutos} min antes: el horario quedó libre desde las {libreDesde.ToString("h:mm tt", EsCo)} (estaba hasta las {a.ScheduledEnd.Value.ToString("h:mm tt", EsCo)})");
                }
            }
            if (to == AppointmentStatus.Cancelled)
                foreach (var nombre in await _promos.LiberarAsync(id, byUserId, "Turno cancelado"))
                    AddHistory(id, "PromotionReleased", to, to, byUserId, $"{nombre} · el uso vuelve al cupo");
            await _context.SaveChangesAsync();
            await bloqueo.ConfirmarAsync();

            _logger.LogInformation("Turno {Id}: {From} → {To} por {By}.", id, from, to, byUserId);
            // Un turno de otro día cancelado al ponerse al día no le escribe al cliente: ya pasó
            if (to == AppointmentStatus.Cancelled && !(atrasado && !porCliente))
                await _correos.EnviarAsync(id, TipoCorreoCita.Cancelacion, porCliente ? null : $"Motivo: {dto.Note!.Trim()}");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // Desde cuándo queda libre la agenda al terminar antes: la hora redondeada hacia arriba a 5 min (margen para despedir
        // al cliente), nunca antes de 5 min después del inicio
        public static DateTime FinAnticipado(DateTime ahora, DateTime inicio)
        {
            var sinSegundos = new DateTime(ahora.Year, ahora.Month, ahora.Day, ahora.Hour, ahora.Minute, 0);
            var resto = sinSegundos.Minute % 5;
            var redondeada = resto == 0 && ahora.Second == 0 ? sinSegundos : sinSegundos.AddMinutes(5 - resto);
            var minimo = inicio.AddMinutes(5);
            return redondeada < minimo ? minimo : redondeada;
        }

        // El colaborador decide sobre sus propios turnos fuera de horario solo si la empresa lo permite
        private async Task<bool> PropioFueraDeHorarioAsync(Appointment appointment, Guid callerId) =>
            appointment.UserId == callerId && await _context.Businesses.AsNoTracking()
                .Where(b => b.BusinessId == appointment.BusinessId)
                .Select(b => b.CollaboratorApprovesOutOfHours).FirstOrDefaultAsync();

        public async Task<ServiceResult<AppointmentDto>> ApproveOutOfHoursAsync(Guid id, Guid callerId, bool callerCanActOnBehalf)
        {
            var appointment = await _context.Appointments.FindAsync(id);
            if (appointment == null)
                return ServiceResult<AppointmentDto>.NotFound("No se encontró la cita especificada.");

            if (!callerCanActOnBehalf && !await PropioFueraDeHorarioAsync(appointment, callerId))
                return ServiceResult<AppointmentDto>.Unauthorized(appointment.UserId == callerId
                    ? "Tus turnos fuera de horario los aprueba el dueño o quien tenga el permiso de flexibilidad."
                    : "No tienes permiso para aprobar esta cita.");

            if (appointment.Status != AppointmentStatus.PendingOutOfHours)
                return ServiceResult<AppointmentDto>.BadRequest("La cita no está pendiente de aprobación por horario.");
            // 🔒 Protocolo de bloqueo: el periodo se revisa ya con el candado de empresa tomado
            await using var b = await _bloqueo.EntrarAsync(appointment.BusinessId, (appointment.DateTimeStart, "Ese turno"));
            if (b.Bloqueado) return ServiceResult<AppointmentDto>.Conflict(b.Error!);

            appointment.Status = AppointmentStatus.Confirmed;
            AddHistory(id, "Status", AppointmentStatus.PendingOutOfHours, AppointmentStatus.Confirmed, callerId, "Aprobado fuera de horario.");
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();

            _logger.LogInformation("Cita {AppointmentId} aprobada (fuera de horario) por {CallerId}.", id, callerId);
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(appointment.BusinessId, id))!);
        }

        public async Task<ServiceResult<AppointmentDto>> RejectOutOfHoursAsync(Guid id, Guid callerId, bool callerCanActOnBehalf)
        {
            var appointment = await _context.Appointments.FindAsync(id);
            if (appointment == null)
                return ServiceResult<AppointmentDto>.NotFound("No se encontró la cita especificada.");

            if (!callerCanActOnBehalf && !await PropioFueraDeHorarioAsync(appointment, callerId))
                return ServiceResult<AppointmentDto>.Unauthorized(appointment.UserId == callerId
                    ? "Tus turnos fuera de horario los aprueba el dueño o quien tenga el permiso de flexibilidad."
                    : "No tienes permiso para rechazar esta cita.");

            if (appointment.Status != AppointmentStatus.PendingOutOfHours)
                return ServiceResult<AppointmentDto>.BadRequest("La cita no está pendiente de aprobación por horario.");

            await using var tx = await _context.Database.BeginTransactionAsync();
            appointment.Status = AppointmentStatus.RejectedOutOfHours;
            AddHistory(id, "Status", AppointmentStatus.PendingOutOfHours, AppointmentStatus.RejectedOutOfHours, callerId, "Rechazado fuera de horario.");
            foreach (var nombre in await _promos.LiberarAsync(id, callerId, "Turno rechazado fuera de horario"))
                AddHistory(id, "PromotionReleased", appointment.Status, appointment.Status, callerId, $"{nombre} · el uso vuelve al cupo");
            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Cita {AppointmentId} rechazada (fuera de horario) por {CallerId}.", id, callerId);
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(appointment.BusinessId, id))!);
        }

        // ---------------------------------------------------------------- Promoción del turno (P2)

        private static decimal MontoPromocion(MotorDescuentos.Resultado r) =>
            r.Lineas.Where(l => l.Origen == DiscountOrigins.Promotion).Sum(l => l.Monto);

        private async Task<string> NombrePromocionAsync(Guid promoId) =>
            await _context.Promotions.Where(p => p.PromotionId == promoId).Select(p => p.Name).FirstOrDefaultAsync() ?? "Promoción";

        // Tras recotizar un turno que tenía promoción: si ya no aplica, se libera su uso; si sigue, se actualiza el monto
        private async Task PromocionTrasRecalcularAsync(Appointment a, Promotion? promoTurno, MotorDescuentos.Resultado calculo, Guid? byUserId, string motivo)
        {
            if (promoTurno == null) return;
            if (calculo.PromocionAplicada == null)
                foreach (var nombre in await _promos.LiberarAsync(a.AppointmentId, byUserId, motivo))
                    AddHistory(a.AppointmentId, "PromotionReleased", a.Status, a.Status, byUserId, $"{nombre} · {motivo}");
            else
                await _promos.ActualizarMontoAsync(a.AppointmentId, MontoPromocion(calculo));
        }

        // Aplicar un código a un turno ya creado (panel), solo sin cobros y con el periodo abierto
        public async Task<ServiceResult<AppointmentDto>> ApplyPromotionAsync(Guid businessId, Guid id, Guid byUserId, string code)
        {
            var fecha = await _context.Appointments.AsNoTracking().Where(x => x.AppointmentId == id && x.BusinessId == businessId)
                .Select(x => (DateTime?)x.DateTimeStart).FirstOrDefaultAsync();
            if (fecha == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");

            await using var b = await _bloqueo.EntrarAsync(businessId, (fecha.Value, "Ese turno"));
            if (b.Bloqueado) return ServiceResult<AppointmentDto>.Conflict(b.Error!);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {id} AND BusinessId = {businessId} FOR UPDATE");
            var a = await _context.Appointments.FirstAsync(x => x.AppointmentId == id);
            var error = await PuedeCambiarPrecioAsync(a);
            if (error != null) return ServiceResult<AppointmentDto>.BadRequest(error);
            if (await _promos.DelTurnoAsync(id) is { } actual)
                return ServiceResult<AppointmentDto>.BadRequest($"El turno ya tiene la promoción «{actual.Name}». Quítala primero.");
            if (a.IsQuoted)
                return ServiceResult<AppointmentDto>.BadRequest("Este servicio es a cotizar: no lleva promociones. El valor se fija al cobrar.");

            var service = await _context.Services.AsNoTracking().FirstAsync(s => s.ServiceId == a.serviceId);
            var lista = a.ListPrice ?? a.Price!.Value;
            var res = await _promos.ResolverAsync(new PromocionesService.Contexto(businessId, a.ClientId, service.ServiceId,
                service.CategoryId, lista, PromotionChannels.Panel, a.DateTimeStart, code, id));
            if (res.Error != null) return ServiceResult<AppointmentDto>.BadRequest(res.Error);
            if (res.PorCodigo == null) return ServiceResult<AppointmentDto>.BadRequest("Escribe el código promocional.");

            var calculo = MotorDescuentos.Calcular(lista, a.ValleyDiscountPct, new[] { _promos.AlMotor(res.PorCodigo) });
            if (calculo.PromocionAplicada == null)
                return ServiceResult<AppointmentDto>.BadRequest("Este turno ya tiene un descuento de Horas Valle mayor que el del código.");
            if (!await _promos.TomarCupoAsync(res.PorCodigo.PromotionId))
                return ServiceResult<AppointmentDto>.BadRequest("Este código ya se agotó.");

            await DescuentosTurno.RecalcularAsync(_context, a, calculo, byUserId, "Se aplicó una promoción", DiscountOrigins.Valley, DiscountOrigins.Promotion);
            var monto = MontoPromocion(calculo);
            _promos.RegistrarUso(businessId, res.PorCodigo.PromotionId, id, a.ClientId, monto, PromotionChannels.Panel, byUserId);
            a.UpdatedAt = DateTime.UtcNow;
            AddHistory(id, "PromotionApplied", a.Status, a.Status, byUserId, $"{res.PorCodigo.Name} · descuento {monto.ToString("C0", EsCo)}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // Quitar la promoción de un turno: vuelve a cotizar Horas Valle a su hora y libera el uso
        public async Task<ServiceResult<AppointmentDto>> RemovePromotionAsync(Guid businessId, Guid id, Guid byUserId)
        {
            var fecha = await _context.Appointments.AsNoTracking().Where(x => x.AppointmentId == id && x.BusinessId == businessId)
                .Select(x => (DateTime?)x.DateTimeStart).FirstOrDefaultAsync();
            if (fecha == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");

            await using var b = await _bloqueo.EntrarAsync(businessId, (fecha.Value, "Ese turno"));
            if (b.Bloqueado) return ServiceResult<AppointmentDto>.Conflict(b.Error!);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {id} AND BusinessId = {businessId} FOR UPDATE");
            var a = await _context.Appointments.FirstAsync(x => x.AppointmentId == id);
            var error = await PuedeCambiarPrecioAsync(a);
            if (error != null) return ServiceResult<AppointmentDto>.BadRequest(error);
            var promoTurno = await _promos.DelTurnoAsync(id);
            if (promoTurno == null) return ServiceResult<AppointmentDto>.BadRequest("El turno no tiene promoción.");

            var pct = a.Status == AppointmentStatus.PendingOutOfHours ? null
                : (await _valley.QuoteAsync(businessId, a.DateTimeStart, (int)(a.DateTimeEnd - a.DateTimeStart).TotalMinutes))?.Pct;
            var calculo = MotorDescuentos.Calcular(a.ListPrice ?? a.Price!.Value, pct);
            await DescuentosTurno.RecalcularAsync(_context, a, calculo, byUserId, "Se quitó la promoción", DiscountOrigins.Valley, DiscountOrigins.Promotion);
            foreach (var nombre in await _promos.LiberarAsync(id, byUserId, "Se quitó del turno"))
                AddHistory(id, "PromotionReleased", a.Status, a.Status, byUserId, $"{nombre} · se quitó del turno");
            a.UpdatedAt = DateTime.UtcNow;
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // El precio de un turno solo se toca sin cobros, sin cortesía y con precio congelado
        private async Task<string?> PuedeCambiarPrecioAsync(Appointment a)
        {
            if (a.Status is AppointmentStatus.Cancelled or AppointmentStatus.RejectedOutOfHours or AppointmentStatus.NoShow)
                return "El turno ya no está activo.";
            if (a.Price == null) return "Este turno no tiene precio congelado (precio histórico no disponible).";
            if (a.ChargeStatus == ChargeStatuses.Courtesy) return "El turno es una cortesía: quítala primero.";
            if (await _context.AppointmentPayments.AnyAsync(p => p.AppointmentId == a.AppointmentId && p.VoidedAt == null))
                return "El turno ya tiene cobros: anúlalos primero para cambiar su precio.";
            if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == a.AppointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.GiftPromo))
                return "El turno tiene un regalo promocional aplicado: anula ese uso primero.";
            if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == a.AppointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Manual))
                return "El turno tiene un cobro menor al valor: quítalo primero.";
            return null;
        }

        // ---------------------------------------------------------------- Avisar al cliente

        public async Task<List<AppointmentDto>> ToContactAsync(Guid businessId, Guid? userId)
        {
            var query = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.NeedsContact && a.DateTimeEnd >= DateTime.Today);
            if (userId.HasValue) query = query.Where(a => a.UserId == userId.Value);
            return await query.OrderBy(a => a.DateTimeStart).Select(Projection()).ToListAsync();
        }

        // Inicio · "Recupera a estos clientes" (2026-11-26): turnos que no se dieron (No asistió o Cancelado) en los
        // últimos días cuyo cliente no volvió a agendar (sin turno abierto desde hoy ni uno atendido después). Uno por
        // cliente (el más reciente), para llamarlo y ofrecerle reprogramar.
        public async Task<List<AppointmentDto>> ToRecoverAsync(Guid businessId, Guid? userId, int days)
        {
            days = Math.Clamp(days, 1, 30);
            var hoy = DateTime.Today;
            var desde = hoy.AddDays(-days);
            var perdidos = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.DateTimeStart >= desde && a.DateTimeStart < hoy.AddDays(1)
                    && (a.Status == AppointmentStatus.NoShow || a.Status == AppointmentStatus.Cancelled));
            if (userId.HasValue) perdidos = perdidos.Where(a => a.UserId == userId.Value);
            var lista = await perdidos
                .Where(a => !_context.Appointments.Any(o => o.BusinessId == businessId && o.ClientId == a.ClientId
                    && ((Abiertos.Contains(o.Status) && o.DateTimeStart >= hoy)
                        || (o.Status == AppointmentStatus.Completed && o.DateTimeStart > a.DateTimeStart))))
                .OrderByDescending(a => a.DateTimeStart).Select(Projection()).ToListAsync();
            return lista.GroupBy(a => a.ClientId).Select(g => g.First()).ToList();
        }

        private static readonly string[] Abiertos =
            { AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.PendingOutOfHours, AppointmentStatus.InProgress };

        // Inicio › «Turnos sin cerrar»: turnos de días anteriores (hasta `days` atrás) que siguen abiertos o finalizaron
        // con saldo sin cobro ni decisión. Con `conPorRegistrar` (quien regulariza cobros), también los que el trabajador
        // dejó Pendientes de cobro (declaró que pagó) de cualquier persona. Los de un periodo cerrado llevan `Locked`.
        public async Task<List<UnclosedAppointmentDto>> UnclosedAsync(Guid businessId, Guid? userId, int days, bool conPorRegistrar)
        {
            days = Math.Clamp(days, 1, 60);
            var hoy = DateTime.Today;
            var desde = hoy.AddDays(-days);
            var enRango = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.DateTimeStart >= desde && a.DateTimeStart < hoy);
            var propios = (userId.HasValue ? enRango.Where(a => a.UserId == userId.Value) : enRango)
                .Where(a => a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed
                    || a.Status == AppointmentStatus.InProgress
                    || (a.Status == AppointmentStatus.Completed && a.ChargeStatus == null));
            var ids = await propios.Select(a => a.AppointmentId).ToListAsync();
            if (conPorRegistrar)
                ids.AddRange(await enRango.Where(a => a.Status == AppointmentStatus.Completed && a.ChargeStatus == ChargeStatuses.Pending)
                    .Select(a => a.AppointmentId).ToListAsync());
            if (ids.Count == 0) return new();

            var cobro = await _context.Appointments.AsNoTracking().Where(a => ids.Contains(a.AppointmentId))
                .Select(a => new { a.AppointmentId, a.ChargeStatus, a.ChargeNote }).ToDictionaryAsync(a => a.AppointmentId);
            var lista = await _context.Appointments.AsNoTracking().Where(a => ids.Contains(a.AppointmentId))
                .OrderBy(a => a.DateTimeStart).Select(Projection()).ToListAsync();

            var cerrados = new Dictionary<DateTime, string?>();
            var r = new List<UnclosedAppointmentDto>();
            foreach (var a in lista)
            {
                var c = cobro[a.AppointmentId];
                var saldo = (a.Price ?? 0) + a.ExtrasTotal - a.PaidAmount;
                var tipo = CierreTardio.Tipo(a.Status, saldo, c.ChargeStatus);
                if (tipo == null) continue;
                var dia = a.DateTimeStart.Date;
                if (!cerrados.TryGetValue(dia, out var bloqueo))
                    cerrados[dia] = bloqueo = await _periodos.BloqueoAsync(businessId, dia, "Ese turno");
                r.Add(UnclosedAppointmentDto.De(a, tipo, bloqueo, c.ChargeNote, saldo));
            }
            return r;
        }

        public async Task<ServiceResult<AppointmentDto>> MarkContactedAsync(Guid businessId, Guid id, Guid byUserId, string? note)
        {
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");

            a.NeedsContact = false;
            a.ContactedAt = DateTime.UtcNow;
            AddHistory(id, "Contacted", a.Status, a.Status, byUserId, string.IsNullOrWhiteSpace(note) ? "Cliente avisado." : note);
            await _context.SaveChangesAsync();
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // Marca turnos que chocan con una ausencia (lo llama TimeOffService)
        public async Task FlagForTimeOffAsync(IEnumerable<Guid> appointmentIds, string reason)
        {
            var ids = appointmentIds.ToList();
            var lista = await _context.Appointments.Where(a => ids.Contains(a.AppointmentId)).ToListAsync();
            foreach (var a in lista)
            {
                a.NeedsContact = true;
                a.ContactReason = reason;
                a.ContactedAt = null;
            }
        }

        // ---------------------------------------------------------------- Auxiliares

        private async Task<ServiceResult<Guid>> ResolveClientAsync(Guid businessId, AppointmentBookDto dto, bool actualizarContacto, DateTime ahora, bool expres = false)
        {
            if (dto.ClientId.HasValue)
            {
                var ok = await _context.Clients.AnyAsync(c => c.ClientId == dto.ClientId && c.BusinessId == businessId);
                return ok ? ServiceResult<Guid>.Ok(dto.ClientId.Value) : ServiceResult<Guid>.BadRequest("El cliente no pertenece a esta empresa.");
            }

            if (dto.NewClient == null || string.IsNullOrWhiteSpace(dto.NewClient.Name))
                return ServiceResult<Guid>.BadRequest("Indica el cliente: elige uno existente o escribe su nombre.");
            // El turno exprés admite un cliente solo con el nombre (no se busca a nadie: se crea uno nuevo)
            if (!expres && string.IsNullOrWhiteSpace(dto.NewClient.Phone) && string.IsNullOrWhiteSpace(dto.NewClient.Email))
                return ServiceResult<Guid>.BadRequest("Para un cliente nuevo indica al menos su teléfono o su correo.");

            // Celular con la regla única (Telefonos): "+57 300 123 4567" y "3001234567" son el mismo cliente
            var phone = Telefonos.Normalizar(dto.NewClient.Phone);
            var email = string.IsNullOrWhiteSpace(dto.NewClient.Email) ? null : dto.NewClient.Email.Trim().ToLowerInvariant();
            if (phone != null && !Telefonos.Valido(phone))
                return ServiceResult<Guid>.BadRequest("El celular debe tener entre 7 y 15 dígitos.");
            if (!Cumpleanos.EsValido(dto.NewClient.BirthDay, dto.NewClient.BirthMonth))
                return ServiceResult<Guid>.BadRequest(Cumpleanos.Invalido);
            var existing = await _context.Clients.FirstOrDefaultAsync(c => c.BusinessId == businessId &&
                ((phone != null && c.Phone == phone) || (email != null && c.Email == email)));
            if (existing != null && !actualizarContacto)
                return ServiceResult<Guid>.Ok(existing.ClientId);
            if (existing != null)
            {
                // Mantener los datos de contacto al día: el cliente pudo cambiar de número
                // (solo si ese teléfono no pertenece a otro cliente de la empresa)
                if (!string.IsNullOrWhiteSpace(phone) && existing.Phone != phone &&
                    !await _context.Clients.AnyAsync(c => c.BusinessId == businessId && c.Phone == phone && c.ClientId != existing.ClientId))
                    existing.Phone = phone;
                if (string.IsNullOrWhiteSpace(existing.Email) && !string.IsNullOrWhiteSpace(email))
                    existing.Email = email;
                await _context.SaveChangesAsync();
                return ServiceResult<Guid>.Ok(existing.ClientId);
            }

            var client = new Client
            {
                ClientId = Guid.NewGuid(),
                BusinessId = businessId,
                Name = dto.NewClient.Name.Trim(),
                Phone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                Email = string.IsNullOrWhiteSpace(email) ? null : email,
                BirthDay = dto.NewClient.BirthDay,
                BirthMonth = dto.NewClient.BirthMonth,
                CreatedAt = ahora
            };
            _context.Clients.Add(client);
            await _context.SaveChangesAsync();
            return ServiceResult<Guid>.Ok(client.ClientId);
        }

        public const string ClienteOcupado = "El cliente ya tiene un turno en ese horario.";

        // Los choques del cliente siempre empiezan igual (la API pública los traduce a su propio texto)
        public static bool EsClienteOcupado(string? error) => error != null && error.StartsWith("El cliente ya tiene");

        // Tope del servicio compartido (también empieza como un choque del cliente)
        public const string ClienteTresALaVez = "El cliente ya tiene 2 servicios a esa hora: solo se pueden 2 a la vez (servicio compartido).";
        public static bool EsTresALaVez(string? error) => error != null && error.StartsWith(ClienteTresALaVez);

        private static readonly CultureInfo Es = new("es-CO");
        private static string Rango(DateTime ini, DateTime fin) => $"de {ini.ToString("h:mm tt", Es)} a {fin.ToString("h:mm tt", Es)}";
        // "… a 3:00 p. m." ya termina en punto: no se agrega otro
        private static string ConPunto(string texto) => texto.EndsWith('.') ? texto : texto + ".";

        // Mensaje del choque con otro turno del colaborador: con qué horas y si es solo por el margen entre turnos
        private async Task<string> ChoqueColaboradorAsync(Guid userId, DateTime start, DateTime end, Guid? excludeId)
        {
            const string generico = "El colaborador ya tiene un turno en ese horario.";
            var exclude = excludeId ?? Guid.Empty;
            var u = await _context.Users.AsNoTracking().Where(x => x.UserId == userId)
                .Select(x => new { x.Name, x.BusinessId }).FirstOrDefaultAsync();
            if (u == null) return generico;
            var margen = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == u.BusinessId)
                .Select(b => b.BufferMinutes).FirstOrDefaultAsync();
            var ini = start.AddMinutes(-margen);
            var fin = end.AddMinutes(margen);
            var otro = await _context.Appointments.AsNoTracking()
                .Where(a => a.UserId == userId && a.AppointmentId != exclude
                    && !AppointmentFreeStatus.All.Contains(a.Status)
                    && a.DateTimeStart < fin && a.DateTimeEnd > ini)
                .OrderBy(a => a.DateTimeStart)
                .Select(a => new { a.DateTimeStart, a.DateTimeEnd })
                .FirstOrDefaultAsync();
            if (otro == null) return generico;
            var soloMargen = !(otro.DateTimeStart < end && otro.DateTimeEnd > start);
            return soloMargen
                ? $"{u.Name} ya tiene un turno {Rango(otro.DateTimeStart, otro.DateTimeEnd)} y la empresa deja {margen} min entre turnos."
                : ConPunto($"{u.Name} ya tiene un turno {Rango(otro.DateTimeStart, otro.DateTimeEnd)}");
        }

        // excludeId2: el otro turno de un intercambio (los dos cambian de persona a la vez)
        // excluir: turnos que se mueven en la misma operación (reprogramar corriendo los del mismo cliente)
        // persona: GuestName del turno (null = la titular). Los turnos del cliente solo chocan entre los de la misma
        // persona (Acompanantes): la titular y su mamá pueden tener el mismo servicio a la misma hora.
        private async Task<string?> LockConflictsAsync(Guid userId, Guid clientId, Guid serviceId, DateTime start, DateTime end, Guid? excludeId, Guid? excludeId2 = null,
            IReadOnlyCollection<Guid>? excluir = null, string? persona = null) =>
            (await ChoqueAsync(userId, clientId, persona, serviceId, start, end, excludeId, excludeId2, excluir)).Mensaje;

        // Mensaje = null: no choca. DelCliente: choca con otro turno de la misma persona del cliente (no con la profesional)
        private sealed record Choque(string? Mensaje, bool DelCliente);

        private async Task<Choque> ChoqueAsync(Guid userId, Guid clientId, string? persona, Guid serviceId, DateTime start, DateTime end, Guid? excludeId,
            Guid? excludeId2 = null, IReadOnlyCollection<Guid>? excluir = null)
        {
            var r = await ChoqueTextoAsync(userId, clientId, persona, serviceId, start, end, excludeId, excludeId2, excluir);
            return new Choque(r.Mensaje, r.DelCliente);
        }

        private async Task<(string? Mensaje, bool DelCliente)> ChoqueTextoAsync(Guid userId, Guid clientId, string? persona, Guid serviceId, DateTime start, DateTime end,
            Guid? excludeId, Guid? excludeId2, IReadOnlyCollection<Guid>? excluir)
        {
            var exclude = excludeId ?? Guid.Empty;
            var exclude2 = excludeId2 ?? Guid.Empty;
            var locked = await _context.Appointments
                .FromSqlInterpolated($@"
                    SELECT * FROM Appointments
                    WHERE Status <> 'Cancelled' AND Status <> 'RejectedOutOfHours' AND Status <> 'NoShow'
                      AND AppointmentId <> {exclude}
                      AND AppointmentId <> {exclude2}
                      AND (UserId = {userId} OR ClientId = {clientId})
                      AND DateTimeStart < {end}
                      AND DateTimeEnd > {start}
                    FOR UPDATE")
                .IgnoreQueryFilters()
                .ToListAsync();
            if (excluir != null) locked = locked.Where(x => !excluir.Contains(x.AppointmentId)).ToList();

            var delColaborador = locked.Where(a => a.UserId == userId).OrderBy(a => a.DateTimeStart).FirstOrDefault();
            if (delColaborador != null)
            {
                var nombre = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.Name).FirstOrDefaultAsync();
                return (nombre == null
                    ? "El colaborador ya tiene un turno en ese horario."
                    : ConPunto($"{nombre} ya tiene un turno {Rango(delColaborador.DateTimeStart, delColaborador.DateTimeEnd)}"), false);
            }

            // El cliente solo puede estar en dos turnos a la vez si son servicios distintos y todos permiten
            // simultaneidad (pueden empezar a horas distintas). El mensaje dice con cuál choca y por qué.
            // Solo cuentan los turnos de la misma persona (la titular o el mismo acompañante).
            var delCliente = locked.Where(a => a.ClientId == clientId && Acompanantes.MismaPersona(a.GuestName, persona))
                .OrderBy(a => a.DateTimeStart).ToList();
            if (delCliente.Count == 0) return (null, false);
            var quien = string.IsNullOrWhiteSpace(persona) ? "El cliente" : persona.Trim();
            var ids = delCliente.Select(a => a.serviceId).Append(serviceId).Distinct().ToList();
            var servicios = await _context.Services.AsNoTracking().Where(s => ids.Contains(s.ServiceId))
                .ToDictionaryAsync(s => s.ServiceId, s => new { s.Name, s.AllowsSimultaneous });
            var colaboradores = delCliente.Select(a => a.UserId).Distinct().ToList();
            var nombres = await _context.Users.AsNoTracking().Where(u => colaboradores.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.Name);
            var nuevo = servicios.GetValueOrDefault(serviceId);

            foreach (var a in delCliente)
            {
                var otro = servicios.GetValueOrDefault(a.serviceId);
                string? porque =
                    a.serviceId == serviceId ? "No puede tomar el mismo servicio dos veces al mismo tiempo."
                    : nuevo is { AllowsSimultaneous: false } ? $"{nuevo.Name} no está marcado como \"se puede hacer al mismo tiempo\" (Servicios)."
                    : otro is { AllowsSimultaneous: false } ? $"{otro.Name} no está marcado como \"se puede hacer al mismo tiempo\" (Servicios)."
                    : null;
                if (porque == null) continue;
                var con = nombres.TryGetValue(a.UserId, out var n) ? $" con {n}" : "";
                return ($"{quien} ya tiene {otro?.Name ?? "un turno"} {Rango(a.DateTimeStart, a.DateTimeEnd)}{con}. {porque}", true);
            }

            // Servicio compartido: máximo 2 a la vez (seguidos no cuentan como a la vez)
            if (ClienteSimultaneos.Tres(delCliente.Select(a => (a.DateTimeStart, a.DateTimeEnd)).ToList(), start, end) is var (i, j))
            {
                string Uno(Appointment a) => $"{servicios.GetValueOrDefault(a.serviceId)?.Name ?? "un turno"} {Rango(a.DateTimeStart, a.DateTimeEnd)}";
                return ($"{ClienteTresALaVez} Ya tiene {Uno(delCliente[i])} y {Uno(delCliente[j])}.", true);
            }
            return (null, false);
        }

        // Turno movido a otra hora: los recordatorios y la confirmación del cliente eran de la hora anterior
        private static void ReiniciarRecordatorios(Appointment a)
        {
            a.ReminderSentAt = null;
            a.ReminderChannel = null;
            a.Reminder2hSentAt = null;
            a.ClientConfirmedAt = null;
        }

        private void AddHistory(Guid appointmentId, string action, string? from, string? to, Guid? by, string? note) =>
            _context.AppointmentHistory.Add(new AppointmentHistory
            {
                HistoryId = Guid.NewGuid(),
                AppointmentId = appointmentId,
                Action = action,
                FromStatus = from,
                ToStatus = to,
                ByUserId = by,
                At = DateTime.UtcNow,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()
            });

        private System.Linq.Expressions.Expression<Func<Appointment, AppointmentDto>> Projection() => a => new AppointmentDto
        {
            AppointmentId = a.AppointmentId,
            BusinessId = a.BusinessId,
            BusinessName = a.Business.Name,
            ClientId = a.ClientId,
            ClientName = a.Client.Name,
            ClientPhone = a.Client.Phone,
            ClientEmail = a.Client.Email,
            CreatedByUserId = a.CreatedByUserId,
            // El cliente se creó con esta misma reserva (quien la hizo escribió su contacto): BookAsync
            // les pone exactamente la misma marca de tiempo al cliente y al turno
            ClientIsNewFromBooking = a.Client.CreatedAt == a.CreatedAt,
            UserId = a.UserId,
            UserName = a.User.Name,
            ServiceId = a.serviceId,
            ServiceName = a.Service.Name,
            DurationMin = MySqlDbFunctionsExtensions.DateDiffMinute(EF.Functions, a.DateTimeStart, a.DateTimeEnd),
            Price = a.Price,
            ListPrice = a.ListPrice,
            ValleyDiscountPct = a.ValleyDiscountPct,
            IsQuoted = a.IsQuoted,
            QuoteBasePrice = a.QuoteBasePrice,
            QuotedAt = a.QuotedAt,
            DateTimeStart = a.DateTimeStart,
            DateTimeEnd = a.DateTimeEnd,
            Status = a.Status,
            Notes = a.Notes,
            CancelReason = a.CancelReason,
            Source = a.Source,
            BundleId = a.BundleId,
            BundleKind = a.BundleKind,
            BundleIndex = a.BundleIndex,
            BundleCount = a.BundleId == null ? null : _context.Appointments.Count(x => x.BundleId == a.BundleId),
            GuestName = a.GuestName,
            GuestRelation = a.GuestRelation,
            GuestPhone = a.GuestPhone,
            GuestSlot = a.GuestSlot,
            CreatedAt = a.CreatedAt,
            StartedAt = a.StartedAt,
            CompletedAt = a.CompletedAt,
            ScheduledEnd = a.ScheduledEnd,
            NeedsContact = a.NeedsContact,
            ContactReason = a.ContactReason,
            ContactedAt = a.ContactedAt,
            ReminderSentAt = a.ReminderSentAt,
            ReminderChannel = a.ReminderChannel,
            Reminder2hSentAt = a.Reminder2hSentAt,
            ClientConfirmedAt = a.ClientConfirmedAt,
            PaidAmount = a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0,
            ExtrasTotal = a.Extras.Where(x => x.VoidedAt == null).Sum(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0,
            ExtrasCount = a.Extras.Count(x => x.VoidedAt == null)
        };
    }
}
