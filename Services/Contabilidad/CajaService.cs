using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Sesiones de caja (docs/FINANZAS.md, F3): abrir con base y responsable, relevar con acta, movimientos manuales
    // de efectivo y cerrar contando (con conciliación opcional de los otros medios). Las diferencias solo se registran.
    public interface ICajaService
    {
        Task<CashSession?> AbiertaAsync(Guid businessId);
        Task<bool> RequiereCajaAsync(Guid businessId);
        // Cerrada = lo ligado a ella ya no se anula ni se edita
        Task<bool> SesionCerradaAsync(Guid? cashSessionId);
        // Primer día operado con sesiones (desde ahí el cuadre diario anterior queda de solo lectura)
        Task<DateTime?> PrimerDiaConSesionesAsync(Guid businessId);

        Task<EstadoCajaDto> EstadoAsync(Guid businessId, bool puedeOperar);
        Task<SesionCajaDto?> DetalleAsync(Guid businessId, Guid id);
        Task<List<SesionCajaResumenDto>> ListarAsync(Guid businessId, DateTime from, DateTime to);
        Task<ServiceResult<SesionCajaDto>> AbrirAsync(Guid businessId, Guid byUserId, AbrirCajaDto dto);
        Task<ServiceResult<SesionCajaDto>> RelevarAsync(Guid businessId, Guid id, Guid byUserId, RelevoCajaDto dto);
        Task<ServiceResult<SesionCajaDto>> MovimientoAsync(Guid businessId, Guid id, Guid byUserId, MovimientoCajaDto dto);
        Task<ServiceResult<SesionCajaDto>> AnularMovimientoAsync(Guid businessId, Guid id, Guid movementId, Guid byUserId, string motivo);
        Task<ServiceResult<SesionCajaDto>> CerrarAsync(Guid businessId, Guid id, Guid byUserId, CerrarCajaDto dto);
    }

    public class CajaService : ICajaService
    {
        private const string Efectivo = "Efectivo";
        private readonly AgendaProDbContext _context;
        private readonly IPeriodosCerrados _periodos;
        private readonly IAuditoria _audit;
        private readonly IBloqueoContable _bloqueo;

        public CajaService(AgendaProDbContext context, IPeriodosCerrados periodos, IAuditoria audit, IBloqueoContable bloqueo)
        {
            _bloqueo = bloqueo;
            _context = context;
            _periodos = periodos;
            _audit = audit;
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string Pesos(decimal v) => CalculoPago.Pesos(v);

        public Task<CashSession?> AbiertaAsync(Guid businessId) =>
            _context.CashSessions.AsNoTracking().FirstOrDefaultAsync(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Open);

        public Task<bool> RequiereCajaAsync(Guid businessId) =>
            _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.RequireOpenCash).FirstAsync();

        public async Task<bool> SesionCerradaAsync(Guid? cashSessionId) =>
            cashSessionId != null && await _context.CashSessions.AnyAsync(s => s.CashSessionId == cashSessionId && s.Status == CashSessionStatus.Closed);

        public async Task<DateTime?> PrimerDiaConSesionesAsync(Guid businessId) =>
            await _context.CashSessions.Where(s => s.BusinessId == businessId).MinAsync(s => (DateTime?)s.BusinessDate);

        // ──────────────────────────────────────────── Lectura

        private async Task<Dictionary<Guid, string>> NombresAsync(Guid businessId) =>
            await _context.Users.AsNoTracking().Where(u => u.BusinessId == businessId).ToDictionaryAsync(u => u.UserId, u => u.Name);

        public async Task<SesionCajaDto?> DetalleAsync(Guid businessId, Guid id)
        {
            var s = await _context.CashSessions.AsNoTracking().FirstOrDefaultAsync(x => x.CashSessionId == id && x.BusinessId == businessId);
            return s == null ? null : await ArmarAsync(s, await NombresAsync(businessId));
        }

        private async Task<SesionCajaDto> ArmarAsync(CashSession s, Dictionary<Guid, string> nombres)
        {
            string? N(Guid? u) => u is Guid g ? nombres.GetValueOrDefault(g) : null;
            var id = s.CashSessionId;
            var abierta = s.Status == CashSessionStatus.Open;

            var cobros = await _context.AppointmentPayments.AsNoTracking().Where(p => p.CashSessionId == id)
                .Select(p => new { p.PaymentId, p.CreatedAt, p.Amount, p.Tip, p.Method, p.VoidedAt, p.VoidReason, p.RecordedByUserId,
                    Cliente = p.Appointment.Client.Name, Servicio = p.Appointment.Service.Name })
                .ToListAsync();
            var gastos = await _context.Expenses.AsNoTracking().Where(e => e.CashSessionId == id)
                .Select(e => new { e.ExpenseId, e.CreatedAt, e.Amount, e.Concept, Categoria = e.Category.Name, e.VoidedAt, e.VoidReason, e.RecordedByUserId })
                .ToListAsync();
            var anticipos = await _context.WorkerAdvances.AsNoTracking().Where(a => a.CashSessionId == id)
                .Select(a => new { a.AdvanceId, a.CreatedAt, a.Amount, a.UserId, a.Note, a.VoidedAt, a.VoidReason, a.RecordedByUserId })
                .ToListAsync();
            var nomina = await _context.WorkerPayouts.AsNoTracking().Where(p => p.CashSessionId == id)
                .Select(p => new { p.PayoutId, p.CreatedAt, p.Amount, p.UserId, p.VoidedAt, p.VoidReason, p.RecordedByUserId,
                    Liq = _context.PayClosureWorkers.Where(w => w.ClosureWorkerId == p.ClosureWorkerId).Select(w => new { w.Seq, w.Closure.Number }).FirstOrDefault() })
                .ToListAsync();
            var manuales = await _context.CashMovements.AsNoTracking().Where(m => m.CashSessionId == id).ToListAsync();
            var relevos = await _context.CashHandovers.AsNoTracking().Where(h => h.CashSessionId == id).OrderBy(h => h.At).ToListAsync();

            var cobrosV = cobros.Where(p => p.VoidedAt == null).ToList();
            var entra = cobrosV.Where(p => p.Method == Efectivo).Sum(p => p.Amount + p.Tip)
                        + manuales.Where(m => m.VoidedAt == null && m.Type == CashMovementTypes.In).Sum(m => m.Amount);
            var sale = gastos.Where(g => g.VoidedAt == null).Sum(g => g.Amount)
                       + anticipos.Where(a => a.VoidedAt == null).Sum(a => a.Amount)
                       + nomina.Where(p => p.VoidedAt == null).Sum(p => p.Amount)
                       + manuales.Where(m => m.VoidedAt == null && m.Type == CashMovementTypes.Out).Sum(m => m.Amount);

            var movs = new List<MovimientoSesionDto>();
            movs.AddRange(cobros.Select(p => new MovimientoSesionDto
            {
                Id = p.PaymentId, Kind = "Cobro", At = p.CreatedAt, Title = p.Cliente ?? "Cliente", Detail = p.Servicio, Method = p.Method,
                Amount = p.Amount, Tip = p.Tip, Voided = p.VoidedAt != null, VoidReason = p.VoidReason, RecordedByName = N(p.RecordedByUserId)
            }));
            movs.AddRange(gastos.Select(g => new MovimientoSesionDto
            {
                Id = g.ExpenseId, Kind = "Gasto", At = g.CreatedAt, Title = g.Concept, Detail = g.Categoria, Method = Efectivo,
                Amount = -g.Amount, Voided = g.VoidedAt != null, VoidReason = g.VoidReason, RecordedByName = N(g.RecordedByUserId)
            }));
            movs.AddRange(anticipos.Select(a => new MovimientoSesionDto
            {
                Id = a.AdvanceId, Kind = "Anticipo", At = a.CreatedAt, Title = $"Anticipo a {N(a.UserId)}", Detail = a.Note, Method = Efectivo,
                Amount = -a.Amount, Voided = a.VoidedAt != null, VoidReason = a.VoidReason, RecordedByName = N(a.RecordedByUserId)
            }));
            movs.AddRange(nomina.Select(p => new MovimientoSesionDto
            {
                Id = p.PayoutId, Kind = "Pago", At = p.CreatedAt, Title = $"Pago a {N(p.UserId)}",
                Detail = p.Liq == null ? null : $"Liquidación CIE-{p.Liq.Number:0000}-{p.Liq.Seq:00}", Method = Efectivo,
                Amount = -p.Amount, Voided = p.VoidedAt != null, VoidReason = p.VoidReason, RecordedByName = N(p.RecordedByUserId)
            }));
            movs.AddRange(manuales.Select(m => new MovimientoSesionDto
            {
                Id = m.MovementId, Kind = m.Type == CashMovementTypes.In ? "Ingreso" : "Retiro", At = m.At, Title = m.Reason, Method = Efectivo,
                Amount = m.Type == CashMovementTypes.In ? m.Amount : -m.Amount, Voided = m.VoidedAt != null, VoidReason = m.VoidReason,
                RecordedByName = N(m.RecordedByUserId), CanVoid = abierta && m.VoidedAt == null
            }));

            // Al cerrar quedó una copia fija de lo reportado por medio; abierta, todo en vivo
            var reportado = new Dictionary<string, decimal>();
            if (!abierta && s.SummaryJson != null)
                try
                {
                    var r = JsonSerializer.Deserialize<ResumenCierre>(s.SummaryJson, CalculoPago.Json);
                    foreach (var m in r?.ByMethod ?? new()) if (m.Reported != null) reportado[m.Method] = m.Reported.Value;
                }
                catch (JsonException) { }

            return new SesionCajaDto
            {
                CashSessionId = s.CashSessionId, Code = s.Code, BusinessDate = s.BusinessDate, Status = s.Status,
                OpenedAt = s.OpenedAt, OpenedByName = N(s.OpenedByUserId), OpeningBase = s.OpeningBase, OpeningSuggested = s.OpeningSuggested,
                OpeningNote = s.OpeningNote, ResponsibleUserId = s.ResponsibleUserId, ResponsibleName = N(s.ResponsibleUserId),
                ClosedAt = s.ClosedAt, ClosedByName = N(s.ClosedByUserId), CloseNote = s.CloseNote,
                CashIn = entra, CashOut = sale,
                Expected = abierta ? s.OpeningBase + entra - sale : s.Expected ?? 0,
                Counted = s.Counted, Difference = s.Difference,
                TotalCollected = cobrosV.Sum(p => p.Amount), TotalTips = cobrosV.Sum(p => p.Tip),
                ByMethod = cobrosV.GroupBy(p => p.Method).Select(g => new MedioCajaDto
                {
                    Method = g.Key, Count = g.Count(), Amount = g.Sum(x => x.Amount), Tips = g.Sum(x => x.Tip),
                    Reported = reportado.TryGetValue(g.Key, out var rep) ? rep : null,
                    Difference = reportado.TryGetValue(g.Key, out var rep2) ? rep2 - g.Sum(x => x.Amount + x.Tip) : null
                }).OrderByDescending(m => m.Amount).ToList(),
                Movements = movs.OrderByDescending(m => m.At).ToList(),
                Handovers = relevos.Select(h => new RelevoDto
                {
                    HandoverId = h.HandoverId, At = h.At, FromName = N(h.FromUserId), ToName = N(h.ToUserId),
                    Expected = h.Expected, Counted = h.Counted, Difference = h.Difference, Note = h.Note
                }).ToList()
            };
        }

        private record ResumenCierre(List<MedioCajaDto> ByMethod);

        public async Task<EstadoCajaDto> EstadoAsync(Guid businessId, bool puedeOperar)
        {
            var abierta = await AbiertaAsync(businessId);
            var nombres = await NombresAsync(businessId);
            var (base_, hay) = await BaseSugeridaAsync(businessId);
            var hoy = FechaColombia.Hoy;
            return new EstadoCajaDto
            {
                Current = abierta == null ? null : await ArmarAsync(abierta, nombres),
                CanOperate = puedeOperar,
                RequireOpenCash = await RequiereCajaAsync(businessId),
                UsesSessions = await _context.CashSessions.AnyAsync(s => s.BusinessId == businessId),
                SuggestedBase = base_,
                HasSuggestion = hay,
                Recent = await ListarAsync(businessId, hoy.AddDays(-30), hoy),
                Team = await _context.Users.AsNoTracking()
                    .Where(u => u.BusinessId == businessId && u.Active && u.Role != Roles.PlatformAdmin)
                    .OrderBy(u => u.Name).Select(u => new PersonaCajaDto { UserId = u.UserId, Name = u.Name }).ToListAsync()
            };
        }

        public async Task<List<SesionCajaResumenDto>> ListarAsync(Guid businessId, DateTime from, DateTime to)
        {
            var desde = from.Date; var hasta = to.Date;
            return await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.BusinessDate >= desde && s.BusinessDate <= hasta)
                .OrderByDescending(s => s.Number)
                .Select(s => new SesionCajaResumenDto
                {
                    CashSessionId = s.CashSessionId, Code = "CAJ-" + s.Number.ToString().PadLeft(4, '0'), BusinessDate = s.BusinessDate,
                    Status = s.Status, OpenedAt = s.OpenedAt, ClosedAt = s.ClosedAt, OpeningBase = s.OpeningBase,
                    Expected = s.Expected, Counted = s.Counted, Difference = s.Difference,
                    ResponsibleName = _context.Users.Where(u => u.UserId == s.ResponsibleUserId).Select(u => u.Name).FirstOrDefault(),
                    Handovers = _context.CashHandovers.Count(h => h.CashSessionId == s.CashSessionId)
                })
                .ToListAsync();
        }

        // Base sugerida: lo contado al cerrar la última sesión (o en el último cuadre diario, si aún no hay sesiones)
        private async Task<(decimal Base, bool Hay)> BaseSugeridaAsync(Guid businessId)
        {
            var ultima = await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Closed)
                .OrderByDescending(s => s.Number).Select(s => s.Counted).FirstOrDefaultAsync();
            if (ultima != null) return (ultima.Value, true);
            var cuadre = await _context.CashDays.AsNoTracking().Where(c => c.BusinessId == businessId)
                .OrderByDescending(c => c.Date).Select(c => (decimal?)c.Counted).FirstOrDefaultAsync();
            return cuadre != null ? (cuadre.Value, true) : (0, false);
        }

        // ──────────────────────────────────────────── Operaciones

        private async Task<bool> EsDelEquipoAsync(Guid businessId, Guid userId) =>
            await _context.Users.AnyAsync(u => u.UserId == userId && u.BusinessId == businessId && u.Active && u.Role != Roles.PlatformAdmin);

        private async Task<CashSession?> AbiertaBloqueadaAsync(Guid businessId, Guid id)
        {
            // 🔒 Lo que cambia una sesión va de a uno (relevo, movimiento y cierre no se cruzan)
            // ToList sin componer: así el FOR UPDATE va tal cual y no dentro de una subconsulta
            var filas = await _context.CashSessions.FromSqlInterpolated(
                $"SELECT * FROM CashSessions WHERE CashSessionId = {id} AND BusinessId = {businessId} FOR UPDATE").IgnoreQueryFilters().ToListAsync();
            return filas.FirstOrDefault();
        }

        public async Task<ServiceResult<SesionCajaDto>> AbrirAsync(Guid businessId, Guid byUserId, AbrirCajaDto dto)
        {
            var hoy = FechaColombia.Hoy;
            var responsable = dto.ResponsibleUserId ?? byUserId;
            if (!await EsDelEquipoAsync(businessId, responsable))
                return ServiceResult<SesionCajaDto>.BadRequest("El responsable debe ser alguien activo del equipo.");

            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → periodo. Una sola apertura a la vez y nunca
            // dentro de un periodo que se está cerrando (P-21).
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<SesionCajaDto>.Conflict(b.Error!);
            var abierta = await AbiertaAsync(businessId);
            if (abierta != null) return ServiceResult<SesionCajaDto>.Conflict($"La caja {abierta.Code} ya está abierta. Ciérrala o haz un relevo.");

            var (sugerida, hay) = await BaseSugeridaAsync(businessId);
            var base_ = Dinero.Redondear(dto.OpeningBase);
            if (hay && base_ != sugerida && Limpio(dto.Note) == null)
                return ServiceResult<SesionCajaDto>.BadRequest($"La base es distinta a lo que quedó al cerrar la última caja ({Pesos(sugerida)}). Escribe por qué.");

            var numero = (await _context.CashSessions.Where(s => s.BusinessId == businessId).MaxAsync(s => (int?)s.Number) ?? 0) + 1;
            var s = new CashSession
            {
                CashSessionId = Guid.NewGuid(), BusinessId = businessId, Number = numero, BusinessDate = hoy, Status = CashSessionStatus.Open,
                OpenedAt = DateTime.UtcNow, OpenedByUserId = byUserId, OpeningBase = base_, OpeningSuggested = hay ? sugerida : null,
                OpeningNote = Limpio(dto.Note), ResponsibleUserId = responsable
            };
            _context.CashSessions.Add(s);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashSession, s.CashSessionId, AuditActions.Open, base_, null,
                new { s.Code, BusinessDate = hoy.ToString("yyyy-MM-dd"), s.OpeningBase, s.OpeningSuggested, s.ResponsibleUserId }, s.OpeningNote);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<SesionCajaDto>.Ok((await DetalleAsync(businessId, s.CashSessionId))!);
        }

        public async Task<ServiceResult<SesionCajaDto>> RelevarAsync(Guid businessId, Guid id, Guid byUserId, RelevoCajaDto dto)
        {
            // 🔒 Protocolo de bloqueo: empresa → sesión → periodo (el día de la caja y hoy)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var s = await AbiertaBloqueadaAsync(businessId, id);
            if (s == null) return ServiceResult<SesionCajaDto>.NotFound("Caja no encontrada.");
            if (s.Status != CashSessionStatus.Open) return ServiceResult<SesionCajaDto>.Conflict($"La caja {s.Code} ya está cerrada.");
            if (await _bloqueo.PeriodoAsync(businessId, (s.BusinessDate, "Esa caja"), (FechaColombia.Hoy, "Hoy")) is { } periodo)
                return ServiceResult<SesionCajaDto>.Conflict(periodo);
            if (dto.ToUserId == s.ResponsibleUserId) return ServiceResult<SesionCajaDto>.BadRequest("Esa persona ya es la responsable de la caja.");
            if (!await EsDelEquipoAsync(businessId, dto.ToUserId))
                return ServiceResult<SesionCajaDto>.BadRequest("Quien recibe debe ser alguien activo del equipo.");

            var actual = await ArmarAsync(s, await NombresAsync(businessId));
            var contado = Dinero.Redondear(dto.Counted);
            var diferencia = contado - actual.Expected;
            if (diferencia != 0 && Limpio(dto.Note) == null)
                return ServiceResult<SesionCajaDto>.BadRequest(
                    $"{(diferencia > 0 ? $"Sobran {Pesos(diferencia)}" : $"Faltan {Pesos(-diferencia)}")} frente a lo esperado ({Pesos(actual.Expected)}). Escribe una nota para el acta.");

            var acta = new CashHandover
            {
                HandoverId = Guid.NewGuid(), CashSessionId = id, BusinessId = businessId, FromUserId = s.ResponsibleUserId, ToUserId = dto.ToUserId,
                At = DateTime.UtcNow, RecordedByUserId = byUserId, Expected = actual.Expected, Counted = contado, Difference = diferencia, Note = Limpio(dto.Note)
            };
            _context.CashHandovers.Add(acta);
            s.ResponsibleUserId = dto.ToUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.CashSession, id, AuditActions.Handover, contado,
                new { acta.FromUserId }, new { s.Code, acta.ToUserId, acta.Expected, acta.Counted, acta.Difference }, acta.Note);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<SesionCajaDto>.Ok((await DetalleAsync(businessId, id))!);
        }

        public async Task<ServiceResult<SesionCajaDto>> MovimientoAsync(Guid businessId, Guid id, Guid byUserId, MovimientoCajaDto dto)
        {
            if (dto.Type is not (CashMovementTypes.In or CashMovementTypes.Out)) return ServiceResult<SesionCajaDto>.BadRequest("Tipo de movimiento no válido.");
            // 🔒 Protocolo de bloqueo: empresa → sesión → periodo (el día de la caja y hoy)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var s = await AbiertaBloqueadaAsync(businessId, id);
            if (s == null) return ServiceResult<SesionCajaDto>.NotFound("Caja no encontrada.");
            if (s.Status != CashSessionStatus.Open) return ServiceResult<SesionCajaDto>.Conflict($"La caja {s.Code} ya está cerrada.");
            if (await _bloqueo.PeriodoAsync(businessId, (s.BusinessDate, "Esa caja"), (FechaColombia.Hoy, "Hoy")) is { } periodo)
                return ServiceResult<SesionCajaDto>.Conflict(periodo);
            var monto = Dinero.Redondear(dto.Amount);
            if (dto.Type == CashMovementTypes.Out)
            {
                var esperado = (await ArmarAsync(s, await NombresAsync(businessId))).Expected;
                if (monto > esperado)
                    return ServiceResult<SesionCajaDto>.BadRequest($"No hay tanto efectivo en la caja: se esperan {Pesos(esperado)}.");
            }
            var m = new CashMovement
            {
                MovementId = Guid.NewGuid(), CashSessionId = id, BusinessId = businessId, Type = dto.Type, Amount = monto,
                Reason = dto.Reason.Trim(), At = DateTime.UtcNow, RecordedByUserId = byUserId
            };
            _context.CashMovements.Add(m);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, m.MovementId, AuditActions.Create, monto, null,
                new { s.Code, m.Type, m.Amount, m.Reason });
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<SesionCajaDto>.Ok((await DetalleAsync(businessId, id))!);
        }

        public async Task<ServiceResult<SesionCajaDto>> AnularMovimientoAsync(Guid businessId, Guid id, Guid movementId, Guid byUserId, string motivo)
        {
            // 🔒 Protocolo de bloqueo: empresa → sesión → periodo (el día de la caja y hoy)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var s = await AbiertaBloqueadaAsync(businessId, id);
            if (s == null) return ServiceResult<SesionCajaDto>.NotFound("Caja no encontrada.");
            if (s.Status != CashSessionStatus.Open) return ServiceResult<SesionCajaDto>.Conflict($"La caja {s.Code} ya está cerrada: sus movimientos ya no cambian.");
            if (await _bloqueo.PeriodoAsync(businessId, (s.BusinessDate, "Esa caja"), (FechaColombia.Hoy, "Hoy")) is { } periodo)
                return ServiceResult<SesionCajaDto>.Conflict(periodo);
            var m = await _context.CashMovements.FirstOrDefaultAsync(x => x.MovementId == movementId && x.CashSessionId == id);
            if (m == null) return ServiceResult<SesionCajaDto>.NotFound("Movimiento no encontrado.");
            if (m.VoidedAt != null) return ServiceResult<SesionCajaDto>.Conflict("Ese movimiento ya estaba anulado.");
            m.VoidedAt = DateTime.UtcNow;
            m.VoidReason = motivo.Trim();
            m.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, m.MovementId, AuditActions.Void, m.Amount,
                new { s.Code, m.Type, m.Amount, m.Reason }, null, m.VoidReason);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<SesionCajaDto>.Ok((await DetalleAsync(businessId, id))!);
        }

        public async Task<ServiceResult<SesionCajaDto>> CerrarAsync(Guid businessId, Guid id, Guid byUserId, CerrarCajaDto dto)
        {
            // 🔒 Protocolo de bloqueo: empresa → sesión → periodo (el día de la caja y hoy)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var s = await AbiertaBloqueadaAsync(businessId, id);
            if (s == null) return ServiceResult<SesionCajaDto>.NotFound("Caja no encontrada.");
            if (s.Status != CashSessionStatus.Open) return ServiceResult<SesionCajaDto>.Conflict($"La caja {s.Code} ya estaba cerrada.");
            if (await _bloqueo.PeriodoAsync(businessId, (s.BusinessDate, "Esa caja"), (FechaColombia.Hoy, "Hoy")) is { } periodo)
                return ServiceResult<SesionCajaDto>.Conflict(periodo);

            var actual = await ArmarAsync(s, await NombresAsync(businessId));
            var contado = Dinero.Redondear(dto.Counted);
            var diferencia = contado - actual.Expected;
            var reportados = dto.Reported.Where(r => !string.IsNullOrWhiteSpace(r.Method) && r.Method != Efectivo)
                .GroupBy(r => r.Method.Trim()).ToDictionary(g => g.Key, g => Dinero.Redondear(g.Last().Amount));
            foreach (var m in actual.ByMethod.Where(m => m.Method != Efectivo))
                if (reportados.TryGetValue(m.Method, out var rep)) { m.Reported = rep; m.Difference = rep - (m.Amount + m.Tips); }
            var descuadres = actual.ByMethod.Any(m => m.Difference is decimal d && d != 0);
            if ((diferencia != 0 || descuadres) && Limpio(dto.Note) == null)
                return ServiceResult<SesionCajaDto>.BadRequest(diferencia != 0
                    ? $"{(diferencia > 0 ? $"Sobran {Pesos(diferencia)}" : $"Faltan {Pesos(-diferencia)}")} en efectivo frente a lo esperado ({Pesos(actual.Expected)}). Escribe una nota para el cierre."
                    : "Lo reportado por algún medio no coincide con lo registrado. Escribe una nota para el cierre.");

            s.Status = CashSessionStatus.Closed;
            s.ClosedAt = DateTime.UtcNow;
            s.ClosedByUserId = byUserId;
            s.Expected = actual.Expected;
            s.Counted = contado;
            s.Difference = diferencia;
            s.CloseNote = Limpio(dto.Note);
            s.SummaryJson = JsonSerializer.Serialize(new
            {
                actual.OpeningBase, actual.CashIn, actual.CashOut, actual.Expected, Counted = contado, Difference = diferencia,
                actual.TotalCollected, actual.TotalTips, actual.ByMethod,
                Movements = actual.Movements.Where(m => !m.Voided).Select(m => new { m.Kind, m.Id, m.Method, m.Amount, m.Tip }).ToList()
            }, CalculoPago.Json);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashSession, id, AuditActions.Close, contado, null,
                new { s.Code, s.Expected, s.Counted, s.Difference, Reported = reportados }, s.CloseNote);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<SesionCajaDto>.Ok((await DetalleAsync(businessId, id))!);
        }
    }
}
