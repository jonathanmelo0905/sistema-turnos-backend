using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Contabilidad;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class AppointmentService : IAppointmentService
    {
        private const int MaxRangeDays = 62;

        private readonly AgendaProDbContext _context;
        private readonly AvailabilityService _availabilityService;
        private readonly ILogger<AppointmentService> _logger;
        private readonly INotificationService _notify;
        private readonly IValleyService _valley;
        private readonly ICorreoCitasService _correos;
        private readonly IPeriodosCerrados _periodos;

        // Protocolo de bloqueo contable (REGLAS-CONTABLES §10.1): todo lo que cambia la producción de un periodo
        // (reservar, completar, cancelar, reprogramar, cambiar servicio, aprobar) toma el mismo candado de empresa que los cierres
        private readonly IBloqueoContable _bloqueo;

        public AppointmentService(AgendaProDbContext context, AvailabilityService availabilityService, ILogger<AppointmentService> logger, INotificationService notify, IValleyService valley, ICorreoCitasService correos, IPeriodosCerrados periodos, IBloqueoContable bloqueo)
        {
            _bloqueo = bloqueo;
            _periodos = periodos;
            _context = context;
            _availabilityService = availabilityService;
            _logger = logger;
            _notify = notify;
            _valley = valley;
            _correos = correos;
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

            var detail = new AppointmentDetailDto { History = history, ClientVisits = visits };
            foreach (var p in typeof(AppointmentDto).GetProperties()) p.SetValue(detail, p.GetValue(a));
            return detail;
        }

        // ---------------------------------------------------------------- Reservar

        // actualizarContacto: si el "cliente nuevo" coincide con uno existente, se le actualiza el teléfono
        // o el correo. Desde el panel solo con clients.contacts.view (si no, cualquiera podría cambiarle
        // el número a un cliente y quedarse con sus avisos).
        public async Task<ServiceResult<AppointmentDto>> BookAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, bool actualizarContacto = true)
        {
            var business = await _context.Businesses.AsNoTracking().FirstOrDefaultAsync(b => b.BusinessId == businessId);
            if (business == null) return ServiceResult<AppointmentDto>.NotFound("Negocio no encontrado.");
            if (business.PruebaVencida(FechaColombia.Hoy))
                return ServiceResult<AppointmentDto>.BadRequest("Terminó la prueba gratis: mientras se registra el primer pago no se pueden agendar turnos nuevos. Los turnos que ya tienes siguen igual.");
            if (business.EstaPausada(DateTime.UtcNow))
                return ServiceResult<AppointmentDto>.BadRequest("El servicio de la empresa está en pausa: por ahora no se pueden agendar turnos nuevos. Los turnos que ya tienes siguen igual.");

            // Un periodo cerrado no recibe turnos nuevos (luego no podrían finalizarse ni cobrarse)
            var bloqueoReserva = await _periodos.BloqueoAsync(businessId, dto.Start, "Esa fecha");
            if (bloqueoReserva != null) return ServiceResult<AppointmentDto>.Conflict(bloqueoReserva);

            var service = await _context.Services.AsNoTracking()
                .FirstOrDefaultAsync(s => s.ServiceId == dto.ServiceId && s.BusinessId == businessId);
            if (service == null) return ServiceResult<AppointmentDto>.NotFound("El servicio no existe en esta empresa.");

            var staffOk = await _context.Users.AnyAsync(u => u.UserId == dto.UserId && u.BusinessId == businessId && u.Active && u.IsWorker);
            if (!staffOk) return ServiceResult<AppointmentDto>.NotFound("El colaborador no existe, está inactivo o no atiende clientes.");

            // Cliente existente o nuevo (si el teléfono ya existe en la empresa, se reutiliza)
            // Segundos enteros: Appointments.CreatedAt es datetime sin fracciones en MySQL (tabla heredada)
            // y Clients.CreatedAt es datetime(6); así las dos guardan el mismo valor
            var ahora = DateTime.UtcNow;
            ahora = new DateTime(ahora.Ticks - ahora.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            var clientResult = await ResolveClientAsync(businessId, dto, actualizarContacto, ahora);
            if (!clientResult.Success) return ServiceResult<AppointmentDto>.BadRequest(clientResult.Error!);
            var clientId = clientResult.Data;

            var start = dto.Start;
            var end = start.AddMinutes(service.DurationMin);

            var validacion = await _availabilityService.IsUserAvailable(dto.UserId, start, end, dto.ServiceId);
            var outOfHours = false;
            if (!validacion.Status)
            {
                if (validacion.Reason == AvailabilityReason.OutOfSchedule && business.AllowOutOfHoursBooking)
                    outOfHours = true;
                else if (validacion.Reason == AvailabilityReason.OverlapsAppointment)
                    return ServiceResult<AppointmentDto>.Conflict(await ChoqueColaboradorAsync(dto.UserId, start, end, null));
                else
                    return ServiceResult<AppointmentDto>.BadRequest(validacion.Mensaje);
            }

            // 🔒 Sección crítica: el chequeo de solapamiento y el INSERT van en la misma transacción
            // con SELECT ... FOR UPDATE, para que dos reservas simultáneas no tomen el mismo hueco.
            // Horas Valle: el descuento lo calcula siempre el servidor (no se confía en el del cliente)
            var valle = outOfHours ? null : await _valley.QuoteAsync(businessId, start, service.DurationMin);
            var descuento = valle?.Pct > 0 ? valle.Pct : (int?)null;
            var precio = descuento.HasValue ? Dinero.Redondear(service.Price * (100 - descuento.Value) / 100m) : service.Price;

            await using var tx = await _context.Database.BeginTransactionAsync();
            await using (var b = await _bloqueo.EntrarAsync(businessId, (dto.Start, "Esa fecha")))
                if (b.Bloqueado) { await tx.RollbackAsync(); return ServiceResult<AppointmentDto>.Conflict(b.Error!); }
            var conflict = await LockConflictsAsync(dto.UserId, clientId, dto.ServiceId, start, end, null);
            if (conflict != null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict(conflict);
            }

            var appointment = new Appointment
            {
                AppointmentId = Guid.NewGuid(),
                BusinessId = businessId,
                ClientId = clientId,
                UserId = dto.UserId,
                serviceId = dto.ServiceId,
                DateTimeStart = start,
                DateTimeEnd = end,
                Price = precio,
                ListPrice = service.Price,
                ValleyDiscountPct = descuento,
                Notes =string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                Source = source,
                CreatedByUserId = byUserId,
                Status = outOfHours ? AppointmentStatus.PendingOutOfHours : AppointmentStatus.Pending,
                // Igual que Client.CreatedAt si el cliente se creó aquí (ContactoCliente lo usa)
                CreatedAt = ahora
            };
            _context.Appointments.Add(appointment);
            AddHistory(appointment.AppointmentId, "Created", null, appointment.Status, byUserId,
                outOfHours ? "Fuera del horario del colaborador: requiere aprobación." : null);

            var clienteNombre = await _context.Clients.Where(c => c.ClientId == clientId).Select(c => c.Name).FirstOrDefaultAsync();
            var cuando = $"{start:dddd d 'de' MMMM, h:mm tt}";
            var enlace = $"turnos?fecha={start:yyyy-MM-dd}";
            if (source == "Web")
                await _notify.NotifyAsync(businessId, (await _notify.OwnersAsync(businessId)).Append(dto.UserId),
                    NotificationTypes.WebBooking, $"Nueva reserva en línea: {clienteNombre}", $"{service.Name} · {cuando}", enlace, appointment.AppointmentId, byUserId);
            if (outOfHours)
                await _notify.NotifyAsync(businessId, (await _notify.WithPermissionAsync(businessId, PermissionCodes.FlexibilityApprove)).Append(dto.UserId),
                    NotificationTypes.OutOfHours, "Turno fuera de horario por aprobar", $"{clienteNombre} · {service.Name} · {cuando}", enlace, appointment.AppointmentId, byUserId);

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Turno {Id} reservado ({Source}) para {UserId} a las {Start}.", appointment.AppointmentId, source, dto.UserId, start);
            // La reserva web la confirma PublicService, después de completar el correo del cliente
            if (source != "Web") await _correos.EnviarAsync(appointment.AppointmentId, TipoCorreoCita.Confirmacion);
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, appointment.AppointmentId))!);
        }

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
            var validacion = await _availabilityService.IsUserAvailable(newUserId, start, end, a.serviceId, id);
            var outOfHours = false;
            // Guid.Empty = lo reprograma el cliente desde la web: solo horas dentro del horario
            var porCliente = byUserId == Guid.Empty;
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
            var conflict = await LockConflictsAsync(newUserId, a.ClientId, a.serviceId, start, end, id);
            if (conflict != null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict(conflict);
            }

            var oldStart = a.DateTimeStart;
            var oldUser = a.UserId;
            var oldStatus = a.Status;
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
                var pct = business.ValleyOnReschedule && !outOfHours
                    ? (await _valley.QuoteAsync(businessId, start, (int)duration.TotalMinutes))?.Pct
                    : null;
                a.ValleyDiscountPct = pct is > 0 ? pct : null;
                a.Price = a.ValleyDiscountPct.HasValue ? Dinero.Redondear(lista.Value * (100 - a.ValleyDiscountPct.Value) / 100m) : lista;
                a.ListPrice = lista;
            }
            // Un turno movido vuelve a quedar por confirmar con el cliente
            a.Status = outOfHours ? AppointmentStatus.PendingOutOfHours : AppointmentStatus.Pending;

            var cambio = newUserId != oldUser ? "Reassigned" : "Rescheduled";
            var nota = $"Antes: {oldStart:dd/MM/yyyy HH:mm}" + (string.IsNullOrWhiteSpace(dto.Note) ? "" : $" · {dto.Note.Trim()}");
            AddHistory(id, cambio, oldStatus, a.Status, byUserId, nota);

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
            }

            await _context.SaveChangesAsync();
            await tx.CommitAsync();

            _logger.LogInformation("Turno {Id} {Accion} por {By}.", id, cambio, byUserId);
            await _correos.EnviarAsync(id, TipoCorreoCita.Reprogramacion,
                $"Antes era el {oldStart.ToString("dddd d 'de' MMMM 'a las' h:mm tt", new System.Globalization.CultureInfo("es-CO"))}.");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        // ---------------------------------------------------------------- Cambiar servicio

        private static readonly System.Globalization.CultureInfo EsCo = new("es-CO");

        private sealed record PlanCambio(Appointment Turno, Service Servicio, ChangeServicePreviewDto Vista, List<(Appointment Turno, DateTime Ini, DateTime Fin)> Corridos);

        // Calcula el cambio sin guardar: nuevo fin, precios, choques y el plan para correr los siguientes
        private async Task<ServiceResult<PlanCambio>> PlanCambioServicioAsync(Guid businessId, Guid id, Guid serviceId)
        {
            var a = await _context.Appointments.FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<PlanCambio>.NotFound("Turno no encontrado.");
            if (AppointmentStatus.IsClosed(a.Status))
                return ServiceResult<PlanCambio>.BadRequest("Este turno ya está cerrado: no se puede cambiar el servicio.");

            var service = await _context.Services.AsNoTracking().FirstOrDefaultAsync(s => s.ServiceId == serviceId && s.BusinessId == businessId);
            if (service == null) return ServiceResult<PlanCambio>.NotFound("El servicio no existe en esta empresa.");
            if (!service.Active) return ServiceResult<PlanCambio>.BadRequest("Ese servicio está desactivado.");
            if (service.ServiceId == a.serviceId) return ServiceResult<PlanCambio>.BadRequest("El turno ya tiene ese servicio.");
            if (!await _context.UserServices.AnyAsync(us => us.UserId == a.UserId && us.ServiceId == serviceId))
                return ServiceResult<PlanCambio>.BadRequest("Quien atiende este turno no presta ese servicio.");

            var margen = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.BufferMinutes).FirstAsync();
            var start = a.DateTimeStart;
            var newEnd = start.AddMinutes(service.DurationMin);

            // Los siguientes turnos del mismo colaborador ese día (los que pueden pisarse)
            var finDia = start.Date.AddDays(1);
            var siguientes = await _context.Appointments
                .Include(x => x.Client).Include(x => x.Service)
                .Where(x => x.UserId == a.UserId && x.AppointmentId != id && x.BusinessId == businessId
                    && x.Status != AppointmentStatus.Cancelled && x.Status != AppointmentStatus.RejectedOutOfHours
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
                EndsOutOfSchedule = !await _availabilityService.FitsScheduleAsync(a.UserId, businessId, start, newEnd)
            };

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
            if (a.Status != AppointmentStatus.PendingOutOfHours)
            {
                var pct = (await _valley.QuoteAsync(businessId, start, service.DurationMin))?.Pct;
                if (pct is > 0)
                {
                    vista.ValleyPct = pct;
                    vista.ValleyPrice = Dinero.Redondear(service.Price * (100 - pct.Value) / 100m);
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
                .Select(x => new { x.UserId, x.DateTimeStart }).FirstOrDefaultAsync();
            if (ref0 == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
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

            if (vista.Conflicts.Count > 0 && dto.Overlap == null)
            {
                await tx.RollbackAsync();
                return ServiceResult<AppointmentDto>.Conflict($"El nuevo servicio se pisa con {vista.Conflicts.Count} turno(s). Elige si dejarlos solapados o correrlos.");
            }

            // Turno principal: servicio, fin y precio
            var antes = await _context.Services.Where(s => s.ServiceId == a.serviceId).Select(s => s.Name).FirstOrDefaultAsync();
            var notaAntes = $"Antes: {antes} · {vista.OldDurationMin} min" + (a.Price.HasValue ? $" · {a.Price.Value.ToString("C0", EsCo)}" : "");
            a.serviceId = service.ServiceId;
            a.DateTimeEnd = vista.NewEnd;
            var conValle = dto.ApplyValley && vista.ValleyPct.HasValue;
            a.ListPrice = service.Price;
            a.ValleyDiscountPct = conValle ? vista.ValleyPct : null;
            a.Price = conValle ? vista.ValleyPrice : service.Price;
            a.UpdatedAt = DateTime.UtcNow;

            // Lo ya cobrado no puede quedar por encima del nuevo total (servicio + adicionales)
            var cobrado = await _context.AppointmentPayments.Where(p => p.AppointmentId == id && p.VoidedAt == null)
                .SumAsync(p => (decimal?)p.Amount) ?? 0;
            if (cobrado > 0)
            {
                var adicionales = await _context.AppointmentExtras.Where(x => x.AppointmentId == id && x.VoidedAt == null)
                    .SumAsync(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0;
                var nuevoTotal = (a.Price ?? 0) + adicionales;
                if (cobrado > nuevoTotal)
                {
                    await tx.RollbackAsync();
                    return ServiceResult<AppointmentDto>.Conflict(
                        $"Ya se cobraron {cobrado.ToString("C0", EsCo)} y con el nuevo servicio el total sería {nuevoTotal.ToString("C0", EsCo)}. Anula primero el cobro que sobra.");
                }
            }

            var solape = vista.Conflicts.Count == 0 ? ""
                : dto.Overlap == "Shift" ? $" · Se corrieron {corridos.Count} turno(s)"
                : $" · Quedó solapado con {vista.Conflicts.Count} turno(s)";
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
            if (!AppointmentStatus.CanMove(a.Status, to))
                return ServiceResult<AppointmentDto>.BadRequest($"No se puede pasar un turno de «{a.Status}» a «{to}».");

            var now = DateTime.Now;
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
            if (to == AppointmentStatus.Cancelled && !porCliente)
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
            if (to == AppointmentStatus.InProgress) a.StartedAt = now;
            if (to == AppointmentStatus.Completed) a.CompletedAt = now;
            if (to == AppointmentStatus.Cancelled) a.CancelReason = dto.Note!.Trim();

            AddHistory(id, "Status", from, to, byUserId, dto.Note);
            await _context.SaveChangesAsync();
            await bloqueo.ConfirmarAsync();

            _logger.LogInformation("Turno {Id}: {From} → {To} por {By}.", id, from, to, byUserId);
            if (to == AppointmentStatus.Cancelled)
                await _correos.EnviarAsync(id, TipoCorreoCita.Cancelacion, porCliente ? null : $"Motivo: {dto.Note!.Trim()}");
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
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

            appointment.Status = AppointmentStatus.RejectedOutOfHours;
            AddHistory(id, "Status", AppointmentStatus.PendingOutOfHours, AppointmentStatus.RejectedOutOfHours, callerId, "Rechazado fuera de horario.");
            await _context.SaveChangesAsync();

            _logger.LogInformation("Cita {AppointmentId} rechazada (fuera de horario) por {CallerId}.", id, callerId);
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(appointment.BusinessId, id))!);
        }

        // ---------------------------------------------------------------- Avisar al cliente

        public async Task<List<AppointmentDto>> ToContactAsync(Guid businessId, Guid? userId)
        {
            var query = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.NeedsContact && a.DateTimeEnd >= DateTime.Today);
            if (userId.HasValue) query = query.Where(a => a.UserId == userId.Value);
            return await query.OrderBy(a => a.DateTimeStart).Select(Projection()).ToListAsync();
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

        private async Task<ServiceResult<Guid>> ResolveClientAsync(Guid businessId, AppointmentBookDto dto, bool actualizarContacto, DateTime ahora)
        {
            if (dto.ClientId.HasValue)
            {
                var ok = await _context.Clients.AnyAsync(c => c.ClientId == dto.ClientId && c.BusinessId == businessId);
                return ok ? ServiceResult<Guid>.Ok(dto.ClientId.Value) : ServiceResult<Guid>.BadRequest("El cliente no pertenece a esta empresa.");
            }

            if (dto.NewClient == null || string.IsNullOrWhiteSpace(dto.NewClient.Name))
                return ServiceResult<Guid>.BadRequest("Indica el cliente: elige uno existente o escribe su nombre.");
            if (string.IsNullOrWhiteSpace(dto.NewClient.Phone) && string.IsNullOrWhiteSpace(dto.NewClient.Email))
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
                    && a.Status != "Cancelled" && a.Status != "RejectedOutOfHours"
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

        private async Task<string?> LockConflictsAsync(Guid userId, Guid clientId, Guid serviceId, DateTime start, DateTime end, Guid? excludeId)
        {
            var exclude = excludeId ?? Guid.Empty;
            var locked = await _context.Appointments
                .FromSqlInterpolated($@"
                    SELECT * FROM Appointments
                    WHERE Status <> 'Cancelled' AND Status <> 'RejectedOutOfHours'
                      AND AppointmentId <> {exclude}
                      AND (UserId = {userId} OR ClientId = {clientId})
                      AND DateTimeStart < {end}
                      AND DateTimeEnd > {start}
                    FOR UPDATE")
                .IgnoreQueryFilters()
                .ToListAsync();

            var delColaborador = locked.Where(a => a.UserId == userId).OrderBy(a => a.DateTimeStart).FirstOrDefault();
            if (delColaborador != null)
            {
                var nombre = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.Name).FirstOrDefaultAsync();
                return nombre == null
                    ? "El colaborador ya tiene un turno en ese horario."
                    : ConPunto($"{nombre} ya tiene un turno {Rango(delColaborador.DateTimeStart, delColaborador.DateTimeEnd)}");
            }

            // El cliente solo puede estar en dos turnos a la vez si son servicios distintos y todos permiten
            // simultaneidad (pueden empezar a horas distintas). El mensaje dice con cuál choca y por qué.
            var delCliente = locked.Where(a => a.ClientId == clientId).OrderBy(a => a.DateTimeStart).ToList();
            if (delCliente.Count == 0) return null;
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
                return $"El cliente ya tiene {otro?.Name ?? "un turno"} {Rango(a.DateTimeStart, a.DateTimeEnd)}{con}. {porque}";
            }
            return null;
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

        private static System.Linq.Expressions.Expression<Func<Appointment, AppointmentDto>> Projection() => a => new AppointmentDto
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
            DateTimeStart = a.DateTimeStart,
            DateTimeEnd = a.DateTimeEnd,
            Status = a.Status,
            Notes = a.Notes,
            CancelReason = a.CancelReason,
            Source = a.Source,
            CreatedAt = a.CreatedAt,
            StartedAt = a.StartedAt,
            CompletedAt = a.CompletedAt,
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
