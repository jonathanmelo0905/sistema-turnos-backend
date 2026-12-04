using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Corrección de un turno ya atendido (REGLAS-CONTABLES §5.6, 2026-12-04): se equivocaron y lo notan después, con el turno
    // Finalizado o No asistió. Se puede corregir quién lo atendió, el día y la hora en que se atendió, o si se atendió
    // (Finalizado ↔ No asistió, Finalizado → Cancelado). No mueve dinero: cambia la producción, las comisiones y lo por cobrar
    // en la fecha del servicio, así que solo con el periodo abierto, con motivo y con todo en el historial y la bitácora.
    public partial class AppointmentService
    {
        public async Task<ServiceResult<AppointmentDto>> CorregirAtendidoAsync(Guid businessId, Guid id, Guid byUserId, CorreccionTurnoDto dto)
        {
            var motivo = dto.Note?.Trim();
            if (string.IsNullOrEmpty(motivo) || motivo.Length < MinComentarioCorreccion)
                return ServiceResult<AppointmentDto>.BadRequest($"Explica por qué se corrige el turno (al menos {MinComentarioCorreccion} caracteres): queda en la bitácora.");
            if (!dto.ConfirmCorrection)
                return ServiceResult<AppointmentDto>.BadRequest("Confirma la corrección del turno.");
            if (dto.Status is not (null or AppointmentStatus.Completed or AppointmentStatus.NoShow or AppointmentStatus.Cancelled))
                return ServiceResult<AppointmentDto>.BadRequest("Estado no válido: Finalizado, No asistió o Cancelado.");

            var ref0 = await _context.Appointments.AsNoTracking()
                .Where(x => x.AppointmentId == id && x.BusinessId == businessId)
                .Select(x => new { x.DateTimeStart }).FirstOrDefaultAsync();
            if (ref0 == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            var nuevaFecha = dto.Start.HasValue ? SinSegundos(dto.Start.Value) : (DateTime?)null;

            // 🔒 Protocolo de bloqueo: empresa → periodos (la fecha del servicio y, si cambia, la nueva) → turno
            await using var b = await _bloqueo.EntrarAsync(businessId, nuevaFecha.HasValue
                ? new[] { (ref0.DateTimeStart, "Ese turno"), (nuevaFecha.Value, "La fecha nueva") }
                : new[] { (ref0.DateTimeStart, "Ese turno") });
            if (b.Bloqueado) return ServiceResult<AppointmentDto>.Conflict(b.Error!);

            var a = await _context.Appointments.Include(x => x.Client).Include(x => x.Service)
                .FirstOrDefaultAsync(x => x.AppointmentId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AppointmentDto>.NotFound("Turno no encontrado.");
            if (a.Status is not (AppointmentStatus.Completed or AppointmentStatus.NoShow))
                return ServiceResult<AppointmentDto>.BadRequest("Solo se corrige un turno Finalizado o No asistió. Uno abierto se cambia con las acciones de siempre.");

            // Qué cambia de verdad
            var cambiaPersona = dto.UserId.HasValue && dto.UserId.Value != a.UserId;
            var cambiaHora = nuevaFecha.HasValue && nuevaFecha.Value != a.DateTimeStart;
            var cambiaEstado = dto.Status != null && dto.Status != a.Status;
            if (!cambiaPersona && !cambiaHora && !cambiaEstado)
                return ServiceResult<AppointmentDto>.BadRequest("No hay nada que corregir: elige otra persona, otra fecha u otro estado.");
            if (cambiaEstado && a.Status == AppointmentStatus.NoShow && dto.Status == AppointmentStatus.Cancelled)
                return ServiceResult<AppointmentDto>.BadRequest("Un «No asistió» solo se corrige a Finalizado (sí vino).");

            User? persona = null;
            if (cambiaPersona)
            {
                persona = await _context.Users.FirstOrDefaultAsync(u => u.UserId == dto.UserId!.Value && u.BusinessId == businessId);
                if (persona == null || !persona.Active || !persona.IsWorker)
                    return ServiceResult<AppointmentDto>.BadRequest("Elige a una persona activa del equipo que atiende.");
            }
            var duracion = a.DateTimeEnd - a.DateTimeStart;
            if (cambiaHora && nuevaFecha!.Value + duracion > DateTime.Now)
                return ServiceResult<AppointmentDto>.BadRequest("El turno corregido no puede terminar en el futuro: se corrige el día y la hora en que ya se atendió.");

            var cobros = await _context.AppointmentPayments.Where(p => p.AppointmentId == id && p.VoidedAt == null)
                .Select(p => new { p.PaidOn, p.Amount }).ToListAsync();
            // Un cobro con fecha de pago en un periodo cerrado ya se liquidó (base «cobrado») a quien atendía: no se mueve
            if (cambiaPersona || cambiaHora)
                foreach (var c in cobros)
                    if (await _periodos.CierreEnAsync(businessId, c.PaidOn) is { } cierre)
                        return ServiceResult<AppointmentDto>.Conflict($"Tiene un cobro del {c.PaidOn:d 'de' MMMM} que ya está en el cierre {cierre.Code}: su comisión se liquidó. Corrígelo con un ajuste.");

            // Deshacer el finalizado: sin dinero ni cosas atadas al servicio atendido
            var deshace = cambiaEstado && a.Status == AppointmentStatus.Completed;
            if (deshace)
            {
                if (cobros.Count > 0)
                    return ServiceResult<AppointmentDto>.Conflict($"Tiene cobros por {cobros.Sum(c => c.Amount).ToString("C0", EsCo)}: anúlalos (o corrígelos con un ajuste) antes de deshacer el finalizado.");
                if (await _context.AppointmentExtras.AnyAsync(x => x.AppointmentId == id && x.VoidedAt == null))
                    return ServiceResult<AppointmentDto>.Conflict("Tiene adicionales: quítalos en el cobro antes de deshacer el finalizado.");
                if (a.ChargeStatus == ChargeStatuses.Courtesy)
                    return ServiceResult<AppointmentDto>.Conflict("Es una cortesía: quítala en el cobro antes de deshacer el finalizado.");
                if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == id && d.VoidedAt == null && d.Origin == DiscountOrigins.GiftPromo))
                    return ServiceResult<AppointmentDto>.Conflict("Tiene un regalo promocional aplicado: anula ese uso antes de deshacer el finalizado.");
                if (await _context.Reviews.AnyAsync(r => r.AppointmentId == id))
                    return ServiceResult<AppointmentDto>.Conflict("El cliente ya dejó una reseña de este servicio: no se puede deshacer el finalizado.");
            }

            var estadoFinal = cambiaEstado ? dto.Status! : a.Status;
            var inicio = cambiaHora ? nuevaFecha!.Value : a.DateTimeStart;
            var fin = inicio + duracion;
            var quien = cambiaPersona ? persona!.UserId : a.UserId;
            // Si queda como atendido, ocupa su tiempo: no puede pisar otro turno de esa persona (ni del cliente)
            if (estadoFinal == AppointmentStatus.Completed && (cambiaPersona || cambiaHora || cambiaEstado))
            {
                var choque = await LockConflictsAsync(quien, a.ClientId, a.serviceId, inicio, fin, id, persona: a.GuestName);
                if (choque != null) return ServiceResult<AppointmentDto>.Conflict(choque);
            }

            // ── Aplicar
            var nombres = await _context.Users.Where(u => u.UserId == a.UserId || u.UserId == quien || u.UserId == byUserId)
                .Select(u => new { u.UserId, u.Name }).ToDictionaryAsync(u => u.UserId, u => u.Name);
            string Nombre(Guid u) => nombres.GetValueOrDefault(u) ?? "—";
            var antes = new { a.UserId, Persona = Nombre(a.UserId), a.DateTimeStart, a.DateTimeEnd, a.Status, a.ChargeStatus };
            var personaAntes = a.UserId;
            var cambios = new List<string>();

            if (cambiaPersona)
            {
                cambios.Add($"Atendió: {Nombre(a.UserId)} → {persona!.Name}");
                a.UserId = persona.UserId;
                // La reseña es de quien atendió
                foreach (var r in await _context.Reviews.Where(r => r.AppointmentId == id).ToListAsync()) r.UserId = persona.UserId;
            }
            if (cambiaHora)
            {
                cambios.Add($"Fecha: {a.DateTimeStart.ToString("ddd d MMM h:mm tt", EsCo)} → {inicio.ToString("ddd d MMM h:mm tt", EsCo)}");
                var delta = inicio - a.DateTimeStart;
                a.DateTimeStart = inicio;
                a.DateTimeEnd = fin;
                if (a.ScheduledEnd.HasValue) a.ScheduledEnd = a.ScheduledEnd.Value + delta;
                if (a.StartedAt.HasValue) a.StartedAt = a.StartedAt.Value + delta;
                if (a.CompletedAt.HasValue) a.CompletedAt = a.CompletedAt.Value + delta;
            }
            if (cambiaEstado)
            {
                cambios.Add($"Estado: {Estado(a.Status)} → {Estado(estadoFinal)}");
                a.Status = estadoFinal;
                if (estadoFinal == AppointmentStatus.Completed)
                {
                    // Sí vino: las horas agendadas, como un cierre tardío
                    a.StartedAt ??= a.DateTimeStart;
                    a.CompletedAt ??= a.DateTimeEnd;
                }
                else
                {
                    a.CompletedAt = null;
                    // Ya no hay nada que cobrar ni decidir
                    a.ChargeStatus = null; a.ChargeNote = null; a.ChargeDecidedByUserId = null; a.ChargeDecidedAt = null;
                }
                if (estadoFinal == AppointmentStatus.Cancelled) a.CancelReason = motivo;
                a.NeedsContact = false;
            }
            a.UpdatedAt = DateTime.UtcNow;

            var resumen = string.Join(" · ", cambios);
            AddHistory(id, "PastCorrected", antes.Status, a.Status, byUserId, $"Turno corregido: {resumen} · Motivo: {motivo}");
            if (cambiaEstado && estadoFinal == AppointmentStatus.Cancelled)
                foreach (var nombre in await _promos.LiberarAsync(id, byUserId, "Turno corregido a cancelado"))
                    AddHistory(id, "PromotionReleased", a.Status, a.Status, byUserId, $"{nombre} · el uso vuelve al cupo");

            // Bitácora contable: cambia la producción y las comisiones del día del servicio
            var total = (a.Price ?? 0) + await _context.AppointmentExtras.Where(x => x.AppointmentId == id && x.VoidedAt == null)
                .SumAsync(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0;
            var montoBitacora = cambiaEstado
                ? (antes.Status == AppointmentStatus.Completed ? -total : estadoFinal == AppointmentStatus.Completed ? total : 0)
                : (decimal?)null;
            _audit.Registrar(businessId, byUserId, AuditEntities.Appointment, id, AuditActions.Correct, montoBitacora, antes,
                new { a.UserId, Persona = Nombre(a.UserId), a.DateTimeStart, a.DateTimeEnd, a.Status, a.ChargeStatus, Service = a.Service?.Name, Total = total, Kind = "PastCorrected" },
                motivo);

            // Avisos: la persona anterior y la nueva (si cambió) y, si no corrigió un dueño, los dueños
            var cliente = a.Client?.Name ?? "Cliente";
            var enlace = $"turnos?fecha={a.DateTimeStart:yyyy-MM-dd}";
            var cuerpo = $"{cliente} · {a.Service?.Name}: {resumen}";
            if (cambiaPersona)
                await _notify.NotifyAsync(businessId, new[] { personaAntes, a.UserId }, NotificationTypes.AppointmentCorrected,
                    "Se corrigió quién atendió un turno", cuerpo, enlace, id, byUserId);
            var duenos = await _notify.OwnersAsync(businessId);
            if (!duenos.Contains(byUserId))
                await _notify.NotifyAsync(businessId, duenos, NotificationTypes.AppointmentCorrected,
                    $"{Nombre(byUserId)} corrigió un turno atendido", cuerpo, enlace, id, byUserId);

            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            _logger.LogInformation("Turno {Id} corregido por {By}: {Resumen}", id, byUserId, resumen);
            return ServiceResult<AppointmentDto>.Ok((await GetDetailAsync(businessId, id))!);
        }

        private static DateTime SinSegundos(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0);

        private static string Estado(string s) => s switch
        {
            AppointmentStatus.Completed => "Finalizado",
            AppointmentStatus.NoShow => "No asistió",
            AppointmentStatus.Cancelled => "Cancelado",
            _ => s
        };
    }
}
