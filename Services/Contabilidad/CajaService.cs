using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Sesiones de caja (docs/FINANZAS.md, F3): abrir con base y responsable, relevar con acta, movimientos manuales
    // de efectivo y cerrar contando (con conciliación opcional de los otros medios). Las diferencias solo se registran.
    public interface ICajaService
    {
        Task<CashSession?> AbiertaAsync(Guid businessId);
        // La caja se exige siempre, salvo con el modo contingencia vigente (T8)
        Task<bool> RequiereCajaAsync(Guid businessId);
        Task<ServiceResult<EstadoCajaDto>> EncenderContingenciaAsync(Guid businessId, Guid byUserId, bool esDueno, string motivo);
        Task<ServiceResult<EstadoCajaDto>> TerminarContingenciaAsync(Guid businessId, Guid byUserId, bool esDueno);
        // Cerrada = lo ligado a ella ya no se anula ni se edita
        Task<bool> SesionCerradaAsync(Guid? cashSessionId);
        // Primer día operado con sesiones (desde ahí el cuadre diario anterior queda de solo lectura)
        Task<DateTime?> PrimerDiaConSesionesAsync(Guid businessId);

        Task<EstadoCajaDto> EstadoAsync(Guid businessId, bool puedeOperar);
        Task<EstadoCajaDto> EstadoAsync(Guid businessId, bool puedeOperar, bool esDueno);
        Task<SesionCajaDto?> DetalleAsync(Guid businessId, Guid id);
        Task<List<SesionCajaResumenDto>> ListarAsync(Guid businessId, DateTime from, DateTime to);
        // esDueno: solo el dueño elige a otra persona como responsable; los demás abren a su nombre
        Task<ServiceResult<SesionCajaDto>> AbrirAsync(Guid businessId, Guid byUserId, AbrirCajaDto dto, bool esDueno);
        Task<ServiceResult<SesionCajaDto>> RelevarAsync(Guid businessId, Guid id, Guid byUserId, RelevoCajaDto dto);
        Task<ServiceResult<SesionCajaDto>> MovimientoAsync(Guid businessId, Guid id, Guid byUserId, MovimientoCajaDto dto);
        // Una salida que dejaría la caja en negativo: sin "cubrir" dice cuánto falta; con "cubrir" registra antes el aporte del dueño
        Task<(string? Error, decimal Faltante)> FaltanteAsync(Guid businessId, Guid sesionId, Guid salidaId, decimal salida, decimal yaIncluido, bool cubrir, Guid byUserId, string que);
        // H-35: los aportes automáticos de una salida (Reference = su id). Al anularla se anulan con ella; al editarla se rehacen
        Task<decimal> AnularAportesDeAsync(Guid businessId, Guid salidaId, Guid byUserId, string motivo);
        Task<ServiceResult<SesionCajaDto>> AnularMovimientoAsync(Guid businessId, Guid id, Guid movementId, Guid byUserId, string motivo);
        Task<ServiceResult<SesionCajaDto>> CerrarAsync(Guid businessId, Guid id, Guid byUserId, CerrarCajaDto dto);

        // Servicios finalizados con saldo (T7): para el cierre de la caja, el resumen y la ficha del cliente
        Task<List<ServicioSinCobroDto>> ConSaldoAsync(Guid businessId, DateTime? from, DateTime? to, Guid? clientId, bool soloSinDecidir);

        // Caja fuerte y pendiente de consignar (T5)
        Task<CajaFuerteDto> CajaFuerteAsync(Guid businessId, DateTime from, DateTime to, bool puedeOperar);
        Task<CajaFuerteDto> CajaFuerteAsync(Guid businessId, DateTime from, DateTime to, bool puedeOperar, Guid callerId, bool esDueno);
        // Caja fuerte T2: responsable (ver, ofrecer, aceptar, rechazar o cancelar la entrega)
        Task<CustodiaCajaFuerteDto> CustodiaAsync(Guid businessId, Guid callerId, bool esDueno, bool puedeOperar);
        Task<ServiceResult<CustodiaCajaFuerteDto>> OfrecerCustodiaAsync(Guid businessId, Guid byUserId, bool esDueno, OfrecerCustodiaDto dto);
        Task<ServiceResult<CustodiaCajaFuerteDto>> DecidirCustodiaAsync(Guid businessId, Guid id, Guid byUserId, bool esDueno, string decision, string? nota);
        Task<string?> NombreResponsableCajaFuerteAsync(Guid businessId);
        // Caja fuerte T3: consignar, entregar a una persona o retiro del dueño (esDueno: el dueño puede aunque no la tenga a cargo)
        Task<ServiceResult<CajaFuerteDto>> ConsignarAsync(Guid businessId, Guid byUserId, ConsignacionDto dto, bool esDueno = true);
        Task<ServiceResult<CajaFuerteDto>> AnularConsignacionAsync(Guid businessId, Guid id, Guid byUserId, string motivo);
    }

    public class CajaService : ICajaService
    {
        // Una diferencia de caja se explica con detalle (no basta "Bien"): qué pasó o que está pendiente de identificar
        public const int MinNotaDiferencia = 15;
        private const string ExplicaDiferencia =
            "Explica la diferencia con detalle (al menos 15 caracteres), por ejemplo: «Sobrante de $ 50 por cambio mal dado, pendiente de identificar».";
        private static bool NotaDeDiferencia(string? nota) => (nota?.Trim().Length ?? 0) >= MinNotaDiferencia;

        private const string Efectivo = "Efectivo";
        private readonly AgendaProDbContext _context;
        private readonly IPeriodosCerrados _periodos;
        private readonly IAuditoria _audit;
        private readonly IBloqueoContable _bloqueo;
        private readonly IDestinatarios _destinatarios;
        private readonly INotificationService _notificaciones;

        public CajaService(AgendaProDbContext context, IPeriodosCerrados periodos, IAuditoria audit, IBloqueoContable bloqueo, IDestinatarios destinatarios,
            INotificationService notificaciones)
        {
            _notificaciones = notificaciones;
            _destinatarios = destinatarios;
            _bloqueo = bloqueo;
            _context = context;
            _periodos = periodos;
            _audit = audit;
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string Pesos(decimal v) => CalculoPago.Pesos(v);

        public Task<CashSession?> AbiertaAsync(Guid businessId) =>
            _context.CashSessions.AsNoTracking().FirstOrDefaultAsync(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Open);

        // ──────────────────────────────────────────── Modo contingencia (T8, REGLAS-CONTABLES §6.5)
        // Vigente = encendido, sin terminar y antes de su vencimiento. La caja se exige siempre; solo así se cobra sin caja.

        public async Task<bool> RequiereCajaAsync(Guid businessId)
        {
            await TerminarSiVencioAsync(businessId);
            var b = await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                .Select(x => new { x.CashContingencyFrom, x.CashContingencyUntil, x.CashContingencyEndedAt }).FirstAsync();
            return !(b.CashContingencyFrom != null && b.CashContingencyEndedAt == null && b.CashContingencyUntil > DateTime.UtcNow);
        }

        // La deja terminada y en la bitácora (quién la encendió, cuándo terminó, por qué y cuántos cobros hubo)
        private async Task CerrarContingenciaAsync(Business b, Guid? byUserId, string porque)
        {
            var desde = b.CashContingencyFrom!.Value;
            var ahora = DateTime.UtcNow;
            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == b.BusinessId && p.WithoutCash && p.CreatedAt >= desde && p.CreatedAt <= ahora && p.VoidedAt == null)
                .Select(p => p.Amount + p.Tip).ToListAsync();
            b.CashContingencyEndedAt = ahora;
            _audit.Registrar(b.BusinessId, byUserId, AuditEntities.CashContingency, b.BusinessId, AuditActions.Close, cobros.Sum(), null,
                new { From = desde, Until = b.CashContingencyUntil, EndedAt = ahora, b.CashContingencyByUserId, Payments = cobros.Count, Amount = cobros.Sum(), EndReason = porque },
                porque);
        }

        // Vence sola a las 24 h: la primera lectura después del vencimiento la deja terminada (con su rastro)
        private async Task TerminarSiVencioAsync(Guid businessId)
        {
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            if (b.CashContingencyFrom == null || b.CashContingencyEndedAt != null || b.CashContingencyUntil > DateTime.UtcNow) return;
            await CerrarContingenciaAsync(b, null, "Venció a las 24 horas");
            await _context.SaveChangesAsync();
        }

        public async Task<ServiceResult<EstadoCajaDto>> EncenderContingenciaAsync(Guid businessId, Guid byUserId, bool esDueno, string motivo)
        {
            // P-20: solo el dueño; quien opera la caja o gestiona la contabilidad no puede
            if (!esDueno) return ServiceResult<EstadoCajaDto>.Unauthorized("El modo contingencia solo lo enciende el dueño.");
            var nota = Limpio(motivo);
            if (nota == null || nota.Length < 5) return ServiceResult<EstadoCajaDto>.BadRequest("Escribe el motivo.");
            await TerminarSiVencioAsync(businessId);
            // 🔒 Protocolo de bloqueo: empresa → periodo (hoy)
            await using var bl = await _bloqueo.EntrarAsync(businessId, (FechaColombia.Hoy, "Hoy"));
            if (bl.Bloqueado) return ServiceResult<EstadoCajaDto>.Conflict(bl.Error!);
            if (await AbiertaAsync(businessId) is { } abierta)
                return ServiceResult<EstadoCajaDto>.Conflict($"La caja {abierta.Code} está abierta: los cobros entran en ella. La contingencia es para cuando no se puede abrir la caja.");
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            if (b.CashContingencyFrom != null && b.CashContingencyEndedAt == null && b.CashContingencyUntil > DateTime.UtcNow)
                return ServiceResult<EstadoCajaDto>.Conflict("El modo contingencia ya está encendido.");
            var ahora = DateTime.UtcNow;
            b.CashContingencyFrom = ahora;
            b.CashContingencyUntil = ahora.AddHours(24);
            b.CashContingencyEndedAt = null;
            b.CashContingencyByUserId = byUserId;
            b.CashContingencyReason = nota;
            _audit.Registrar(businessId, byUserId, AuditEntities.CashContingency, businessId, AuditActions.Open, null, null,
                new { From = ahora, Until = b.CashContingencyUntil, Reason = nota }, nota);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await bl.ConfirmarAsync();
            return ServiceResult<EstadoCajaDto>.Ok(await EstadoAsync(businessId, true, true));
        }

        public async Task<ServiceResult<EstadoCajaDto>> TerminarContingenciaAsync(Guid businessId, Guid byUserId, bool esDueno)
        {
            if (!esDueno) return ServiceResult<EstadoCajaDto>.Unauthorized("El modo contingencia solo lo termina el dueño (o vence solo).");
            await using var bl = await _bloqueo.EntrarAsync(businessId);
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            if (b.CashContingencyFrom == null || b.CashContingencyEndedAt != null || b.CashContingencyUntil <= DateTime.UtcNow)
                return ServiceResult<EstadoCajaDto>.Conflict("El modo contingencia no está encendido.");
            await CerrarContingenciaAsync(b, byUserId, "La terminó el dueño");
            await _context.SaveChangesAsync();
            await bl.ConfirmarAsync();
            return ServiceResult<EstadoCajaDto>.Ok(await EstadoAsync(businessId, true, true));
        }

        private async Task<ContingenciaDto?> ContingenciaAsync(Guid businessId, Dictionary<Guid, string> nombres)
        {
            var b = await _context.Businesses.AsNoTracking().FirstAsync(x => x.BusinessId == businessId);
            if (b.CashContingencyFrom is not DateTime desde) return null;
            var hasta = b.CashContingencyEndedAt ?? DateTime.UtcNow;
            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.WithoutCash && p.CreatedAt >= desde && p.CreatedAt <= hasta && p.VoidedAt == null)
                .Select(p => p.Amount + p.Tip).ToListAsync();
            return new ContingenciaDto
            {
                Active = b.CashContingencyEndedAt == null && b.CashContingencyUntil > DateTime.UtcNow,
                From = desde, Until = b.CashContingencyUntil ?? desde, EndedAt = b.CashContingencyEndedAt,
                ByName = b.CashContingencyByUserId is Guid u ? nombres.GetValueOrDefault(u) : null, Reason = b.CashContingencyReason,
                Payments = cobros.Count, Amount = cobros.Sum()
            };
        }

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
            if (s == null) return null;
            var nombres = await NombresAsync(businessId);
            var vivo = await ArmarAsync(s, nombres);
            // T9 (REGLAS §6.4, AZ-024): cerrada y con acta en la foto → el acta es la foto; lo posterior va aparte
            var acta = s.Status == CashSessionStatus.Closed ? LeerActa(s.SummaryJson) : null;
            if (acta == null) return vivo;
            acta.FromSnapshot = true;
            acta.Later = await PosteriorAsync(businessId, s, acta, vivo, nombres);
            return acta;
        }

        // Acta guardada al cerrar (desde T9). Las cajas cerradas antes no la tienen: se muestran en vivo, como antes.
        private record FotoCierre(SesionCajaDto? Acta);
        private static SesionCajaDto? LeerActa(string? json)
        {
            if (json == null) return null;
            try { return JsonSerializer.Deserialize<FotoCierre>(json, CalculoPago.Json)?.Acta; }
            catch (JsonException) { return null; }
        }

        // Lo que no estaba en el acta o cambió después del cierre: movimientos ligados a la caja que no están en la foto
        // o cuya anulación difiere, y las regularizaciones cuyo efectivo se dio por contado en este arqueo (T7)
        private async Task<List<MovimientoSesionDto>> PosteriorAsync(Guid businessId, CashSession s, SesionCajaDto acta, SesionCajaDto vivo, Dictionary<Guid, string> nombres)
        {
            var enActa = acta.Movements.ToDictionary(m => m.Id);
            var r = vivo.Movements
                .Where(m => !enActa.TryGetValue(m.Id, out var a) || a.Voided != m.Voided)
                .Select(m => { m.Detail = (enActa.ContainsKey(m.Id) ? "Cambió después del cierre" : "Se ligó después del cierre") + (m.Detail != null ? " · " + m.Detail : ""); return m; })
                .ToList();
            var regs = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.CountedInSessionId == s.CashSessionId)
                .Select(p => new { p.PaymentId, p.CreatedAt, p.Amount, p.Tip, p.Method, p.VoidedAt, p.VoidReason, p.RecordedByUserId, p.PaidOn, p.RegularizationNote,
                    Cliente = p.Appointment.Client.Name, Servicio = p.Appointment.Service.Name })
                .ToListAsync();
            r.AddRange(regs.Select(p => new MovimientoSesionDto
            {
                Id = p.PaymentId, Kind = "Cobro", At = p.CreatedAt, Title = p.Cliente ?? "Cliente",
                Detail = $"Regularización: pagó el {p.PaidOn:dd/MM/yyyy}, contado en este arqueo · {p.Servicio} · {p.RegularizationNote}",
                Method = p.Method, Amount = p.Amount, Tip = p.Tip, Voided = p.VoidedAt != null, VoidReason = p.VoidReason,
                RecordedByName = p.RecordedByUserId is Guid u ? nombres.GetValueOrDefault(u) : null
            }));
            // T10: ajustes de los cobros y gastos de esta caja (la corrigen sin cambiar su acta)
            var ids = acta.Movements.Where(m => m.Kind is "Cobro" or "Gasto").Select(m => m.Id).ToList();
            var ajustes = await _context.FinancialAdjustments.AsNoTracking().Where(a => a.BusinessId == businessId && ids.Contains(a.SourceId)).ToListAsync();
            r.AddRange(ajustes.Select(a => new MovimientoSesionDto
            {
                Id = a.AdjustmentId, Kind = "Ajuste", At = a.CreatedAt, Title = $"Ajuste {a.Code}",
                Detail = $"Corrige: {a.SourceText} · {a.Reason}{(a.CashEffect ? " · con efectivo hoy" : " · sin mover efectivo")}",
                Method = a.Method ?? "—", Amount = a.Amount, Voided = a.VoidedAt != null, VoidReason = a.VoidReason,
                RecordedByName = nombres.GetValueOrDefault(a.RecordedByUserId)
            }));
            return r.OrderBy(m => m.At).ToList();
        }

        private async Task<SesionCajaDto> ArmarAsync(CashSession s, Dictionary<Guid, string> nombres)
        {
            string? N(Guid? u) => u is Guid g ? nombres.GetValueOrDefault(g) : null;
            var id = s.CashSessionId;
            var abierta = s.Status == CashSessionStatus.Open;

            var cobros = await _context.AppointmentPayments.AsNoTracking().Where(p => p.CashSessionId == id)
                .Select(p => new { p.PaymentId, p.CreatedAt, p.Amount, p.Tip, p.Method, p.VoidedAt, p.VoidReason, p.RecordedByUserId, p.TipStatus, p.TipAlert,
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
            // T10: ajustes con efecto en caja (efectivo real de hoy): + entra (más ingreso o gasto menor), − sale
            var ajustes = await _context.FinancialAdjustments.AsNoTracking().Where(a => a.CashSessionId == id).ToListAsync();
            decimal Efecto(FinancialAdjustment a) => a.Kind == AdjustmentKinds.Income ? a.Amount : -a.Amount;
            // P5: ventas de tarjetas de regalo (entra) y sus devoluciones o ventas anuladas (sale), con cualquier medio:
            // todas van al cuadre por medio; solo las de efectivo mueven el esperado
            var regalos = await _context.GiftCardMovements.AsNoTracking().Where(m => m.CashSessionId == id && m.Money > 0)
                .Select(m => new { m.MovementId, m.Kind, m.Money, m.Method, m.CreatedAt, m.ByUserId, m.Reason, Codigo = m.GiftCard.Code }).ToListAsync();
            decimal EfectoRegalo(string kind, decimal money) => kind == GiftMovementKinds.Sale ? money : -money;

            var cobrosV = cobros.Where(p => p.VoidedAt == null).ToList();
            // El traslado del cierre sale después de contar: no entra en el esperado
            var traslado = manuales.FirstOrDefault(m => m.AtClose && m.VoidedAt == null);
            manuales = manuales.Where(m => !m.AtClose).ToList();
            // T6 (P-17 y P-18): la propina entregada en el momento no queda en la caja; la que queda en custodia, sí
            var entra = cobrosV.Where(p => p.Method == Efectivo).Sum(p => p.Amount + (p.TipStatus == TipStatuses.Delivered ? 0 : p.Tip))
                        + manuales.Where(m => m.VoidedAt == null && m.Type == CashMovementTypes.In).Sum(m => m.Amount);
            var sale = gastos.Where(g => g.VoidedAt == null).Sum(g => g.Amount)
                       + anticipos.Where(a => a.VoidedAt == null).Sum(a => a.Amount)
                       + nomina.Where(p => p.VoidedAt == null).Sum(p => p.Amount)
                       + manuales.Where(m => m.VoidedAt == null && m.Type == CashMovementTypes.Out).Sum(m => m.Amount);
            entra += ajustes.Where(a => a.VoidedAt == null && Efecto(a) > 0).Sum(Efecto);
            var regalosEfectivo = regalos.Where(r => r.Method == Efectivo).ToList();
            entra += regalosEfectivo.Where(r => r.Kind == GiftMovementKinds.Sale).Sum(r => r.Money);
            sale += regalosEfectivo.Where(r => r.Kind != GiftMovementKinds.Sale).Sum(r => r.Money);
            sale += ajustes.Where(a => a.VoidedAt == null && Efecto(a) < 0).Sum(a => -Efecto(a));

            var movs = new List<MovimientoSesionDto>();
            movs.AddRange(cobros.Select(p => new MovimientoSesionDto
            {
                Id = p.PaymentId, Kind = "Cobro", At = p.CreatedAt, Title = p.Cliente ?? "Cliente", Detail = p.Servicio, Method = p.Method,
                Amount = p.Amount, Tip = p.Tip, Voided = p.VoidedAt != null, VoidReason = p.VoidReason, RecordedByName = N(p.RecordedByUserId),
                TipDelivered = p.TipStatus == TipStatuses.Delivered, TipAlert = p.TipAlert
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
            movs.AddRange(manuales.Select(m => Manual(m, N, abierta)));
            movs.AddRange(ajustes.Select(a => new MovimientoSesionDto
            {
                Id = a.AdjustmentId, Kind = "Ajuste", At = a.CreatedAt, Title = $"Ajuste {a.Code}", Detail = $"{a.SourceText} · {a.Reason}",
                Method = Efectivo, Amount = Efecto(a), Voided = a.VoidedAt != null, VoidReason = a.VoidReason, RecordedByName = N(a.RecordedByUserId)
            }));

            // Las filas no se anulan: una venta anulada lleva su propia fila de salida (SaleVoid)
            movs.AddRange(regalos.Select(r => new MovimientoSesionDto
            {
                Id = r.MovementId, Kind = "Regalo", At = r.CreatedAt,
                Title = r.Kind == GiftMovementKinds.Sale ? $"Venta de tarjeta de regalo {r.Codigo}"
                      : r.Kind == GiftMovementKinds.Refund ? $"Devolución de tarjeta de regalo {r.Codigo}" : $"Venta anulada de tarjeta de regalo {r.Codigo}",
                Detail = r.Reason, Method = r.Method ?? Efectivo, Amount = EfectoRegalo(r.Kind, r.Money), RecordedByName = N(r.ByUserId)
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
                OpeningDifference = s.OpeningSuggested is decimal sug ? s.OpeningBase - sug : null,
                RetainedForNext = s.RetainedForNext,
                TransferredAtClose = s.Counted is decimal ct && s.RetainedForNext is decimal rt ? ct - rt : null,
                CloseTransfer = traslado == null ? null : Manual(traslado, N, false),
                TotalCollected = cobrosV.Sum(p => p.Amount), TotalTips = cobrosV.Sum(p => p.Tip),
                TotalGiftCards = regalos.Sum(r => EfectoRegalo(r.Kind, r.Money)),
                ByMethod = PorMedio(cobrosV.Select(p => (p.Method, p.Amount, p.Tip)).ToList(),
                    regalos.Select(r => (r.Method ?? Efectivo, EfectoRegalo(r.Kind, r.Money))).ToList(), reportado),
                Movements = movs.OrderByDescending(m => m.At).ToList(),
                Handovers = relevos.Select(h => new RelevoDto
                {
                    HandoverId = h.HandoverId, At = h.At, FromName = N(h.FromUserId), ToName = N(h.ToUserId),
                    Expected = h.Expected, Counted = h.Counted, Difference = h.Difference, Note = h.Note
                }).ToList()
            };
        }

        private record ResumenCierre(List<MedioCajaDto> ByMethod);

        // Cuadre por medio: cobros (con propina) y tarjetas de regalo vendidas o devueltas con ese medio
        private static List<MedioCajaDto> PorMedio(List<(string Method, decimal Amount, decimal Tip)> cobros,
            List<(string Method, decimal Money)> regalos, Dictionary<string, decimal> reportado) =>
            cobros.Select(c => c.Method).Concat(regalos.Select(r => r.Method)).Distinct().Select(medio =>
            {
                var cs = cobros.Where(c => c.Method == medio).ToList();
                var rs = regalos.Where(r => r.Method == medio).ToList();
                var m = new MedioCajaDto
                {
                    Method = medio, Count = cs.Count, Amount = cs.Sum(c => c.Amount), Tips = cs.Sum(c => c.Tip),
                    GiftCount = rs.Count, GiftCards = rs.Sum(r => r.Money)
                };
                if (reportado.TryGetValue(medio, out var rep)) { m.Reported = rep; m.Difference = rep - Esperado(m); }
                return m;
            }).OrderByDescending(m => m.Amount + m.GiftCards).ToList();

        private static decimal Esperado(MedioCajaDto m) => m.Amount + m.Tips + m.GiftCards;

        private static MovimientoSesionDto Manual(CashMovement m, Func<Guid?, string?> n, bool abierta) => new()
        {
            Id = m.MovementId, Kind = m.Type == CashMovementTypes.In ? "Ingreso" : "Retiro", At = m.At,
            Title = CashNatures.Nombre(m.Nature, m.Type), Detail = DetalleManual(m), Method = Efectivo,
            Amount = m.Type == CashMovementTypes.In ? m.Amount : -m.Amount, Voided = m.VoidedAt != null, VoidReason = m.VoidReason,
            RecordedByName = n(m.RecordedByUserId), CanVoid = abierta && !m.AtClose && m.VoidedAt == null,
            Nature = m.Nature, Place = m.Place, ReceiverName = m.ReceiverName, Reference = m.Reference, AtClose = m.AtClose,
            RecipientKind = TiposDestinatario.De(m.RecipientUserId, m.RecipientId, m.RecipientDocument), RecipientPhone = m.RecipientPhone,
            RecipientDocument = DatoPersonal.Enmascarar(m.RecipientDocument)
        };

        // "Banco · Ref. 123 · Juan · motivo"
        private static string DetalleManual(CashMovement m) => string.Join(" · ", new[]
        {
            m.Place == null ? null : (m.Type == CashMovementTypes.In ? "Desde " : "A ") + CashPlaces.Nombre(m.Place).ToLowerInvariant(),
            m.ReceiverName, m.RecipientDocument == null ? null : "CC " + DatoPersonal.Enmascarar(m.RecipientDocument),
            m.Reference == null || Guid.TryParse(m.Reference, out _) ? null : "Ref. " + m.Reference, m.Reason   // un Guid es la salida de un aporte automático (H-35): el motivo ya la nombra
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

        public Task<EstadoCajaDto> EstadoAsync(Guid businessId, bool puedeOperar) => EstadoAsync(businessId, puedeOperar, false);

        public async Task<EstadoCajaDto> EstadoAsync(Guid businessId, bool puedeOperar, bool esDueno)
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
                TargetBase = await _context.Businesses.Where(x => x.BusinessId == businessId).Select(x => x.CashTargetBase).FirstAsync(),
                Contingency = await ContingenciaAsync(businessId, nombres),
                CanManageContingency = esDueno,
                WithoutCashCount = await _context.AppointmentPayments.CountAsync(p => p.BusinessId == businessId && p.WithoutCash && p.CashSessionId == null && p.VoidedAt == null),
                WithoutCashAmount = await _context.AppointmentPayments.Where(p => p.BusinessId == businessId && p.WithoutCash && p.CashSessionId == null && p.VoidedAt == null).SumAsync(p => (decimal?)(p.Amount + p.Tip)) ?? 0,
                Recent = await ListarAsync(businessId, hoy.AddDays(-30), hoy),
                SafeCustodianName = await NombreResponsableCajaFuerteAsync(businessId),
                Team = await PuedenTenerCaja(businessId).AsNoTracking()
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
                    Expected = s.Expected, Counted = s.Counted, Difference = s.Difference, RetainedForNext = s.RetainedForNext,
                    OpeningDifference = s.OpeningSuggested != null ? s.OpeningBase - s.OpeningSuggested : null,
                    TransferredAtClose = s.Counted != null && s.RetainedForNext != null ? s.Counted - s.RetainedForNext : null,
                    CloseDestination = _context.CashMovements.Where(m => m.CashSessionId == s.CashSessionId && m.AtClose && m.VoidedAt == null)
                        .Select(m => m.Nature == CashNatures.OwnerWithdrawal ? "Retiro del dueño"
                            : m.Place == CashPlaces.Safe ? "Caja fuerte" : m.Place == CashPlaces.Bank ? "Banco" : "Persona").FirstOrDefault(),
                    ResponsibleName = _context.Users.Where(u => u.UserId == s.ResponsibleUserId).Select(u => u.Name).FirstOrDefault(),
                    Handovers = _context.CashHandovers.Count(h => h.CashSessionId == s.CashSessionId)
                })
                .ToListAsync();
        }

        // Base sugerida: lo que quedó en la caja al cerrar la última sesión (cerradas antes de registrar lo que queda:
        // lo contado), o lo contado en el último cuadre diario si aún no hay sesiones
        private async Task<(decimal Base, bool Hay)> BaseSugeridaAsync(Guid businessId)
        {
            var ultima = await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Closed)
                .OrderByDescending(s => s.Number).Select(s => new { s.RetainedForNext, s.Counted }).FirstOrDefaultAsync();
            if (ultima != null) return (ultima.RetainedForNext ?? ultima.Counted ?? 0, true);
            var cuadre = await _context.CashDays.AsNoTracking().Where(c => c.BusinessId == businessId)
                .OrderByDescending(c => c.Date).Select(c => (decimal?)c.Counted).FirstOrDefaultAsync();
            return cuadre != null ? (cuadre.Value, true) : (0, false);
        }

        // ──────────────────────────────────────────── Operaciones

        // Quién puede responder por la caja (2026-11-21): alguien activo del equipo que sea dueño, opere la caja o gestione
        // la contabilidad. Es la lista del panel (Team) y la regla al abrir y al relevar.
        private IQueryable<User> PuedenTenerCaja(Guid businessId) => _context.Users.Where(u =>
            u.BusinessId == businessId && u.Active && u.Role != Roles.PlatformAdmin
            && (u.Role == Roles.Owner || u.UserPermissions.Any(p => p.Permission.Code == PermissionCodes.CashOperate
                                                                  || p.Permission.Code == PermissionCodes.AccountingManage)));

        private Task<bool> PuedeTenerCajaAsync(Guid businessId, Guid userId) =>
            PuedenTenerCaja(businessId).AnyAsync(u => u.UserId == userId);

        private async Task<CashSession?> AbiertaBloqueadaAsync(Guid businessId, Guid id)
        {
            // 🔒 Lo que cambia una sesión va de a uno (relevo, movimiento y cierre no se cruzan)
            // ToList sin componer: así el FOR UPDATE va tal cual y no dentro de una subconsulta
            var filas = await _context.CashSessions.FromSqlInterpolated(
                $"SELECT * FROM CashSessions WHERE CashSessionId = {id} AND BusinessId = {businessId} FOR UPDATE").IgnoreQueryFilters().ToListAsync();
            return filas.FirstOrDefault();
        }

        public async Task<ServiceResult<SesionCajaDto>> AbrirAsync(Guid businessId, Guid byUserId, AbrirCajaDto dto, bool esDueno)
        {
            var hoy = FechaColombia.Hoy;
            var responsable = dto.ResponsibleUserId ?? byUserId;
            if (!esDueno && responsable != byUserId)
                return ServiceResult<SesionCajaDto>.BadRequest("Al abrir la caja, la responsable eres tú. Solo el dueño la abre a nombre de otra persona.");
            if (!await PuedeTenerCajaAsync(businessId, responsable))
                return ServiceResult<SesionCajaDto>.BadRequest("El responsable debe ser alguien activo del equipo con permiso para operar la caja.");

            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → periodo. Una sola apertura a la vez y nunca
            // dentro de un periodo que se está cerrando (P-21).
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<SesionCajaDto>.Conflict(b.Error!);
            var abierta = await AbiertaAsync(businessId);
            if (abierta != null) return ServiceResult<SesionCajaDto>.Conflict($"La caja {abierta.Code} ya está abierta. Ciérrala o haz un relevo.");

            var (sugerida, hay) = await BaseSugeridaAsync(businessId);
            var base_ = Dinero.Redondear(dto.OpeningBase);
            // P-07 y P-36: abrir con más o con menos de lo que quedó exige nota (dinero que aparece o que falta entre dos cajas).
            // Si el dueño pone sencillo, lo claro es abrir con lo que quedó y registrar un aporte del dueño.
            if (hay && base_ != sugerida && Limpio(dto.Note) == null)
                return ServiceResult<SesionCajaDto>.BadRequest(base_ < sugerida
                    ? $"En la caja quedaron {Pesos(sugerida)} y la base es {Pesos(base_)}: faltan {Pesos(sugerida - base_)}. Escribe por qué."
                    : $"En la caja quedaron {Pesos(sugerida)} y la base es {Pesos(base_)}: sobran {Pesos(base_ - sugerida)}. Escribe por qué (si el dueño puso dinero, abre con lo que quedó y registra un aporte del dueño).");

            // T8: abrir la caja termina el modo contingencia (con su rastro)
            var negocio = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            if (negocio.CashContingencyFrom != null && negocio.CashContingencyEndedAt == null)
                await CerrarContingenciaAsync(negocio, byUserId, negocio.CashContingencyUntil > DateTime.UtcNow ? "Terminó al abrir la caja" : "Venció a las 24 horas");

            var numero = (await _context.CashSessions.Where(s => s.BusinessId == businessId).MaxAsync(s => (int?)s.Number) ?? 0) + 1;
            var s = new CashSession
            {
                CashSessionId = Guid.NewGuid(), BusinessId = businessId, Number = numero, BusinessDate = hoy, Status = CashSessionStatus.Open,
                OpenedAt = DateTime.UtcNow, OpenedByUserId = byUserId, OpeningBase = base_, OpeningSuggested = hay ? sugerida : null,
                OpeningNote = Limpio(dto.Note), ResponsibleUserId = responsable
            };
            _context.CashSessions.Add(s);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashSession, s.CashSessionId, AuditActions.Open, base_, null,
                new { s.Code, BusinessDate = hoy.ToString("yyyy-MM-dd"), s.OpeningBase, s.OpeningSuggested,
                    OpeningDifference = hay ? base_ - sugerida : (decimal?)null, s.ResponsibleUserId }, s.OpeningNote);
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
            if (!await PuedeTenerCajaAsync(businessId, dto.ToUserId))
                return ServiceResult<SesionCajaDto>.BadRequest("Quien recibe debe ser alguien activo del equipo con permiso para operar la caja.");

            var actual = await ArmarAsync(s, await NombresAsync(businessId));
            var contado = Dinero.Redondear(dto.Counted);
            var diferencia = contado - actual.Expected;
            if (diferencia != 0 && !NotaDeDiferencia(dto.Note))
                return ServiceResult<SesionCajaDto>.BadRequest(
                    $"{(diferencia > 0 ? $"Sobran {Pesos(diferencia)}" : $"Faltan {Pesos(-diferencia)}")} frente a lo esperado ({Pesos(actual.Expected)}). {ExplicaDiferencia}");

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

        // Naturaleza y destino de un movimiento manual (REGLAS-CONTABLES §2.1 y §6.4, P-06). Devuelve el error o null.
        // Traslado: lugar obligatorio; al banco, el número de la consignación; a la caja fuerte o a una persona, quién recibe.
        private static string? ValidarNaturaleza(string tipo, string naturaleza, string? lugar, string? receptor, string? referencia)
        {
            var sale = tipo == CashMovementTypes.Out;
            if (!CashNatures.Todas.Contains(naturaleza)) return "Naturaleza del movimiento no válida.";
            if (naturaleza == CashNatures.OwnerContribution && sale) return "Un aporte del dueño solo entra a la caja.";
            if (naturaleza == CashNatures.OwnerWithdrawal && !sale) return "Un retiro del dueño solo sale de la caja.";
            if (lugar != null && !CashPlaces.Todos.Contains(lugar)) return "Lugar no válido: caja fuerte, banco o persona.";
            if (naturaleza != CashNatures.CashTransfer) return null;
            if (lugar == null) return sale ? "Di a dónde va el efectivo: caja fuerte, banco o persona." : "Di de dónde viene el efectivo: caja fuerte, banco o persona.";
            if (lugar == CashPlaces.Bank && sale && referencia == null) return "Escribe el número de la consignación.";
            if (lugar == CashPlaces.Safe && receptor == null)
                return sale ? "La caja fuerte no tiene responsable: asígnala en Caja › Caja fuerte o escribe quién guarda el efectivo." : "Escribe quién saca el efectivo de la caja fuerte.";
            // Caja fuerte T1: entregar a una persona se valida con el destinatario (IDestinatarios) y la nota
            if (lugar == CashPlaces.Person && !sale && receptor == null) return "Escribe quién trae el efectivo.";
            return null;
        }

        public const string FaltaEfectivo = "FaltaEfectivo";

        // Condición 6 de los auditores (quinta revisión de Claudia, R-03 de OpenIA): un esperado negativo no es efectivo real.
        // Si una salida (gasto, anticipo, pago o ajuste) es mayor que lo que hay, lo que faltaba lo puso alguien: sin "cubrir"
        // se responde cuánto falta (409 FaltaEfectivo); con "cubrir" primero se registra un aporte del dueño por esa diferencia,
        // y así el arqueo cuadra. Lo llama quien ya tiene el bloqueo de la empresa y la sesión abierta.
        // yaIncluido: lo que esa misma salida ya resta del esperado (al editar un gasto ligado a esta caja).
        public async Task<(string? Error, decimal Faltante)> FaltanteAsync(Guid businessId, Guid sesionId, Guid salidaId, decimal salida, decimal yaIncluido, bool cubrir, Guid byUserId, string que)
        {
            var s = await _context.CashSessions.AsNoTracking().FirstAsync(x => x.CashSessionId == sesionId && x.BusinessId == businessId);
            var hay = (await ArmarAsync(s, new())).Expected + yaIncluido;
            var faltante = salida - hay;
            if (faltante <= 0) return (null, 0);
            if (!cubrir)
                return ($"En la caja {s.Code} hay {Pesos(Math.Max(hay, 0))} y {que} es de {Pesos(salida)}: faltan {Pesos(faltante)}. Si el dueño puso lo que faltaba, regístralo como su aporte.", faltante);
            var m = new CashMovement
            {
                MovementId = Guid.NewGuid(), CashSessionId = sesionId, BusinessId = businessId, Type = CashMovementTypes.In, Amount = faltante,
                Reason = $"Lo que faltaba para {que}", At = DateTime.UtcNow, RecordedByUserId = byUserId, Nature = CashNatures.OwnerContribution,
                Reference = salidaId.ToString()
            };
            _context.CashMovements.Add(m);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, m.MovementId, AuditActions.Create, faltante, null,
                new { s.Code, m.Type, m.Amount, m.Reason, m.Nature, m.Reference });
            return (null, faltante);
        }

        // H-35 (sexta revisión de Claudia): si se anula solo la salida, su aporte seguiría sumando al esperado y el cierre
        // mostraría un faltante falso. Se anulan juntos, en la misma transacción. Devuelve lo que sumaban.
        public async Task<decimal> AnularAportesDeAsync(Guid businessId, Guid salidaId, Guid byUserId, string motivo)
        {
            var referencia = salidaId.ToString();
            var aportes = await _context.CashMovements.Where(m => m.BusinessId == businessId && m.Reference == referencia
                && m.Nature == CashNatures.OwnerContribution && m.Type == CashMovementTypes.In && m.VoidedAt == null && !m.AtClose).ToListAsync();
            foreach (var m in aportes)
            {
                m.VoidedAt = DateTime.UtcNow;
                m.VoidReason = motivo.Length <= 300 ? motivo : motivo[..300];
                m.VoidedByUserId = byUserId;
                _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, m.MovementId, AuditActions.Void, m.Amount,
                    new { m.Type, m.Amount, m.Reason, m.Nature, m.Reference }, null, m.VoidReason);
            }
            return aportes.Sum(m => m.Amount);
        }

        public async Task<ServiceResult<SesionCajaDto>> MovimientoAsync(Guid businessId, Guid id, Guid byUserId, MovimientoCajaDto dto)
        {
            if (dto.Type is not (CashMovementTypes.In or CashMovementTypes.Out)) return ServiceResult<SesionCajaDto>.BadRequest("Tipo de movimiento no válido.");
            var naturaleza = Limpio(dto.Nature) ?? CashNatures.Other;
            var lugar = naturaleza == CashNatures.CashTransfer ? Limpio(dto.Place) : null;
            var receptor = Limpio(dto.ReceiverName);
            // Caja fuerte T2: lo que va a (o sale de) la caja fuerte queda a cargo de su responsable
            if (lugar == CashPlaces.Safe && receptor == null) receptor = await NombreResponsableCajaFuerteAsync(businessId);
            var referencia = Limpio(dto.Reference);
            if (ValidarNaturaleza(dto.Type, naturaleza, lugar, receptor, referencia) is { } malo) return ServiceResult<SesionCajaDto>.BadRequest(malo);
            // 🔒 Protocolo de bloqueo: empresa → sesión → periodo (el día de la caja y hoy)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var s = await AbiertaBloqueadaAsync(businessId, id);
            if (s == null) return ServiceResult<SesionCajaDto>.NotFound("Caja no encontrada.");
            if (s.Status != CashSessionStatus.Open) return ServiceResult<SesionCajaDto>.Conflict($"La caja {s.Code} ya está cerrada.");
            if (await _bloqueo.PeriodoAsync(businessId, (s.BusinessDate, "Esa caja"), (FechaColombia.Hoy, "Hoy")) is { } periodo)
                return ServiceResult<SesionCajaDto>.Conflict(periodo);
            var monto = Dinero.Redondear(dto.Amount);
            // Caja fuerte T1: entregar a una persona exige a quién (identificado) y por qué
            Destinatario? quien = null;
            if (dto.Type == CashMovementTypes.Out && lugar == CashPlaces.Person)
            {
                if (!Destinatarios.NotaDeEntrega(dto.Reason)) return ServiceResult<SesionCajaDto>.BadRequest(Destinatarios.PideNota);
                (quien, var errorQuien) = await _destinatarios.ResolverAsync(businessId, dto.Recipient, byUserId);
                if (errorQuien != null) return ServiceResult<SesionCajaDto>.BadRequest(errorQuien);
            }
            if (dto.Type == CashMovementTypes.Out)
            {
                var esperado = (await ArmarAsync(s, await NombresAsync(businessId))).Expected;
                if (monto > esperado)
                    return ServiceResult<SesionCajaDto>.BadRequest($"No hay tanto efectivo en la caja: se esperan {Pesos(esperado)}.");
            }
            var m = new CashMovement
            {
                MovementId = Guid.NewGuid(), CashSessionId = id, BusinessId = businessId, Type = dto.Type, Amount = monto,
                Reason = dto.Reason.Trim(), At = DateTime.UtcNow, RecordedByUserId = byUserId,
                Nature = naturaleza, Place = lugar, ReceiverName = quien?.Name ?? receptor, Reference = referencia,
                RecipientUserId = quien?.UserId, RecipientId = quien?.RecipientId, RecipientPhone = quien?.Phone, RecipientDocument = quien?.Document
            };
            _context.CashMovements.Add(m);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, m.MovementId, AuditActions.Create, monto, null,
                new { s.Code, m.Type, m.Amount, m.Reason, m.Nature, m.Place, m.ReceiverName, m.Reference, m.RecipientUserId, m.RecipientId });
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
            if (m.AtClose) return ServiceResult<SesionCajaDto>.Conflict("El traslado del cierre no se anula.");
            m.VoidedAt = DateTime.UtcNow;
            m.VoidReason = motivo.Trim();
            m.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, m.MovementId, AuditActions.Void, m.Amount,
                new { s.Code, m.Type, m.Amount, m.Reason, m.Nature, m.Place, m.ReceiverName, m.Reference }, null, m.VoidReason);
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

            // T7 (decisión 16): la caja no se cierra con servicios finalizados del día sin cobro y sin decisión
            var sinDecidir = await ConSaldoAsync(businessId, s.BusinessDate, s.BusinessDate, null, true);
            if (sinDecidir.Count > 0)
                return ServiceResult<SesionCajaDto>.Conflict(
                    $"Hay {sinDecidir.Count} servicio{(sinDecidir.Count == 1 ? "" : "s")} finalizado{(sinDecidir.Count == 1 ? "" : "s")} de hoy sin cobro "
                    + $"({string.Join(", ", sinDecidir.Take(3).Select(x => $"{x.ClientName} · {x.ServiceName}"))}{(sinDecidir.Count > 3 ? "…" : "")}). "
                    + "Cóbralos o marca cada uno como pendiente, cortesía o no pagó.");

            var actual = await ArmarAsync(s, await NombresAsync(businessId));
            var contado = Dinero.Redondear(dto.Counted);
            var diferencia = contado - actual.Expected;
            // Contado = lo que queda (la base de la próxima) + lo que sale (traslado del cierre, con destino: P-06)
            var queda = dto.RetainedForNext is decimal r ? Dinero.Redondear(r) : contado;
            if (queda > contado)
                return ServiceResult<SesionCajaDto>.BadRequest($"No puede quedar más de lo contado ({Pesos(contado)}).");
            var saleAlCerrar = contado - queda;
            CashMovement? traslado = null;
            if (saleAlCerrar > 0)
            {
                var t = dto.Transfer;
                if (t == null)
                    return ServiceResult<SesionCajaDto>.BadRequest($"Salen {Pesos(saleAlCerrar)} de la caja: di a dónde van (caja fuerte, banco o persona) o si es un retiro del dueño.");
                var nat = Limpio(t.Nature) ?? CashNatures.CashTransfer;
                if (nat is not (CashNatures.CashTransfer or CashNatures.OwnerWithdrawal))
                    return ServiceResult<SesionCajaDto>.BadRequest("Lo que sale al cerrar es un traslado (caja fuerte, banco o persona) o un retiro del dueño.");
                var lugar = nat == CashNatures.CashTransfer ? Limpio(t.Place) : null;
                // Caja fuerte T2: lo que va a la caja fuerte queda a cargo de su responsable
                if (lugar == CashPlaces.Safe && Limpio(t.ReceiverName) == null) t.ReceiverName = await NombreResponsableCajaFuerteAsync(businessId);
                if (ValidarNaturaleza(CashMovementTypes.Out, nat, lugar, Limpio(t.ReceiverName), Limpio(t.Reference)) is { } malo)
                    return ServiceResult<SesionCajaDto>.BadRequest(malo);
                // Caja fuerte T1: entregar a una persona al cerrar exige a quién (identificado) y por qué
                Destinatario? quien = null;
                if (lugar == CashPlaces.Person)
                {
                    if (!Destinatarios.NotaDeEntrega(t.Note)) return ServiceResult<SesionCajaDto>.BadRequest(Destinatarios.PideNota);
                    (quien, var errorQuien) = await _destinatarios.ResolverAsync(businessId, t.Recipient, byUserId);
                    if (errorQuien != null) return ServiceResult<SesionCajaDto>.BadRequest(errorQuien);
                }
                var porque = Limpio(t.Note);
                var motivo = porque == null ? $"Al cerrar {s.Code}" : $"Al cerrar {s.Code}: {porque}";
                traslado = new CashMovement
                {
                    MovementId = Guid.NewGuid(), CashSessionId = id, BusinessId = businessId, Type = CashMovementTypes.Out, Amount = saleAlCerrar,
                    Reason = motivo.Length <= 200 ? motivo : motivo[..200],
                    At = DateTime.UtcNow, RecordedByUserId = byUserId, AtClose = true,
                    Nature = nat, Place = lugar, ReceiverName = quien?.Name ?? Limpio(t.ReceiverName), Reference = Limpio(t.Reference),
                    RecipientUserId = quien?.UserId, RecipientId = quien?.RecipientId, RecipientPhone = quien?.Phone, RecipientDocument = quien?.Document
                };
            }
            var reportados = dto.Reported.Where(r => !string.IsNullOrWhiteSpace(r.Method) && r.Method != Efectivo)
                .GroupBy(r => r.Method.Trim()).ToDictionary(g => g.Key, g => Dinero.Redondear(g.Last().Amount));
            foreach (var m in actual.ByMethod.Where(m => m.Method != Efectivo))
                if (reportados.TryGetValue(m.Method, out var rep)) { m.Reported = rep; m.Difference = rep - Esperado(m); }
            var descuadres = actual.ByMethod.Any(m => m.Difference is decimal d && d != 0);
            if ((diferencia != 0 || descuadres) && !NotaDeDiferencia(dto.Note))
                return ServiceResult<SesionCajaDto>.BadRequest(diferencia != 0
                    ? $"{(diferencia > 0 ? $"Sobran {Pesos(diferencia)}" : $"Faltan {Pesos(-diferencia)}")} en efectivo frente a lo esperado ({Pesos(actual.Expected)}). {ExplicaDiferencia}"
                    : $"Lo reportado por algún medio no coincide con lo registrado. {ExplicaDiferencia}");

            s.Status = CashSessionStatus.Closed;
            s.ClosedAt = DateTime.UtcNow;
            s.ClosedByUserId = byUserId;
            s.Expected = actual.Expected;
            s.Counted = contado;
            s.Difference = diferencia;
            s.RetainedForNext = queda;
            s.CloseNote = Limpio(dto.Note);
            if (traslado != null)
            {
                _context.CashMovements.Add(traslado);
                _audit.Registrar(businessId, byUserId, AuditEntities.CashMovement, traslado.MovementId, AuditActions.Create, saleAlCerrar, null,
                    new { s.Code, traslado.Type, traslado.Amount, traslado.Reason, traslado.Nature, traslado.Place, traslado.ReceiverName, traslado.Reference, traslado.AtClose,
                        traslado.RecipientUserId, traslado.RecipientId });
            }
            // T9: el acta completa queda en la foto (cifras, medios con lo reportado, movimientos, relevos y el traslado)
            var nombresCierre = await NombresAsync(businessId);
            actual.Status = CashSessionStatus.Closed;
            actual.ClosedAt = s.ClosedAt;
            actual.ClosedByName = nombresCierre.GetValueOrDefault(byUserId);
            actual.CloseNote = s.CloseNote;
            actual.Counted = contado;
            actual.Difference = diferencia;
            actual.RetainedForNext = queda;
            actual.TransferredAtClose = saleAlCerrar;
            actual.CloseTransfer = traslado == null ? null : Manual(traslado, u => u is Guid g ? nombresCierre.GetValueOrDefault(g) : null, false);
            foreach (var m in actual.Movements) m.CanVoid = false;
            s.SummaryJson = JsonSerializer.Serialize(new
            {
                Acta = actual,
                actual.OpeningBase, actual.CashIn, actual.CashOut, actual.Expected, Counted = contado, Difference = diferencia,
                RetainedForNext = queda, TransferredAtClose = saleAlCerrar,
                CloseTransfer = traslado == null ? null : new { traslado.Nature, traslado.Place, traslado.ReceiverName, traslado.Reference },
                actual.TotalCollected, actual.TotalTips, actual.TotalGiftCards, actual.ByMethod,
                Movements = actual.Movements.Where(m => !m.Voided).Select(m => new { m.Kind, m.Id, m.Method, m.Amount, m.Tip }).ToList()
            }, CalculoPago.Json);
            _audit.Registrar(businessId, byUserId, AuditEntities.CashSession, id, AuditActions.Close, contado, null,
                new { s.Code, s.Expected, s.Counted, s.Difference, RetainedForNext = queda, TransferredAtClose = saleAlCerrar, Reported = reportados }, s.CloseNote);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<SesionCajaDto>.Ok((await DetalleAsync(businessId, id))!);
        }
    
        // ──────────────────────────────────────────── Servicios con saldo (T7, decisión 16)
        // Servicios finalizados cuyo total (precio + adicionales vigentes) supera lo cobrado. soloSinDecidir: los que
        // todavía no tienen estado (pendiente, cortesía o no pagó): esos no dejan cerrar la caja del día.

        public async Task<List<ServicioSinCobroDto>> ConSaldoAsync(Guid businessId, DateTime? from, DateTime? to, Guid? clientId, bool soloSinDecidir)
        {
            var q = _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.Status == AppointmentStatus.Completed);
            if (from is DateTime d) q = q.Where(a => a.DateTimeStart >= d.Date);
            if (to is DateTime h) { var fin = h.Date.AddDays(1); q = q.Where(a => a.DateTimeStart < fin); }
            if (clientId is Guid c) q = q.Where(a => a.ClientId == c);
            if (soloSinDecidir) q = q.Where(a => a.ChargeStatus == null);
            var filas = await q.Select(a => new
            {
                a.AppointmentId, a.DateTimeStart, a.ClientId, Cliente = a.Client.Name, Servicio = a.Service.Name, a.UserId,
                a.ChargeStatus, a.ChargeNote, a.ChargeDecidedByUserId,
                Total = (a.Price ?? 0)
                        + (_context.AppointmentExtras.Where(x => x.AppointmentId == a.AppointmentId && x.VoidedAt == null).Sum(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0),
                Pagado = a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0
            }).ToListAsync();
            var nombres = await NombresAsync(businessId);
            return filas.Where(f => f.Total - f.Pagado > 0).OrderBy(f => f.DateTimeStart).Select(f => new ServicioSinCobroDto
            {
                AppointmentId = f.AppointmentId, Start = f.DateTimeStart, ClientId = f.ClientId, ClientName = f.Cliente, ServiceName = f.Servicio,
                WorkerName = nombres.GetValueOrDefault(f.UserId), Total = f.Total, Paid = f.Pagado, Pending = f.Total - f.Pagado,
                ChargeStatus = f.ChargeStatus, ChargeNote = f.ChargeNote,
                ChargeDecidedByName = f.ChargeDecidedByUserId is Guid u ? nombres.GetValueOrDefault(u) : null
            }).ToList();
        }

        // ──────────────────────────────────────────── Responsable de la caja fuerte (Caja fuerte T2)
        // La responsable es la de la última entrega aceptada. Pasarla: quien la tiene o el dueño la ofrece (si no la tiene
        // nadie, también quien opera la caja) a otra persona habilitada con el conteo; quien recibe acepta o rechaza.

        private Task<SafeCustodyHandover?> UltimaAceptadaAsync(Guid businessId) =>
            _context.SafeCustodyHandovers.AsNoTracking()
                .Where(h => h.BusinessId == businessId && h.Status == SafeCustodyStatus.Accepted)
                .OrderByDescending(h => h.DecidedAt).FirstOrDefaultAsync();

        public async Task<string?> NombreResponsableCajaFuerteAsync(Guid businessId)
        {
            var h = await UltimaAceptadaAsync(businessId);
            return h == null ? null : await _context.Users.AsNoTracking().Where(u => u.UserId == h.ToUserId).Select(u => u.Name).FirstOrDefaultAsync();
        }

        private static string Link => "contabilidad?pestana=caja";

        public async Task<CustodiaCajaFuerteDto> CustodiaAsync(Guid businessId, Guid callerId, bool esDueno, bool puedeOperar)
        {
            var nombres = await NombresAsync(businessId);
            string N(Guid? u) => u is Guid g ? nombres.GetValueOrDefault(g) ?? "Alguien" : "";
            var filas = await _context.SafeCustodyHandovers.AsNoTracking().Where(h => h.BusinessId == businessId)
                .OrderByDescending(h => h.RequestedAt).ToListAsync();
            var aceptadas = filas.Where(h => h.Status == SafeCustodyStatus.Accepted).OrderBy(h => h.DecidedAt).ToList();
            var actual = aceptadas.LastOrDefault();
            var pendiente = filas.FirstOrDefault(h => h.Status == SafeCustodyStatus.Pending);
            EntregaCustodiaDto Dto(SafeCustodyHandover h)
            {
                var i = aceptadas.IndexOf(h);
                return new EntregaCustodiaDto
                {
                    Id = h.HandoverId, FromUserId = h.FromUserId, FromName = h.FromUserId == null ? null : N(h.FromUserId), ToUserId = h.ToUserId,
                    ToName = N(h.ToUserId), Expected = h.Expected, Counted = h.Counted, Difference = h.Difference, Note = h.Note, Status = h.Status,
                    RequestedAt = h.RequestedAt, RequestedByName = N(h.RequestedByUserId), DecidedAt = h.DecidedAt, DecisionNote = h.DecisionNote,
                    Until = i >= 0 && i + 1 < aceptadas.Count ? aceptadas[i + 1].DecidedAt : null
                };
            }
            var puedeOfrecer = puedeOperar && pendiente == null && (esDueno || actual == null || actual.ToUserId == callerId);
            return new CustodiaCajaFuerteDto
            {
                InSafe = await PendienteConsignarAsync(businessId),
                Current = actual == null ? null : new ResponsableCajaFuerteDto { UserId = actual.ToUserId, Name = N(actual.ToUserId), Since = actual.DecidedAt!.Value },
                Pending = pendiente == null ? null : Dto(pendiente),
                History = filas.Select(Dto).ToList(),
                CanOffer = puedeOfrecer,
                CanDecide = pendiente != null && pendiente.ToUserId == callerId,
                CanCancel = pendiente != null && (esDueno || pendiente.RequestedByUserId == callerId),
                Candidates = await PuedenTenerCaja(businessId).AsNoTracking().Where(u => actual == null || u.UserId != actual.ToUserId)
                    .OrderBy(u => u.Name).Select(u => new PersonaCajaDto { UserId = u.UserId, Name = u.Name }).ToListAsync()
            };
        }

        public async Task<ServiceResult<CustodiaCajaFuerteDto>> OfrecerCustodiaAsync(Guid businessId, Guid byUserId, bool esDueno, OfrecerCustodiaDto dto)
        {
            // 🔒 Protocolo de bloqueo: empresa (una sola entrega pendiente a la vez y el conteo contra lo que hay)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            if (await _context.SafeCustodyHandovers.AnyAsync(h => h.BusinessId == businessId && h.Status == SafeCustodyStatus.Pending))
                return ServiceResult<CustodiaCajaFuerteDto>.Conflict("Ya hay una entrega de la caja fuerte esperando respuesta: que la acepten o cancélala primero.");
            var actual = await UltimaAceptadaAsync(businessId);
            if (!esDueno && actual != null && actual.ToUserId != byUserId)
                return ServiceResult<CustodiaCajaFuerteDto>.Unauthorized("La caja fuerte la pasa quien la tiene a cargo o el dueño.");
            if (actual != null && actual.ToUserId == dto.ToUserId)
                return ServiceResult<CustodiaCajaFuerteDto>.BadRequest("Esa persona ya tiene la caja fuerte a cargo.");
            if (!await PuedeTenerCajaAsync(businessId, dto.ToUserId))
                return ServiceResult<CustodiaCajaFuerteDto>.BadRequest("Quien recibe debe ser alguien activo del equipo con permiso para operar la caja.");

            var esperado = await PendienteConsignarAsync(businessId);
            var contado = Dinero.Redondear(dto.Counted);
            var diferencia = contado - esperado;
            if (diferencia != 0 && !NotaDeDiferencia(dto.Note))
                return ServiceResult<CustodiaCajaFuerteDto>.BadRequest(
                    $"{(diferencia > 0 ? $"Sobran {Pesos(diferencia)}" : $"Faltan {Pesos(-diferencia)}")} frente a lo que debería haber en la caja fuerte ({Pesos(esperado)}). {ExplicaDiferencia}");

            var h = new SafeCustodyHandover
            {
                HandoverId = Guid.NewGuid(), BusinessId = businessId, FromUserId = actual?.ToUserId, ToUserId = dto.ToUserId,
                Expected = esperado, Counted = contado, Difference = diferencia, Note = Limpio(dto.Note), Status = SafeCustodyStatus.Pending,
                RequestedAt = DateTime.UtcNow, RequestedByUserId = byUserId
            };
            _context.SafeCustodyHandovers.Add(h);
            _audit.Registrar(businessId, byUserId, AuditEntities.SafeCustody, h.HandoverId, AuditActions.Handover, contado, null,
                new { h.FromUserId, h.ToUserId, h.Expected, h.Counted, h.Difference, h.Status }, h.Note);
            var nombres = await NombresAsync(businessId);
            await _notificaciones.NotifyAsync(businessId, new[] { dto.ToUserId }, NotificationTypes.SafeCustodyOffered,
                "Te pasan la caja fuerte", $"{nombres.GetValueOrDefault(byUserId) ?? "Alguien"} te entrega la caja fuerte con {Pesos(contado)}. Cuéntala y acéptala o recházala.",
                Link, null, byUserId);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<CustodiaCajaFuerteDto>.Ok(await CustodiaAsync(businessId, byUserId, esDueno, true));
        }

        // Aceptar (acepto lo contado) o rechazar (con motivo) la entrega que es para mí; cancelar la que ofrecí (o el dueño)
        public async Task<ServiceResult<CustodiaCajaFuerteDto>> DecidirCustodiaAsync(Guid businessId, Guid id, Guid byUserId, bool esDueno, string decision, string? nota)
        {
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var h = await _context.SafeCustodyHandovers.FirstOrDefaultAsync(x => x.HandoverId == id && x.BusinessId == businessId);
            if (h == null) return ServiceResult<CustodiaCajaFuerteDto>.NotFound("Entrega no encontrada.");
            if (h.Status != SafeCustodyStatus.Pending) return ServiceResult<CustodiaCajaFuerteDto>.Conflict("Esa entrega ya tuvo respuesta.");
            nota = Limpio(nota);
            switch (decision)
            {
                case SafeCustodyStatus.Accepted:
                case SafeCustodyStatus.Rejected:
                    if (h.ToUserId != byUserId) return ServiceResult<CustodiaCajaFuerteDto>.Unauthorized("Solo quien recibe la caja fuerte la acepta o la rechaza.");
                    if (decision == SafeCustodyStatus.Rejected && (nota?.Length ?? 0) < 10)
                        return ServiceResult<CustodiaCajaFuerteDto>.BadRequest("Escribe por qué no la recibes (al menos 10 caracteres), por ejemplo: «No cuadra lo contado, faltan billetes».");
                    // Al aceptar, lo que hay pudo cambiar desde que se ofreció: se acepta lo contado
                    if (decision == SafeCustodyStatus.Accepted && !await PuedeTenerCajaAsync(businessId, byUserId))
                        return ServiceResult<CustodiaCajaFuerteDto>.BadRequest("Ya no tienes permiso para operar la caja: pídele al dueño el permiso antes de aceptar.");
                    break;
                case SafeCustodyStatus.Cancelled:
                    if (!esDueno && h.RequestedByUserId != byUserId)
                        return ServiceResult<CustodiaCajaFuerteDto>.Unauthorized("La cancela quien la ofreció o el dueño.");
                    break;
                default:
                    return ServiceResult<CustodiaCajaFuerteDto>.BadRequest("Decisión no válida.");
            }
            var antes = new { h.Status };
            h.Status = decision;
            h.DecidedAt = DateTime.UtcNow;
            h.DecidedByUserId = byUserId;
            h.DecisionNote = nota;
            _audit.Registrar(businessId, byUserId, AuditEntities.SafeCustody, h.HandoverId,
                decision == SafeCustodyStatus.Cancelled ? AuditActions.Void : AuditActions.Decide, h.Counted, antes,
                new { h.FromUserId, h.ToUserId, h.Counted, h.Status }, nota);
            if (decision != SafeCustodyStatus.Cancelled)
            {
                var nombres = await NombresAsync(businessId);
                var quien = nombres.GetValueOrDefault(byUserId) ?? "Alguien";
                await _notificaciones.NotifyAsync(businessId, new[] { h.RequestedByUserId }, NotificationTypes.SafeCustodyDecided,
                    decision == SafeCustodyStatus.Accepted ? $"{quien} recibió la caja fuerte" : $"{quien} no recibió la caja fuerte",
                    decision == SafeCustodyStatus.Accepted ? $"Desde ahora la caja fuerte ({Pesos(h.Counted)}) está a su cargo." : $"Motivo: {nota}",
                    Link, null, byUserId);
            }
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<CustodiaCajaFuerteDto>.Ok(await CustodiaAsync(businessId, byUserId, esDueno, true));
        }

        // ──────────────────────────────────────────── Caja fuerte (T5; salidas en Caja fuerte T3)
        // En la caja fuerte = traslados de las cajas a la caja fuerte − lo que volvió a una caja − salidas (consignaciones,
        // entregas a personas y retiros del dueño). Es todo el historial (no depende del rango); el rango solo filtra la lista
        // y los subtotales.

        private Task<decimal> PendienteConsignarAsync(Guid businessId) => EnCajaFuerteAsync(businessId);

        private async Task<decimal> EnCajaFuerteAsync(Guid businessId)
        {
            var mov = await _context.CashMovements.AsNoTracking()
                .Where(m => m.BusinessId == businessId && m.Place == CashPlaces.Safe && m.VoidedAt == null)
                .Select(m => m.Type == CashMovementTypes.Out ? m.Amount : -m.Amount).SumAsync();
            var consignado = await _context.SafeDeposits.AsNoTracking()
                .Where(d => d.BusinessId == businessId && d.VoidedAt == null).SumAsync(d => d.Amount);
            return mov - consignado;
        }

        public Task<CajaFuerteDto> CajaFuerteAsync(Guid businessId, DateTime from, DateTime to, bool puedeOperar) =>
            CajaFuerteAsync(businessId, from, to, puedeOperar, Guid.Empty, false);

        // Saca dinero la responsable o el dueño; si no la tiene nadie, quien opera la caja
        private async Task<bool> PuedeSacarAsync(Guid businessId, Guid callerId, bool esDueno, bool puedeOperar)
        {
            if (!puedeOperar) return false;
            if (esDueno) return true;
            var actual = await UltimaAceptadaAsync(businessId);
            return actual == null || actual.ToUserId == callerId;
        }

        public async Task<CajaFuerteDto> CajaFuerteAsync(Guid businessId, DateTime from, DateTime to, bool puedeOperar, Guid callerId, bool esDueno)
        {
            var desde = from.Date; var hasta = to.Date;
            var nombres = await NombresAsync(businessId);
            string? N(Guid? u) => u is Guid g ? nombres.GetValueOrDefault(g) : null;

            var movs = await _context.CashMovements.AsNoTracking()
                .Where(m => m.BusinessId == businessId && (m.Place == CashPlaces.Safe || m.Place == CashPlaces.Bank))
                .Join(_context.CashSessions, m => m.CashSessionId, x => x.CashSessionId, (m, x) => new { m, x.Number, x.BusinessDate })
                .Where(r => r.BusinessDate >= desde && r.BusinessDate <= hasta)
                .ToListAsync();
            var deps = await _context.SafeDeposits.AsNoTracking()
                .Where(d => d.BusinessId == businessId && d.Date >= desde && d.Date <= hasta).ToListAsync();

            var fuerte = movs.Where(r => r.m.Place == CashPlaces.Safe).ToList();
            var items = fuerte.Select(r => new MovimientoCajaFuerteDto
            {
                Id = r.m.MovementId, Kind = r.m.Type == CashMovementTypes.Out ? "Entra" : "Sale", At = r.m.At, Date = r.BusinessDate,
                Amount = r.m.Type == CashMovementTypes.Out ? r.m.Amount : -r.m.Amount, SessionCode = $"CAJ-{r.Number:0000}",
                CashSessionId = r.m.CashSessionId, ReceiverName = r.m.ReceiverName, Reference = r.m.Reference, Note = r.m.AtClose ? "Al cerrar la caja" : r.m.Reason,
                RecordedByName = N(r.m.RecordedByUserId), Voided = r.m.VoidedAt != null, VoidReason = r.m.VoidReason
            }).Concat(deps.Select(d => new MovimientoCajaFuerteDto
            {
                Id = d.DepositId, Kind = d.Kind switch { SafeOutKinds.Person => "Entrega", SafeOutKinds.OwnerWithdrawal => "Retiro", _ => "Consignacion" },
                At = d.RecordedAt, Date = d.Date, Amount = -d.Amount, Reference = d.Reference, ReceiverName = d.ReceiverName,
                RecipientDocument = DatoPersonal.Enmascarar(d.RecipientDocument),
                Note = d.Note, RecordedByName = N(d.RecordedByUserId), Voided = d.VoidedAt != null, VoidReason = d.VoidReason,
                CanVoid = puedeOperar && d.VoidedAt == null
            })).OrderByDescending(i => i.At).ToList();

            var vig = fuerte.Where(r => r.m.VoidedAt == null).ToList();
            return new CajaFuerteDto
            {
                Pending = await PendienteConsignarAsync(businessId),
                InRange = vig.Where(r => r.m.Type == CashMovementTypes.Out).Sum(r => r.m.Amount),
                OutRange = vig.Where(r => r.m.Type == CashMovementTypes.In).Sum(r => r.m.Amount),
                DepositedRange = deps.Where(d => d.VoidedAt == null && d.Kind == SafeOutKinds.Bank).Sum(d => d.Amount),
                DeliveredRange = deps.Where(d => d.VoidedAt == null && d.Kind == SafeOutKinds.Person).Sum(d => d.Amount),
                WithdrawnRange = deps.Where(d => d.VoidedAt == null && d.Kind == SafeOutKinds.OwnerWithdrawal).Sum(d => d.Amount),
                CanTakeOut = await PuedeSacarAsync(businessId, callerId, esDueno, puedeOperar),
                ToBankDirect = movs.Where(r => r.m.Place == CashPlaces.Bank && r.m.Type == CashMovementTypes.Out && r.m.VoidedAt == null).Sum(r => r.m.Amount),
                CanOperate = puedeOperar,
                Items = items
            };
        }

        public async Task<ServiceResult<CajaFuerteDto>> ConsignarAsync(Guid businessId, Guid byUserId, ConsignacionDto dto, bool esDueno = true)
        {
            var hoy = FechaColombia.Hoy;
            var tipo = Limpio(dto.Kind) ?? SafeOutKinds.Bank;
            if (!SafeOutKinds.Todos.Contains(tipo)) return ServiceResult<CajaFuerteDto>.BadRequest("Salida no válida: consignar, entregar a una persona o retiro del dueño.");
            var referencia = Limpio(dto.Reference);
            var nota = Limpio(dto.Note);
            if (tipo == SafeOutKinds.Bank && (referencia?.Length ?? 0) < 3) return ServiceResult<CajaFuerteDto>.BadRequest("Escribe el número de la consignación.");
            if (tipo == SafeOutKinds.Person && !Destinatarios.NotaDeEntrega(nota)) return ServiceResult<CajaFuerteDto>.BadRequest(Destinatarios.PideNota);

            // 🔒 Protocolo de bloqueo: empresa → periodo (hoy). Con la empresa bloqueada, lo que hay no cambia mientras tanto.
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<CajaFuerteDto>.Conflict(b.Error!);
            if (!await PuedeSacarAsync(businessId, byUserId, esDueno, true))
                return ServiceResult<CajaFuerteDto>.Unauthorized("Saca dinero de la caja fuerte quien la tiene a cargo o el dueño.");
            var monto = Dinero.Redondear(dto.Amount);
            var hay = await EnCajaFuerteAsync(businessId);
            if (monto > hay)
                return ServiceResult<CajaFuerteDto>.BadRequest($"En la caja fuerte hay {Pesos(hay)}.");

            // A quién: una persona (equipo, de confianza u otra, identificada) o, en un retiro, un dueño del equipo
            Destinatario? quien = null;
            if (tipo == SafeOutKinds.Person)
            {
                (quien, var error) = await _destinatarios.ResolverAsync(businessId, dto.Recipient, byUserId);
                if (error != null) return ServiceResult<CajaFuerteDto>.BadRequest(error);
            }
            else if (tipo == SafeOutKinds.OwnerWithdrawal)
            {
                var dueno = dto.Recipient?.UserId is Guid u
                    ? await _context.Users.AsNoTracking().Where(x => x.UserId == u && x.BusinessId == businessId && x.Active && x.Role == Roles.Owner)
                        .Select(x => new { x.UserId, x.Name }).FirstOrDefaultAsync()
                    : null;
                if (dueno == null) return ServiceResult<CajaFuerteDto>.BadRequest("Elige qué dueño hace el retiro.");
                quien = new Destinatario(dueno.Name, dueno.UserId, null, null, null);
            }

            var d = new SafeDeposit
            {
                DepositId = Guid.NewGuid(), BusinessId = businessId, Date = hoy, Amount = monto, Kind = tipo, Reference = referencia,
                Note = nota, RecordedAt = DateTime.UtcNow, RecordedByUserId = byUserId,
                ReceiverName = quien?.Name, RecipientUserId = quien?.UserId, RecipientId = quien?.RecipientId,
                RecipientPhone = quien?.Phone, RecipientDocument = quien?.Document
            };
            _context.SafeDeposits.Add(d);
            _audit.Registrar(businessId, byUserId, AuditEntities.SafeDeposit, d.DepositId, AuditActions.Create, monto, null,
                new { Date = hoy.ToString("yyyy-MM-dd"), d.Kind, d.Amount, d.Reference, d.Note, d.ReceiverName, d.RecipientUserId, d.RecipientId, InSafeBefore = hay });
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<CajaFuerteDto>.Ok(await CajaFuerteAsync(businessId, hoy.AddDays(-30), hoy, true, byUserId, esDueno));
        }

        public async Task<ServiceResult<CajaFuerteDto>> AnularConsignacionAsync(Guid businessId, Guid id, Guid byUserId, string motivo)
        {
            var hoy = FechaColombia.Hoy;
            // 🔒 Protocolo de bloqueo: empresa → periodo (el día de la consignación y hoy) → registro
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var d = await _context.SafeDeposits.FirstOrDefaultAsync(x => x.DepositId == id && x.BusinessId == businessId);
            if (d == null) return ServiceResult<CajaFuerteDto>.NotFound("Salida de la caja fuerte no encontrada.");
            if (await _bloqueo.PeriodoAsync(businessId, (d.Date, "Esa consignación"), (hoy, "Hoy")) is { } periodo)
                return ServiceResult<CajaFuerteDto>.Conflict(periodo);
            if (d.VoidedAt != null) return ServiceResult<CajaFuerteDto>.Conflict("Esa salida ya estaba anulada.");
            d.VoidedAt = DateTime.UtcNow;
            d.VoidReason = motivo.Trim();
            d.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.SafeDeposit, d.DepositId, AuditActions.Void, d.Amount,
                new { Date = d.Date.ToString("yyyy-MM-dd"), d.Kind, d.Amount, d.Reference, d.ReceiverName }, null, d.VoidReason);
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<CajaFuerteDto>.Ok(await CajaFuerteAsync(businessId, hoy.AddDays(-30), hoy, true));
        }
    }
}
