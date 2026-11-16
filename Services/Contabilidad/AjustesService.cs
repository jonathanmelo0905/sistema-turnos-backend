using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Documento de ajuste de ingreso o gasto (Finanzas 2 T10; REGLAS-CONTABLES §7; decisión 9; auditoría H-04, P-09 a P-11, P-35).
    // Corrige un cobro o un gasto que ya no se puede tocar (su caja cerrada o su periodo cerrado) sin cambiar el original:
    // el ajuste lleva la fecha de hoy (periodo actual), el motivo, quién lo autoriza (alguien distinto de quien registró el
    // original; el dueño puede autorizarse a sí mismo con motivo, decisión 17) y, solo si hoy se movió efectivo real, un
    // efecto en la caja abierta. Se reporta como "ajustes de periodos anteriores". No se borra: se anula con motivo.
    public interface IAjustesService
    {
        Task<List<AjusteFinancieroDto>> ListarAsync(Guid businessId, DateTime? from, DateTime? to, Guid? sourceId);
        Task<ServiceResult<AjusteFinancieroDto>> CrearAsync(Guid businessId, Guid byUserId, bool esDueno, AjusteCrearDto dto);
        Task<ServiceResult<AjusteFinancieroDto>> AnularAsync(Guid businessId, Guid id, Guid byUserId, string motivo);
    }

    public class AjustesService : IAjustesService
    {
        private const string Efectivo = "Efectivo";
        private readonly AgendaProDbContext _context;
        private readonly IBloqueoContable _bloqueo;
        private readonly IPeriodosCerrados _periodos;
        private readonly ICajaService _caja;
        private readonly IAuditoria _audit;

        public AjustesService(AgendaProDbContext context, IBloqueoContable bloqueo, IPeriodosCerrados periodos, ICajaService caja, IAuditoria audit)
        {
            _context = context; _bloqueo = bloqueo; _periodos = periodos; _caja = caja; _audit = audit;
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string Pesos(decimal v) => CalculoPago.Pesos(v);

        // El original, con lo que hace falta para decidir si se puede ajustar
        private record Origen(string Tipo, Guid Id, decimal Monto, DateTime Fecha, Guid? RegistradoPor, Guid? Sesion, bool Anulado, string Texto);

        private async Task<Origen?> OrigenAsync(Guid businessId, string tipo, Guid id)
        {
            if (tipo == AdjustmentSources.Payment)
                return await _context.AppointmentPayments.AsNoTracking().Where(p => p.PaymentId == id && p.BusinessId == businessId)
                    .Select(p => new Origen(tipo, p.PaymentId, p.Amount, p.PaidOn, p.RecordedByUserId, p.CashSessionId ?? p.CountedInSessionId, p.VoidedAt != null,
                        "Cobro de " + (p.Appointment.Client.Name ?? "cliente") + " · " + p.Appointment.Service.Name + " · " + p.Method))
                    .FirstOrDefaultAsync();
            if (tipo == AdjustmentSources.Expense)
                return await _context.Expenses.AsNoTracking().Where(e => e.ExpenseId == id && e.BusinessId == businessId)
                    .Select(e => new Origen(tipo, e.ExpenseId, e.Amount, e.Date, e.RecordedByUserId, e.CashSessionId, e.VoidedAt != null,
                        "Gasto: " + e.Concept + " (" + e.Category.Name + ") · " + e.Method))
                    .FirstOrDefaultAsync();
            return null;
        }

        public async Task<List<AjusteFinancieroDto>> ListarAsync(Guid businessId, DateTime? from, DateTime? to, Guid? sourceId)
        {
            var q = _context.FinancialAdjustments.AsNoTracking().Where(a => a.BusinessId == businessId);
            if (from is DateTime d) q = q.Where(a => a.Date >= d.Date);
            if (to is DateTime h) q = q.Where(a => a.Date <= h.Date);
            if (sourceId is Guid s) q = q.Where(a => a.SourceId == s);
            var nombres = await _context.Users.AsNoTracking().Where(u => u.BusinessId == businessId).ToDictionaryAsync(u => u.UserId, u => u.Name);
            var lista = await q.OrderByDescending(a => a.Number).ToListAsync();
            var sesiones = lista.Where(a => a.CashSessionId != null).Select(a => a.CashSessionId!.Value).Distinct().ToList();
            var cajas = await _context.CashSessions.AsNoTracking().Where(x => sesiones.Contains(x.CashSessionId))
                .ToDictionaryAsync(x => x.CashSessionId, x => new { x.Number, x.Status });
            var hoyAbierto = await _periodos.CierreEnAsync(businessId, FechaColombia.Hoy) == null;
            return lista.Select(a => new AjusteFinancieroDto
            {
                AdjustmentId = a.AdjustmentId, Code = a.Code, Kind = a.Kind, SourceType = a.SourceType, SourceId = a.SourceId,
                SourceText = a.SourceText, SourceDate = a.SourceDate, Amount = a.Amount, Date = a.Date, Reason = a.Reason,
                CashEffect = a.CashEffect, Method = a.Method,
                CashSession = a.CashSessionId is Guid c && cajas.TryGetValue(c, out var x) ? $"CAJ-{x.Number:0000}" : null,
                RecordedByName = nombres.GetValueOrDefault(a.RecordedByUserId), AuthorizedByName = nombres.GetValueOrDefault(a.AuthorizedByUserId),
                SelfAuthorized = a.SelfAuthorized, AuthorizationNote = a.AuthorizationNote, CreatedAt = a.CreatedAt,
                VoidedAt = a.VoidedAt, VoidReason = a.VoidReason,
                CanVoid = a.VoidedAt == null && hoyAbierto && !(a.CashSessionId is Guid cc && cajas.TryGetValue(cc, out var y) && y.Status == CashSessionStatus.Closed)
            }).ToList();
        }

        public async Task<ServiceResult<AjusteFinancieroDto>> CrearAsync(Guid businessId, Guid byUserId, bool esDueno, AjusteCrearDto dto)
        {
            var motivo = Limpio(dto.Reason);
            if (motivo == null || motivo.Length < 5) return ServiceResult<AjusteFinancieroDto>.BadRequest("Escribe el motivo del ajuste.");
            if (dto.Amount == 0) return ServiceResult<AjusteFinancieroDto>.BadRequest("El ajuste no puede ser de $0.");
            var tipo = dto.SourceType;
            if (tipo is not (AdjustmentSources.Payment or AdjustmentSources.Expense))
                return ServiceResult<AjusteFinancieroDto>.BadRequest("Un ajuste corrige un cobro o un gasto.");
            var hoy = FechaColombia.Hoy;
            var monto = Dinero.Redondear(dto.Amount);

            // 🔒 Protocolo de bloqueo: empresa → periodo (hoy: el ajuste va en el periodo actual) → caja abierta (si mueve efectivo)
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<AjusteFinancieroDto>.Conflict(b.Error!);
            var o = await OrigenAsync(businessId, tipo, dto.SourceId);
            if (o == null) return ServiceResult<AjusteFinancieroDto>.NotFound("Registro no encontrado.");
            if (o.Anulado) return ServiceResult<AjusteFinancieroDto>.Conflict("Ese registro está anulado: no se ajusta.");

            // Solo lo que ya no se puede tocar: su caja cerrada o su periodo cerrado. Lo demás se edita o se anula directo.
            var cierre = await _periodos.CierreEnAsync(businessId, o.Fecha);
            var cajaCerrada = o.Sesion is Guid sid && await _caja.SesionCerradaAsync(sid);
            if (cierre == null && !cajaCerrada)
                return ServiceResult<AjusteFinancieroDto>.BadRequest("Ese registro todavía se puede anular o editar: corrígelo directamente.");

            // Los ajustes no dejan el registro en negativo
            var previos = await _context.FinancialAdjustments.Where(a => a.SourceId == o.Id && a.VoidedAt == null).SumAsync(a => (decimal?)a.Amount) ?? 0;
            if (o.Monto + previos + monto < 0)
                return ServiceResult<AjusteFinancieroDto>.BadRequest($"El ajuste dejaría el registro en negativo: vale {Pesos(o.Monto + previos)} con los ajustes anteriores.");

            // Autorización: alguien distinto de quien registró el original; el dueño puede autorizarse a sí mismo con motivo
            var nota = Limpio(dto.AuthorizationNote);
            var auto = o.RegistradoPor == byUserId;
            if (auto && !esDueno)
                return ServiceResult<AjusteFinancieroDto>.Unauthorized("El ajuste lo autoriza alguien distinto de quien registró el original (o el dueño, con motivo).");
            if (auto && (nota == null || nota.Length < 5))
                return ServiceResult<AjusteFinancieroDto>.BadRequest("Registraste el original: para autorizarte a ti mismo, escribe el motivo de la autorización.");

            // Efecto en caja: solo si hoy se movió efectivo real (una devolución, un pago que faltó). Entra a la caja abierta.
            var kind = tipo == AdjustmentSources.Payment ? AdjustmentKinds.Income : AdjustmentKinds.Expense;
            CashSession? caja = null;
            var ajusteId = Guid.NewGuid();
            if (dto.CashEffect)
            {
                caja = await _bloqueo.CajaAbiertaAsync(businessId);
                if (caja == null) return ServiceResult<AjusteFinancieroDto>.Conflict("Para mover efectivo hoy, abre la caja.");
                var efecto = kind == AdjustmentKinds.Income ? monto : -monto;
                if (efecto < 0)
                {
                    var (falta, faltante) = await _caja.FaltanteAsync(businessId, caja.CashSessionId, ajusteId, -efecto, 0, dto.CoverShortfall, byUserId, "el ajuste");
                    if (falta != null) return ServiceResult<AjusteFinancieroDto>.Conflict(falta, CajaService.FaltaEfectivo, faltante);
                }
            }

            var numero = (await _context.FinancialAdjustments.Where(a => a.BusinessId == businessId).MaxAsync(a => (int?)a.Number) ?? 0) + 1;
            var aj = new FinancialAdjustment
            {
                AdjustmentId = ajusteId, BusinessId = businessId, Number = numero, Kind = kind, SourceType = tipo, SourceId = o.Id,
                SourceDate = o.Fecha.Date, SourceText = o.Texto.Length <= 200 ? o.Texto : o.Texto[..200], Amount = monto, Date = hoy, Reason = motivo,
                CashEffect = dto.CashEffect, Method = dto.CashEffect ? Efectivo : null, CashSessionId = caja?.CashSessionId,
                RecordedByUserId = byUserId, AuthorizedByUserId = byUserId, SelfAuthorized = auto, AuthorizationNote = nota, CreatedAt = DateTime.UtcNow
            };
            _context.FinancialAdjustments.Add(aj);

            // T11 (P-34, regla 4 de Claudia): si ese cobro ya se liquidó con base "cobrado", la comisión se corrige con un ajuste
            // posterior (descuento o bono con motivo) que entra en la siguiente liquidación de esa persona y se ve en su comprobante
            if (tipo == AdjustmentSources.Payment)
            {
                var liquidadas = await _context.PayClosureLines.AsNoTracking()
                    .Where(l => l.PaymentId == o.Id && l.Base == CommissionBases.Collected
                                && l.Worker.Closure.VoidedAt == null && l.Worker.Closure.ReplacedByClosureId == null)
                    .Select(l => new { l.Price, l.Commission, l.Worker.UserId, l.Worker.ClosureId, l.Worker.Closure.Number }).ToListAsync();
                foreach (var g in liquidadas.GroupBy(l => new { l.UserId, l.ClosureId, l.Number }))
                {
                    var baseLiq = g.Sum(l => l.Price);
                    if (baseLiq <= 0) continue;
                    var delta = Dinero.Redondear(g.Sum(l => l.Commission) * monto / baseLiq);
                    if (delta == 0) continue;
                    var post = new PayClosureAdjustment
                    {
                        AdjustmentId = Guid.NewGuid(), BusinessId = businessId, OriginClosureId = g.Key.ClosureId, UserId = g.Key.UserId,
                        Type = delta < 0 ? "Descuento" : "Bono", Amount = Math.Abs(delta),
                        Reason = $"Ajuste {aj.Code} de un cobro liquidado en CIE-{g.Key.Number:0000}: {motivo}".Length <= 300
                            ? $"Ajuste {aj.Code} de un cobro liquidado en CIE-{g.Key.Number:0000}: {motivo}"
                            : $"Ajuste {aj.Code} de un cobro liquidado en CIE-{g.Key.Number:0000}",
                        CreatedByUserId = byUserId, CreatedAt = DateTime.UtcNow,
                        Kind = delta < 0 ? DeductionKinds.CommissionCorrection : null, Group = delta < 0 ? DeductionKinds.Remuneration : null,
                        WorkerConsent = true, ConsentNote = "Corrección automática de la comisión (no es una multa)"
                    };
                    _context.PayClosureAdjustments.Add(post);
                    _audit.Registrar(businessId, byUserId, AuditEntities.ClosureAdjustment, post.AdjustmentId, AuditActions.Create, post.Amount, null,
                        new { post.Type, post.Amount, post.Reason, post.UserId, Origin = $"CIE-{g.Key.Number:0000}", From = aj.Code });
                }
            }

            _audit.Registrar(businessId, byUserId, AuditEntities.FinancialAdjustment, aj.AdjustmentId, AuditActions.Create, monto, null,
                new { aj.Code, aj.Kind, aj.SourceType, aj.SourceId, SourceDate = aj.SourceDate.ToString("yyyy-MM-dd"), aj.Amount, aj.CashEffect, aj.CashSessionId,
                    aj.SelfAuthorized, aj.AuthorizationNote, ClosedIn = cierre?.Code, SourceCashClosed = cajaCerrada }, motivo);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AjusteFinancieroDto>.Ok((await ListarAsync(businessId, null, null, o.Id)).First(x => x.AdjustmentId == aj.AdjustmentId));
        }

        public async Task<ServiceResult<AjusteFinancieroDto>> AnularAsync(Guid businessId, Guid id, Guid byUserId, string motivo)
        {
            var nota = Limpio(motivo);
            if (nota == null || nota.Length < 5) return ServiceResult<AjusteFinancieroDto>.BadRequest("Escribe el motivo.");
            // 🔒 Protocolo de bloqueo: empresa → periodo (el del ajuste y hoy) → su caja
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var aj = await _context.FinancialAdjustments.FirstOrDefaultAsync(a => a.AdjustmentId == id && a.BusinessId == businessId);
            if (aj == null) return ServiceResult<AjusteFinancieroDto>.NotFound("Ajuste no encontrado.");
            if (aj.VoidedAt != null) return ServiceResult<AjusteFinancieroDto>.Conflict("Ese ajuste ya estaba anulado.");
            if (await _bloqueo.PeriodoAsync(businessId, (aj.Date, "Ese ajuste"), (FechaColombia.Hoy, "Hoy")) is { } periodo)
                return ServiceResult<AjusteFinancieroDto>.Conflict(periodo);
            if (aj.CashSessionId is Guid sid && await _caja.SesionCerradaAsync(sid))
                return ServiceResult<AjusteFinancieroDto>.Conflict("El efectivo de ese ajuste quedó en una caja cerrada: ya no se anula. Registra otro ajuste.");
            aj.VoidedAt = DateTime.UtcNow;
            aj.VoidReason = nota;
            aj.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.FinancialAdjustment, aj.AdjustmentId, AuditActions.Void, aj.Amount,
                new { aj.Code, aj.Amount, aj.SourceId }, null, nota);
            await _caja.AnularAportesDeAsync(businessId, aj.AdjustmentId, byUserId, $"Se anuló el ajuste que lo originó: {nota}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AjusteFinancieroDto>.Ok((await ListarAsync(businessId, null, null, aj.SourceId)).First(x => x.AdjustmentId == id));
        }
    }
}
