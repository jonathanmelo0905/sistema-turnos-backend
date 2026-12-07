using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class AvailabilityService
    {
        private const int MaxRangeDays = 31;
        public const int SlotStepMin = 15;

        private readonly AgendaProDbContext _context;
        private readonly ILogger<AvailabilityService> _logger;
        private readonly IValleyService _valley;
        private readonly AgendaApp.Services.Contabilidad.IPeriodosCerrados _periodos;

        public AvailabilityService(AgendaProDbContext context, ILogger<AvailabilityService> logger, IValleyService valley, AgendaApp.Services.Contabilidad.IPeriodosCerrados periodos)
        {
            _periodos = periodos;
            _context = context;
            _logger = logger;
            _valley = valley;
        }

        /// <summary>
        /// ✅ Verifica si un colaborador (usuario) está disponible en un rango de tiempo específico.
        /// </summary>
        /// <param name="expres">Turno exprés: admite una hora que ya pasó (el servicio se prestó o empezó antes de registrarlo)
        /// y fuera de la jornada; los choques (con el margen de la empresa) y las ausencias siguen contando.</param>
        /// <param name="publico">Reserva desde la web: las horas extra de un día en que la empresa no atiende no cuentan.</param>
        /// <param name="clientId">Cliente del turno: sus otros turnos con la misma persona no exigen el margen (servicios seguidos).</param>
        /// <param name="excludeAppointmentId2">Otro turno que no cuenta como choque (intercambio: los dos turnos cambian de persona a la vez).</param>
        public async Task<ResultadoService> IsUserAvailable(Guid userId, DateTime start, DateTime end, Guid serviceId, Guid? excludeAppointmentId = null, bool publico = false, bool expres = false, Guid? clientId = null, Guid? excludeAppointmentId2 = null)
        {
            // 🧩 0️⃣ Validar que el servicio exista
            var service = await _context.Services
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.ServiceId == serviceId);

            if (service == null || !service.Active)
                return new ResultadoService { Status = false, Mensaje = "El servicio no existe o está desactivado.", Reason = AvailabilityReason.ServiceNotFound };

            if (!expres && start < DateTime.Now)
                return new ResultadoService { Status = false, Mensaje = "Ese horario ya pasó.", Reason = AvailabilityReason.InPast };

            // Jornadas del servicio (2026-11-28): solo la web las respeta; el panel agenda a cualquier hora
            if (publico && !JornadasServicio.Permite(service.AllowedShifts, start.TimeOfDay))
                return new ResultadoService { Status = false, Mensaje = JornadasServicio.Motivo(service.Name, service.AllowedShifts), Reason = AvailabilityReason.OutOfServiceShift };

            // 🧩 0️⃣.2 Validar que el usuario ofrezca este servicio
            var userProvidesService = await _context.UserServices
                .AnyAsync(us => us.UserId == userId && us.ServiceId == serviceId);

            if (!userProvidesService)
                return new ResultadoService { Status = false, Mensaje = "el colaborador no presta este servicio, no puede agendarse", Reason = AvailabilityReason.ServiceNotProvided };

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            if (user == null || !user.Active)
                return new ResultadoService { Status = false, Mensaje = "El colaborador no existe o está inactivo.", Reason = AvailabilityReason.UserNotFound };

            // Una ausencia aprobada nunca se salta, ni siquiera por la vía de flexibilidad
            if (await TimeOffCoversAsync(userId, start, end))
                return new ResultadoService { Status = false, Mensaje = "El colaborador tiene una ausencia aprobada en ese horario.", Reason = AvailabilityReason.TimeOff };

            // 🧩 1️⃣-3️⃣ Intersección empresa ∩ colaborador, menos almuerzo y excepciones (lógica compartida con GetAvailableSlotsAsync)
            // El exprés no mira la jornada (se atiende a quien llega), sí los choques de abajo
            var dayIntervals = expres ? null : await GetDayIntervalsAsync(userId, user.BusinessId, start.Date, publico);

            if (dayIntervals != null && dayIntervals.Count == 0)
                return new ResultadoService { Status = false, Mensaje = "El colaborador no tiene disponibilidad ese día (negocio cerrado, sin horario configurado, o excepción de día completo).", Reason = AvailabilityReason.OutOfSchedule };

            if (dayIntervals != null && !dayIntervals.Any(interval => start.TimeOfDay >= interval.Start && end.TimeOfDay <= interval.End))
            {
                // Panel (2026-12-07): si solo lo impide el almuerzo, se dice (se puede agendar encima con confirmación)
                if (!publico && await AlmuerzoQueCruzaAsync(user, start, end) is { } alm)
                    return alm;
                return new ResultadoService { Status = false, Mensaje = "El horario solicitado no está disponible (fuera de horario, cruza el almuerzo, o coincide con una excepción).", Reason = AvailabilityReason.OutOfSchedule };
            }

            // 4️⃣ Verificar solapamiento con otras citas (excluye canceladas y turnos fuera de
            // horario rechazados — ninguno de los dos sigue ocupando el horario).
            // El margen de la empresa se exige antes y después de cada turno, salvo entre turnos del mismo
            // cliente (servicios seguidos con la misma persona).
            var margen = await _context.Businesses.Where(b => b.BusinessId == user.BusinessId)
                .Select(b => b.BufferMinutes).FirstAsync();
            var ocupadoIni = start.AddMinutes(-margen);
            var ocupadoFin = end.AddMinutes(margen);
            var mismo = clientId ?? Guid.Empty;
            var overlapping = await _context.Appointments.AnyAsync(a =>
                a.UserId == userId &&
                a.AppointmentId != excludeAppointmentId &&
                a.AppointmentId != excludeAppointmentId2 &&
                !AppointmentFreeStatus.All.Contains(a.Status) &&
                (a.ClientId == mismo
                    ? a.DateTimeStart < end && a.DateTimeEnd > start
                    : a.DateTimeStart < ocupadoFin && a.DateTimeEnd > ocupadoIni)
            );

            if (overlapping)
            {
                _logger.LogInformation("Disponibilidad rechazada para usuario {UserId}: solapamiento con otra cita.", userId);
                return new ResultadoService { Status = false, Mensaje = "solapamiento con otras citas", Reason = AvailabilityReason.OverlapsAppointment };
            }

            // ✅ Si pasa todas las validaciones, está disponible
            return new ResultadoService { Status = true, Mensaje = "pasa todas las validaciones, está disponible", Reason = AvailabilityReason.Available };
        }

        /// <summary>
        /// ¿El rango cabría en la jornada si no almorzara? Entonces lo impide solo el almuerzo: OverlapsBreak con la
        /// pausa en Data (AlmuerzoCruzado). null = lo impide otra cosa.
        /// </summary>
        private async Task<ResultadoService?> AlmuerzoQueCruzaAsync(User user, DateTime start, DateTime end)
        {
            if (end.Date != start.Date && end.TimeOfDay != TimeSpan.Zero) return null;
            var fin = end.Date > start.Date ? TimeSpan.FromHours(24) : end.TimeOfDay;
            var sinAlmuerzo = await GetDayIntervalsAsync(user.UserId, user.BusinessId, start.Date, conAlmuerzo: false);
            if (!sinAlmuerzo.Any(i => start.TimeOfDay >= i.Start && fin <= i.End)) return null;
            if (await AlmuerzoDelDiaAsync(user.UserId, user.BusinessId, start.Date) is not { } p) return null;
            var cruzado = AlmuerzoCruzado.De(user.Name, start.Date, p.Inicio, p.Fin, DateTime.Now);
            return new ResultadoService { Status = false, Mensaje = cruzado.Message, Reason = AvailabilityReason.OverlapsBreak, Data = cruzado };
        }

        /// <summary>
        /// Almuerzo que rige ese día para la persona (marca del día o fijo, recortado a su jornada), o null.
        /// </summary>
        public async Task<(TimeSpan Inicio, TimeSpan Fin)?> AlmuerzoDelDiaAsync(Guid userId, Guid businessId, DateTime date)
        {
            date = date.Date;
            var dia = await DiaEmpresa.DeAsync(_context, businessId, date);
            if (!dia.Abre) return null;
            var sigue = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.FollowsBusinessSchedule).FirstOrDefaultAsync();
            var dow = DiaEmpresa.DiaSemana(date);
            var h = await _context.UserSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.DayOfWeek == dow);
            var delDia = (await Almuerzo.DelDiaAsync(_context, new[] { userId }, date)).TryGetValue(userId, out var m) ? m : ((TimeSpan, TimeSpan)?)null;
            return dia.Jornada(userId, sigue, Almuerzo.Aplicar(h, delDia)) is { PausaInicio: { } p1, PausaFin: { } p2 } ? (p1, p2) : null;
        }

        /// <summary>
        /// 🕓 Calcula los huecos libres de un colaborador en un rango de fechas.
        /// Si se indica serviceId, filtra los huecos por la duración de ese servicio (caso cliente agendando).
        /// Si no se indica, devuelve los huecos crudos sin filtrar por duración (caso colaborador viendo su agenda).
        /// </summary>
        /// <param name="publico">Reserva sin sesión: aplica la antelación mínima y los días hacia adelante de la empresa.</param>
        /// <param name="excludeAppointmentId">Turno que se está reprogramando: su propio horario cuenta como libre
        /// (así se puede correr 15 min dentro de su misma franja). Solo aplica si el turno es de la misma empresa.</param>
        /// <param name="bloque">Servicios seguidos con la misma persona (2 o más, en orden): los inicios son los de un
        /// bloque continuo que dura la suma, sin margen entre ellos. serviceId pasa a ser el primero.</param>
        /// <param name="clientId">Cliente que reserva (solo panel): sus turnos con esta persona no exigen el margen.</param>
        /// <param name="duracionAjustada">Solo panel, un servicio y sin reprogramar: los inicios se calculan con esta duración
        /// (ajustar el tiempo al agendar) en vez de la del servicio. Quien llama ya la validó.</param>
        public async Task<ServiceResult<AvailabilityResponseDto>> GetAvailableSlotsAsync(Guid userId, Guid? serviceId, DateTime startDate, DateTime endDate, bool publico = false, Guid? excludeAppointmentId = null, IReadOnlyList<Guid>? bloque = null, Guid? clientId = null, int? duracionAjustada = null)
        {
            if (bloque != null && bloque.Count < 2) bloque = null;
            if (bloque != null) serviceId = bloque[0];
            startDate = startDate.Date;
            endDate = endDate.Date;

            if (endDate < startDate)
                return ServiceResult<AvailabilityResponseDto>.BadRequest("La fecha de fin no puede ser anterior a la fecha de inicio.");

            if ((endDate - startDate).TotalDays > MaxRangeDays)
                return ServiceResult<AvailabilityResponseDto>.BadRequest($"El rango de fechas no puede superar los {MaxRangeDays} días.");

            var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            if (user == null || !user.Active)
                return ServiceResult<AvailabilityResponseDto>.NotFound("El colaborador no existe o está inactivo.");
            // Oculto en la web: no se le reserva en línea (sí se reprograma un turno que ya tiene con él)
            if (publico && !user.ShowOnWeb && excludeAppointmentId == null)
                return ServiceResult<AvailabilityResponseDto>.NotFound("Esta persona no recibe reservas en línea.");

            int? durationMin = null;
            Guid? clienteReprogramar = null;
            // Servicios de la persona (duración y jornadas): con Automático, el paso de cada jornada sale del más corto
            // que la web deja reservar en ella
            var serviciosPersona = new List<(int Dur, byte Jornadas)>();
            // Jornadas de cada tramo (minutos desde el inicio): en la web, cada servicio debe empezar en una permitida
            var jornadasTramos = new List<(int Offset, byte Jornadas)>();
            // Tramos del bloque (duración y precio) para cotizar Horas Valle por tramo
            var tramos = new List<(int Dur, decimal Precio)>();
            // A cotizar (REGLAS §5.4): sin Horas Valle (en un bloque, su tramo cuenta con precio 0)
            var aCotizar = false;

            if (serviceId.HasValue)
            {
                var service = await _context.Services.AsNoTracking().FirstOrDefaultAsync(s => s.ServiceId == serviceId.Value);
                if (service == null || !service.Active)
                    return ServiceResult<AvailabilityResponseDto>.NotFound("El servicio no existe o está desactivado.");

                var userProvidesService = await _context.UserServices
                    .AnyAsync(us => us.UserId == userId && us.ServiceId == serviceId.Value);

                if (!userProvidesService)
                    return ServiceResult<AvailabilityResponseDto>.BadRequest("El colaborador no presta este servicio.");

                durationMin = service.DurationMin;
                aCotizar = service.QuoteOnly;
                jornadasTramos.Add((0, service.AllowedShifts));

                if (bloque != null)
                {
                    var resto = bloque.Skip(1).ToList();
                    var otros = await _context.Services.AsNoTracking().Where(s => resto.Contains(s.ServiceId) && s.Active).ToListAsync();
                    var presta = await _context.UserServices.Where(us => us.UserId == userId && resto.Contains(us.ServiceId))
                        .Select(us => us.ServiceId).ToListAsync();
                    tramos.Add((service.DurationMin, service.QuoteOnly ? 0 : service.Price));
                    foreach (var id in resto)
                    {
                        var s = otros.FirstOrDefault(x => x.ServiceId == id);
                        if (s == null) return ServiceResult<AvailabilityResponseDto>.NotFound("Uno de los servicios no existe o está desactivado.");
                        if (!presta.Contains(id)) return ServiceResult<AvailabilityResponseDto>.BadRequest($"El colaborador no presta {s.Name}.");
                        jornadasTramos.Add((tramos.Sum(t => t.Dur), s.AllowedShifts));
                        tramos.Add((s.DurationMin, s.QuoteOnly ? 0 : s.Price));
                    }
                    durationMin = tramos.Sum(t => t.Dur);
                }

                // Con qué servicios se puede llenar lo que sobre (intervalo Automático)
                serviciosPersona = (await _context.UserServices
                    .Where(us => us.UserId == userId && us.Service.Active)
                    .Select(us => new { us.Service.DurationMin, us.Service.AllowedShifts }).Distinct().ToListAsync())
                    .Select(x => (x.DurationMin, x.AllowedShifts)).ToList();

                if (duracionAjustada is int ajustada && !publico && bloque == null && !excludeAppointmentId.HasValue)
                    durationMin = ajustada;
            }

            if (excludeAppointmentId.HasValue &&
                !await _context.Appointments.AnyAsync(a => a.AppointmentId == excludeAppointmentId.Value && a.BusinessId == user.BusinessId))
                excludeAppointmentId = null;

            // Reprogramar: el turno se mueve con lo que dura hoy (pudo acortarse con "Ajustar duración"),
            // no con la duración del servicio; RescheduleAsync guarda con esa misma duración
            if (excludeAppointmentId.HasValue && bloque == null && serviceId.HasValue)
            {
                var turno = await _context.Appointments.AsNoTracking()
                    .Where(a => a.AppointmentId == excludeAppointmentId.Value && a.serviceId == serviceId.Value)
                    .Select(a => new { a.DateTimeStart, a.DateTimeEnd, a.ClientId }).FirstOrDefaultAsync();
                if (turno != null)
                {
                    var min = (int)(turno.DateTimeEnd - turno.DateTimeStart).TotalMinutes;
                    if (min > 0) durationMin = min;
                    // Panel (2026-11-28): además de las horas libres, las que sirven corriendo sus otros turnos y las que no, con el porqué
                    if (!publico) clienteReprogramar = turno.ClientId;
                }
            }

            var politica = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == user.BusinessId)
                .Select(b => new { b.MinAdvanceMinutes, b.BufferMinutes, b.MaxDaysAhead, b.SlotIntervalMin }).FirstAsync();
            var margen = TimeSpan.FromMinutes(politica.BufferMinutes);
            // Primer inicio que puede tomar el cliente y último día que puede reservar
            var desde = publico ? DateTime.Now.AddMinutes(politica.MinAdvanceMinutes) : DateTime.Now;
            var ultimoDia = publico ? DateTime.Today.AddDays(politica.MaxDaysAhead - 1) : DateTime.MaxValue;

            // Horas Valle de la empresa (en caché); solo importan cuando se consulta con servicio
            var valle = durationMin.HasValue && !(aCotizar && tramos.Count <= 1) ? await _valley.GetStateAsync(user.BusinessId) : null;

            var response = new AvailabilityResponseDto
            {
                UserId = userId,
                ServiceId = serviceId,
                DurationMin = durationMin
            };

            // Duración propia del primer servicio para el paso Automático (en un bloque, no la suma)
            int? serviceDur = durationMin.HasValue && tramos.Count > 1 ? tramos[0].Dur : durationMin;
            // Web: cada servicio del bloque (o el único) empieza en una jornada que permite
            bool TramosEnJornada(TimeSpan inicio) =>
                jornadasTramos.All(j => JornadasServicio.Permite(j.Jornadas, inicio + TimeSpan.FromMinutes(j.Offset)));

            for (var date = startDate; date <= endDate; date = date.AddDays(1))
            {
                var dayIntervals = await GetDayIntervalsAsync(userId, user.BusinessId, date, publico);
                var jornadaDia = dayIntervals.ToList();

                // Restar citas existentes de ese día
                var appointments = await _context.Appointments
                    .Where(a => a.UserId == userId
                        && a.AppointmentId != excludeAppointmentId
                        && !AppointmentFreeStatus.All.Contains(a.Status)
                        && a.DateTimeStart < date.AddDays(1) && a.DateTimeEnd > date)
                    .ToListAsync();

                // Lo libre de la jornada: menos los turnos, lo que ya pasó y lo que no alcanza para el servicio
                List<(TimeSpan Start, TimeSpan End)> Libre(List<(TimeSpan Start, TimeSpan End)> tramos)
                {
                    // Cada turno ocupa también el margen antes y después (no con los del mismo cliente: van seguidos)
                    foreach (var appt in appointments)
                    {
                        var m = clientId.HasValue && appt.ClientId == clientId.Value ? TimeSpan.Zero : margen;
                        var ini = appt.DateTimeStart.TimeOfDay - m;
                        tramos = SubtractInterval(tramos, ini < TimeSpan.Zero ? TimeSpan.Zero : ini, appt.DateTimeEnd.TimeOfDay + m);
                    }

                    // Lo que ya pasó (o no cumple la antelación mínima) no se ofrece; tampoco los días
                    // más allá del límite de la empresa
                    if (date < desde.Date || date > ultimoDia)
                        tramos.Clear();
                    else if (date == desde.Date)
                        tramos = SubtractInterval(tramos, TimeSpan.Zero, RoundUp5(desde.TimeOfDay));  // hoy: desde "ya mismo" (5 min)

                    // Filtrar por duración del servicio (si aplica)
                    if (durationMin.HasValue)
                        tramos = tramos.Where(i => (i.End - i.Start).TotalMinutes >= durationMin.Value).ToList();
                    return tramos;
                }
                dayIntervals = Libre(dayIntervals);

                var day = new AvailabilityDayDto
                {
                    Date = date,
                    Slots = dayIntervals
                        .Select(i => new AvailabilitySlotDto { Start = date + i.Start, End = date + i.End })
                        .ToList(),
                    TimeOff = await TimeOffLabelAsync(userId, date)
                };

                if (durationMin.HasValue)
                {
                    // La web ofrece las horas en fila con el intervalo de la empresa (Automático: según el servicio
                    // más corto de la persona más el margen); el panel, cada 15 min
                    // En la web, además, solo en las jornadas del servicio y con el paso de cada jornada
                    if (publico)
                    {
                        var jornadas = jornadasTramos.Count > 0 ? jornadasTramos[0].Jornadas : JornadasServicio.Todas;
                        int PasoDe(byte j) => IntervaloReservas.PasoWeb(politica.SlotIntervalMin,
                            serviciosPersona.Where(s => (JornadasServicio.Normal(s.Jornadas) & j) != 0).Select(s => s.Dur)
                                .Append(serviceDur ?? durationMin.Value), politica.BufferMinutes);
                        foreach (var t in IntervaloReservas.IniciosPorJornadas(dayIntervals, durationMin.Value, jornadas, PasoDe))
                            if (TramosEnJornada(t)) day.Starts.Add(date + t);
                    }
                    else
                        foreach (var t in IntervaloReservas.Inicios(dayIntervals, durationMin.Value, SlotStepMin))
                            day.Starts.Add(date + t);

                    // Servicio seguido (panel): la hora exacta en que termina otro turno del mismo cliente con esta
                    // persona también se ofrece (25 min → 8:25), aunque no caiga en el paso de 15
                    if (clientId.HasValue)
                    {
                        var dur = TimeSpan.FromMinutes(durationMin.Value);
                        foreach (var fin in appointments.Where(a => a.ClientId == clientId.Value && a.DateTimeEnd.Date == date).Select(a => a.DateTimeEnd.TimeOfDay))
                            if (dayIntervals.Any(i => fin >= i.Start && fin + dur <= i.End) && !day.Starts.Contains(date + fin)
                                && (!publico || TramosEnJornada(fin)))
                                day.Starts.Add(date + fin);
                        day.Starts.Sort();
                    }

                    if (valle != null)
                        foreach (var s in day.Starts)
                            if ((tramos.Count > 1 ? ValleBloque(valle, s, tramos) : _valley.Quote(valle, s, durationMin.Value)) is { Pct: > 0 } q) day.Valley.Add(q);
                }

                // Panel (2026-12-07): horas que solo impide el almuerzo de la persona; se agendan con advertencia
                if (!publico && durationMin.HasValue && date >= desde.Date
                    && await AlmuerzoDelDiaAsync(userId, user.BusinessId, date) is { } alm)
                {
                    var dur = TimeSpan.FromMinutes(durationMin.Value);
                    var sinAlmuerzo = Libre(await GetDayIntervalsAsync(userId, user.BusinessId, date, conAlmuerzo: false));
                    var libres = day.Starts.ToHashSet();
                    day.BreakStarts = IntervaloReservas.Inicios(sinAlmuerzo, durationMin.Value, SlotStepMin)
                        .Where(t => t < alm.Fin && t + dur > alm.Inicio).Select(t => date + t).Where(s => !libres.Contains(s)).ToList();
                    if (day.BreakStarts.Count > 0)
                        day.Break = AlmuerzoCruzado.De(user.Name, date, alm.Inicio, alm.Fin, DateTime.Now);
                }

                if (clienteReprogramar is Guid cliente && durationMin.HasValue && date >= desde.Date)
                    await HorasReprogramarAsync(day, date, jornadaDia, appointments, cliente, durationMin.Value, politica.BufferMinutes,
                        user.Name, date == desde.Date ? RoundUp5(desde.TimeOfDay) : TimeSpan.Zero);

                response.Days.Add(day);
            }

            return ServiceResult<AvailabilityResponseDto>.Ok(response);
        }

        // Reprogramar en el panel (2026-11-28): cada hora de la grilla (de a 15) donde el turno cabe en la jornada pero no
        // está libre: o sirve corriendo sus otros turnos del mismo cliente (ShiftStarts), o no y se dice por qué (Blocked)
        private async Task HorasReprogramarAsync(AvailabilityDayDto day, DateTime date, List<(TimeSpan Start, TimeSpan End)> jornada,
            List<Appointment> delDia, Guid cliente, int durMin, int margen, string persona, TimeSpan desde)
        {
            day.ShiftStarts = new();
            day.Blocked = new();
            var turnos = delDia.Select(x => new CorrimientoTurnos.Turno(x.AppointmentId, x.DateTimeStart, x.DateTimeEnd, x.ClientId,
                CorrimientoTurnos.Movible(x.Status))).ToList();
            var libres = day.Starts.ToHashSet();
            var dur = TimeSpan.FromMinutes(durMin);
            Dictionary<Guid, (string Cliente, string Servicio)>? nombres = null;
            var paso = TimeSpan.FromMinutes(SlotStepMin);
            for (var t = TimeSpan.FromMinutes(Math.Ceiling(desde.TotalMinutes / SlotStepMin) * SlotStepMin); t + dur <= TimeSpan.FromHours(24); t += paso)
            {
                var ini = date + t;
                var fin = ini + dur;
                if (libres.Contains(ini) || !CorrimientoTurnos.Cabe(jornada, ini, fin)) continue;
                var plan = CorrimientoTurnos.Planear(ini, fin, cliente, margen, turnos, (i, f) => CorrimientoTurnos.Cabe(jornada, i, f));
                if (plan.Ok)
                {
                    if (plan.Corridos.Count > 0) day.ShiftStarts.Add(new HoraConCorrimientoDto { Start = ini, Moves = plan.Corridos.Count });
                    continue;
                }
                nombres ??= await NombresTurnosAsync(delDia.Select(x => x.AppointmentId).ToList());
                day.Blocked.Add(Bloqueo(plan, ini, date, jornada, margen, persona, nombres));
            }
        }

        public async Task<Dictionary<Guid, (string Cliente, string Servicio)>> NombresTurnosAsync(List<Guid> ids) =>
            (await _context.Appointments.AsNoTracking().Where(x => ids.Contains(x.AppointmentId))
                .Select(x => new { x.AppointmentId, Cliente = x.Client.Name, Servicio = x.Service.Name }).ToListAsync())
            .ToDictionary(x => x.AppointmentId, x => (x.Cliente, x.Servicio));

        // Por qué no se puede a esa hora (lo comparten la disponibilidad, la vista previa y el 409 al guardar)
        public static HoraBloqueadaDto Bloqueo(CorrimientoTurnos.Plan plan, DateTime ini, DateTime dia, List<(TimeSpan Start, TimeSpan End)> jornada,
            int margen, string persona, IReadOnlyDictionary<Guid, (string Cliente, string Servicio)> nombres)
        {
            if (plan.Bloquea is { } b)
            {
                var (cli, ser) = nombres.TryGetValue(b.Id, out var n) ? n : ("otro cliente", "otro servicio");
                return new HoraBloqueadaDto
                {
                    Start = ini, Kind = "OtherClient", AppointmentId = b.Id, ClientName = cli, ServiceName = ser, From = b.Ini, To = b.Fin,
                    Reason = CorrimientoTurnos.TextoBloqueo(cli, ser, b.Ini, b.Fin, persona, plan.SoloMargen, margen)
                };
            }
            var c = plan.FueraDeHorario!;
            var (cliente, servicio) = nombres.TryGetValue(c.Id, out var m) ? m : ("el cliente", "su otro servicio");
            var cierre = CorrimientoTurnos.Cierre(dia, jornada, c.Ini);
            return new HoraBloqueadaDto
            {
                Start = ini, Kind = "AfterClose", AppointmentId = c.Id, ClientName = cliente, ServiceName = servicio, From = c.Ini, To = c.Fin,
                CloseAt = cierre, Reason = CorrimientoTurnos.TextoCierre(servicio, c.Fin, persona, cierre)
            };
        }

        /// <summary>Tramos en que la persona atiende ese día (horario, pausa, horas extra; sin restar turnos). Panel.</summary>
        public Task<List<(TimeSpan Start, TimeSpan End)>> JornadaAsync(Guid userId, Guid businessId, DateTime date) =>
            GetDayIntervalsAsync(userId, businessId, date);

        // Horas Valle de un bloque de servicios seguidos: cada tramo se cotiza en su hora y el % que se muestra es
        // el descuento total sobre la suma de los precios (al reservar, cada turno guarda el suyo).
        private ValleyQuoteDto? ValleBloque(ValleyStateDto valle, DateTime inicio, List<(int Dur, decimal Precio)> tramos)
        {
            decimal lista = 0, descuento = 0;
            var t = inicio;
            foreach (var (dur, precio) in tramos)
            {
                var q = _valley.Quote(valle, t, dur);
                lista += precio;
                descuento += precio * (q?.Pct ?? 0) / 100m;
                t = t.AddMinutes(dur);
            }
            if (lista <= 0 || descuento <= 0) return null;
            var pct = (int)Math.Round(descuento * 100m / lista, MidpointRounding.AwayFromZero);
            return pct <= 0 ? null : new ValleyQuoteDto { Start = inicio, Pct = pct, BasePct = pct, OverlapPct = 100, Full = false };
        }

        /// <summary>
        /// Para reservar: quién presta el servicio y a qué horas puede empezar ese día.
        /// Con <paramref name="bloque"/> (servicios seguidos): solo quien presta todos y con el bloque completo libre.
        /// </summary>
        public async Task<ServiceResult<List<StaffAvailabilityDto>>> GetServiceAvailabilityAsync(Guid businessId, Guid serviceId, DateTime date, bool publico = false, Guid? excludeAppointmentId = null, IReadOnlyList<Guid>? bloque = null, Guid? clientId = null, int? duracionAjustada = null)
        {
            if (bloque != null && bloque.Count < 2) bloque = null;
            if (bloque != null)
            {
                serviceId = bloque[0];
                var distintos = bloque.Distinct().ToList();
                var activos = await _context.Services.CountAsync(s => distintos.Contains(s.ServiceId) && s.BusinessId == businessId && s.Active);
                if (activos != distintos.Count)
                    return ServiceResult<List<StaffAvailabilityDto>>.NotFound("Uno de los servicios no existe o está desactivado.");
            }
            var service = await _context.Services.AsNoTracking()
                .FirstOrDefaultAsync(s => s.ServiceId == serviceId && s.BusinessId == businessId && s.Active);
            if (service == null)
                return ServiceResult<List<StaffAvailabilityDto>>.NotFound("El servicio no existe o está desactivado.");

            var staff = await _context.UserServices.AsNoTracking()
                .Where(us => us.ServiceId == serviceId && us.User.Active && us.User.IsWorker && us.User.BusinessId == businessId
                    && (!publico || us.User.ShowOnWeb))
                .Select(us => new { us.UserId, us.User.Name })
                .OrderBy(u => u.Name)
                .ToListAsync();
            if (bloque != null)
            {
                // Solo quien presta todos los servicios del bloque
                var distintos = bloque.Distinct().ToList();
                var todos = await _context.UserServices.AsNoTracking()
                    .Where(us => distintos.Contains(us.ServiceId))
                    .GroupBy(us => us.UserId).Where(g => g.Count() == distintos.Count).Select(g => g.Key).ToListAsync();
                staff = staff.Where(u => todos.Contains(u.UserId)).ToList();
            }

            var result = new List<StaffAvailabilityDto>();
            foreach (var u in staff)
            {
                var day = await GetAvailableSlotsAsync(u.UserId, serviceId, date.Date, date.Date, publico, excludeAppointmentId, bloque, clientId, duracionAjustada);
                var d = day.Data?.Days.FirstOrDefault();
                result.Add(new StaffAvailabilityDto
                {
                    UserId = u.UserId,
                    Name = u.Name,
                    Starts = d?.Starts ?? new List<DateTime>(),
                    TimeOff = d?.TimeOff,
                    Valley = d?.Valley ?? new List<ValleyQuoteDto>(),
                    ShiftStarts = d?.ShiftStarts,
                    Blocked = d?.Blocked,
                    BreakStarts = d?.BreakStarts,
                    Break = d?.Break
                });
            }
            return ServiceResult<List<StaffAvailabilityDto>>.Ok(result);
        }

        /// <summary>
        /// ¿El rango cabe en el horario del colaborador ese día (horario, almuerzo, excepciones,
        /// festivos y ausencias)? No mira otros turnos. Lo usa el cambio de servicio para avisar.
        /// </summary>
        public async Task<bool> FitsScheduleAsync(Guid userId, Guid businessId, DateTime start, DateTime end)
        {
            if (end.Date != start.Date && end.TimeOfDay != TimeSpan.Zero) return false;
            if (await TimeOffCoversAsync(userId, start, end)) return false;
            var intervalos = await GetDayIntervalsAsync(userId, businessId, start.Date);
            var fin = end.Date > start.Date ? TimeSpan.FromHours(24) : end.TimeOfDay;
            return intervalos.Any(i => start.TimeOfDay >= i.Start && fin <= i.End);
        }

        /// <summary>
        /// Calcula los intervalos libres de un día: horario de empresa ∩ horario del colaborador,
        /// menos el almuerzo del colaborador, aplicando luego las excepciones puntuales de ese día.
        /// Negocio sin BusinessSchedule configurado para ese día = cerrado (fail-safe).
        /// </summary>
        /// Horas extra: se suman aunque salgan del horario de la empresa. Si la empresa no atiende ese día
        /// (cerrado o festivo) solo cuentan para el panel (publico = false); la web no las ofrece.
        /// <param name="conAlmuerzo">false = sin restar el almuerzo (panel: qué horas solo impide el almuerzo).</param>
        private async Task<List<(TimeSpan Start, TimeSpan End)>> GetDayIntervalsAsync(Guid userId, Guid businessId, DateTime date, bool publico = false, bool conAlmuerzo = true)
        {
            // Un día dentro de un cierre contable vigente no recibe turnos: la web no lo ofrece
            // (el panel lo rechaza al reservar con el mensaje del cierre)
            if (publico && await _periodos.CierreEnAsync(businessId, date) != null)
                return new List<(TimeSpan, TimeSpan)>();

            // Cómo atiende la empresa esa fecha (horario semanal, festivos y fechas especiales) y la jornada de la persona
            var dia = await DiaEmpresa.DeAsync(_context, businessId, date);
            if (!dia.Abre && publico) return new List<(TimeSpan, TimeSpan)>(); // la web no ofrece nada; el panel, solo las horas extra

            var intervals = new List<(TimeSpan Start, TimeSpan End)>();
            if (dia.Abre)
            {
                var sigue = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.FollowsBusinessSchedule).FirstOrDefaultAsync();
                var dow = DiaEmpresa.DiaSemana(date);
                var userSchedule = await _context.UserSchedules.AsNoTracking()
                    .FirstOrDefaultAsync(s => s.UserId == userId && s.DayOfWeek == dow);
                // Almuerzo que rige: el que marcó para este día en Inicio o, si no, el fijo de su jornada (Almuerzo)
                userSchedule = conAlmuerzo
                    ? Almuerzo.Aplicar(userSchedule, (await Almuerzo.DelDiaAsync(_context, new[] { userId }, date)).TryGetValue(userId, out var alm) ? alm : null)
                    : Almuerzo.SinAlmuerzo(userSchedule);
                // Jornada regular, menos el almuerzo. Si ese día está libre queda vacía, pero se siguen sumando las
                // horas extra: "este domingo viene a cubrir".
                if (dia.Jornada(userId, sigue, userSchedule) is { } j)
                {
                    intervals.Add((j.Inicio, j.Fin));
                    if (j.PausaInicio is { } p1 && j.PausaFin is { } p2)
                        intervals = SubtractInterval(intervals, p1, p2);
                }
            }

            // Excepciones puntuales de ese día
            var exceptions = await _context.UserScheduleExceptions
                .AsNoTracking()
                .Where(e => e.UserId == userId && e.Date == date)
                .ToListAsync();

            // Excepción de día completo (IsAvailable=false, sin horario) -> sin huecos ese día
            if (exceptions.Any(e => !e.IsAvailable && string.IsNullOrWhiteSpace(e.StartTime) && string.IsNullOrWhiteSpace(e.EndTime)))
                return new List<(TimeSpan, TimeSpan)>();

            foreach (var ex in exceptions)
            {
                if (!TimeSpan.TryParse(ex.StartTime, out var exStart) ||
                    !TimeSpan.TryParse(ex.EndTime, out var exEnd) ||
                    exStart >= exEnd)
                    continue;

                if (!ex.IsAvailable)
                {
                    // Bloqueo puntual: se resta
                    intervals = SubtractInterval(intervals, exStart, exEnd);
                }
                else
                {
                    // Horas extra: se suman completas, también fuera del horario de la empresa
                    intervals.Add((exStart, exEnd));
                }
            }

            // Ausencias aprobadas: día completo, nada; por horas, se resta
            var timeOffs = await _context.TimeOffRequests.AsNoTracking()
                .Where(t => t.UserId == userId && t.Status == TimeOffStatus.Approved && t.StartDate <= date && t.EndDate >= date)
                .ToListAsync();

            foreach (var t in timeOffs)
            {
                if (!t.IsPartial) return new List<(TimeSpan, TimeSpan)>();
                if (TimeSpan.TryParse(t.StartTime, out var tIni) && TimeSpan.TryParse(t.EndTime, out var tFin))
                    intervals = SubtractInterval(intervals, tIni, tFin);
            }

            // Finalizó su día: desde esa hora no recibe más turnos (tampoco en horas extra)
            if (await DiaEmpresa.FinalizadoAsync(_context, userId, date) is { } termino)
                intervals = SubtractInterval(intervals, termino, TimeSpan.FromHours(24));

            return MergeIntervals(intervals);
        }

        /// <summary>
        /// Horas de inicio libres hoy para un turno exprés: cada 15 min de 5:00 a. m. a medianoche, más "ahora"
        /// (redondeado hacia abajo a 5 min). Incluye las que ya pasaron y las de fuera de la jornada (marcadas);
        /// quita las que chocan con otro turno (con el margen de la empresa) o con una ausencia aprobada.
        /// </summary>
        public async Task<List<ExpressSlotDto>> ExpressSlotsAsync(Guid businessId, Guid userId, int duracionMin, DateTime ahora)
        {
            // Hora "de pared" sin zona (como el resto de la API): DateTime.Now saldría con "-05:00"
            ahora = DateTime.SpecifyKind(ahora, DateTimeKind.Unspecified);
            var dia = ahora.Date;
            var margen = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.BufferMinutes).FirstAsync();
            var ocupados = await _context.Appointments.AsNoTracking()
                .Where(a => a.UserId == userId && !AppointmentFreeStatus.All.Contains(a.Status)
                            && a.DateTimeStart < dia.AddDays(1) && a.DateTimeEnd > dia)
                .Select(a => new { a.DateTimeStart, a.DateTimeEnd }).ToListAsync();
            var ausencias = await _context.TimeOffRequests.AsNoTracking()
                .Where(t => t.UserId == userId && t.Status == TimeOffStatus.Approved && t.StartDate <= dia && t.EndDate >= dia)
                .ToListAsync();
            // Jornada sin el almuerzo: una hora en el almuerzo sale como de la jornada, pero marcada (InBreak)
            var jornada = await GetDayIntervalsAsync(userId, businessId, dia, conAlmuerzo: false);
            var almuerzo = await AlmuerzoDelDiaAsync(userId, businessId, dia);

            var ahoraRedondo = dia.AddMinutes(Math.Floor(ahora.TimeOfDay.TotalMinutes / 5) * 5);
            // Huecos exactos (2026-11-26): también la hora en que queda libre tras cada turno (con el margen, a 5 min),
            // para no perder los minutos hasta la siguiente hora de 15 (turno hasta las 6:10 → 6:10)
            var finesExactos = ocupados.Select(a => a.DateTimeEnd.AddMinutes(margen))
                .Select(f => dia.AddMinutes(Math.Ceiling((f - dia).TotalMinutes / 5) * 5))
                .Where(f => f >= dia && f < dia.AddDays(1));
            var candidatos = Enumerable.Range(0, (24 - 5) * 4).Select(i => dia.AddHours(5).AddMinutes(i * 15))
                .Append(ahoraRedondo).Concat(finesExactos).Distinct().OrderBy(x => x);
            var r = new List<ExpressSlotDto>();
            foreach (var ini in candidatos)
            {
                var fin = ini.AddMinutes(duracionMin);
                if (fin > dia.AddDays(1)) continue;
                var desde = ini.AddMinutes(-margen);
                var hasta = fin.AddMinutes(margen);
                if (ocupados.Any(a => a.DateTimeStart < hasta && a.DateTimeEnd > desde)) continue;
                if (ausencias.Any(t => CubreAusencia(t, ini, fin))) continue;
                var finDia = fin.Date > dia ? TimeSpan.FromHours(24) : fin.TimeOfDay;
                r.Add(new ExpressSlotDto
                {
                    Start = ini,
                    InSchedule = jornada.Any(j => ini.TimeOfDay >= j.Start && finDia <= j.End),
                    InBreak = almuerzo is { } a && ini.TimeOfDay < a.Fin && finDia > a.Inicio,
                    Now = ini == ahoraRedondo
                });
            }
            return r;
        }

        public Task<int?> DuracionServicioAsync(Guid businessId, Guid serviceId) =>
            _context.Services.AsNoTracking().Where(s => s.ServiceId == serviceId && s.BusinessId == businessId && s.Active)
                .Select(s => (int?)s.DurationMin).FirstOrDefaultAsync();

        private static bool CubreAusencia(TimeOffRequest t, DateTime start, DateTime end)
        {
            if (!t.IsPartial) return true;
            if (!TimeSpan.TryParse(t.StartTime, out var a) || !TimeSpan.TryParse(t.EndTime, out var b)) return true;
            return start < t.StartDate + b && end > t.StartDate + a;
        }

        private async Task<bool> TimeOffCoversAsync(Guid userId, DateTime start, DateTime end)
        {
            var day = start.Date;
            var timeOffs = await _context.TimeOffRequests.AsNoTracking()
                .Where(t => t.UserId == userId && t.Status == TimeOffStatus.Approved && t.StartDate <= end.Date && t.EndDate >= day)
                .ToListAsync();

            return timeOffs.Any(t =>
            {
                if (!t.IsPartial) return true;
                if (!TimeSpan.TryParse(t.StartTime, out var a) || !TimeSpan.TryParse(t.EndTime, out var b)) return true;
                return start < t.StartDate + b && end > t.StartDate + a;
            });
        }

        private async Task<string?> TimeOffLabelAsync(Guid userId, DateTime date)
        {
            var t = await _context.TimeOffRequests.AsNoTracking()
                .Where(x => x.UserId == userId && x.Status == TimeOffStatus.Approved && x.StartDate <= date && x.EndDate >= date)
                .FirstOrDefaultAsync();
            if (t == null) return null;
            return t.IsPartial ? $"{t.Type} {t.StartTime}-{t.EndTime}" : t.Type;
        }

        /// <summary>
        /// Franjas de un día en que cada colaborador no recibe turnos (empresa cerrada, fuera de su jornada,
        /// pausa, bloqueos puntuales y ausencias aprobadas). Misma lógica que GetDayIntervalsAsync, pero
        /// conservando el porqué de cada franja para pintarla en la agenda.
        /// </summary>
        /// <param name="conMotivo">Usuarios de los que se puede mostrar el motivo libre (ausencias y bloqueos).</param>
        public async Task<List<AgendaUserBlocksDto>> GetAgendaBlocksAsync(Guid businessId, DateTime date, List<Guid>? userIds, Func<Guid, bool> conMotivo)
        {
            date = date.Date;
            // Sin lista: todo el equipo que atiende clientes
            userIds ??= await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == businessId && u.Active && u.IsWorker).Select(u => u.UserId).ToListAsync();
            var dia = TimeSpan.Zero;
            var finDia = TimeSpan.FromHours(24);
            AgendaBlockDto Bloque(TimeSpan ini, TimeSpan fin, string kind, string label, string? reason = null, string? tipo = null, bool completo = false) =>
                new() { Start = date + ini, End = date + fin, Kind = kind, Label = label, Reason = reason, TimeOffType = tipo, FullDay = completo };

            var dow = DiaEmpresa.DiaSemana(date);
            var diaEmpresa = await DiaEmpresa.DeAsync(_context, businessId, date);
            var abierto = diaEmpresa.Abre;
            var abre = diaEmpresa.Apertura;
            var cierra = diaEmpresa.Cierre;

            // Horas extra de ese día (pueden salir del horario de la empresa)
            var extrasDia = await _context.UserScheduleExceptions.AsNoTracking()
                .Where(e => userIds.Contains(e.UserId) && e.Date == date && e.IsAvailable).ToListAsync();
            List<(TimeSpan Start, TimeSpan End)> ExtrasDe(Guid u) => MergeIntervals(extrasDia
                .Where(e => e.UserId == u && TimeSpan.TryParse(e.StartTime, out _) && TimeSpan.TryParse(e.EndTime, out _))
                .Select(e => (TimeSpan.Parse(e.StartTime!), TimeSpan.Parse(e.EndTime!)))
                .Where(x => x.Item1 < x.Item2).ToList());
            string? NotaExtra(Guid u, TimeSpan ini, TimeSpan fin) => extrasDia.FirstOrDefault(e => e.UserId == u
                && TimeSpan.TryParse(e.StartTime, out var x) && TimeSpan.TryParse(e.EndTime, out var y) && x < fin && y > ini)?.Reason;

            // Partes de [desde, hasta) que no cubren las horas extra: ahí va "cerrado"; lo cubierto se marca "Horas extra"
            void Cerrado(AgendaUserBlocksDto r, TimeSpan desde, TimeSpan hasta, string etiqueta, bool completo, List<(TimeSpan Start, TimeSpan End)> extras)
            {
                if (desde >= hasta) return;
                var resto = new List<(TimeSpan Start, TimeSpan End)> { (desde, hasta) };
                foreach (var x in extras) resto = SubtractInterval(resto, x.Start, x.End);
                foreach (var c in resto) r.Blocks.Add(Bloque(c.Start, c.End, AgendaBlockKinds.Closed, etiqueta, completo: completo && extras.Count == 0));
                foreach (var x in extras)
                {
                    var a = x.Start > desde ? x.Start : desde;
                    var b = x.End < hasta ? x.End : hasta;
                    if (a < b) r.Blocks.Add(Bloque(a, b, AgendaBlockKinds.Extra, "Horas extra", NotaExtra(r.UserId, a, b)));
                }
            }

            if (!abierto)
            {
                // La empresa no atiende: quien tiene horas extra ese día atiende solo en ellas (se agenda desde el panel)
                var label = diaEmpresa.Etiqueta ?? "La empresa no atiende";
                var cerradoRes = new List<AgendaUserBlocksDto>();
                foreach (var u in userIds)
                {
                    var r = new AgendaUserBlocksDto { UserId = u };
                    Cerrado(r, dia, finDia, label, true, ExtrasDe(u));
                    cerradoRes.Add(r);
                }
                return cerradoRes;
            }

            var horarios = await _context.UserSchedules.AsNoTracking()
                .Where(s => userIds.Contains(s.UserId) && s.DayOfWeek == dow).ToListAsync();
            var siguen = (await _context.Users.AsNoTracking().Where(u => userIds.Contains(u.UserId) && u.FollowsBusinessSchedule)
                .Select(u => u.UserId).ToListAsync()).ToHashSet();
            // Almuerzo marcado para este día en Inicio (manda sobre el fijo)
            var almuerzosDia = await Almuerzo.DelDiaAsync(_context, userIds, date);
            var finalizados = await _context.UserDayEnds.AsNoTracking()
                .Where(d => userIds.Contains(d.UserId) && d.Date == date && d.UndoneAt == null)
                .OrderBy(d => d.CreatedAt).ToListAsync();
            var excepciones = await _context.UserScheduleExceptions.AsNoTracking()
                .Where(e => userIds.Contains(e.UserId) && e.Date == date).ToListAsync();
            var ausencias = await _context.TimeOffRequests.AsNoTracking()
                .Where(t => userIds.Contains(t.UserId) && t.Status == TimeOffStatus.Approved && t.StartDate <= date && t.EndDate >= date)
                .ToListAsync();

            var resultado = new List<AgendaUserBlocksDto>();
            foreach (var userId in userIds)
            {
                var motivo = conMotivo(userId);
                var r = new AgendaUserBlocksDto { UserId = userId };
                resultado.Add(r);

                // Antes de abrir y después de cerrar la empresa (por si la agenda se amplía por un turno fuera de hora)
                // Las horas extra fuera de ese horario quedan como "Horas extra" en vez de "Empresa cerrada"
                var extrasU = ExtrasDe(userId);
                Cerrado(r, dia, abre, "Empresa cerrada", false, extrasU);
                Cerrado(r, cierra, finDia, "Empresa cerrada", false, extrasU);

                // Fecha especial abierta solo para algunos: quien no está elegido no trabaja (salvo sus horas extra)
                if (!diaEmpresa.Trabaja(userId))
                {
                    var especial = diaEmpresa.Especial?.Reason;
                    Cerrado(r, abre, cierra, string.IsNullOrWhiteSpace(especial) ? "No trabaja este día" : $"No trabaja: {especial}", true, extrasU);
                    continue;
                }

                // Finalizó su día: de esa hora al cierre (se pinta encima de lo demás)
                var fin = finalizados.LastOrDefault(d => d.UserId == userId);
                if (fin != null && fin.EndedAt.TimeOfDay < cierra)
                {
                    var desde = fin.EndedAt.TimeOfDay > abre ? fin.EndedAt.TimeOfDay : abre;
                    r.Blocks.Add(Bloque(desde, cierra, AgendaBlockKinds.DayEnded, $"Terminó su día a las {fin.EndedAt.ToString("h:mm tt", new System.Globalization.CultureInfo("es-CO"))}"));
                }

                // Ausencia aprobada de día completo: todo el horario de la empresa
                var completa = ausencias.FirstOrDefault(t => t.UserId == userId && !t.IsPartial);
                if (completa != null)
                {
                    r.Blocks.Add(Bloque(abre, cierra, AgendaBlockKinds.TimeOff, completa.Type, motivo ? completa.Reason : null, completa.Type, true));
                    continue;
                }

                var exUsuario = excepciones.Where(e => e.UserId == userId).ToList();
                var exDiaCompleto = exUsuario.FirstOrDefault(e => !e.IsAvailable && string.IsNullOrWhiteSpace(e.StartTime) && string.IsNullOrWhiteSpace(e.EndTime));
                if (exDiaCompleto != null)
                {
                    r.Blocks.Add(Bloque(abre, cierra, AgendaBlockKinds.Exception, "No trabaja hoy", motivo ? exDiaCompleto.Reason : null, completo: true));
                    continue;
                }

                // Jornada: la de la persona ese día (DiaEmpresa.Jornada), más las horas extra de ese día
                var semanal = horarios.FirstOrDefault(s => s.UserId == userId);
                var h = Almuerzo.Aplicar(semanal, almuerzosDia.TryGetValue(userId, out var almDia) ? almDia : null);
                var trabaja = new List<(TimeSpan Start, TimeSpan End)>();
                (TimeSpan Start, TimeSpan End)? pausa = null;
                if (diaEmpresa.Jornada(userId, siguen.Contains(userId), h) is { } jor)
                {
                    trabaja.Add((jor.Inicio, jor.Fin));
                    if (jor.PausaInicio is { } pi && jor.PausaFin is { } pf) pausa = (pi, pf);
                }
                foreach (var ex in exUsuario.Where(e => e.IsAvailable))
                    if (TimeSpan.TryParse(ex.StartTime, out var eIni) && TimeSpan.TryParse(ex.EndTime, out var eFin))
                    {
                        var a = eIni > abre ? eIni : abre;
                        var b = eFin < cierra ? eFin : cierra;
                        if (a < b) trabaja.Add((a, b));
                    }
                trabaja = MergeIntervals(trabaja);

                // Fuera de jornada = horario de la empresa menos lo que trabaja
                var fuera = new List<(TimeSpan Start, TimeSpan End)> { (abre, cierra) };
                foreach (var t in trabaja) fuera = SubtractInterval(fuera, t.Start, t.End);
                var etiquetaFuera = trabaja.Count == 0 ? "Día libre" : "Fuera de horario";
                foreach (var f in fuera)
                    r.Blocks.Add(Bloque(f.Start, f.End, AgendaBlockKinds.OutOfSchedule, etiquetaFuera, completo: trabaja.Count == 0));

                if (pausa is { } p)
                {
                    // Una hora extra encima de la pausa la deja libre
                    var resto = new List<(TimeSpan Start, TimeSpan End)> { p };
                    foreach (var ex in exUsuario.Where(e => e.IsAvailable))
                        if (TimeSpan.TryParse(ex.StartTime, out var eIni) && TimeSpan.TryParse(ex.EndTime, out var eFin))
                            resto = SubtractInterval(resto, eIni, eFin);
                    foreach (var x in resto) r.Blocks.Add(Bloque(x.Start, x.End, AgendaBlockKinds.Break, "Almuerzo"));
                }

                foreach (var ex in exUsuario.Where(e => !e.IsAvailable))
                    if (TimeSpan.TryParse(ex.StartTime, out var eIni) && TimeSpan.TryParse(ex.EndTime, out var eFin) && eIni < eFin)
                        r.Blocks.Add(Bloque(eIni, eFin, AgendaBlockKinds.Exception, "Bloqueado", motivo ? ex.Reason : null));

                foreach (var t in ausencias.Where(t => t.UserId == userId && t.IsPartial))
                    if (TimeSpan.TryParse(t.StartTime, out var tIni) && TimeSpan.TryParse(t.EndTime, out var tFin) && tIni < tFin)
                        r.Blocks.Add(Bloque(tIni, tFin, AgendaBlockKinds.TimeOff, t.Type, motivo ? t.Reason : null, t.Type));
            }
            return resultado;
        }

        // Redondea hacia arriba a 5 min (10:07 pasa a 10:10): la primera hora de hoy es "ya mismo"
        private static TimeSpan RoundUp5(TimeSpan t) => TimeSpan.FromMinutes(Math.Ceiling(t.TotalMinutes / 5) * 5);

        private static List<(TimeSpan Start, TimeSpan End)> SubtractInterval(
            List<(TimeSpan Start, TimeSpan End)> intervals, TimeSpan cutStart, TimeSpan cutEnd)
        {
            var result = new List<(TimeSpan Start, TimeSpan End)>();

            foreach (var (start, end) in intervals)
            {
                if (cutEnd <= start || cutStart >= end)
                {
                    // Sin cruce con el bloque a restar
                    result.Add((start, end));
                    continue;
                }

                if (cutStart > start)
                    result.Add((start, cutStart));

                if (cutEnd < end)
                    result.Add((cutEnd, end));
            }

            return result.Where(i => i.Start < i.End).ToList();
        }

        private static List<(TimeSpan Start, TimeSpan End)> MergeIntervals(List<(TimeSpan Start, TimeSpan End)> intervals)
        {
            var sorted = intervals.Where(i => i.Start < i.End).OrderBy(i => i.Start).ToList();
            var merged = new List<(TimeSpan Start, TimeSpan End)>();

            foreach (var interval in sorted)
            {
                if (merged.Count > 0 && interval.Start <= merged[^1].End)
                {
                    var last = merged[^1];
                    merged[^1] = (last.Start, interval.End > last.End ? interval.End : last.End);
                }
                else
                {
                    merged.Add(interval);
                }
            }

            return merged;
        }
    }
}
