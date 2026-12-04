using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Cobros de turnos, gastos, caja diaria, esquemas de pago y anticipos (docs/CONTABILIDAD.md)
    public interface IContabilidadService
    {
        Task<AjustesContablesDto> AjustesAsync(Guid businessId);
        Task GuardarAjustesAsync(Guid businessId, Guid byUserId, AjustesContablesDto dto);

        Task<ServiceResult<CobrosTurnoDto>> CobrosTurnoAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, bool puedeVer = true);
        Task<ServiceResult<CobrosTurnoDto>> CobrarAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, CobroCrearDto dto);
        Task<ServiceResult<CobrosTurnoDto>> AnularCobroAsync(Guid businessId, Guid paymentId, Guid callerId, bool puedeGestionar, string motivo);
        // T7: decisión sobre un servicio finalizado sin cobro (pendiente, cortesía, no pagó) y los servicios con saldo
        Task<ServiceResult<CobrosTurnoDto>> FijarCotizacionAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, CotizacionDto dto);
        Task<ServiceResult<CobrosTurnoDto>> DescuentoManualAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, DescuentoManualDto dto);
        Task<ServiceResult<CobrosTurnoDto>> QuitarDescuentoManualAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, QuitarDescuentoDto dto);
        Task<ServiceResult<CobrosTurnoDto>> DecidirCobroAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, bool operaCaja, EstadoCobroDto dto);
        Task<List<ServicioSinCobroDto>> ConSaldoAsync(Guid businessId, DateTime? from, DateTime? to, Guid? clientId, bool soloSinDecidir);
        // T8: cobros sin caja (contingencia) por regularizar y pasarlos a la caja abierta
        Task<List<CobroDto>> SinCajaAsync(Guid businessId);
        Task<ServiceResult<CobroDto>> PasarACajaAsync(Guid businessId, Guid paymentId, Guid byUserId, string nota);

        Task<List<CategoriaGastoDto>> CategoriasAsync(Guid businessId);
        Task<ServiceResult<CategoriaGastoDto>> GuardarCategoriaAsync(Guid businessId, Guid? id, Guid byUserId, CategoriaGastoGuardarDto dto);
        // soloDe: quien solo registra gastos (expenses.register) ve únicamente los que registró él
        Task<List<GastoDto>> GastosAsync(Guid businessId, DateTime from, DateTime to, Guid? soloDe = null);
        Task<ServiceResult<GastoDto>> GuardarGastoAsync(Guid businessId, Guid? id, Guid byUserId, GastoGuardarDto dto);
        Task<ServiceResult<GastoDto>> AnularGastoAsync(Guid businessId, Guid id, Guid byUserId, string motivo);

        Task<CajaDiaDto> CajaAsync(Guid businessId, DateTime fecha);
        Task<ServiceResult<CajaDiaDto>> CuadrarCajaAsync(Guid businessId, DateTime fecha, Guid byUserId, CajaCerrarDto dto);
        Task<List<CajaResumenDto>> CuadresAsync(Guid businessId, DateTime from, DateTime to);
        // Libro de propinas por persona (T6)
        Task<LibroPropinasDto> LibroPropinasAsync(Guid businessId, DateTime from, DateTime to);

        Task<List<TrabajadorPagoDto>> TrabajadoresAsync(Guid businessId);
        Task<ServiceResult<PerfilPagoDto>> PerfilAsync(Guid businessId, Guid userId);
        // T14: el documento y la cuenta completos (del esquema actual o de la copia de un comprobante); queda en la bitácora
        Task<ServiceResult<DatosPersonalesDto>> RevelarDatosAsync(Guid businessId, Guid callerId, Guid? userId, Guid? closureWorkerId);
        Task<ServiceResult<PerfilPagoDto>> GuardarPerfilAsync(Guid businessId, Guid userId, Guid byUserId, bool esDueno, EsquemaPagoDto dto);
        Task<ServiceResult<LiquidacionDto>> SimularAsync(Guid businessId, Guid userId, SimularDto dto);
        Task<List<AnticipoDto>> AnticiposAsync(Guid businessId, Guid? userId);
        Task<ServiceResult<AnticipoDto>> CrearAnticipoAsync(Guid businessId, Guid userId, Guid byUserId, AnticipoCrearDto dto);
        Task<ServiceResult<AnticipoDto>> AnularAnticipoAsync(Guid businessId, Guid id, Guid byUserId, string motivo);
    }

    public class ContabilidadService : IContabilidadService
    {
        private const string Efectivo = "Efectivo";
        private readonly AgendaProDbContext _context;
        private readonly IPeriodosCerrados _periodos;
        private readonly ICierresService _cierres;
        private readonly IAuditoria _audit;
        private readonly ICajaService _caja;
        private readonly IBloqueoContable _bloqueo;
        private readonly AgendaApp.Services.Regalos.ISaldosRegalo _saldos;

        public ContabilidadService(AgendaProDbContext context, IPeriodosCerrados periodos, ICierresService cierres, IAuditoria audit, ICajaService caja,
            IBloqueoContable bloqueo, AgendaApp.Services.Regalos.ISaldosRegalo saldos)
        {
            _saldos = saldos;
            _bloqueo = bloqueo;
            _context = context;
            _periodos = periodos;
            _cierres = cierres;
            _audit = audit;
            _caja = caja;
        }

        private const string SinCaja = "No hay caja abierta. Pídele a quien opera la caja que la abra para registrar este movimiento.";

        // ¿Lo ligado a esta sesión, o (sin sesión) el efectivo de ese día con cuadre diario, ya quedó cerrado?
        // La sesión se bloquea antes de mirarla: así no se cierra mientras se anula o edita lo que tiene ligado (AZ-018).
        private async Task<string?> CajaCerradaAsync(Guid businessId, Guid? sesion, DateTime fecha, string metodo, string que)
        {
            if (sesion != null)
            {
                var s = await _bloqueo.SesionAsync(businessId, sesion.Value);
                if (s == null || s.Status != CashSessionStatus.Closed) return null;
                return $"{que} quedó en la caja {s.Code}, que ya se cerró: ya no cambia. Registra la corrección en la caja abierta.";
            }
            return await CajaCuadradaAsync(businessId, fecha, metodo)
                ? $"La caja del {fecha:dd/MM/yyyy} ya se cuadró: {que.ToLowerInvariant()} en efectivo de ese día ya no cambia."
                : null;
        }

        // Sesión a la que se liga un gasto o anticipo en efectivo: la caja abierta si ya estaba abierta ese día
        // (también una caja abierta desde un día anterior que sigue sin cerrar: el efectivo salió de ella).
        // Un día anterior sin caja abierta no toca ninguna caja (su arqueo ya se cerró con su nota de diferencia).
        // Con "Exigir caja abierta" y sin caja, el efectivo de hoy no se registra.
        // R-02 (OpenIA v0.4/v0.5): la regla, aparte para probarla sin depender del reloj (Tests/ReglasCajaTests.cs)
        public static bool SaleDeLaCajaAbierta(DateTime abiertaDesde, DateTime fecha, DateTime hoy) =>
            fecha.Date <= hoy.Date && abiertaDesde.Date <= fecha.Date;

        private async Task<(Guid? Sesion, string? Error)> SesionParaSalidaAsync(Guid businessId, DateTime fecha, string metodo)
        {
            if (metodo != Efectivo || fecha.Date > FechaColombia.Hoy) return (null, null);
            var abierta = await _bloqueo.CajaAbiertaAsync(businessId);
            if (abierta != null && SaleDeLaCajaAbierta(abierta.BusinessDate, fecha, FechaColombia.Hoy)) return (abierta.CashSessionId, null);
            if (fecha.Date != FechaColombia.Hoy) return (null, null);
            return await _caja.RequiereCajaAsync(businessId) ? (null, SinCaja) : (null, null);
        }

        // Fotos de cada registro para la bitácora (antes / después)
        private static object Foto(AppointmentPayment p) => new { p.AppointmentId, p.Amount, p.Tip, p.Method, p.Reference, PaidOn = p.PaidOn.ToString("yyyy-MM-dd"),
            p.TipStatus, p.TipAlert, p.TipApprovedByUserId, p.TipApprovalNote, p.RegularizationNote, p.RegularizationApprovedByUserId, p.CountedInSessionId, p.CashSessionId };
        private static object Foto(Expense e) => new { Date = e.Date.ToString("yyyy-MM-dd"), e.CategoryId, e.Concept, e.Supplier, e.Amount, e.Method, e.Reference, e.Note };
        private static object Foto(WorkerAdvance a) => new { a.UserId, Date = a.Date.ToString("yyyy-MM-dd"), a.Amount, a.Method, a.Note };
        private static object Foto(WorkerPayProfile p) => new
        {
            p.BaseMonthly, p.Scheme, p.CommissionPct, p.FixedPerService, p.Threshold, p.OverThresholdPct, p.TiersJson,
            p.DocumentNumber, p.PaymentAccount,
            ServiceRates = p.ServiceRates.OrderBy(r => r.ServiceId).Select(r => new { r.ServiceId, r.Pct, r.Fixed }).ToList()
        };

        public async Task<ServiceResult<DatosPersonalesDto>> RevelarDatosAsync(Guid businessId, Guid callerId, Guid? userId, Guid? closureWorkerId)
        {
            DatosPersonalesDto? datos;
            Guid? persona;
            string origen;
            if (closureWorkerId is Guid cw)
            {
                var w = await _context.PayClosureWorkers.AsNoTracking().Where(x => x.ClosureWorkerId == cw && x.BusinessId == businessId)
                    .Select(x => new { x.UserId, x.DocumentNumber, x.PaymentAccount, x.Seq, x.Closure.Number }).FirstOrDefaultAsync();
                if (w == null) return ServiceResult<DatosPersonalesDto>.NotFound("Comprobante no encontrado.");
                // Cierres de antes de T14 sin las columnas: la copia en JSON todavía los tiene
                var doc = w.DocumentNumber; var cuenta = w.PaymentAccount;
                if (doc == null || cuenta == null)
                {
                    var detalle = await _context.PayClosureWorkers.AsNoTracking().Where(x => x.ClosureWorkerId == cw).Select(x => x.DetailJson).FirstAsync();
                    var l = JsonSerializer.Deserialize<LiquidacionDto>(detalle, CalculoPago.Json);
                    doc ??= DatoPersonal.EsEnmascarado(l?.DocumentNumber) ? null : l?.DocumentNumber;
                    cuenta ??= DatoPersonal.EsEnmascarado(l?.PaymentAccount) ? null : l?.PaymentAccount;
                }
                datos = new DatosPersonalesDto { DocumentNumber = doc, PaymentAccount = cuenta };
                persona = w.UserId;
                origen = $"Comprobante CIE-{w.Number:0000}-{w.Seq:00}";
            }
            else if (userId is Guid u)
            {
                if (!await _context.Users.AnyAsync(x => x.UserId == u && x.BusinessId == businessId))
                    return ServiceResult<DatosPersonalesDto>.NotFound("Persona no encontrada.");
                var p = await _context.WorkerPayProfiles.AsNoTracking().Where(x => x.UserId == u && x.BusinessId == businessId)
                    .Select(x => new { x.DocumentNumber, x.PaymentAccount }).FirstOrDefaultAsync();
                datos = new DatosPersonalesDto { DocumentNumber = p?.DocumentNumber, PaymentAccount = p?.PaymentAccount };
                persona = u;
                origen = "Esquema de pago";
            }
            else return ServiceResult<DatosPersonalesDto>.BadRequest("Falta la persona o el comprobante.");

            // Queda en la bitácora quién vio qué (sin el dato: solo qué campos tenía)
            _audit.Registrar(businessId, callerId, AuditEntities.PersonalData, closureWorkerId ?? persona, AuditActions.View, null, null,
                new { Source = origen, UserId = persona, Document = datos.DocumentNumber != null, Account = datos.PaymentAccount != null });
            await _context.SaveChangesAsync();
            return ServiceResult<DatosPersonalesDto>.Ok(datos);
        }

        private void Historial(Guid appointmentId, string accion, Guid by, string nota) =>
            _context.AppointmentHistory.Add(new AppointmentHistory
            {
                HistoryId = Guid.NewGuid(), AppointmentId = appointmentId, Action = accion, ByUserId = by, At = DateTime.UtcNow,
                Note = nota.Length <= 300 ? nota : nota[..300]
            });

        private static bool EsSaldo(CobroItemDto i) => string.Equals(i.Method?.Trim(), GiftCardTerms.MetodoSaldo, StringComparison.OrdinalIgnoreCase);

        private static string? Metodo(string? m) =>
            PaymentMethods.Todos.FirstOrDefault(x => string.Equals(x, m?.Trim(), StringComparison.OrdinalIgnoreCase));

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        // ──────────────────────────────────────────── Ajustes

        public async Task<AjustesContablesDto> AjustesAsync(Guid businessId)
        {
            var a = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)
                .Select(b => new AjustesContablesDto { TaxId = b.TaxId, TipsPaidInClosure = b.TipsPaidInClosure, RequireOpenCash = b.RequireOpenCash, CashTargetBase = b.CashTargetBase, TipDeliveredCap = b.TipDeliveredCap, DeductionCap = b.DeductionCap }).FirstAsync();
            // T11: la base de la comisión que rige hoy (sin filas: "cobrado" desde siempre)
            var hoy = FechaColombia.Hoy;
            var vigente = await _context.BusinessCommissionBases.AsNoTracking().Where(x => x.BusinessId == businessId && x.ValidFrom <= hoy)
                .OrderByDescending(x => x.ValidFrom).ThenByDescending(x => x.CreatedAt).Select(x => new { x.Base, x.ValidFrom }).FirstOrDefaultAsync();
            a.CommissionBase = vigente?.Base ?? CommissionBases.Collected;
            a.CommissionBaseFrom = vigente?.ValidFrom;
            return a;
        }

        // T11: cambiar la base de la comisión del negocio. Aplica desde el inicio del periodo sin cerrar (nunca dentro de un
        // periodo cerrado): así un servicio nunca comisiona dos veces ni se queda sin comisión.
        private async Task CambiarBaseComisionAsync(Guid businessId, Guid byUserId, string nueva)
        {
            var actual = (await AjustesAsync(businessId)).CommissionBase;
            if (actual == nueva) return;
            var ultimo = await _periodos.UltimoCierreAsync(businessId);
            var desde = ultimo?.To.Date.AddDays(1) ?? CalculoPago.DesdeSiempre;
            var mismaFecha = await _context.BusinessCommissionBases.FirstOrDefaultAsync(x => x.BusinessId == businessId && x.ValidFrom == desde);
            if (mismaFecha != null) { mismaFecha.Base = nueva; mismaFecha.CreatedByUserId = byUserId; mismaFecha.CreatedAt = DateTime.UtcNow; }
            else _context.BusinessCommissionBases.Add(new BusinessCommissionBase
            {
                Id = Guid.NewGuid(), BusinessId = businessId, ValidFrom = desde, Base = nueva, CreatedByUserId = byUserId, CreatedAt = DateTime.UtcNow
            });
            _audit.Registrar(businessId, byUserId, AuditEntities.Settings, businessId, AuditActions.Config, null,
                new { CommissionBase = actual }, new { CommissionBase = nueva, ValidFrom = desde.ToString("yyyy-MM-dd") });
        }

        public async Task GuardarAjustesAsync(Guid businessId, Guid byUserId, AjustesContablesDto dto)
        {
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            var antes = new { b.TaxId, b.TipsPaidInClosure, b.RequireOpenCash, b.CashTargetBase, b.TipDeliveredCap, b.DeductionCap };
            b.TaxId = Limpio(dto.TaxId);
            b.TipsPaidInClosure = dto.TipsPaidInClosure;
            // T8: la caja se exige siempre; cobrar sin caja es el modo contingencia (solo el dueño, con vencimiento)
            b.RequireOpenCash = true;
            b.CashTargetBase = dto.CashTargetBase is decimal tb ? Dinero.Redondear(tb) : null;
            b.TipDeliveredCap = dto.TipDeliveredCap is decimal tc ? Dinero.Redondear(tc) : null;
            b.DeductionCap = dto.DeductionCap is decimal dc ? Dinero.Redondear(dc) : null;
            var despues = new { b.TaxId, b.TipsPaidInClosure, b.RequireOpenCash, b.CashTargetBase, b.TipDeliveredCap, b.DeductionCap };
            if (dto.CommissionBase != null && CommissionBases.Todas.Contains(dto.CommissionBase))
                await CambiarBaseComisionAsync(businessId, byUserId, dto.CommissionBase);
            if (JsonSerializer.Serialize(antes) != JsonSerializer.Serialize(despues))
                _audit.Registrar(businessId, byUserId, AuditEntities.Settings, businessId, AuditActions.Config, null, antes, despues);
            await _context.SaveChangesAsync();
        }

        // ──────────────────────────────────────────── Cobros

        // Adicionales vigentes del turno (se suman al precio del servicio para cobrar)
        private async Task<decimal> ExtrasAsync(Guid appointmentId) =>
            await _context.AppointmentExtras.Where(x => x.AppointmentId == appointmentId && x.VoidedAt == null)
                .SumAsync(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0;

        private async Task<bool> PuedeCobrarAsync(Appointment a, Guid callerId, bool puedeGestionar) =>
            puedeGestionar || a.UserId == callerId || await _context.Users.AnyAsync(u => u.UserId == callerId &&
                (u.Role == Roles.Owner || u.UserPermissions.Any(p => p.Permission.Code == PermissionCodes.CollaboratorsManage)));

        public async Task<ServiceResult<CobrosTurnoDto>> CobrosTurnoAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, bool puedeVer = true)
        {
            var a = await _context.Appointments.AsNoTracking().Include(x => x.Service)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<CobrosTurnoDto>.NotFound("Turno no encontrado.");
            // Los cobros de un turno los ve quien ve la contabilidad o quien puede cobrarlo (quien atiende o gestiona el equipo)
            if (!puedeVer && !puedeGestionar && !await PuedeCobrarAsync(a, callerId, false))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("No tienes permiso para ver los cobros de este turno.");

            var pagos = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.AppointmentId == appointmentId)
                .OrderBy(p => p.CreatedAt)
                .Select(p => new CobroDto
                {
                    PaymentId = p.PaymentId, AppointmentId = p.AppointmentId, Amount = p.Amount, Tip = p.Tip, Method = p.Method,
                    Reference = p.Reference, PaidOn = p.PaidOn, CreatedAt = p.CreatedAt, VoidedAt = p.VoidedAt, VoidReason = p.VoidReason,
                    TipStatus = p.TipStatus, TipAlert = p.TipAlert, TipApprovalNote = p.TipApprovalNote,
                    IsRegularization = p.RegularizationNote != null, RegularizationNote = p.RegularizationNote,
                    WithoutCash = p.WithoutCash, AssignNote = p.AssignNote,
                    Locked = _context.PayClosures.Any(c => c.BusinessId == p.BusinessId && c.VoidedAt == null && c.ReplacedByClosureId == null && c.From <= p.PaidOn && c.To >= p.PaidOn)
                             || _context.CashSessions.Any(x => (x.CashSessionId == p.CashSessionId || x.CashSessionId == p.CountedInSessionId) && x.Status == CashSessionStatus.Closed),
                    Adjusted = _context.FinancialAdjustments.Where(a => a.SourceId == p.PaymentId && a.VoidedAt == null).Sum(a => (decimal?)a.Amount) ?? 0,
                    AssignedSession = p.WithoutCash ? _context.CashSessions.Where(x => x.CashSessionId == p.CashSessionId).Select(x => "CAJ-" + x.Number.ToString().PadLeft(4, '0')).FirstOrDefault() : null,
                    RegularizationApprovedByName = _context.Users.Where(u => u.UserId == p.RegularizationApprovedByUserId).Select(u => u.Name).FirstOrDefault(),
                    CountedInSession = _context.CashSessions.Where(x => x.CashSessionId == p.CountedInSessionId).Select(x => "CAJ-" + x.Number.ToString().PadLeft(4, '0')).FirstOrDefault(),
                    TipApprovedByName = _context.Users.Where(u => u.UserId == p.TipApprovedByUserId).Select(u => u.Name).FirstOrDefault(),
                    RecordedByName = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault()
                })
                .ToListAsync();

            var cierre = await _periodos.CierreEnAsync(businessId, a.DateTimeStart);
            var precioServicio = a.Price ?? 0;
            var extras = await ExtrasAsync(appointmentId);
            var precio = precioServicio + extras;
            var pagado = pagos.Where(p => p.VoidedAt == null).Sum(p => p.Amount);
            var hoyAbierto = await _periodos.CierreEnAsync(businessId, FechaColombia.Hoy) == null;
            var abierto = cierre == null && hoyAbierto;
            var caja = await _caja.AbiertaAsync(businessId);
            var negocio = await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                .Select(x => new { x.TipsPaidInClosure, x.TipDeliveredCap }).FirstAsync();
            var manual = await _context.AppointmentDiscounts.AsNoTracking()
                .Where(d => d.AppointmentId == appointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Manual)
                .Select(d => new DescuentoManualVistaDto
                {
                    Amount = d.Amount, Note = d.Note, CreatedAt = d.CreatedAt,
                    ByName = _context.Users.Where(u => u.UserId == d.CreatedByUserId).Select(u => u.Name).FirstOrDefault()
                }).FirstOrDefaultAsync();
            return ServiceResult<CobrosTurnoDto>.Ok(new CobrosTurnoDto
            {
                TipsHeldByDefault = negocio.TipsPaidInClosure,
                TipDeliveredCap = negocio.TipDeliveredCap,
                CanApproveTips = puedeGestionar,
                RequireOpenCash = await _caja.RequiereCajaAsync(businessId),
                CashSession = caja?.Code,
                CashResponsible = caja == null ? null : await _context.Users.Where(u => u.UserId == caja.ResponsibleUserId).Select(u => u.Name).FirstOrDefaultAsync(),
                Price = precio,
                ServicePrice = precioServicio,
                PriceUnavailable = a.Price == null,
                IsQuoted = a.IsQuoted,
                QuoteBasePrice = a.QuoteBasePrice,
                QuotedAt = a.QuotedAt,
                CanQuote = a.IsQuoted && abierto && a.Price != null && a.ChargeStatus != ChargeStatuses.Courtesy
                           && a.Status is AppointmentStatus.Completed or AppointmentStatus.InProgress
                           && await PuedeCobrarAsync(a, callerId, puedeGestionar),
                ManualDiscount = manual,
                CanDiscount = abierto && a.Price != null && !a.IsQuoted && a.ChargeStatus != ChargeStatuses.Courtesy
                              && a.Status is AppointmentStatus.Completed or AppointmentStatus.InProgress
                              && await PuedeCobrarAsync(a, callerId, puedeGestionar),
                ExtrasTotal = extras,
                Paid = pagado,
                Tips = pagos.Where(p => p.VoidedAt == null).Sum(p => p.Tip),
                Pending = Math.Max(0, precio - pagado),
                ClosedIn = cierre?.Code,
                // T7 (P-44): un servicio de un periodo cerrado se cobra hoy (cobro de periodos anteriores); solo hoy debe estar abierto
                CanCharge = hoyAbierto && a.Status is AppointmentStatus.Completed or AppointmentStatus.InProgress
                            && await PuedeCobrarAsync(a, callerId, puedeGestionar),
                CanVoid = hoyAbierto && puedeGestionar,
                FromClosedPeriod = cierre != null,
                ChargeStatus = a.ChargeStatus,
                ChargeNote = a.ChargeNote,
                CanDecide = abierto && a.Status == AppointmentStatus.Completed && (puedeGestionar || await PuedeCobrarAsync(a, callerId, false)),
                CanRegularize = hoyAbierto && puedeGestionar,
                Payments = pagos
            });
        }

        public async Task<ServiceResult<CobrosTurnoDto>> CobrarAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, CobroCrearDto dto)
        {
            if (dto.Items.Count == 0) return ServiceResult<CobrosTurnoDto>.BadRequest("Agrega al menos un medio de pago.");
            foreach (var i in dto.Items)
            {
                // P5: "Saldo" = usar una tarjeta de regalo (no se elige a mano: llega con su código)
                if (EsSaldo(i))
                {
                    if (string.IsNullOrWhiteSpace(i.GiftCode)) return ServiceResult<CobrosTurnoDto>.BadRequest("Escribe el código de la tarjeta de regalo.");
                    if (i.Tip > 0) return ServiceResult<CobrosTurnoDto>.BadRequest("La propina no se paga con el saldo de una tarjeta de regalo: regístrala con otro medio.");
                    if (i.Amount <= 0) return ServiceResult<CobrosTurnoDto>.BadRequest("Escribe cuánto se usa de la tarjeta de regalo.");
                    continue;
                }
                if (Metodo(i.Method) == null) return ServiceResult<CobrosTurnoDto>.BadRequest("Medio de pago no válido.");
                if (i.Amount < 0 || i.Tip < 0 || i.Amount + i.Tip <= 0) return ServiceResult<CobrosTurnoDto>.BadRequest("Cada medio de pago debe tener un monto mayor a cero.");
                // P-46: solo la propina en efectivo se entrega en el momento; la de tarjeta o transferencia queda en custodia
                if (i.TipDelivered == true && i.Tip > 0 && Metodo(i.Method) != Efectivo)
                    return ServiceResult<CobrosTurnoDto>.BadRequest($"La propina en {Metodo(i.Method)} no se entrega en el momento: queda en custodia y se paga en la liquidación.");
            }
            var hoy = FechaColombia.Hoy;

            // T7 (REGLAS-CONTABLES §6.6): regularización = el pago ocurrió otro día y se registra hoy. Fecha real, motivo y
            // autorización (quien gestiona la contabilidad; el dueño puede autorizarse a sí mismo con el motivo, decisión 17).
            var ocurrio = dto.OccurredOn?.Date ?? hoy;
            var regulariza = ocurrio != hoy;
            var notaReg = Limpio(dto.RegularizationNote);
            if (ocurrio > hoy) return ServiceResult<CobrosTurnoDto>.BadRequest("La fecha real del pago no puede ser posterior a hoy.");
            if (regulariza && !puedeGestionar)
                return ServiceResult<CobrosTurnoDto>.Unauthorized("Un pago de otro día lo regulariza quien gestiona la contabilidad.");
            if (regulariza && (notaReg == null || notaReg.Length < 5))
                return ServiceResult<CobrosTurnoDto>.BadRequest("Escribe por qué el pago se registra tarde.");
            if (!regulariza && dto.CountedInSessionId != null)
                return ServiceResult<CobrosTurnoDto>.BadRequest("Solo un pago de otro día puede estar contado en una caja anterior.");
            if (regulariza && dto.Items.Any(EsSaldo))
                return ServiceResult<CobrosTurnoDto>.BadRequest("El saldo de una tarjeta de regalo se usa el día del cobro: no se regulariza.");

            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → periodo → caja → turno.
            // Un cobro a la vez por turno (dos no pasan juntos el tope) y nunca dentro de una caja o un periodo que se cierra.
            // Una regularización también exige abierto el periodo del día real del pago (su recaudo va allí).
            await using var b = regulariza
                ? await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"), (ocurrio, "El día real del pago"))
                : await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<CobrosTurnoDto>.Conflict(b.Error!);
            var caja = await _bloqueo.CajaAbiertaAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");

            var a = await _context.Appointments.Include(x => x.Service)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<CobrosTurnoDto>.NotFound("Turno no encontrado.");
            if (!await PuedeCobrarAsync(a, callerId, puedeGestionar))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("Solo quien atiende el turno o quien gestiona la contabilidad registra su cobro.");
            if (a.Status is not (AppointmentStatus.Completed or AppointmentStatus.InProgress))
                return ServiceResult<CobrosTurnoDto>.BadRequest("Solo se cobran turnos en atención o finalizados.");
            // P-44: el servicio de un periodo cerrado se cobra hoy y el cierre no cambia. Su propina en custodia no entraría
            // en ninguna liquidación (la de ese periodo ya se hizo), así que solo se acepta entregada en el momento.
            var deCerrado = await _periodos.CierreEnAsync(businessId, a.DateTimeStart) != null;

            // Regularización contada en una caja cerrada: su efectivo ya está en ese arqueo (P-43)
            CashSession? contada = null;
            if (dto.CountedInSessionId is Guid cs)
            {
                contada = await _bloqueo.SesionAsync(businessId, cs);
                if (contada == null) return ServiceResult<CobrosTurnoDto>.NotFound("Caja no encontrada.");
                if (contada.Status != CashSessionStatus.Closed)
                    return ServiceResult<CobrosTurnoDto>.BadRequest($"La caja {contada.Code} sigue abierta: el efectivo entra en ella como un cobro normal.");
                if (contada.BusinessDate.Date < ocurrio)
                    return ServiceResult<CobrosTurnoDto>.BadRequest($"La caja {contada.Code} es del {contada.BusinessDate:dd/MM/yyyy}: anterior al día del pago.");
                if (dto.Items.All(i => Metodo(i.Method) != Efectivo))
                    return ServiceResult<CobrosTurnoDto>.BadRequest("Solo el efectivo se cuenta en una caja.");
            }
            // ¿Dónde queda cada medio? Hoy normal: todos en la caja abierta. Regularización: el efectivo ya contado queda
            // enlazado a su caja (no suma a la de hoy); el efectivo sin contar entra hoy; los otros medios, fuera del arqueo.
            Guid? Sesion(string metodo) => !regulariza ? caja?.CashSessionId
                : metodo == Efectivo && contada == null ? caja?.CashSessionId : null;
            // El uso de una tarjeta de regalo ("Saldo") no mueve la caja: no la exige
            var necesitaCaja = dto.Items.Where(i => !EsSaldo(i)).Any(i => !regulariza || (Metodo(i.Method) == Efectivo && contada == null));

            // Caja (F3): todo cobro entra en la caja abierta; si se exige caja y no hay, no se cobra.
            if (necesitaCaja && caja == null && await _caja.RequiereCajaAsync(businessId))
                return ServiceResult<CobrosTurnoDto>.Conflict(SinCaja);
            if (caja == null && dto.Items.Any(i => Metodo(i.Method) == Efectivo) && await CajaCuadradaAsync(businessId, hoy, Efectivo))
                return ServiceResult<CobrosTurnoDto>.Conflict("La caja de hoy ya se cuadró: un cobro en efectivo ya no entra en ese cuadre. Regístralo con otro medio o pídele a quien gestiona la contabilidad que lo resuelva.");

            if (a.Price == null) return ServiceResult<CobrosTurnoDto>.Conflict(PrecioHistorico.NoDisponible);
            // §5.4: un servicio a cotizar se cobra después de fijar su valor (queda la traza de quién y cuánto)
            if (a.IsQuoted && a.QuotedAt == null)
                return ServiceResult<CobrosTurnoDto>.Conflict("Este servicio es a cotizar: fija primero su valor (mínimo el precio base).");
            var extrasTurno = await ExtrasAsync(appointmentId);
            var pagado = await _context.AppointmentPayments.Where(p => p.AppointmentId == appointmentId && p.VoidedAt == null)
                .SumAsync(p => (decimal?)p.Amount) ?? 0;

            // P5 (REGLAS §12.2): tarjetas de regalo del cobro. Cada una se bloquea (FOR UPDATE, después de la empresa y el turno)
            // y se valida con su saldo actual: dos usos simultáneos se serializan y el segundo ve el saldo nuevo.
            var tarjetas = new Dictionary<CobroItemDto, GiftCard>();
            foreach (var i in dto.Items.Where(EsSaldo))
            {
                var tarjeta = await _saldos.BloquearPorCodigoAsync(businessId, i.GiftCode!);
                if (tarjeta == null) return ServiceResult<CobrosTurnoDto>.BadRequest("Código de tarjeta de regalo no válido.");
                if (tarjetas.Values.Any(t => t.GiftCardId == tarjeta.GiftCardId))
                    return ServiceResult<CobrosTurnoDto>.BadRequest("Esa tarjeta ya va en este cobro: suma los montos en una sola línea.");
                if (await _saldos.NoUsableAsync(tarjeta, a, hoy) is { } noUsable) return ServiceResult<CobrosTurnoDto>.Conflict(noUsable);
                if (Dinero.Redondear(i.Amount) > tarjeta.Balance)
                    return ServiceResult<CobrosTurnoDto>.Conflict($"La tarjeta {tarjeta.Code} tiene {CalculoPago.Pesos(tarjeta.Balance)}: no alcanza para {CalculoPago.Pesos(i.Amount)}.");
                tarjetas[i] = tarjeta;
            }
            bool EsPromocional(CobroItemDto i) => tarjetas.TryGetValue(i, out var t) && t.Origin == GiftCardOrigins.Promotional;

            // Regalo promocional: no es saldo ni pago; es un descuento (GiftPromo) que baja el precio neto del servicio.
            // Cambia la producción del servicio, así que su periodo debe estar abierto.
            var promocional = dto.Items.Where(EsPromocional).Sum(i => Dinero.Redondear(i.Amount));
            if (promocional > 0)
            {
                if (await _bloqueo.PeriodoAsync(businessId, (a.DateTimeStart, "Ese turno")) is { } periodoServicio)
                    return ServiceResult<CobrosTurnoDto>.Conflict(periodoServicio);
                var cabe = Math.Min(a.Price.Value, a.Price.Value + extrasTurno - pagado);
                if (promocional > cabe)
                    return ServiceResult<CobrosTurnoDto>.BadRequest($"El regalo promocional solo cubre el servicio y lo que falta por cobrar ({CalculoPago.Pesos(Math.Max(0, cabe))}).");
            }
            var precio = a.Price.Value - promocional + extrasTurno;
            var nuevo = dto.Items.Where(i => !EsPromocional(i)).Sum(i => i.Amount);
            if (pagado + nuevo > precio)
                return ServiceResult<CobrosTurnoDto>.BadRequest(
                    $"El cobro supera el total del turno ({CalculoPago.Pesos(precio)}; ya cobrado {CalculoPago.Pesos(pagado)}). Si el cliente dejó más, regístralo como propina.");

            // T6 (REGLAS-CONTABLES §9): cada propina queda en custodia o se entrega en el momento (solo efectivo).
            // Sin dato, lo que diga el negocio. Una propina entregada en un pago parcial dispara la alerta y, por encima
            // del tope (sin tope: cualquiera), pide aprobación de quien gestiona la contabilidad, con motivo (P-47).
            var negocio = await _context.Businesses.Where(x => x.BusinessId == businessId)
                .Select(x => new { x.TipsPaidInClosure, x.TipDeliveredCap }).FirstAsync();
            bool Entregada(CobroItemDto i) => i.Tip > 0 && Metodo(i.Method) == Efectivo && (i.TipDelivered ?? !negocio.TipsPaidInClosure);
            var entregada = dto.Items.Where(Entregada).Sum(i => Dinero.Redondear(i.Tip));
            if (deCerrado && dto.Items.Any(i => i.Tip > 0 && !Entregada(i)))
                return ServiceResult<CobrosTurnoDto>.BadRequest("Ese servicio es de un periodo cerrado: su liquidación ya se hizo y una propina en custodia no se pagaría. Regístrala entregada en el momento (efectivo) o sin propina.");
            var parcial = pagado + nuevo < precio;
            var alerta = parcial && entregada > 0;
            var aprobacion = Limpio(dto.TipApprovalNote);
            var pideAprobacion = alerta && entregada > (negocio.TipDeliveredCap ?? 0);
            if (pideAprobacion)
            {
                var tope = negocio.TipDeliveredCap is decimal t ? $"el tope es {CalculoPago.Pesos(t)}" : "no hay tope definido";
                if (!puedeGestionar)
                    return ServiceResult<CobrosTurnoDto>.Conflict($"Pago parcial con {CalculoPago.Pesos(entregada)} de propina entregada ({tope}): lo aprueba quien gestiona la contabilidad. Deja la propina en custodia o pídele que registre el cobro.");
                if (aprobacion == null || aprobacion.Length < 5)
                    return ServiceResult<CobrosTurnoDto>.BadRequest($"Pago parcial con {CalculoPago.Pesos(entregada)} de propina entregada ({tope}): escribe el motivo de la aprobación.");
            }

            foreach (var i in dto.Items.Where(EsPromocional))
            {
                var t = tarjetas[i];
                var monto = Dinero.Redondear(i.Amount);
                var antesT = AgendaApp.Services.Regalos.SaldosRegalo.Foto(t);
                var linea = new AppointmentDiscount
                {
                    AppointmentDiscountId = Guid.NewGuid(), BusinessId = businessId, AppointmentId = appointmentId,
                    Origin = DiscountOrigins.GiftPromo, GiftCardId = t.GiftCardId, Amount = monto, CreatedByUserId = callerId
                };
                _context.AppointmentDiscounts.Add(linea);
                var precioAntes = a.Price!.Value;
                a.Price = precioAntes - monto;
                _saldos.Mover(t, GiftMovementKinds.Redeem, -monto, callerId, hoy, m => { m.DiscountId = linea.AppointmentDiscountId; m.AppointmentId = appointmentId; });
                t.Status = AgendaApp.Services.Regalos.SaldosRegalo.EstadoPorSaldo(t);
                _audit.Registrar(businessId, callerId, AuditEntities.GiftCard, t.GiftCardId, AuditActions.Redeem, monto, antesT,
                    new { Card = AgendaApp.Services.Regalos.SaldosRegalo.Foto(t), AppointmentId = appointmentId, Discount = monto, PriceBefore = precioAntes, PriceAfter = a.Price });
                Historial(appointmentId, "GiftPromoApplied", callerId,
                    $"Regalo promocional {t.Code}: descuento de {CalculoPago.Pesos(monto)} (precio {CalculoPago.Pesos(precioAntes)} → {CalculoPago.Pesos(a.Price.Value)})");
            }
            foreach (var i in dto.Items.Where(i => !EsPromocional(i)))
            {
                var tarjeta = tarjetas.GetValueOrDefault(i);
                var metodo = tarjeta != null ? GiftCardTerms.MetodoSaldo : Metodo(i.Method)!;
                var pago = new AppointmentPayment
                {
                    PaymentId = Guid.NewGuid(), BusinessId = businessId, AppointmentId = appointmentId,
                    Amount = Dinero.Redondear(i.Amount), Tip = Dinero.Redondear(i.Tip), Method = metodo,
                    Reference = tarjeta?.Code ?? Limpio(i.Reference), PaidOn = ocurrio, RecordedByUserId = callerId, CreatedAt = DateTime.UtcNow,
                    // El saldo no entra a ninguna caja (no es efectivo ni otro medio que se concilie)
                    CashSessionId = tarjeta != null ? null : Sesion(metodo),
                    GiftCardId = tarjeta?.GiftCardId,
                    RegularizationNote = regulariza ? notaReg : null, RegularizationApprovedByUserId = regulariza ? callerId : null,
                    CountedInSessionId = regulariza && Metodo(i.Method) == Efectivo ? contada?.CashSessionId : null,
                    // T8: sin caja abierta (modo contingencia): queda marcado para pasarlo a una caja después
                    WithoutCash = !regulariza && caja == null && tarjeta == null,
                    TipStatus = i.Tip <= 0 ? null : Entregada(i) ? TipStatuses.Delivered : TipStatuses.Held
                };
                if (pago.TipStatus == TipStatuses.Delivered && alerta)
                {
                    pago.TipAlert = true;
                    if (pideAprobacion) { pago.TipApprovedByUserId = callerId; pago.TipApprovalNote = aprobacion; }
                }
                _context.AppointmentPayments.Add(pago);
                _audit.Registrar(businessId, callerId, AuditEntities.Payment, pago.PaymentId, AuditActions.Create, pago.Amount + pago.Tip, null, Foto(pago));
                if (tarjeta != null)
                {
                    // StoredValueRedeemed: el saldo (pasivo) se convierte en servicio cobrado; no mueve la caja
                    var antesT = AgendaApp.Services.Regalos.SaldosRegalo.Foto(tarjeta);
                    _saldos.Mover(tarjeta, GiftMovementKinds.Redeem, -pago.Amount, callerId, hoy, m => { m.PaymentId = pago.PaymentId; m.AppointmentId = appointmentId; });
                    tarjeta.Status = AgendaApp.Services.Regalos.SaldosRegalo.EstadoPorSaldo(tarjeta);
                    _audit.Registrar(businessId, callerId, AuditEntities.GiftCard, tarjeta.GiftCardId, AuditActions.Redeem, pago.Amount, antesT,
                        new { Card = AgendaApp.Services.Regalos.SaldosRegalo.Foto(tarjeta), pago.PaymentId, AppointmentId = appointmentId });
                }
                Historial(appointmentId, "PaymentAdded", callerId,
                    (tarjeta != null ? $"Cobro {CalculoPago.Pesos(pago.Amount)} con la tarjeta de regalo {tarjeta.Code}" : $"Cobro {CalculoPago.Pesos(pago.Amount)} en {pago.Method}") + (pago.Tip > 0
                        ? $" + propina {CalculoPago.Pesos(pago.Tip)} ({(pago.TipStatus == TipStatuses.Delivered ? "entregada en el momento" : "en custodia")})" : "")
                    + (regulariza ? $" · pagado el {ocurrio:dd/MM/yyyy}" + (pago.CountedInSessionId != null ? $", contado en {contada!.Code}" : "") : ""));
            }
            // Pagado completo: la decisión de saldo (pendiente o no pagó) ya no aplica
            if (a.ChargeStatus is ChargeStatuses.Pending or ChargeStatuses.Unpaid && pagado + nuevo >= precio)
            {
                _audit.Registrar(businessId, callerId, AuditEntities.ChargeStatus, appointmentId, AuditActions.Update, null,
                    new { a.ChargeStatus, a.ChargeNote }, new { ChargeStatus = (string?)null, Reason = "Pagado completo" });
                a.ChargeStatus = null; a.ChargeNote = null; a.ChargeDecidedByUserId = callerId; a.ChargeDecidedAt = DateTime.UtcNow;
            }
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await CobrosTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        // ──────────────────────────────────────────── Estado de cobro de un servicio (T7, REGLAS-CONTABLES §5.1)

        public Task<List<ServicioSinCobroDto>> ConSaldoAsync(Guid businessId, DateTime? from, DateTime? to, Guid? clientId, bool soloSinDecidir) =>
            _caja.ConSaldoAsync(businessId, from, to, clientId, soloSinDecidir);

        public async Task<ServiceResult<CobrosTurnoDto>> DecidirCobroAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, bool operaCaja, EstadoCobroDto dto)
        {
            var estado = Limpio(dto.Status);
            var nota = Limpio(dto.Note);
            if (estado != null && !ChargeStatuses.Todos.Contains(estado)) return ServiceResult<CobrosTurnoDto>.BadRequest("Estado no válido.");
            var hoy = FechaColombia.Hoy;

            // 🔒 Protocolo de bloqueo: empresa → periodo (el del servicio y hoy) → turno
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await _context.Appointments.Include(x => x.Service).FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<CobrosTurnoDto>.NotFound("Turno no encontrado.");
            if (a.Status != AppointmentStatus.Completed) return ServiceResult<CobrosTurnoDto>.BadRequest("Solo se decide el cobro de un servicio finalizado.");
            if (await _bloqueo.PeriodoAsync(businessId, (a.DateTimeStart, "Ese turno"), (hoy, "Hoy")) is { } periodo)
                return ServiceResult<CobrosTurnoDto>.Conflict(periodo);
            if (estado == a.ChargeStatus) return ServiceResult<CobrosTurnoDto>.Conflict("Ese servicio ya tiene ese estado.");
            // Cortesía (o quitarla) cambia la producción: la autoriza quien gestiona la contabilidad (decisión 17: el dueño
            // puede autorizarse a sí mismo con el motivo). Pendiente y no pagó: también quien opera la caja o atiende el turno.
            var tocaCortesia = estado == ChargeStatuses.Courtesy || a.ChargeStatus == ChargeStatuses.Courtesy;
            if (tocaCortesia && !puedeGestionar)
                return ServiceResult<CobrosTurnoDto>.Unauthorized("Una cortesía la autoriza quien gestiona la contabilidad.");
            if (!tocaCortesia && !puedeGestionar && !operaCaja && !await PuedeCobrarAsync(a, callerId, false))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("No puedes decidir el cobro de este turno.");
            if (estado != null && (nota == null || nota.Length < 5)) return ServiceResult<CobrosTurnoDto>.BadRequest("Escribe el motivo.");

            var extras = await ExtrasAsync(appointmentId);
            var pagado = await _context.AppointmentPayments.Where(p => p.AppointmentId == appointmentId && p.VoidedAt == null)
                .SumAsync(p => (decimal?)p.Amount) ?? 0;
            if (a.Price == null) return ServiceResult<CobrosTurnoDto>.Conflict(PrecioHistorico.NoDisponible);
            var precio = a.Price ?? 0;
            if (estado == ChargeStatuses.Courtesy)
            {
                if (pagado > 0) return ServiceResult<CobrosTurnoDto>.BadRequest("Ya tiene cobros: una cortesía es del servicio completo. Anula los cobros o déjalo pendiente.");
                if (extras > 0) return ServiceResult<CobrosTurnoDto>.BadRequest("Tiene adicionales: quítalos o cóbralos antes de la cortesía.");
                if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == appointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Manual))
                    return ServiceResult<CobrosTurnoDto>.BadRequest("Tiene un cobro menor al valor (descuento manual): quítalo antes de la cortesía.");
            }
            else if (estado != null && precio + extras - pagado <= 0)
                return ServiceResult<CobrosTurnoDto>.BadRequest("Ese servicio no tiene saldo.");

            var antes = new { a.ChargeStatus, a.ChargeNote, a.Price, a.PriceBeforeCourtesy };
            if (a.ChargeStatus == ChargeStatuses.Courtesy) { a.Price = a.PriceBeforeCourtesy; a.PriceBeforeCourtesy = null; }
            if (estado == ChargeStatuses.Courtesy) { a.PriceBeforeCourtesy = precio; a.Price = 0; }
            a.ChargeStatus = estado;
            a.ChargeNote = nota;
            a.ChargeDecidedByUserId = callerId;
            a.ChargeDecidedAt = DateTime.UtcNow;
            _audit.Registrar(businessId, callerId, AuditEntities.ChargeStatus, appointmentId, AuditActions.Update,
                estado == ChargeStatuses.Courtesy ? precio : precio + extras - pagado, antes,
                new { a.ChargeStatus, a.ChargeNote, a.Price, a.PriceBeforeCourtesy, SelfAuthorized = tocaCortesia }, nota);
            Historial(appointmentId, "ChargeStatus", callerId, estado switch
            {
                ChargeStatuses.Pending => $"Queda pendiente: {nota}",
                ChargeStatuses.Courtesy => $"Cortesía (descuento del 100 %, antes {CalculoPago.Pesos(precio)}): {nota}",
                ChargeStatuses.Unpaid => $"No pagó: {nota}",
                _ => "Se quitó la decisión sobre el cobro"
            });
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await CobrosTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        // ──────────────────────────────────────────── Servicio a cotizar (REGLAS-CONTABLES §5.4)

        public async Task<ServiceResult<CobrosTurnoDto>> FijarCotizacionAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, CotizacionDto dto)
        {
            var valor = Dinero.Redondear(dto.Amount);
            var nota = Limpio(dto.Note);
            var hoy = FechaColombia.Hoy;

            // 🔒 Protocolo de bloqueo: empresa → periodo (el del servicio y hoy) → turno
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await _context.Appointments.Include(x => x.Service).FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<CobrosTurnoDto>.NotFound("Turno no encontrado.");
            if (!a.IsQuoted || a.QuoteBasePrice == null) return ServiceResult<CobrosTurnoDto>.BadRequest("Este servicio no es a cotizar: su precio quedó fijo al reservar.");
            if (!await PuedeCobrarAsync(a, callerId, puedeGestionar))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("El valor lo fija quien puede cobrar el turno.");
            if (a.Status is not (AppointmentStatus.Completed or AppointmentStatus.InProgress))
                return ServiceResult<CobrosTurnoDto>.BadRequest("El valor se fija con el turno en atención o finalizado.");
            if (await _bloqueo.PeriodoAsync(businessId, (a.DateTimeStart, "Ese turno"), (hoy, "Hoy")) is { } periodo)
                return ServiceResult<CobrosTurnoDto>.Conflict(periodo);
            if (a.Price == null) return ServiceResult<CobrosTurnoDto>.Conflict(PrecioHistorico.NoDisponible);
            if (a.ChargeStatus == ChargeStatuses.Courtesy) return ServiceResult<CobrosTurnoDto>.BadRequest("El turno es una cortesía: quítala primero.");
            if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == appointmentId && d.VoidedAt == null))
                return ServiceResult<CobrosTurnoDto>.BadRequest("El turno tiene un descuento aplicado (regalo promocional o cobro menor al valor): quítalo primero.");

            var error = Cotizacion.Validar(valor, a.QuoteBasePrice.Value, await CobradoConAjustesAsync(appointmentId), await ExtrasAsync(appointmentId));
            if (error != null) return ServiceResult<CobrosTurnoDto>.BadRequest(error);
            if (valor == a.Price && a.QuotedAt != null) return ServiceResult<CobrosTurnoDto>.Conflict("Ese ya es el valor del servicio.");

            var antes = new { a.ListPrice, a.Price, a.QuoteBasePrice, a.QuotedAt };
            var precioAntes = a.Price.Value;
            a.ListPrice = valor;
            a.Price = valor;
            a.QuotedAt = DateTime.UtcNow;
            a.UpdatedAt = DateTime.UtcNow;
            _audit.Registrar(businessId, callerId, AuditEntities.Appointment, appointmentId, AuditActions.Quote, valor - precioAntes, antes,
                new { a.ListPrice, a.Price, a.QuoteBasePrice, Service = a.Service?.Name, ServiceDate = a.DateTimeStart }, nota);
            Historial(appointmentId, "QuotedPriceSet", callerId,
                $"Valor cotizado {CalculoPago.Pesos(valor)} (antes {CalculoPago.Pesos(precioAntes)}; base {CalculoPago.Pesos(a.QuoteBasePrice.Value)})"
                + (nota == null ? "" : $": {nota}"));
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await CobrosTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        // ──────────────────────────────────────────── Cobro menor al valor: descuento manual (REGLAS-CONTABLES §5.5)

        public async Task<ServiceResult<CobrosTurnoDto>> DescuentoManualAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, DescuentoManualDto dto)
        {
            var monto = Dinero.Redondear(dto.Amount);
            var nota = Limpio(dto.Note);
            if (nota == null || nota.Length < 10) return ServiceResult<CobrosTurnoDto>.BadRequest("Escribe por qué el servicio valió menos (mínimo 10 caracteres).");
            if (monto <= 0) return ServiceResult<CobrosTurnoDto>.BadRequest("Escribe el valor del descuento.");
            var hoy = FechaColombia.Hoy;

            // 🔒 Protocolo de bloqueo: empresa → periodo (el del servicio y hoy) → turno
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await _context.Appointments.Include(x => x.Service).FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<CobrosTurnoDto>.NotFound("Turno no encontrado.");
            if (!await PuedeCobrarAsync(a, callerId, puedeGestionar))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("El cobro menor al valor lo hace quien puede cobrar el turno.");
            if (a.Status is not (AppointmentStatus.Completed or AppointmentStatus.InProgress))
                return ServiceResult<CobrosTurnoDto>.BadRequest("Se cobra menos con el turno en atención o finalizado.");
            if (await _bloqueo.PeriodoAsync(businessId, (a.DateTimeStart, "Ese turno"), (hoy, "Hoy")) is { } periodo)
                return ServiceResult<CobrosTurnoDto>.Conflict(periodo);
            if (a.Price == null) return ServiceResult<CobrosTurnoDto>.Conflict(PrecioHistorico.NoDisponible);
            if (a.ChargeStatus == ChargeStatuses.Courtesy) return ServiceResult<CobrosTurnoDto>.BadRequest("El turno es una cortesía: quítala primero.");
            if (a.IsQuoted) return ServiceResult<CobrosTurnoDto>.BadRequest("Es un servicio a cotizar: fija el valor que se cobra.");
            if (await _context.AppointmentDiscounts.AnyAsync(d => d.AppointmentId == appointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Manual))
                return ServiceResult<CobrosTurnoDto>.BadRequest("Ya tiene un cobro menor al valor: quítalo primero para cambiarlo.");

            var precioAntes = a.Price.Value;
            if (monto >= precioAntes)
                return ServiceResult<CobrosTurnoDto>.BadRequest($"El descuento debe ser menor al valor del servicio ({CalculoPago.Pesos(precioAntes)}). Si no se cobra nada, usa cortesía.");
            var extras = await ExtrasAsync(appointmentId);
            var cobrado = await CobradoConAjustesAsync(appointmentId);
            if (precioAntes - monto + extras < cobrado)
                return ServiceResult<CobrosTurnoDto>.BadRequest($"Ya se cobraron {CalculoPago.Pesos(cobrado)}: el total no puede quedar por debajo.");

            var antes = new { a.ListPrice, a.Price };
            _context.AppointmentDiscounts.Add(new AppointmentDiscount
            {
                AppointmentDiscountId = Guid.NewGuid(),
                BusinessId = businessId,
                AppointmentId = appointmentId,
                Origin = DiscountOrigins.Manual,
                Amount = monto,
                BusinessAbsorbs = false,
                Note = nota,
                CreatedByUserId = callerId
            });
            a.Price = precioAntes - monto;
            a.UpdatedAt = DateTime.UtcNow;
            // Si con el valor menor ya quedó pagado, la decisión de pendiente / no pagó deja de aplicar (como al cobrar completo)
            if (cobrado > 0 && cobrado >= a.Price + extras && a.ChargeStatus is ChargeStatuses.Pending or ChargeStatuses.Unpaid)
            {
                _audit.Registrar(businessId, callerId, AuditEntities.ChargeStatus, appointmentId, AuditActions.Update, null,
                    new { a.ChargeStatus, a.ChargeNote }, new { ChargeStatus = (string?)null, Reason = "Pagado completo con el valor menor" });
                a.ChargeStatus = null; a.ChargeNote = null; a.ChargeDecidedByUserId = callerId; a.ChargeDecidedAt = DateTime.UtcNow;
            }
            _audit.Registrar(businessId, callerId, AuditEntities.Appointment, appointmentId, AuditActions.Discount, -monto, antes,
                new { a.ListPrice, a.Price, Discount = monto, Service = a.Service?.Name, ServiceDate = a.DateTimeStart }, nota);
            Historial(appointmentId, "ManualDiscount", callerId,
                $"Cobro menor al valor: descuento de {CalculoPago.Pesos(monto)} (de {CalculoPago.Pesos(precioAntes)} a {CalculoPago.Pesos(a.Price.Value)}): {nota}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await CobrosTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        public async Task<ServiceResult<CobrosTurnoDto>> QuitarDescuentoManualAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, QuitarDescuentoDto dto)
        {
            var nota = Limpio(dto.Note);
            var hoy = FechaColombia.Hoy;

            // 🔒 Protocolo de bloqueo: empresa → periodo (el del servicio y hoy) → turno
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await _context.Appointments.Include(x => x.Service).FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<CobrosTurnoDto>.NotFound("Turno no encontrado.");
            if (!await PuedeCobrarAsync(a, callerId, puedeGestionar))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("Lo quita quien puede cobrar el turno.");
            if (await _bloqueo.PeriodoAsync(businessId, (a.DateTimeStart, "Ese turno"), (hoy, "Hoy")) is { } periodo)
                return ServiceResult<CobrosTurnoDto>.Conflict(periodo);
            var linea = await _context.AppointmentDiscounts
                .FirstOrDefaultAsync(d => d.AppointmentId == appointmentId && d.VoidedAt == null && d.Origin == DiscountOrigins.Manual);
            if (linea == null) return ServiceResult<CobrosTurnoDto>.NotFound("El turno no tiene un cobro menor al valor.");
            if (a.Price == null) return ServiceResult<CobrosTurnoDto>.Conflict(PrecioHistorico.NoDisponible);

            var antes = new { a.ListPrice, a.Price };
            var precioAntes = a.Price.Value;
            linea.VoidedAt = DateTime.UtcNow;
            linea.VoidedByUserId = callerId;
            linea.VoidReason = nota ?? "Se quitó el cobro menor al valor";
            a.Price = precioAntes + linea.Amount;
            a.UpdatedAt = DateTime.UtcNow;
            _audit.Registrar(businessId, callerId, AuditEntities.Appointment, appointmentId, AuditActions.Discount, linea.Amount, antes,
                new { a.ListPrice, a.Price, Removed = linea.Amount, Service = a.Service?.Name, ServiceDate = a.DateTimeStart }, linea.VoidReason);
            Historial(appointmentId, "ManualDiscountRemoved", callerId,
                $"Se quitó el cobro menor al valor ({CalculoPago.Pesos(linea.Amount)}): el servicio vuelve a {CalculoPago.Pesos(a.Price.Value)}"
                + (nota == null ? "" : $": {nota}"));
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await CobrosTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        private async Task<decimal> CobradoConAjustesAsync(Guid appointmentId)
        {
            var cobros = await _context.AppointmentPayments.Where(p => p.AppointmentId == appointmentId && p.VoidedAt == null)
                .Select(p => new { p.PaymentId, p.Amount }).ToListAsync();
            if (cobros.Count == 0) return 0;
            var ids = cobros.Select(c => c.PaymentId).ToList();
            var ajustes = await _context.FinancialAdjustments
                .Where(x => x.SourceType == AdjustmentSources.Payment && ids.Contains(x.SourceId) && x.VoidedAt == null)
                .SumAsync(x => (decimal?)x.Amount) ?? 0;
            return cobros.Sum(c => c.Amount) + ajustes;
        }

        // ──────────────────────────────────────────── Cobros sin caja (T8, REGLAS-CONTABLES §6.5)

        public async Task<List<CobroDto>> SinCajaAsync(Guid businessId) =>
            await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.WithoutCash && p.CashSessionId == null && p.VoidedAt == null)
                .OrderBy(p => p.CreatedAt)
                .Select(p => new CobroDto
                {
                    PaymentId = p.PaymentId, AppointmentId = p.AppointmentId, Amount = p.Amount, Tip = p.Tip, Method = p.Method,
                    Reference = p.Reference, PaidOn = p.PaidOn, CreatedAt = p.CreatedAt, TipStatus = p.TipStatus, WithoutCash = true,
                    RecordedByName = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
                    ClientName = p.Appointment.Client.Name, ServiceName = p.Appointment.Service.Name,
                    WorkerName = _context.Users.Where(u => u.UserId == p.Appointment.UserId).Select(u => u.Name).FirstOrDefault()
                }).ToListAsync();

        // Regularizar un cobro sin caja: pasa a la caja abierta, con motivo. Su efectivo (cobro y propina en custodia) entra a
        // ese arqueo; la fecha del pago (recaudo) no cambia.
        public async Task<ServiceResult<CobroDto>> PasarACajaAsync(Guid businessId, Guid paymentId, Guid byUserId, string nota)
        {
            var motivo = Limpio(nota);
            if (motivo == null || motivo.Length < 5) return ServiceResult<CobroDto>.BadRequest("Escribe el motivo.");
            // 🔒 Protocolo de bloqueo: empresa → periodo (hoy) → caja abierta → cobro
            await using var b = await _bloqueo.EntrarAsync(businessId, (FechaColombia.Hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<CobroDto>.Conflict(b.Error!);
            var caja = await _bloqueo.CajaAbiertaAsync(businessId);
            if (caja == null) return ServiceResult<CobroDto>.Conflict("Abre la caja para pasarle los cobros sin caja.");
            var p = await _context.AppointmentPayments.FirstOrDefaultAsync(x => x.PaymentId == paymentId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<CobroDto>.NotFound("Cobro no encontrado.");
            if (!p.WithoutCash || p.CashSessionId != null) return ServiceResult<CobroDto>.Conflict("Ese cobro no está pendiente de caja.");
            if (p.VoidedAt != null) return ServiceResult<CobroDto>.Conflict("Ese cobro está anulado.");
            p.CashSessionId = caja.CashSessionId;
            p.AssignedToSessionAt = DateTime.UtcNow;
            p.AssignedByUserId = byUserId;
            p.AssignNote = motivo;
            _audit.Registrar(businessId, byUserId, AuditEntities.Payment, p.PaymentId, AuditActions.Update, p.Amount + p.Tip,
                new { CashSessionId = (Guid?)null, p.WithoutCash }, new { p.CashSessionId, Session = caja.Code, p.AssignNote }, motivo);
            Historial(p.AppointmentId, "PaymentAssigned", byUserId, $"Cobro sin caja ({CalculoPago.Pesos(p.Amount)} en {p.Method}) pasó a la caja {caja.Code}: {motivo}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<CobroDto>.Ok((await SinCajaAsync(businessId)).FirstOrDefault(x => x.PaymentId == paymentId)
                ?? new CobroDto { PaymentId = p.PaymentId, AppointmentId = p.AppointmentId, Amount = p.Amount, Tip = p.Tip, Method = p.Method, PaidOn = p.PaidOn, WithoutCash = true, AssignedSession = caja.Code, AssignNote = motivo });
        }

        public async Task<ServiceResult<CobrosTurnoDto>> AnularCobroAsync(Guid businessId, Guid paymentId, Guid callerId, bool puedeGestionar, string motivo)
        {
            // 🔒 Protocolo de bloqueo: empresa → periodo → caja del cobro; el cobro se lee ya con el bloqueo tomado
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var p = await _context.AppointmentPayments.Include(x => x.Appointment)
                .FirstOrDefaultAsync(x => x.PaymentId == paymentId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<CobrosTurnoDto>.NotFound("Cobro no encontrado.");
            if (p.VoidedAt != null) return ServiceResult<CobrosTurnoDto>.Conflict("Ese cobro ya estaba anulado.");
            // Quien lo registró puede corregirlo el mismo día; después, solo quien gestiona la contabilidad
            if (!puedeGestionar && !(p.RecordedByUserId == callerId && p.PaidOn == FechaColombia.Hoy))
                return ServiceResult<CobrosTurnoDto>.Unauthorized("Solo quien gestiona la contabilidad anula cobros de otros días o de otras personas.");
            // T7: el recaudo es del día del pago; el servicio puede ser de un periodo cerrado (cobro de periodos anteriores)
            if (await _bloqueo.PeriodoAsync(businessId, (p.PaidOn, "Ese cobro"), (FechaColombia.Hoy, "Hoy")) is { } bloqueo)
                return ServiceResult<CobrosTurnoDto>.Conflict(bloqueo);
            if (await CajaCerradaAsync(businessId, p.CashSessionId ?? p.CountedInSessionId, p.PaidOn, p.Method, "Ese cobro") is { } cerrada)
                return ServiceResult<CobrosTurnoDto>.Conflict(cerrada);

            p.VoidedAt = DateTime.UtcNow;
            p.VoidReason = motivo.Trim();
            p.VoidedByUserId = callerId;
            _audit.Registrar(businessId, callerId, AuditEntities.Payment, p.PaymentId, AuditActions.Void, p.Amount + p.Tip, Foto(p), null, p.VoidReason);
            // P5: anular el uso de una tarjeta devuelve su saldo en la misma transacción
            if (await _saldos.AnularUsoAsync(businessId, p, callerId, p.VoidReason) is { } noSeAnula)
                return ServiceResult<CobrosTurnoDto>.Conflict(noSeAnula);
            Historial(p.AppointmentId, "PaymentVoided", callerId, $"Cobro {CalculoPago.Pesos(p.Amount)} en {p.Method} anulado: {p.VoidReason}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await CobrosTurnoAsync(businessId, p.AppointmentId, callerId, puedeGestionar);
        }

        // ──────────────────────────────────────────── Gastos

        public async Task<List<CategoriaGastoDto>> CategoriasAsync(Guid businessId)
        {
            if (!await _context.ExpenseCategories.AnyAsync(c => c.BusinessId == businessId))
            {
                var orden = 0;
                foreach (var (nombre, icono) in ExpenseCategoriesSeed.Iniciales)
                    _context.ExpenseCategories.Add(new ExpenseCategory
                    {
                        CategoryId = Guid.NewGuid(), BusinessId = businessId, Name = nombre, Icon = icono, Order = orden++
                    });
                await _context.SaveChangesAsync();
            }
            return await _context.ExpenseCategories.AsNoTracking().Where(c => c.BusinessId == businessId)
                .OrderBy(c => c.Order).ThenBy(c => c.Name)
                .Select(c => new CategoriaGastoDto { CategoryId = c.CategoryId, Name = c.Name, Icon = c.Icon, Active = c.Active })
                .ToListAsync();
        }

        public async Task<ServiceResult<CategoriaGastoDto>> GuardarCategoriaAsync(Guid businessId, Guid? id, Guid byUserId, CategoriaGastoGuardarDto dto)
        {
            var nombre = dto.Name.Trim();
            if (await _context.ExpenseCategories.AnyAsync(c => c.BusinessId == businessId && c.Name == nombre && c.CategoryId != id))
                return ServiceResult<CategoriaGastoDto>.Conflict("Ya existe una categoría con ese nombre.");
            ExpenseCategory? c;
            if (id == null)
            {
                c = new ExpenseCategory
                {
                    CategoryId = Guid.NewGuid(), BusinessId = businessId,
                    Order = (await _context.ExpenseCategories.Where(x => x.BusinessId == businessId).MaxAsync(x => (int?)x.Order) ?? 0) + 1
                };
                _context.ExpenseCategories.Add(c);
            }
            else
            {
                c = await _context.ExpenseCategories.FirstOrDefaultAsync(x => x.CategoryId == id && x.BusinessId == businessId);
                if (c == null) return ServiceResult<CategoriaGastoDto>.NotFound("Categoría no encontrada.");
            }
            var antesCat = id == null ? null : new { c.Name, c.Icon, c.Active };
            c.Name = nombre;
            c.Icon = Limpio(dto.Icon) ?? "receipt_long";
            c.Active = dto.Active;
            _audit.Registrar(businessId, byUserId, AuditEntities.ExpenseCategory, c.CategoryId, id == null ? AuditActions.Create : AuditActions.Update,
                null, antesCat, new { c.Name, c.Icon, c.Active });
            await _context.SaveChangesAsync();
            return ServiceResult<CategoriaGastoDto>.Ok(new CategoriaGastoDto { CategoryId = c.CategoryId, Name = c.Name, Icon = c.Icon, Active = c.Active });
        }

        private IQueryable<GastoDto> ProyectarGastos(IQueryable<Expense> q) => q.Select(e => new GastoDto
        {
            ExpenseId = e.ExpenseId, Date = e.Date, CategoryId = e.CategoryId, CategoryName = e.Category.Name, CategoryIcon = e.Category.Icon,
            Concept = e.Concept, Supplier = e.Supplier, Amount = e.Amount, Method = e.Method, Reference = e.Reference, Note = e.Note,
            CreatedAt = e.CreatedAt, VoidedAt = e.VoidedAt, VoidReason = e.VoidReason, RecordedByUserId = e.RecordedByUserId,
            RecordedByName = _context.Users.Where(u => u.UserId == e.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
            ClosedNumber = _context.PayClosures.Where(c => c.BusinessId == e.BusinessId && c.VoidedAt == null && c.ReplacedByClosureId == null && c.From <= e.Date && c.To >= e.Date)
                .Select(c => (int?)c.Number).FirstOrDefault(),
            Locked = _context.PayClosures.Any(c => c.BusinessId == e.BusinessId && c.VoidedAt == null && c.ReplacedByClosureId == null && c.From <= e.Date && c.To >= e.Date)
                     || _context.CashSessions.Any(x => x.CashSessionId == e.CashSessionId && x.Status == CashSessionStatus.Closed),
            Adjusted = _context.FinancialAdjustments.Where(a => a.SourceId == e.ExpenseId && a.VoidedAt == null).Sum(a => (decimal?)a.Amount) ?? 0
        });

        public async Task<List<GastoDto>> GastosAsync(Guid businessId, DateTime from, DateTime to, Guid? soloDe = null)
        {
            var desde = from.Date; var hasta = to.Date;
            var lista = await ProyectarGastos(_context.Expenses.AsNoTracking()
                    .Where(e => e.BusinessId == businessId && e.Date >= desde && e.Date <= hasta)
                    .Where(e => soloDe == null || e.RecordedByUserId == soloDe)
                    .OrderByDescending(e => e.Date).ThenByDescending(e => e.CreatedAt))
                .ToListAsync();
            foreach (var g in lista) g.ClosedIn = Codigo(g.ClosedNumber);
            return lista;
        }

        private static string? Codigo(int? n) => n == null ? null : $"CIE-{n:0000}";

        private async Task<GastoDto> GastoAsync(Guid id)
        {
            var g = await ProyectarGastos(_context.Expenses.AsNoTracking().Where(e => e.ExpenseId == id)).FirstAsync();
            g.ClosedIn = Codigo(g.ClosedNumber);
            return g;
        }

        public async Task<ServiceResult<GastoDto>> GuardarGastoAsync(Guid businessId, Guid? id, Guid byUserId, GastoGuardarDto dto)
        {
            var fecha = dto.Date.Date;
            if (fecha > FechaColombia.Hoy) return ServiceResult<GastoDto>.BadRequest("La fecha del gasto no puede ser futura.");
            var metodo = Metodo(dto.Method);
            if (metodo == null) return ServiceResult<GastoDto>.BadRequest("Medio de pago no válido.");
            if (!await _context.ExpenseCategories.AnyAsync(c => c.CategoryId == dto.CategoryId && c.BusinessId == businessId && c.Active))
                return ServiceResult<GastoDto>.BadRequest("Elige una categoría activa.");

            // 🔒 Protocolo de bloqueo: empresa → periodo → caja; el gasto que se edita se lee ya con el bloqueo tomado
            await using var b = await _bloqueo.EntrarAsync(businessId, (fecha, "Ese gasto"));
            if (b.Bloqueado) return ServiceResult<GastoDto>.Conflict(b.Error!);

            Expense? e;
            object? antes = null;
            if (id == null)
            {
                e = new Expense { ExpenseId = Guid.NewGuid(), BusinessId = businessId, RecordedByUserId = byUserId, CreatedAt = DateTime.UtcNow };
                _context.Expenses.Add(e);
            }
            else
            {
                e = await _context.Expenses.FirstOrDefaultAsync(x => x.ExpenseId == id && x.BusinessId == businessId);
                if (e == null) return ServiceResult<GastoDto>.NotFound("Gasto no encontrado.");
                if (e.VoidedAt != null) return ServiceResult<GastoDto>.Conflict("Ese gasto está anulado: no se edita.");
                if (await _bloqueo.PeriodoAsync(businessId, (e.Date, "Ese gasto")) is { } bloqueoAnterior)
                    return ServiceResult<GastoDto>.Conflict(bloqueoAnterior);
                antes = Foto(e);
                e.UpdatedAt = DateTime.UtcNow;
                e.UpdatedByUserId = byUserId;
            }
            if (id != null && await CajaCerradaAsync(businessId, e.CashSessionId, e.Date, e.Method, "Ese gasto") is { } cerradaAntes)
                return ServiceResult<GastoDto>.Conflict(cerradaAntes);
            var (sesionGasto, sinCaja) = await SesionParaSalidaAsync(businessId, fecha, metodo);
            if (sinCaja != null) return ServiceResult<GastoDto>.Conflict(sinCaja);
            if (sesionGasto == null && await CajaCuadradaAsync(businessId, fecha, metodo))
                return ServiceResult<GastoDto>.Conflict("La caja de ese día ya se cuadró: los gastos en efectivo de ese día ya no cambian.");
            // Al editar, el aporte automático anterior se anula y se vuelve a calcular con el valor nuevo (H-35)
            var aporteAnterior = id != null ? await _caja.AnularAportesDeAsync(businessId, e.ExpenseId, byUserId, "El gasto se editó: el aporte se recalcula") : 0;
            if (sesionGasto is Guid sg)
            {
                var yaIncluido = (id != null && e.CashSessionId == sg ? e.Amount : 0) - aporteAnterior;
                var (falta, faltante) = await _caja.FaltanteAsync(businessId, sg, e.ExpenseId, Dinero.Redondear(dto.Amount), yaIncluido,
                    dto.CoverShortfall || aporteAnterior > 0, byUserId, $"el gasto \"{(dto.Concept.Trim().Length <= 100 ? dto.Concept.Trim() : dto.Concept.Trim()[..100])}\"");
                if (falta != null) return ServiceResult<GastoDto>.Conflict(falta, CajaService.FaltaEfectivo, faltante);
            }
            e.CashSessionId = sesionGasto;

            e.Date = fecha;
            e.CategoryId = dto.CategoryId;
            e.Concept = dto.Concept.Trim();
            e.Supplier = Limpio(dto.Supplier);
            e.Amount = Dinero.Redondear(dto.Amount);
            e.Method = metodo;
            e.Reference = Limpio(dto.Reference);
            e.Note = Limpio(dto.Note);
            _audit.Registrar(businessId, byUserId, AuditEntities.Expense, e.ExpenseId, id == null ? AuditActions.Create : AuditActions.Update,
                e.Amount, antes, Foto(e));
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<GastoDto>.Ok(await GastoAsync(e.ExpenseId));
        }

        private Task<bool> CajaCuadradaAsync(Guid businessId, DateTime fecha, string metodo) =>
            metodo == Efectivo
                ? _context.CashDays.AnyAsync(c => c.BusinessId == businessId && c.Date == fecha.Date)
                : Task.FromResult(false);

        public async Task<ServiceResult<GastoDto>> AnularGastoAsync(Guid businessId, Guid id, Guid byUserId, string motivo)
        {
            // 🔒 Protocolo de bloqueo: empresa → periodo → caja del gasto
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var e = await _context.Expenses.FirstOrDefaultAsync(x => x.ExpenseId == id && x.BusinessId == businessId);
            if (e == null) return ServiceResult<GastoDto>.NotFound("Gasto no encontrado.");
            if (e.VoidedAt != null) return ServiceResult<GastoDto>.Conflict("Ese gasto ya estaba anulado.");
            if (await _bloqueo.PeriodoAsync(businessId, (e.Date, "Ese gasto")) is { } bloqueo)
                return ServiceResult<GastoDto>.Conflict(bloqueo);
            if (await CajaCerradaAsync(businessId, e.CashSessionId, e.Date, e.Method, "Ese gasto") is { } cerrada)
                return ServiceResult<GastoDto>.Conflict(cerrada);
            e.VoidedAt = DateTime.UtcNow;
            e.VoidReason = motivo.Trim();
            e.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.Expense, e.ExpenseId, AuditActions.Void, e.Amount, Foto(e), null, e.VoidReason);
            await _caja.AnularAportesDeAsync(businessId, e.ExpenseId, byUserId, $"Se anuló el gasto que lo originó: {e.VoidReason}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<GastoDto>.Ok(await GastoAsync(id));
        }

        // ──────────────────────────────────────────── Libro de propinas (T6, REGLAS-CONTABLES §9)
        // Por persona y por la fecha del turno (como la liquidación): recibidas, entregadas en el momento, en custodia y,
        // de la custodia, lo que aún no está en un cierre vigente de esa persona. Frente al promedio de propina por servicio.

        public async Task<LibroPropinasDto> LibroPropinasAsync(Guid businessId, DateTime from, DateTime to)
        {
            var desde = from.Date; var hasta = to.Date.AddDays(1);
            // T11: como la liquidación, la propina va por la fecha del servicio (base "atendido") o la del pago (base "cobrado")
            var baseDe = await _cierres.BaseComisionAsync(businessId);
            var pagos = (await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.Tip > 0
                            && ((p.Appointment.DateTimeStart >= desde && p.Appointment.DateTimeStart < hasta) || (p.PaidOn >= desde && p.PaidOn < hasta)))
                .Select(p => new { p.PaymentId, p.Tip, p.TipStatus, p.TipAlert, p.Appointment.UserId, Servicio = p.Appointment.DateTimeStart, p.PaidOn })
                .ToListAsync())
                .Select(p => new { p.PaymentId, p.Tip, p.TipStatus, p.TipAlert, p.UserId,
                    Fecha = baseDe(p.UserId, p.Servicio) == CommissionBases.Attended ? p.Servicio : p.PaidOn })
                .Where(p => p.Fecha >= desde && p.Fecha < hasta)
                .ToList();
            var servicios = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.Status == AppointmentStatus.Completed && a.DateTimeStart >= desde && a.DateTimeStart < hasta)
                .GroupBy(a => a.UserId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
            // Cierres vigentes (ni anulados ni reemplazados) de cada persona: su custodia ya está liquidada
            var cierres = await _context.PayClosureWorkers.AsNoTracking()
                .Where(w => w.BusinessId == businessId && w.Closure.VoidedAt == null && w.Closure.ReplacedByClosureId == null
                            && w.Closure.From < hasta && w.Closure.To >= desde)
                .Select(w => new { w.UserId, w.Closure.From, w.Closure.To }).ToListAsync();
            bool Liquidada(Guid u, DateTime f) => cierres.Any(c => c.UserId == u && f.Date >= c.From.Date && f.Date <= c.To.Date);

            var nombres = await _context.Users.AsNoTracking().Where(u => u.BusinessId == businessId).ToDictionaryAsync(u => u.UserId, u => u.Name);
            var totalServicios = servicios.Values.Sum();
            var recibido = pagos.Sum(p => p.Tip);
            var promedio = totalServicios > 0 ? Dinero.Redondear(recibido / totalServicios) : 0;

            var personas = pagos.Select(p => p.UserId).Concat(servicios.Keys).Distinct().Select(u =>
            {
                var suyos = pagos.Where(p => p.UserId == u).ToList();
                var n = servicios.GetValueOrDefault(u);
                var rec = suyos.Sum(p => p.Tip);
                var ent = suyos.Where(p => p.TipStatus == TipStatuses.Delivered).Sum(p => p.Tip);
                var porServicio = n > 0 ? Dinero.Redondear(rec / n) : 0;
                return new PropinasPersonaDto
                {
                    UserId = u, Name = nombres.GetValueOrDefault(u) ?? "—", Services = n,
                    WithTip = suyos.Select(p => p.Fecha).Count(), Received = rec, Delivered = ent, Held = rec - ent,
                    HeldUnsettled = suyos.Where(p => p.TipStatus != TipStatuses.Delivered && !Liquidada(u, p.Fecha)).Sum(p => p.Tip),
                    PerService = porServicio,
                    VsAveragePct = promedio > 0 && n > 0 ? Math.Round((porServicio / promedio - 1) * 100, 0, MidpointRounding.AwayFromZero) : null,
                    Alerts = suyos.Count(p => p.TipAlert)
                };
            }).Where(p => p.Received > 0 || p.Services > 0).OrderByDescending(p => p.Received).ThenBy(p => p.Name).ToList();

            var idsAlerta = pagos.Where(p => p.TipAlert).Select(p => p.PaymentId).ToList();
            var alertas = await _context.AppointmentPayments.AsNoTracking().Where(p => idsAlerta.Contains(p.PaymentId))
                .OrderByDescending(p => p.CreatedAt).Take(50)
                .Select(p => new CobroDto
                {
                    PaymentId = p.PaymentId, AppointmentId = p.AppointmentId, Amount = p.Amount, Tip = p.Tip, Method = p.Method,
                    PaidOn = p.PaidOn, CreatedAt = p.CreatedAt, TipStatus = p.TipStatus, TipAlert = p.TipAlert, TipApprovalNote = p.TipApprovalNote,
                    TipApprovedByName = _context.Users.Where(u => u.UserId == p.TipApprovedByUserId).Select(u => u.Name).FirstOrDefault(),
                    RecordedByName = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
                    ClientName = p.Appointment.Client.Name, ServiceName = p.Appointment.Service.Name,
                    WorkerName = _context.Users.Where(u => u.UserId == p.Appointment.UserId).Select(u => u.Name).FirstOrDefault()
                }).ToListAsync();

            return new LibroPropinasDto
            {
                From = from.Date, To = to.Date, Received = recibido,
                Delivered = personas.Sum(p => p.Delivered), Held = personas.Sum(p => p.Held), HeldUnsettled = personas.Sum(p => p.HeldUnsettled),
                AveragePerService = promedio, Alerts = idsAlerta.Count, People = personas, AlertPayments = alertas
            };
        }

        // ──────────────────────────────────────────── Caja

        public async Task<CajaDiaDto> CajaAsync(Guid businessId, DateTime fecha)
        {
            var dia = fecha.Date;
            var pagos = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.PaidOn == dia)
                .OrderBy(p => p.CreatedAt)
                .Select(p => new CobroDto
                {
                    PaymentId = p.PaymentId, AppointmentId = p.AppointmentId, Amount = p.Amount, Tip = p.Tip, Method = p.Method,
                    Reference = p.Reference, PaidOn = p.PaidOn, CreatedAt = p.CreatedAt, VoidedAt = p.VoidedAt, VoidReason = p.VoidReason,
                    TipStatus = p.TipStatus, TipAlert = p.TipAlert, TipApprovalNote = p.TipApprovalNote,
                    IsRegularization = p.RegularizationNote != null, RegularizationNote = p.RegularizationNote,
                    WithoutCash = p.WithoutCash, AssignNote = p.AssignNote,
                    Locked = _context.PayClosures.Any(c => c.BusinessId == p.BusinessId && c.VoidedAt == null && c.ReplacedByClosureId == null && c.From <= p.PaidOn && c.To >= p.PaidOn)
                             || _context.CashSessions.Any(x => (x.CashSessionId == p.CashSessionId || x.CashSessionId == p.CountedInSessionId) && x.Status == CashSessionStatus.Closed),
                    Adjusted = _context.FinancialAdjustments.Where(a => a.SourceId == p.PaymentId && a.VoidedAt == null).Sum(a => (decimal?)a.Amount) ?? 0,
                    AssignedSession = p.WithoutCash ? _context.CashSessions.Where(x => x.CashSessionId == p.CashSessionId).Select(x => "CAJ-" + x.Number.ToString().PadLeft(4, '0')).FirstOrDefault() : null,
                    RegularizationApprovedByName = _context.Users.Where(u => u.UserId == p.RegularizationApprovedByUserId).Select(u => u.Name).FirstOrDefault(),
                    CountedInSession = _context.CashSessions.Where(x => x.CashSessionId == p.CountedInSessionId).Select(x => "CAJ-" + x.Number.ToString().PadLeft(4, '0')).FirstOrDefault(),
                    TipApprovedByName = _context.Users.Where(u => u.UserId == p.TipApprovedByUserId).Select(u => u.Name).FirstOrDefault(),
                    RecordedByName = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
                    ClientName = p.Appointment.Client.Name, ServiceName = p.Appointment.Service.Name, WorkerName = p.Appointment.User.Name
                })
                .ToListAsync();
            var gastos = (await GastosAsync(businessId, dia, dia)).Where(g => g.Method == Efectivo && g.VoidedAt == null).ToList();
            var anticipos = (await AnticiposAsync(businessId, null, dia)).Where(a => a.Method == Efectivo && a.VoidedAt == null).ToList();

            var vigentes = pagos.Where(p => p.VoidedAt == null).ToList();
            var entra = vigentes.Where(p => p.Method == Efectivo).Sum(p => p.Amount + (p.TipStatus == TipStatuses.Delivered ? 0 : p.Tip));
            var sale = gastos.Sum(g => g.Amount) + anticipos.Sum(a => a.Amount);

            var hasta = dia.AddDays(1);
            var sinCobro = await _context.Appointments.CountAsync(a => a.BusinessId == businessId && a.Status == AppointmentStatus.Completed
                && a.DateTimeStart >= dia && a.DateTimeStart < hasta && !a.Payments.Any(p => p.VoidedAt == null));

            var cuadre = await _context.CashDays.AsNoTracking().FirstOrDefaultAsync(c => c.BusinessId == businessId && c.Date == dia);
            var cierre = await _periodos.CierreEnAsync(businessId, dia);
            var dto = new CajaDiaDto
            {
                Date = dia,
                Closed = cuadre != null,
                ClosedIn = cierre?.Code,
                CashIn = entra,
                CashOut = sale,
                TotalCollected = vigentes.Sum(p => p.Amount),
                TotalTips = vigentes.Sum(p => p.Tip),
                UnpaidCompleted = sinCobro,
                ByMethod = vigentes.GroupBy(p => p.Method)
                    .Select(g => new CajaMetodoDto { Method = g.Key, Count = g.Count(), Amount = g.Sum(x => x.Amount), Tips = g.Sum(x => x.Tip) })
                    .OrderByDescending(x => x.Amount + x.Tips).ToList(),
                Payments = pagos,
                CashExpenses = gastos,
                CashAdvances = anticipos
            };

            if (cuadre != null)
            {
                dto.OpeningBase = cuadre.OpeningBase;
                dto.CashIn = cuadre.CashIn;
                dto.CashOut = cuadre.CashOut;
                dto.Expected = cuadre.Expected;
                dto.Counted = cuadre.Counted;
                dto.Difference = cuadre.Difference;
                dto.Note = cuadre.Note;
                dto.ClosedAt = cuadre.ClosedAt;
                dto.ClosedByName = await _context.Users.Where(u => u.UserId == cuadre.ClosedByUserId).Select(u => u.Name).FirstOrDefaultAsync();
            }
            // Reporte del día: la caja se abre y se cierra por sesiones (las de ese día) y lo cobrado fuera de caja
            dto.Sessions = await _caja.ListarAsync(businessId, dia, dia);
            var fuera = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.PaidOn == dia && p.VoidedAt == null && p.CashSessionId == null)
                .Select(p => p.Amount + p.Tip).ToListAsync();
            dto.OutsideCount = fuera.Count;
            dto.OutsideAmount = fuera.Sum();
            return dto;
        }

        // Ya no hay cuadre por fecha: la caja se abre y se cierra por sesiones (CajaService). Los cuadres diarios
        // anteriores (CashDays) quedan solo para leer. Se conserva la ruta para responder con el motivo.
        public Task<ServiceResult<CajaDiaDto>> CuadrarCajaAsync(Guid businessId, DateTime fecha, Guid byUserId, CajaCerrarDto dto) =>
            Task.FromResult(ServiceResult<CajaDiaDto>.Conflict(
                "La caja se abre y se cierra por sesiones (Contabilidad › Caja). El cuadre por día ya no se usa."));

        public async Task<List<CajaResumenDto>> CuadresAsync(Guid businessId, DateTime from, DateTime to)
        {
            var desde = from.Date; var hasta = to.Date;
            return await _context.CashDays.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.Date >= desde && c.Date <= hasta)
                .OrderByDescending(c => c.Date)
                .Select(c => new CajaResumenDto
                {
                    Date = c.Date, Expected = c.Expected, Counted = c.Counted, Difference = c.Difference,
                    ClosedByName = _context.Users.Where(u => u.UserId == c.ClosedByUserId).Select(u => u.Name).FirstOrDefault()
                })
                .ToListAsync();
        }

        // ──────────────────────────────────────────── Esquemas de pago

        public async Task<List<TrabajadorPagoDto>> TrabajadoresAsync(Guid businessId)
        {
            var hoy = FechaColombia.Hoy;
            var inicioMes = new DateTime(hoy.Year, hoy.Month, 1);
            var finMes = inicioMes.AddMonths(1).AddDays(-1);

            var perfiles = await _context.WorkerPayProfiles.AsNoTracking().Include(p => p.ServiceRates)
                .Where(p => p.BusinessId == businessId).ToDictionaryAsync(p => p.UserId);
            var usuarios = await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == businessId && u.Role != Roles.PlatformAdmin)
                .Select(u => new { u.UserId, u.Name, u.Username, u.PhotoUrl, u.Role, u.IsWorker, u.Active })
                .ToListAsync();
            var liquidacion = (await _cierres.LiquidarAsync(businessId, inicioMes, finMes)).ToDictionary(l => l.UserId);
            // T12: pendiente = monto − lo descontado en cierres vigentes
            var anticipos = (await _context.WorkerAdvances.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.VoidedAt == null)
                .Select(a => new { a.UserId, Pendiente = a.Amount - (_context.WorkerAdvanceApplications.Where(x => x.AdvanceId == a.AdvanceId
                        && _context.PayClosures.Any(c => c.ClosureId == x.ClosureId && c.VoidedAt == null && c.ReplacedByClosureId == null))
                    .Sum(x => (decimal?)x.Amount) ?? 0) })
                .ToListAsync())
                .Where(a => a.Pendiente > 0).GroupBy(a => a.UserId).ToDictionary(g => g.Key, g => g.Sum(x => x.Pendiente));

            return usuarios
                // Un inactivo sigue saliendo si tiene esquema, producción este mes o anticipos pendientes:
                // desactivar no borra lo que trabajó (sigue en los cierres y en el resumen)
                .Where(u => u.Active || perfiles.ContainsKey(u.UserId)
                    || (liquidacion.TryGetValue(u.UserId, out var lq) && (lq.Services > 0 || lq.Total != 0))
                    || anticipos.ContainsKey(u.UserId))
                .Select(u =>
                {
                    perfiles.TryGetValue(u.UserId, out var p);
                    liquidacion.TryGetValue(u.UserId, out var l);
                    var esquema = CalculoPago.DesdePerfil(p);
                    return new TrabajadorPagoDto
                    {
                        UserId = u.UserId, Name = u.Name, Username = u.Username, PhotoUrl = u.PhotoUrl, Role = u.Role,
                        IsWorker = u.IsWorker, Active = u.Active, Configured = p != null, Scheme = esquema.Tipo,
                        Summary = CalculoPago.Resumen(esquema),
                        ServicesMonth = l?.Services ?? 0, ProductionMonth = l?.Production ?? 0, EstimatedMonth = l?.Total ?? 0,
                        PendingAdvances = anticipos.GetValueOrDefault(u.UserId)
                    };
                })
                .OrderByDescending(t => t.Active).ThenByDescending(t => t.IsWorker).ThenBy(t => t.Name)
                .ToList();
        }

        private static EsquemaPagoDto ADto(WorkerPayProfile? p, Dictionary<Guid, string> nombres)
        {
            if (p == null) return new EsquemaPagoDto { Summary = "Sin configurar" };
            var e = CalculoPago.DesdePerfil(p);
            return new EsquemaPagoDto
            {
                StartDate = p.StartDate, EndDate = p.EndDate, CommissionBase = p.CommissionBase,
                BaseMonthly = p.BaseMonthly, Scheme = p.Scheme, CommissionPct = p.CommissionPct, FixedPerService = p.FixedPerService,
                Threshold = p.Threshold, OverThresholdPct = p.OverThresholdPct,
                Tiers = e.Tramos.Select(t => new TramoDto { UpTo = t.Hasta, Pct = t.Pct }).ToList(),
                ServiceRates = p.ServiceRates.Select(r => new TarifaServicioDto
                {
                    ServiceId = r.ServiceId, ServiceName = nombres.GetValueOrDefault(r.ServiceId), Pct = r.Pct, Fixed = r.Fixed
                }).OrderBy(r => r.ServiceName).ToList(),
                DocumentNumber = DatoPersonal.Enmascarar(p.DocumentNumber), PaymentAccount = DatoPersonal.Enmascarar(p.PaymentAccount), UpdatedAt = p.UpdatedAt,
                Summary = CalculoPago.Resumen(e)
            };
        }

        public async Task<ServiceResult<PerfilPagoDto>> PerfilAsync(Guid businessId, Guid userId)
        {
            var u = await _context.Users.AsNoTracking()
                .Where(x => x.UserId == userId && x.BusinessId == businessId && x.Role != Roles.PlatformAdmin)
                .Select(x => new { x.UserId, x.Name }).FirstOrDefaultAsync();
            if (u == null) return ServiceResult<PerfilPagoDto>.NotFound("Persona no encontrada.");

            var p = await _context.WorkerPayProfiles.AsNoTracking().Include(x => x.ServiceRates)
                .FirstOrDefaultAsync(x => x.UserId == userId && x.BusinessId == businessId);
            var conTarifa = p?.ServiceRates.Select(r => r.ServiceId).ToList() ?? new List<Guid>();
            var servicios = await _context.Services.AsNoTracking()
                .Where(s => s.BusinessId == businessId &&
                            (s.UserServices.Any(us => us.UserId == userId) || conTarifa.Contains(s.ServiceId)))
                .OrderBy(s => s.Name)
                .Select(s => new ServicioTarifaOpcionDto { ServiceId = s.ServiceId, Name = s.Name, Price = s.Price, CategoryName = s.Category != null ? s.Category.Name : null })
                .ToListAsync();
            var nombres = servicios.ToDictionary(s => s.ServiceId, s => s.Name);

            // Historial de versiones (la más reciente primero); un perfil sin versiones muestra la inicial implícita
            var ultimo = await _periodos.UltimoCierreAsync(businessId);
            var hoy = FechaColombia.Hoy;
            var filas = await _context.WorkerPayProfileVersions.AsNoTracking()
                .Where(v => v.BusinessId == businessId && v.UserId == userId)
                .OrderBy(v => v.ValidFrom).ThenBy(v => v.CreatedAt)
                .Select(v => new { v.ValidFrom, v.SnapshotJson, v.IsInitial, v.CreatedAt,
                    Por = _context.Users.Where(x => x.UserId == v.CreatedByUserId).Select(x => x.Name).FirstOrDefault() })
                .ToListAsync();
            var versiones = filas.GroupBy(v => v.ValidFrom.Date).Select(g => g.Last())
                .Select(v => new VersionEsquemaDto
                {
                    ValidFrom = v.ValidFrom.Date, IsInitial = v.IsInitial, CreatedAt = v.CreatedAt, CreatedByName = v.Por,
                    Summary = CalculoPago.Resumen(CalculoPago.DesdeVersion(CierresService.LeerVersion(v.SnapshotJson)))
                }).ToList();
            if (versiones.Count == 0 && p != null)
                versiones.Add(new VersionEsquemaDto { ValidFrom = CalculoPago.DesdeSiempre, IsInitial = true, Implicit = true, Summary = CalculoPago.Resumen(CalculoPago.DesdePerfil(p)) });
            var vigente = versiones.Where(v => v.ValidFrom <= hoy).LastOrDefault();
            if (vigente != null) vigente.Current = true;
            versiones.Reverse();

            return ServiceResult<PerfilPagoDto>.Ok(new PerfilPagoDto
            {
                UserId = u.UserId, Name = u.Name, Configured = p != null, Profile = ADto(p, nombres), Services = servicios,
                Versions = versiones, OpenFrom = ultimo?.To.AddDays(1) ?? CalculoPago.DesdeSiempre, LastClosure = ultimo?.Code
            });
        }

        private async Task<(CalculoPago.Esquema? Esquema, string? Error)> ValidarEsquemaAsync(Guid businessId, EsquemaPagoDto dto)
        {
            if (!PaySchemes.Todos.Contains(dto.Scheme)) return (null, "Elige un esquema de pago válido.");
            if (dto.BaseMonthly < 0) return (null, "La base no puede ser negativa.");
            var tramos = dto.Tiers.Select(t => new CalculoPago.Tramo(t.UpTo, t.Pct)).ToList();
            switch (dto.Scheme)
            {
                case PaySchemes.None when dto.BaseMonthly <= 0:
                    return (null, "Con \"Solo base fija\" escribe el valor de la base mensual.");
                case PaySchemes.Commission when dto.CommissionPct <= 0 || dto.CommissionPct > 100:
                    return (null, "Escribe el porcentaje de comisión (mayor que 0 y hasta 100).");
                case PaySchemes.FixedPerService when dto.FixedPerService <= 0:
                    return (null, "Escribe cuánto se paga por cada servicio.");
                case PaySchemes.OverThreshold when dto.Threshold <= 0:
                    return (null, "Escribe el tope mensual de producción.");
                case PaySchemes.OverThreshold when dto.OverThresholdPct <= 0 || dto.OverThresholdPct > 100:
                    return (null, "Escribe el porcentaje sobre lo que pase del tope (mayor que 0 y hasta 100).");
                case PaySchemes.Tiered:
                    var error = CalculoPago.ValidarTramos(tramos);
                    if (error != null) return (null, error);
                    break;
            }

            var tarifas = new Dictionary<Guid, CalculoPago.Tarifa>();
            if (dto.Scheme is PaySchemes.Commission or PaySchemes.FixedPerService)
            {
                var ids = dto.ServiceRates.Select(r => r.ServiceId).Distinct().ToList();
                if (ids.Count != dto.ServiceRates.Count) return (null, "Hay un servicio repetido en las tarifas.");
                var validos = await _context.Services.Where(s => s.BusinessId == businessId && ids.Contains(s.ServiceId)).CountAsync();
                if (validos != ids.Count) return (null, "Una de las tarifas es de un servicio que no existe.");
                foreach (var r in dto.ServiceRates)
                {
                    if ((r.Pct == null) == (r.Fixed == null)) return (null, "Cada tarifa por servicio lleva un porcentaje o un valor fijo (uno de los dos).");
                    if (r.Pct is < 0 or > 100) return (null, "El porcentaje de cada servicio va de 0 a 100.");
                    if (r.Fixed is < 0) return (null, "El valor fijo de un servicio no puede ser negativo.");
                    tarifas[r.ServiceId] = new CalculoPago.Tarifa(r.Pct, r.Fixed);
                }
            }
            return (new CalculoPago.Esquema(dto.BaseMonthly, dto.Scheme, dto.CommissionPct, dto.FixedPerService, dto.Threshold,
                dto.OverThresholdPct, dto.Scheme == PaySchemes.Tiered ? tramos : new List<CalculoPago.Tramo>(), tarifas), null);
        }

        public async Task<ServiceResult<PerfilPagoDto>> GuardarPerfilAsync(Guid businessId, Guid userId, Guid byUserId, bool esDueno, EsquemaPagoDto dto)
        {
            if (!await _context.Users.AnyAsync(u => u.UserId == userId && u.BusinessId == businessId && u.Role != Roles.PlatformAdmin))
                return ServiceResult<PerfilPagoDto>.NotFound("Persona no encontrada.");
            if (userId == byUserId && !esDueno)
                return ServiceResult<PerfilPagoDto>.Unauthorized("Tu propio esquema de pago lo configura el dueño.");
            var (esquema, error) = await ValidarEsquemaAsync(businessId, dto);
            if (error != null) return ServiceResult<PerfilPagoDto>.BadRequest(error);
            if (dto.StartDate != null && dto.EndDate != null && dto.EndDate.Value.Date < dto.StartDate.Value.Date)
                return ServiceResult<PerfilPagoDto>.BadRequest("La fecha de retiro debe ser igual o posterior a la de ingreso.");

            // 🔒 Protocolo de bloqueo: con la empresa bloqueada no se crea un cierre mientras cambia el esquema
            await using var b = await _bloqueo.EntrarAsync(businessId);
            // Desde cuándo aplica: nunca dentro de un periodo ya cerrado (ese pago ya quedó fijo en su cierre)
            var ultimo = await _periodos.UltimoCierreAsync(businessId);
            var abierto = ultimo?.To.Date.AddDays(1) ?? CalculoPago.DesdeSiempre;
            var desde = dto.ValidFrom?.Date ?? abierto;
            if (desde < abierto)
                return ServiceResult<PerfilPagoDto>.BadRequest(
                    $"Hasta el {ultimo!.To:dd/MM/yyyy} ya está cerrado ({ultimo.Code}): el cambio puede aplicar desde el {abierto:dd/MM/yyyy}.");

            var p = await _context.WorkerPayProfiles.Include(x => x.ServiceRates).FirstOrDefaultAsync(x => x.UserId == userId);
            var antesPerfil = p == null ? null : Foto(p);
            var versionAnterior = p == null ? null : EsquemaVersionado.De(p);
            var conVersiones = await _context.WorkerPayProfileVersions.AnyAsync(v => v.UserId == userId && v.BusinessId == businessId);
            if (p == null)
            {
                p = new WorkerPayProfile { UserId = userId, BusinessId = businessId };
                _context.WorkerPayProfiles.Add(p);
            }
            p.BaseMonthly = Dinero.Redondear(dto.BaseMonthly);
            p.Scheme = dto.Scheme;
            p.CommissionPct = dto.Scheme == PaySchemes.Commission ? dto.CommissionPct : 0;
            p.FixedPerService = dto.Scheme == PaySchemes.FixedPerService ? Dinero.Redondear(dto.FixedPerService) : 0;
            p.Threshold = dto.Scheme == PaySchemes.OverThreshold ? Dinero.Redondear(dto.Threshold) : 0;
            p.OverThresholdPct = dto.Scheme == PaySchemes.OverThreshold ? dto.OverThresholdPct : 0;
            p.TiersJson = dto.Scheme == PaySchemes.Tiered ? JsonSerializer.Serialize(esquema!.Tramos, CalculoPago.Json) : null;
            // T14: el panel recibe ••••4521; si vuelve igual, el dato no cambió
            if (!DatoPersonal.EsEnmascarado(dto.DocumentNumber)) p.DocumentNumber = Limpio(dto.DocumentNumber);
            if (!DatoPersonal.EsEnmascarado(dto.PaymentAccount)) p.PaymentAccount = Limpio(dto.PaymentAccount);
            p.StartDate = dto.StartDate?.Date;
            p.EndDate = dto.EndDate?.Date;
            // T11: base propia de la comisión (null = la del negocio)
            p.CommissionBase = CommissionBases.Todas.Contains(dto.CommissionBase) ? dto.CommissionBase : null;
            p.UpdatedAt = DateTime.UtcNow;
            p.UpdatedByUserId = byUserId;

            _context.WorkerServiceRates.RemoveRange(p.ServiceRates);
            var tarifas = esquema!.PorServicio.Select(x => new WorkerServiceRate { UserId = userId, ServiceId = x.Key, Pct = x.Value.Pct, Fixed = x.Value.Fijo }).ToList();
            _context.WorkerServiceRates.AddRange(tarifas);
            var despuesPerfil = new
            {
                p.BaseMonthly, p.Scheme, p.CommissionPct, p.FixedPerService, p.Threshold, p.OverThresholdPct, p.TiersJson,
                p.DocumentNumber, p.PaymentAccount, p.CommissionBase,
                ServiceRates = tarifas.OrderBy(r => r.ServiceId).Select(r => new { r.ServiceId, r.Pct, r.Fixed }).ToList()
            };
            // Versión: la anterior (perfil sin versiones) queda escrita como inicial "desde siempre"; la nueva, desde "desde".
            // Si lo único que cambió son datos del comprobante o las fechas de ingreso/retiro, no hay versión nueva.
            var nueva = new EsquemaVersionado
            {
                BaseMonthly = p.BaseMonthly, Scheme = p.Scheme, CommissionPct = p.CommissionPct, FixedPerService = p.FixedPerService,
                Threshold = p.Threshold, OverThresholdPct = p.OverThresholdPct, TiersJson = p.TiersJson,
                ServiceRates = tarifas.OrderBy(r => r.ServiceId).Select(r => new TarifaVersionada { ServiceId = r.ServiceId, Pct = r.Pct, Fixed = r.Fixed }).ToList(),
                CommissionBase = p.CommissionBase
            };
            if (versionAnterior != null && !conVersiones)
                _context.WorkerPayProfileVersions.Add(new WorkerPayProfileVersion
                {
                    VersionId = Guid.NewGuid(), BusinessId = businessId, UserId = userId, ValidFrom = CalculoPago.DesdeSiempre,
                    SnapshotJson = JsonSerializer.Serialize(versionAnterior, CalculoPago.Json), IsInitial = true,
                    CreatedByUserId = byUserId, CreatedAt = DateTime.UtcNow
                });
            var rigeEseDia = conVersiones
                ? await _context.WorkerPayProfileVersions.AsNoTracking()
                    .Where(v => v.UserId == userId && v.BusinessId == businessId && v.ValidFrom <= desde)
                    .OrderByDescending(v => v.ValidFrom).ThenByDescending(v => v.CreatedAt).Select(v => v.SnapshotJson).FirstOrDefaultAsync()
                : versionAnterior == null ? null : JsonSerializer.Serialize(versionAnterior, CalculoPago.Json);
            var nuevaJson = JsonSerializer.Serialize(nueva, CalculoPago.Json);
            var hayCambio = rigeEseDia != nuevaJson
                            || await _context.WorkerPayProfileVersions.AnyAsync(v => v.UserId == userId && v.BusinessId == businessId && v.ValidFrom > desde);
            if (hayCambio)
                _context.WorkerPayProfileVersions.Add(new WorkerPayProfileVersion
                {
                    VersionId = Guid.NewGuid(), BusinessId = businessId, UserId = userId, ValidFrom = desde,
                    SnapshotJson = nuevaJson, CreatedByUserId = byUserId, CreatedAt = DateTime.UtcNow
                });

            _audit.Registrar(businessId, byUserId, AuditEntities.PayProfile, userId, antesPerfil == null ? AuditActions.Create : AuditActions.Update,
                null, antesPerfil, new { despuesPerfil, ValidFrom = hayCambio ? desde.ToString("yyyy-MM-dd") : null, StartDate = p.StartDate?.ToString("yyyy-MM-dd"), EndDate = p.EndDate?.ToString("yyyy-MM-dd") });

            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await PerfilAsync(businessId, userId);
        }

        public async Task<ServiceResult<LiquidacionDto>> SimularAsync(Guid businessId, Guid userId, SimularDto dto)
        {
            if (!await _context.Users.AnyAsync(u => u.UserId == userId && u.BusinessId == businessId && u.Role != Roles.PlatformAdmin))
                return ServiceResult<LiquidacionDto>.NotFound("Persona no encontrada.");
            CalculoPago.Esquema? esquema = null;
            DateTime? desdeVersion = null;
            if (dto.Profile != null)
            {
                var (e, error) = await ValidarEsquemaAsync(businessId, dto.Profile);
                if (error != null) return ServiceResult<LiquidacionDto>.BadRequest(error);
                esquema = e;
                var ultimo = await _periodos.UltimoCierreAsync(businessId);
                desdeVersion = dto.Profile.ValidFrom?.Date ?? ultimo?.To.Date.AddDays(1) ?? CalculoPago.DesdeSiempre;
            }
            var hoy = FechaColombia.Hoy;
            var from = (dto.From ?? new DateTime(hoy.Year, hoy.Month, 1)).Date;
            var to = (dto.To ?? from.AddMonths(1).AddDays(-1)).Date;
            if (to < from || (to - from).TotalDays > 366) return ServiceResult<LiquidacionDto>.BadRequest("Rango de fechas no válido.");
            var r = await _cierres.SimularAsync(businessId, userId, from, to, esquema, desdeVersion, dto.Profile?.StartDate, dto.Profile?.EndDate);
            return r == null ? ServiceResult<LiquidacionDto>.NotFound("Persona no encontrada.") : ServiceResult<LiquidacionDto>.Ok(r);
        }

        // ──────────────────────────────────────────── Anticipos

        public async Task<List<AnticipoDto>> AnticiposAsync(Guid businessId, Guid? userId) => await AnticiposAsync(businessId, userId, null);

        private async Task<List<AnticipoDto>> AnticiposAsync(Guid businessId, Guid? userId, DateTime? dia)
        {
            var lista = await _context.WorkerAdvances.AsNoTracking()
                .Where(a => a.BusinessId == businessId && (userId == null || a.UserId == userId) && (dia == null || a.Date == dia))
                .OrderByDescending(a => a.Date).ThenByDescending(a => a.CreatedAt)
                .Select(a => new AnticipoDto
                {
                    AdvanceId = a.AdvanceId, UserId = a.UserId, Date = a.Date, Amount = a.Amount, Method = a.Method, Note = a.Note,
                    VoidedAt = a.VoidedAt, VoidReason = a.VoidReason,
                    WorkerName = _context.Users.Where(u => u.UserId == a.UserId).Select(u => u.Name).FirstOrDefault(),
                    DeductedNumber = _context.PayClosures.Where(c => c.ClosureId == a.ClosureId).Select(c => (int?)c.Number).FirstOrDefault(),
                    Applied = _context.WorkerAdvanceApplications.Where(x => x.AdvanceId == a.AdvanceId
                            && _context.PayClosures.Any(c => c.ClosureId == x.ClosureId && c.VoidedAt == null && c.ReplacedByClosureId == null))
                        .Sum(x => (decimal?)x.Amount) ?? 0
                })
                .ToListAsync();
            foreach (var a in lista)
            {
                a.DeductedIn = Codigo(a.DeductedNumber);
                a.Pending = a.VoidedAt == null ? Math.Max(0, a.Amount - a.Applied) : 0;
            }
            return lista;
        }

        public async Task<ServiceResult<AnticipoDto>> CrearAnticipoAsync(Guid businessId, Guid userId, Guid byUserId, AnticipoCrearDto dto)
        {
            if (!await _context.Users.AnyAsync(u => u.UserId == userId && u.BusinessId == businessId && u.Role != Roles.PlatformAdmin))
                return ServiceResult<AnticipoDto>.NotFound("Persona no encontrada.");
            var fecha = dto.Date.Date;
            if (fecha > FechaColombia.Hoy) return ServiceResult<AnticipoDto>.BadRequest("La fecha del anticipo no puede ser futura.");
            // T12 (decisión 12): se descuenta del pago con la autorización del trabajador
            if (!dto.WorkerConsent || Limpio(dto.ConsentNote) is not { Length: >= 3 })
                return ServiceResult<AnticipoDto>.BadRequest("Falta la autorización del trabajador para descontarlo de su pago (cómo y cuándo la dio).");
            var metodo = Metodo(dto.Method);
            if (metodo == null) return ServiceResult<AnticipoDto>.BadRequest("Medio de pago no válido.");
            // 🔒 Protocolo de bloqueo: empresa → periodo → caja
            await using var b = await _bloqueo.EntrarAsync(businessId, (fecha, "Ese anticipo"));
            if (b.Bloqueado) return ServiceResult<AnticipoDto>.Conflict(b.Error!);
            var (sesionAnticipo, sinCaja) = await SesionParaSalidaAsync(businessId, fecha, metodo);
            if (sinCaja != null) return ServiceResult<AnticipoDto>.Conflict(sinCaja);
            if (sesionAnticipo == null && await CajaCuadradaAsync(businessId, fecha, metodo))
                return ServiceResult<AnticipoDto>.Conflict("La caja de ese día ya se cuadró: registra el anticipo en efectivo con la fecha de hoy.");
            var anticipoId = Guid.NewGuid();
            if (sesionAnticipo is Guid sa)
            {
                var (falta, faltante) = await _caja.FaltanteAsync(businessId, sa, anticipoId, Dinero.Redondear(dto.Amount), 0, dto.CoverShortfall, byUserId, "el anticipo");
                if (falta != null) return ServiceResult<AnticipoDto>.Conflict(falta, CajaService.FaltaEfectivo, faltante);
            }

            var a = new WorkerAdvance
            {
                AdvanceId = anticipoId, BusinessId = businessId, UserId = userId, Date = fecha, Amount = Dinero.Redondear(dto.Amount),
                Method = metodo, Note = Limpio(dto.Note), RecordedByUserId = byUserId, CreatedAt = DateTime.UtcNow,
                CashSessionId = sesionAnticipo, WorkerConsent = true, ConsentNote = Limpio(dto.ConsentNote)
            };
            _context.WorkerAdvances.Add(a);
            _audit.Registrar(businessId, byUserId, AuditEntities.Advance, a.AdvanceId, AuditActions.Create, a.Amount, null, Foto(a));
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AnticipoDto>.Ok((await AnticiposAsync(businessId, userId)).First(x => x.AdvanceId == a.AdvanceId));
        }

        public async Task<ServiceResult<AnticipoDto>> AnularAnticipoAsync(Guid businessId, Guid id, Guid byUserId, string motivo)
        {
            // 🔒 Protocolo de bloqueo: empresa → periodo → caja del anticipo (un cierre no lo toma mientras se anula)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var a = await _context.WorkerAdvances.FirstOrDefaultAsync(x => x.AdvanceId == id && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AnticipoDto>.NotFound("Anticipo no encontrado.");
            if (a.VoidedAt != null) return ServiceResult<AnticipoDto>.Conflict("Ese anticipo ya estaba anulado.");
            if (a.ClosureId != null || await _context.WorkerAdvanceApplications.AnyAsync(x => x.AdvanceId == a.AdvanceId
                    && _context.PayClosures.Any(c => c.ClosureId == x.ClosureId && c.VoidedAt == null && c.ReplacedByClosureId == null)))
                return ServiceResult<AnticipoDto>.Conflict("Ese anticipo ya se descontó (todo o en parte) en un cierre.");
            if (await _bloqueo.PeriodoAsync(businessId, (a.Date, "Ese anticipo")) is { } bloqueo)
                return ServiceResult<AnticipoDto>.Conflict(bloqueo);
            if (await CajaCerradaAsync(businessId, a.CashSessionId, a.Date, a.Method, "Ese anticipo") is { } cerrada)
                return ServiceResult<AnticipoDto>.Conflict(cerrada);
            a.VoidedAt = DateTime.UtcNow;
            a.VoidReason = motivo.Trim();
            a.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.Advance, a.AdvanceId, AuditActions.Void, a.Amount, Foto(a), null, a.VoidReason);
            await _caja.AnularAportesDeAsync(businessId, a.AdvanceId, byUserId, $"Se anuló el anticipo que lo originó: {a.VoidReason}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AnticipoDto>.Ok((await AnticiposAsync(businessId, a.UserId)).First(x => x.AdvanceId == id));
        }
    }
}
