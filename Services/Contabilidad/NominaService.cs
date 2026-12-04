using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Pagos de nómina y estado de cuenta por persona (docs/FINANZAS.md, F4). Cada liquidación de un cierre queda
    // "Pendiente" hasta que se registran sus pagos (uno o varios); lo pagado en efectivo hoy sale de la caja abierta.
    public interface INominaService
    {
        Task<ServiceResult<EstadoPagoDto>> RegistrarAsync(Guid businessId, Guid closureWorkerId, Guid byUserId, PagoNominaCrearDto dto);
        Task<ServiceResult<EstadoPagoDto>> AnularAsync(Guid businessId, Guid payoutId, Guid byUserId, string motivo);
        Task<ServiceResult<List<EstadoPagoDto>>> MarcarPagadasAsync(Guid businessId, Guid closureId, Guid byUserId, MarcarPagadasDto dto);
        Task<ServiceResult<EstadoCuentaDto>> EstadoCuentaAsync(Guid businessId, Guid userId, DateTime from, DateTime to);
    }

    public class NominaService : INominaService
    {
        private const string Efectivo = "Efectivo";
        private readonly AgendaProDbContext _context;
        private readonly ICierresService _cierres;
        private readonly ICajaService _caja;
        private readonly IAuditoria _audit;

        private readonly IBloqueoContable _bloqueo;

        public NominaService(AgendaProDbContext context, ICierresService cierres, ICajaService caja, IAuditoria audit, IBloqueoContable bloqueo)
        {
            _bloqueo = bloqueo;
            _context = context;
            _cierres = cierres;
            _caja = caja;
            _audit = audit;
        }

        private static string? Metodo(string? m) =>
            PaymentMethods.Todos.FirstOrDefault(x => string.Equals(x, m?.Trim(), StringComparison.OrdinalIgnoreCase));
        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string Pesos(decimal v) => CalculoPago.Pesos(v);

        private static object Foto(WorkerPayout p) => new
        {
            p.UserId, p.ClosureWorkerId, p.Amount, p.Method, p.Reference, PaidOn = p.PaidOn.ToString("yyyy-MM-dd"), p.IsRetroactive, p.CashSessionId, p.Source
        };

        private async Task<decimal> PagadoAsync(Guid closureWorkerId) =>
            await _context.WorkerPayouts.Where(p => p.ClosureWorkerId == closureWorkerId && p.VoidedAt == null).SumAsync(p => (decimal?)p.Amount) ?? 0;

        private async Task<EstadoPagoDto> EstadoAsync(Guid businessId, Guid closureWorkerId)
        {
            var w = await _context.PayClosureWorkers.AsNoTracking().Include(x => x.Closure)
                .FirstAsync(x => x.ClosureWorkerId == closureWorkerId && x.BusinessId == businessId);
            var pagos = await PagosAsync(businessId, x => x.ClosureWorkerId == closureWorkerId);
            var pagado = pagos.Where(p => p.VoidedAt == null).Sum(p => p.Amount);
            return new EstadoPagoDto
            {
                ClosureWorkerId = w.ClosureWorkerId, Code = $"{w.Closure.Code}-{w.Seq:00}", Total = w.Total, Paid = pagado,
                Pending = Math.Max(0, w.Total - pagado), PayStatus = PayStatuses.De(w.Total, pagado), Payouts = pagos
            };
        }

        public async Task<List<PagoNominaDto>> PagosAsync(Guid businessId, System.Linq.Expressions.Expression<Func<WorkerPayout, bool>> filtro, int max = 200)
        {
            var filas = await _context.WorkerPayouts.AsNoTracking().Where(p => p.BusinessId == businessId).Where(filtro)
                .OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.CreatedAt).Take(max)
                .Select(p => new
                {
                    p,
                    Por = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
                    Liq = _context.PayClosureWorkers.Where(w => w.ClosureWorkerId == p.ClosureWorkerId).Select(w => new { w.Seq, w.Closure.Number }).FirstOrDefault(),
                    Caja = _context.CashSessions.Where(s => s.CashSessionId == p.CashSessionId).Select(s => (int?)s.Number).FirstOrDefault()
                })
                .ToListAsync();
            return filas.Select(x => new PagoNominaDto
            {
                PayoutId = x.p.PayoutId, ClosureWorkerId = x.p.ClosureWorkerId,
                PayslipCode = x.Liq == null ? null : $"CIE-{x.Liq.Number:0000}-{x.Liq.Seq:00}",
                Amount = x.p.Amount, Method = x.p.Method, Reference = x.p.Reference, PaidOn = x.p.PaidOn, Note = x.p.Note,
                IsRetroactive = x.p.IsRetroactive, CashSession = x.Caja == null ? null : $"CAJ-{x.Caja:0000}", Source = x.p.Source, RecordedByName = x.Por,
                CreatedAt = x.p.CreatedAt, VoidedAt = x.p.VoidedAt, VoidReason = x.p.VoidReason
            }).ToList();
        }

        // ──────────────────────────────────────────── Pagos

        public async Task<ServiceResult<EstadoPagoDto>> RegistrarAsync(Guid businessId, Guid closureWorkerId, Guid byUserId, PagoNominaCrearDto dto)
        {
            var metodo = Metodo(dto.Method);
            if (metodo == null) return ServiceResult<EstadoPagoDto>.BadRequest("Medio de pago no válido.");
            // De dónde salió la plata (REGLAS §8.3): la dueña (por defecto: de lo que recibió en el cuadre, no toca la caja),
            // la caja de hoy (solo efectivo) o las cuentas de la empresa (nunca efectivo)
            var origen = string.IsNullOrWhiteSpace(dto.Source) ? PayoutSources.Owner : dto.Source.Trim();
            if (!PayoutSources.Todos.Contains(origen)) return ServiceResult<EstadoPagoDto>.BadRequest("Origen del pago no válido: la dueña, la caja o las cuentas de la empresa.");
            if (origen == PayoutSources.Cash && metodo != Efectivo) return ServiceResult<EstadoPagoDto>.BadRequest("De la caja solo se paga en efectivo.");
            if (origen == PayoutSources.Accounts && metodo == Efectivo) return ServiceResult<EstadoPagoDto>.BadRequest("Desde las cuentas de la empresa no se paga en efectivo: elige transferencia, Nequi u otro medio.");
            var deCaja = origen == PayoutSources.Cash;
            var hoy = FechaColombia.Hoy;
            // Lo que sale de la caja es de hoy; lo demás se puede registrar con un día anterior
            var fecha = deCaja ? hoy : (dto.Date?.Date ?? hoy);
            if (fecha > hoy) return ServiceResult<EstadoPagoDto>.BadRequest("La fecha del pago no puede ser futura.");

            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → caja → liquidación. Un pago a la vez por liquidación
            // (dos a la vez no pasan lo pendiente) y el efectivo nunca entra en una caja que se está cerrando (AZ-018).
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var abierta = deCaja ? await _bloqueo.CajaAbiertaAsync(businessId) : null;
            await _bloqueo.FilaAsync(
                $"SELECT ClosureWorkerId FROM PayClosureWorkers WHERE ClosureWorkerId = {closureWorkerId} AND BusinessId = {businessId} FOR UPDATE");
            var w = await _context.PayClosureWorkers.AsNoTracking().Include(x => x.Closure)
                .FirstOrDefaultAsync(x => x.ClosureWorkerId == closureWorkerId && x.BusinessId == businessId);
            if (w == null) return ServiceResult<EstadoPagoDto>.NotFound("Liquidación no encontrada.");
            if (w.Closure.VoidedAt != null) return ServiceResult<EstadoPagoDto>.Conflict($"El cierre {w.Closure.Code} está anulado: su liquidación no se paga.");
            if (w.Closure.ReplacedByClosureId != null) return ServiceResult<EstadoPagoDto>.Conflict($"El cierre {w.Closure.Code} fue reemplazado: registra el pago en el cierre nuevo.");
            if (w.Total <= 0) return ServiceResult<EstadoPagoDto>.Conflict("Esta liquidación no tiene nada por pagar.");
            var pendiente = w.Total - await PagadoAsync(closureWorkerId);
            var monto = Dinero.Redondear(dto.Amount);
            if (monto > pendiente)
                return ServiceResult<EstadoPagoDto>.BadRequest(pendiente <= 0
                    ? "Esta liquidación ya está pagada."
                    : $"El pago supera lo pendiente ({Pesos(pendiente)}).");

            Guid? sesion = null;
            if (deCaja)
            {
                if (abierta != null) sesion = abierta.CashSessionId;
                else if (await _caja.RequiereCajaAsync(businessId))
                    return ServiceResult<EstadoPagoDto>.Conflict("No hay caja abierta: el pago \"de la caja\" sale de ella. Ábrela, o registra que lo pagó la dueña.");
                else if (await _context.CashDays.AnyAsync(c => c.BusinessId == businessId && c.Date == hoy))
                    return ServiceResult<EstadoPagoDto>.Conflict("La caja de hoy ya se cuadró: registra el pago con otro medio.");
            }
            var pagoId = Guid.NewGuid();
            if (sesion is Guid sp)
            {
                var (falta, faltante) = await _caja.FaltanteAsync(businessId, sp, pagoId, monto, 0, dto.CoverShortfall, byUserId, "el pago");
                if (falta != null) return ServiceResult<EstadoPagoDto>.Conflict(falta, CajaService.FaltaEfectivo, faltante);
            }

            var p = new WorkerPayout
            {
                PayoutId = pagoId, BusinessId = businessId, UserId = w.UserId, ClosureWorkerId = closureWorkerId, Amount = monto,
                Method = metodo, Reference = Limpio(dto.Reference), PaidOn = fecha, Note = Limpio(dto.Note), CashSessionId = sesion,
                Source = origen, RecordedByUserId = byUserId, CreatedAt = DateTime.UtcNow
            };
            _context.WorkerPayouts.Add(p);
            _audit.Registrar(businessId, byUserId, AuditEntities.Payout, p.PayoutId, AuditActions.Create, monto, null, Foto(p), $"{w.Closure.Code}-{w.Seq:00}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<EstadoPagoDto>.Ok(await EstadoAsync(businessId, closureWorkerId));
        }

        public async Task<ServiceResult<EstadoPagoDto>> AnularAsync(Guid businessId, Guid payoutId, Guid byUserId, string motivo)
        {
            // 🔒 Protocolo de bloqueo: empresa → caja del pago; el pago se lee ya con el bloqueo tomado
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var p = await _context.WorkerPayouts.FirstOrDefaultAsync(x => x.PayoutId == payoutId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<EstadoPagoDto>.NotFound("Pago no encontrado.");
            if (p.VoidedAt != null) return ServiceResult<EstadoPagoDto>.Conflict("Ese pago ya estaba anulado.");
            if (p.CashSessionId is Guid sesion && (await _bloqueo.SesionAsync(businessId, sesion))?.Status == CashSessionStatus.Closed)
                return ServiceResult<EstadoPagoDto>.Conflict("Ese pago salió de una caja que ya se cerró: ya no se anula.");
            p.VoidedAt = DateTime.UtcNow;
            p.VoidReason = motivo.Trim();
            p.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.Payout, p.PayoutId, AuditActions.Void, p.Amount, Foto(p), null, p.VoidReason);
            await _caja.AnularAportesDeAsync(businessId, p.PayoutId, byUserId, $"Se anuló el pago que lo originó: {p.VoidReason}");
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<EstadoPagoDto>.Ok(await EstadoAsync(businessId, p.ClosureWorkerId));
        }

        // Liquidaciones pagadas por fuera antes de registrar pagos: se registra lo pendiente de cada una, sin efectivo
        // (no pasa por la caja) y marcado como registro retroactivo
        public async Task<ServiceResult<List<EstadoPagoDto>>> MarcarPagadasAsync(Guid businessId, Guid closureId, Guid byUserId, MarcarPagadasDto dto)
        {
            var metodo = Metodo(dto.Method);
            if (metodo == null) return ServiceResult<List<EstadoPagoDto>>.BadRequest("Medio de pago no válido.");
            // Nunca pasa por la caja: lo pagó la dueña (por defecto, cualquier medio) o salió de las cuentas (no en efectivo)
            var origen = string.IsNullOrWhiteSpace(dto.Source) ? PayoutSources.Owner : dto.Source.Trim();
            if (origen is not (PayoutSources.Owner or PayoutSources.Accounts))
                return ServiceResult<List<EstadoPagoDto>>.BadRequest("Marcar pagadas no pasa por la caja: elige que lo pagó la dueña o que salió de las cuentas de la empresa.");
            if (origen == PayoutSources.Accounts && metodo == Efectivo)
                return ServiceResult<List<EstadoPagoDto>>.BadRequest("Desde las cuentas de la empresa no se paga en efectivo.");
            var fecha = dto.Date.Date;
            if (fecha > FechaColombia.Hoy) return ServiceResult<List<EstadoPagoDto>>.BadRequest("La fecha del pago no puede ser futura.");

            // 🔒 Protocolo de bloqueo: empresa (no pasa por la caja: nunca es en efectivo)
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var c = await _context.PayClosures.AsNoTracking().Include(x => x.Workers)
                .FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (c == null) return ServiceResult<List<EstadoPagoDto>>.NotFound("Cierre no encontrado.");
            if (c.VoidedAt != null) return ServiceResult<List<EstadoPagoDto>>.Conflict($"El cierre {c.Code} está anulado.");
            if (c.ReplacedByClosureId != null) return ServiceResult<List<EstadoPagoDto>>.Conflict($"El cierre {c.Code} fue reemplazado: usa el cierre nuevo.");
            if (fecha < c.To.Date) return ServiceResult<List<EstadoPagoDto>>.BadRequest($"La fecha del pago debe ser desde el fin del periodo ({c.To:dd/MM/yyyy}).");

            var ids = c.Workers.Select(w => w.ClosureWorkerId).ToList();
            var pagado = await _context.WorkerPayouts.Where(p => ids.Contains(p.ClosureWorkerId) && p.VoidedAt == null)
                .GroupBy(p => p.ClosureWorkerId).Select(g => new { g.Key, Total = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Total);
            var marcados = new List<Guid>();
            foreach (var w in c.Workers.OrderBy(w => w.Seq))
            {
                var pendiente = w.Total - pagado.GetValueOrDefault(w.ClosureWorkerId);
                if (w.Total <= 0 || pendiente <= 0) continue;
                var p = new WorkerPayout
                {
                    PayoutId = Guid.NewGuid(), BusinessId = businessId, UserId = w.UserId, ClosureWorkerId = w.ClosureWorkerId, Amount = pendiente,
                    Method = metodo, PaidOn = fecha, Note = Limpio(dto.Note) ?? "Registro retroactivo", IsRetroactive = true, Source = origen,
                    RecordedByUserId = byUserId, CreatedAt = DateTime.UtcNow
                };
                _context.WorkerPayouts.Add(p);
                _audit.Registrar(businessId, byUserId, AuditEntities.Payout, p.PayoutId, AuditActions.Create, p.Amount, null, Foto(p),
                    $"{c.Code}-{w.Seq:00} marcada como pagada");
                marcados.Add(w.ClosureWorkerId);
            }
            if (marcados.Count == 0) return ServiceResult<List<EstadoPagoDto>>.Conflict("No hay liquidaciones pendientes en este cierre.");
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            var r = new List<EstadoPagoDto>();
            foreach (var id in marcados) r.Add(await EstadoAsync(businessId, id));
            return ServiceResult<List<EstadoPagoDto>>.Ok(r);
        }

        // ──────────────────────────────────────────── Estado de cuenta

        public async Task<ServiceResult<EstadoCuentaDto>> EstadoCuentaAsync(Guid businessId, Guid userId, DateTime from, DateTime to)
        {
            var u = await _context.Users.AsNoTracking()
                .Where(x => x.UserId == userId && x.BusinessId == businessId && x.Role != Roles.PlatformAdmin)
                .Select(x => new { x.UserId, x.Name, x.PhotoUrl, x.Role, x.Username, x.Active }).FirstOrDefaultAsync();
            if (u == null) return ServiceResult<EstadoCuentaDto>.NotFound("Persona no encontrada.");
            var perfil = await _context.WorkerPayProfiles.AsNoTracking().Where(p => p.UserId == userId && p.BusinessId == businessId)
                .Select(p => new { p.StartDate, p.EndDate, p.DocumentNumber, p.PaymentAccount }).FirstOrDefaultAsync();
            from = from.Date; to = to.Date;
            if (to < from) (from, to) = (to, from);
            if ((to - from).TotalDays > 366) return ServiceResult<EstadoCuentaDto>.BadRequest("Elige un rango de hasta un año.");

            var rango = (await _cierres.SimularAsync(businessId, userId, from, to, null))!;
            // Cómo se pagó cada turno del rango (solo para mostrar en el detalle del día)
            var turnosRango = rango.Lines.Select(l => l.AppointmentId).Distinct().ToList();
            var cobrosPorTurno = (await _context.AppointmentPayments.AsNoTracking()
                    .Where(p => turnosRango.Contains(p.AppointmentId) && p.VoidedAt == null)
                    .OrderBy(p => p.CreatedAt)
                    .Select(p => new { p.AppointmentId, p.Method, p.Amount, p.PaidOn }).ToListAsync())
                .GroupBy(p => p.AppointmentId)
                .ToDictionary(x => x.Key, x => x.Select(p => new CobroDiaCuentaDto { Method = p.Method, Amount = p.Amount, PaidOn = p.PaidOn }).ToList());
            var hoy = FechaColombia.Hoy;
            var ultimo = await _context.PayClosures.AsNoTracking().Where(c => c.BusinessId == businessId && c.VoidedAt == null && c.ReplacedByClosureId == null)
                .OrderByDescending(c => c.To).Select(c => (DateTime?)c.To).FirstOrDefaultAsync();
            var abiertoDesde = ultimo?.AddDays(1).Date ?? new DateTime(hoy.Year, hoy.Month, 1);
            var abierto = abiertoDesde <= hoy ? await _cierres.SimularAsync(businessId, userId, abiertoDesde, hoy, null) : null;

            // Primero las vigentes (las anuladas o reemplazadas son historial), luego por fecha
            var liqs = await _context.PayClosureWorkers.AsNoTracking().Where(w => w.BusinessId == businessId && w.UserId == userId)
                .OrderBy(w => w.Closure.VoidedAt != null || w.Closure.ReplacedByClosureId != null).ThenByDescending(w => w.Closure.From)
                .Select(w => new { w.ClosureWorkerId, w.ClosureId, w.Seq, w.Total, w.Closure.Number, w.Closure.From, w.Closure.To, w.Closure.VoidedAt,
                    Reemplazo = _context.PayClosures.Where(x => x.ClosureId == w.Closure.ReplacedByClosureId).Select(x => (int?)x.Number).FirstOrDefault() })
                .Take(24).ToListAsync();
            var ids = liqs.Select(l => l.ClosureWorkerId).ToList();
            var pagado = await _context.WorkerPayouts.Where(p => ids.Contains(p.ClosureWorkerId) && p.VoidedAt == null)
                .GroupBy(p => p.ClosureWorkerId).Select(g => new { g.Key, Total = g.Sum(x => x.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Total);
            var liquidaciones = liqs.Select(l =>
            {
                var pg = pagado.GetValueOrDefault(l.ClosureWorkerId);
                return new LiquidacionCuentaDto
                {
                    ClosureWorkerId = l.ClosureWorkerId, ClosureId = l.ClosureId, Code = $"CIE-{l.Number:0000}-{l.Seq:00}", From = l.From, To = l.To,
                    Total = l.Total, Paid = pg, Pending = l.VoidedAt == null && l.Reemplazo == null ? Math.Max(0, l.Total - pg) : 0,
                    PayStatus = PayStatuses.De(l.Total, pg), Voided = l.VoidedAt != null,
                    ReplacedBy = l.Reemplazo == null ? null : $"CIE-{l.Reemplazo:0000}"
                };
            }).ToList();

            var anticipos = await _context.WorkerAdvances.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.UserId == userId && a.Date >= from && a.Date <= to)
                .OrderByDescending(a => a.Date)
                .Select(a => new AnticipoDto
                {
                    AdvanceId = a.AdvanceId, UserId = a.UserId, Date = a.Date, Amount = a.Amount, Method = a.Method, Note = a.Note,
                    VoidedAt = a.VoidedAt, VoidReason = a.VoidReason,
                    DeductedNumber = _context.PayClosures.Where(c => c.ClosureId == a.ClosureId).Select(c => (int?)c.Number).FirstOrDefault()
                }).ToListAsync();
            foreach (var a in anticipos) a.DeductedIn = a.DeductedNumber == null ? null : $"CIE-{a.DeductedNumber:0000}";

            return ServiceResult<EstadoCuentaDto>.Ok(new EstadoCuentaDto
            {
                UserId = u.UserId, Name = u.Name, PhotoUrl = u.PhotoUrl, From = from, To = to,
                Role = u.Role, Username = u.Username, Active = u.Active, StartDate = perfil?.StartDate, EndDate = perfil?.EndDate,
                DocumentNumber = DatoPersonal.Enmascarar(perfil?.DocumentNumber), PaymentAccount = DatoPersonal.Enmascarar(perfil?.PaymentAccount),
                SchemeText = rango.SchemeText,
                PerLine = rango.Scheme is PaySchemes.Commission or PaySchemes.FixedPerService,
                Range = Tramo(rango, from, to),
                Days = rango.Lines.GroupBy(l => l.Date.Date).OrderBy(g => g.Key).Select(g => new DiaCuentaDto
                {
                    Date = g.Key,
                    // Turnos distintos: con base «cobrado» un turno pagado en dos medios trae una línea por pago
                    Services = g.Where(l => !EsAdicional(l)).Select(l => l.AppointmentId).Distinct().Count(),
                    Amount = g.Sum(l => l.Price),
                    Tips = g.Sum(l => l.Tip),
                    Commission = g.Sum(l => l.Commission),
                    Lines = DetalleDia(g, cobrosPorTurno)
                }).ToList(),
                OpenPeriod = abierto == null ? new TramoCuentaDto { From = abiertoDesde, To = hoy } : Tramo(abierto, abiertoDesde, hoy),
                Liquidations = liquidaciones,
                Payouts = await PagosAsync(businessId, p => p.UserId == userId, 50),
                Advances = anticipos,
                PendingTotal = liquidaciones.Sum(l => l.Pending),
                // T12: pendiente = monto − lo descontado en cierres vigentes
                PendingAdvances = await _context.WorkerAdvances.Where(a => a.BusinessId == businessId && a.UserId == userId && a.VoidedAt == null)
                    .SumAsync(a => (decimal?)(a.Amount - (_context.WorkerAdvanceApplications.Where(x => x.AdvanceId == a.AdvanceId
                        && _context.PayClosures.Any(c => c.ClosureId == x.ClosureId && c.VoidedAt == null && c.ReplacedByClosureId == null))
                        .Sum(x => (decimal?)x.Amount) ?? 0))) ?? 0
            });
        }

        private static bool EsAdicional(LineaLiquidacionDto l) => l.ServiceName.StartsWith("+ ");

        // Detalle del día (solo para mostrar): un renglón por turno con su valor total aunque se haya liquidado por pagos
        // (base «cobrado»: una línea por pago), y debajo sus adicionales; cada turno dice cómo se pagó. Las sumas son las del día.
        private static List<LineaDiaCuentaDto> DetalleDia(IEnumerable<LineaLiquidacionDto> lineas, Dictionary<Guid, List<CobroDiaCuentaDto>> cobros)
        {
            var r = new List<LineaDiaCuentaDto>();
            foreach (var turno in lineas.GroupBy(l => l.AppointmentId).OrderBy(t => t.Min(l => l.Date)))
            {
                var primera = turno.OrderBy(l => l.Date).First();
                var servicio = turno.Where(l => !EsAdicional(l)).ToList();
                var tasas = servicio.Select(l => l.RateText).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();
                r.Add(new LineaDiaCuentaDto
                {
                    AppointmentId = turno.Key, Time = primera.Date, ClientName = primera.ClientName,
                    ServiceName = servicio.FirstOrDefault()?.ServiceName ?? primera.ServiceName.TrimStart('+', ' '),
                    Price = servicio.Sum(l => l.Price), Tip = servicio.Sum(l => l.Tip), Commission = servicio.Sum(l => l.Commission),
                    RateText = string.Join(" · ", tasas), Base = primera.Base,
                    Payments = cobros.GetValueOrDefault(turno.Key) ?? new()
                });
                foreach (var adicional in turno.Where(EsAdicional).GroupBy(l => l.ServiceName))
                    r.Add(new LineaDiaCuentaDto
                    {
                        AppointmentId = turno.Key, Time = primera.Date, ClientName = primera.ClientName, IsExtra = true,
                        ServiceName = adicional.Key[2..],
                        Price = adicional.Sum(l => l.Price), Tip = adicional.Sum(l => l.Tip), Commission = adicional.Sum(l => l.Commission),
                        RateText = string.Join(" · ", adicional.Select(l => l.RateText).Where(t => !string.IsNullOrEmpty(t)).Distinct()),
                        Base = primera.Base
                    });
            }
            return r;
        }

        private static TramoCuentaDto Tramo(LiquidacionDto l, DateTime from, DateTime to) => new()
        {
            From = from, To = to, Services = l.Services, Production = l.Production, Tips = l.Tips, Base = l.Base, Variable = l.Variable,
            Advances = l.Advances, Total = l.Total, BaseText = l.BaseText, VariableText = l.VariableText
        };
    }
}
