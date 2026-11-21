using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Liquidación del equipo, resumen contable y cierres de periodo (docs/CONTABILIDAD.md)
    public interface ICierresService
    {
        Task<ResumenContableDto> ResumenAsync(Guid businessId, DateTime from, DateTime to);
        // T11: base de la comisión que rige para una persona en una fecha (Attended | Collected)
        Task<Func<Guid, DateTime, string>> BaseComisionAsync(Guid businessId);
        Task<ServiceResult<CierreVistaDto>> VistaPreviaAsync(Guid businessId, CierrePedidoDto pedido);
        Task<ServiceResult<CierreDetalleDto>> CrearAsync(Guid businessId, Guid byUserId, CierrePedidoDto pedido);
        Task<List<CierreResumenDto>> ListarAsync(Guid businessId);
        Task<CierreDetalleDto?> DetalleAsync(Guid businessId, Guid closureId);
        Task<ServiceResult<CierreDetalleDto>> AnularAsync(Guid businessId, Guid closureId, Guid byUserId, AnularCierreDto dto);
        // F5: ajustes posteriores y cierre rectificativo
        Task<ServiceResult<AjustePosteriorDto>> CrearAjusteAsync(Guid businessId, Guid closureId, Guid byUserId, AjustePosteriorCrearDto dto);
        Task<ServiceResult<AjustePosteriorDto>> AnularAjusteAsync(Guid businessId, Guid adjustmentId, Guid byUserId, string motivo);
        Task<ServiceResult<CierreVistaDto>> VistaPreviaReemplazoAsync(Guid businessId, Guid closureId, List<AjusteDto> ajustes);
        Task<ServiceResult<CierreDetalleDto>> ReemplazarAsync(Guid businessId, Guid closureId, Guid byUserId, ReemplazarCierreDto dto);
        Task<List<ComprobanteResumenDto>> ComprobantesAsync(Guid businessId, Guid userId);
        Task<ComprobanteDto?> ComprobanteAsync(Guid businessId, Guid closureWorkerId, Guid? soloDeUsuario);
        // Liquidación de una persona en un rango (simulador): con el esquema guardado o uno sin guardar
        Task<LiquidacionDto?> SimularAsync(Guid businessId, Guid userId, DateTime from, DateTime to, CalculoPago.Esquema? esquema,
            DateTime? desdeVersion = null, DateTime? ingreso = null, DateTime? retiro = null);
        // Versiones del esquema de cada persona (con la inicial implícita de los perfiles anteriores a la F2)
        Task<Dictionary<Guid, List<CalculoPago.Vigencia>>> VigenciasAsync(Guid businessId, Guid? soloUsuario = null);
        Task<List<LiquidacionDto>> LiquidarAsync(Guid businessId, DateTime from, DateTime to, IReadOnlyList<AjusteDto>? ajustes = null);
        Task<EmpresaDocDto> EmpresaDocAsync(Guid businessId);
    }

    public class CierresService : ICierresService
    {
        private const int MaxDias = 366;
        private readonly AgendaProDbContext _context;
        private readonly INotificationService _notify;
        private readonly ILogger<CierresService> _logger;
        private readonly IAuditoria _audit;

        private readonly IBloqueoContable _bloqueo;

        public CierresService(AgendaProDbContext context, INotificationService notify, ILogger<CierresService> logger, IAuditoria audit,
            IBloqueoContable bloqueo)
        {
            _bloqueo = bloqueo;
            _context = context;
            _notify = notify;
            _logger = logger;
            _audit = audit;
        }

        private static object Foto(PayClosure c) => new
        {
            c.Number, From = c.From.ToString("yyyy-MM-dd"), To = c.To.ToString("yyyy-MM-dd"), c.Name, c.Collected, c.Production, c.Tips,
            c.Expenses, c.Payroll, c.Profit, c.Appointments, c.UnpaidAppointments,
            Workers = c.Workers.OrderBy(w => w.Seq).Select(w => new { w.Seq, w.UserId, w.WorkerName, w.Production, w.Total }).ToList()
        };

        // Asumido (P4): descuentos vigentes del turno que asume el negocio (la comisión va sobre el precio de lista)
        private record Fila(Guid AppointmentId, Guid UserId, DateTime Fecha, string Cliente, Guid ServiceId, string Servicio,
            decimal Precio, decimal Propina, decimal Pagado, decimal PropinaEntregada = 0, string? EstadoCobro = null, decimal? PrecioLista = null,
            decimal Asumido = 0)
        {
            // Adicionales vigentes del turno (se cargan aparte)
            public List<FilaAdicional> Adicionales { get; init; } = new();
            public decimal TotalAdicionales => Adicionales.Sum(x => x.Total);
            public decimal Total => Precio + TotalAdicionales;
        }

        private record FilaAdicional(Guid AppointmentId, string Nombre, int Cantidad, decimal Total, string Modo, decimal? Pct);

        // ──────────────────────────────────────────── Carga

        private async Task<List<Fila>> ProduccionAsync(Guid businessId, DateTime from, DateTime to, Guid? userId = null)
        {
            var desde = from.Date;
            var hasta = to.Date.AddDays(1);
            var filas = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.Status == AppointmentStatus.Completed
                            && a.DateTimeStart >= desde && a.DateTimeStart < hasta
                            && (userId == null || a.UserId == userId))
                .Select(a => new Fila(a.AppointmentId, a.UserId, a.DateTimeStart, a.Client.Name ?? "Cliente", a.serviceId, a.Service.Name,
                    a.Price ?? 0,
                    a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Tip) ?? 0,
                    a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0,
                    a.Payments.Where(p => p.VoidedAt == null && p.TipStatus == TipStatuses.Delivered).Sum(p => (decimal?)p.Tip) ?? 0,
                    a.ChargeStatus, a.ListPrice,
                    a.Discounts.Where(d => d.VoidedAt == null && d.BusinessAbsorbs).Sum(d => (decimal?)d.Amount) ?? 0))
                .ToListAsync();

            var adicionales = await _context.AppointmentExtras.AsNoTracking()
                .Where(x => x.BusinessId == businessId && x.VoidedAt == null && x.Appointment.Status == AppointmentStatus.Completed
                            && x.Appointment.DateTimeStart >= desde && x.Appointment.DateTimeStart < hasta
                            && (userId == null || x.Appointment.UserId == userId))
                .OrderBy(x => x.CreatedAt)
                .Select(x => new FilaAdicional(x.AppointmentId, x.Name, x.Quantity, x.UnitPrice * x.Quantity, x.CommissionMode, x.CommissionPct))
                .ToListAsync();
            if (adicionales.Count == 0) return filas;
            var porTurno = adicionales.GroupBy(x => x.AppointmentId).ToDictionary(g => g.Key, g => g.ToList());
            return filas.Select(f => porTurno.TryGetValue(f.AppointmentId, out var l) ? f with { Adicionales = l } : f).ToList();
        }

        public async Task<Dictionary<Guid, List<CalculoPago.Vigencia>>> VigenciasAsync(Guid businessId, Guid? soloUsuario = null)
        {
            var versiones = await _context.WorkerPayProfileVersions.AsNoTracking()
                .Where(v => v.BusinessId == businessId && (soloUsuario == null || v.UserId == soloUsuario))
                .OrderBy(v => v.ValidFrom).ThenBy(v => v.CreatedAt).ToListAsync();
            var r = versiones.GroupBy(v => v.UserId).ToDictionary(g => g.Key, g => g
                .GroupBy(v => v.ValidFrom.Date).Select(x => x.Last())       // mismo día: vale la última guardada
                .Select(v => new CalculoPago.Vigencia(v.ValidFrom.Date, CalculoPago.DesdeVersion(LeerVersion(v.SnapshotJson))))
                .ToList());
            // Perfil sin versiones (anterior a la F2): sus valores actuales valen desde siempre
            var sinVersion = await _context.WorkerPayProfiles.AsNoTracking().Include(p => p.ServiceRates)
                .Where(p => p.BusinessId == businessId && (soloUsuario == null || p.UserId == soloUsuario)
                            && !_context.WorkerPayProfileVersions.Any(v => v.UserId == p.UserId))
                .ToListAsync();
            foreach (var p in sinVersion)
                r[p.UserId] = new() { new CalculoPago.Vigencia(CalculoPago.DesdeSiempre, CalculoPago.DesdePerfil(p)) };
            return r;
        }

        public static EsquemaVersionado LeerVersion(string json)
        {
            try { return JsonSerializer.Deserialize<EsquemaVersionado>(json, CalculoPago.Json) ?? new(); }
            catch (JsonException) { return new(); }
        }

        // ──────────────────────────────────────────── Base de la comisión (T11, REGLAS-CONTABLES §8.2)
        // La base de un servicio es la que regía el día del servicio: la de la persona (su versión del esquema), si tiene una
        // propia; si no, la del negocio (BusinessCommissionBases, con vigencia; sin filas = "cobrado").

        private record BasesComision(List<(DateTime Desde, string Base)> Negocio, Dictionary<Guid, List<(DateTime Desde, string? Base)>> PorPersona);

        private async Task<BasesComision> BasesAsync(Guid businessId, Guid? soloUsuario)
        {
            var negocio = (await _context.BusinessCommissionBases.AsNoTracking().Where(b => b.BusinessId == businessId)
                    .OrderBy(b => b.ValidFrom).ThenBy(b => b.CreatedAt).Select(b => new { b.ValidFrom, b.Base }).ToListAsync())
                .Select(b => (b.ValidFrom.Date, b.Base)).ToList();
            if (negocio.Count == 0) negocio.Add((CalculoPago.DesdeSiempre, CommissionBases.Collected));
            var versiones = await _context.WorkerPayProfileVersions.AsNoTracking()
                .Where(v => v.BusinessId == businessId && (soloUsuario == null || v.UserId == soloUsuario))
                .OrderBy(v => v.ValidFrom).ThenBy(v => v.CreatedAt).Select(v => new { v.UserId, v.ValidFrom, v.SnapshotJson }).ToListAsync();
            var porPersona = versiones.GroupBy(v => v.UserId).ToDictionary(g => g.Key,
                g => g.Select(v => (v.ValidFrom.Date, LeerVersion(v.SnapshotJson).CommissionBase)).ToList());
            var sinVersion = await _context.WorkerPayProfiles.AsNoTracking()
                .Where(p => p.BusinessId == businessId && (soloUsuario == null || p.UserId == soloUsuario) && !porPersona.Keys.Contains(p.UserId))
                .Select(p => new { p.UserId, p.CommissionBase }).ToListAsync();
            foreach (var p in sinVersion) porPersona[p.UserId] = new() { (CalculoPago.DesdeSiempre, p.CommissionBase) };
            return new BasesComision(negocio, porPersona);
        }

        public async Task<Func<Guid, DateTime, string>> BaseComisionAsync(Guid businessId)
        {
            var b = await BasesAsync(businessId, null);
            return (u, d) => BaseDe(b, u, d);
        }

        private static string BaseDe(BasesComision b, Guid userId, DateTime fecha)
        {
            var dia = fecha.Date;
            if (b.PorPersona.TryGetValue(userId, out var vs))
            {
                var v = vs.LastOrDefault(x => x.Desde <= dia);
                if (v.Base != null) return v.Base;
            }
            return b.Negocio.LastOrDefault(x => x.Desde <= dia).Base ?? CommissionBases.Collected;
        }

        // Líneas de base "cobrado": cada pago del periodo (por su fecha) de un servicio cuya base es "cobrado", repartido en
        // proporción entre el servicio y sus adicionales (regla 3 de Claudia). La base del pago es su monto más sus ajustes
        // vigentes (T10). La fecha de la línea es la del servicio: de ella sale el porcentaje (regla 2).
        private async Task<List<(Guid UserId, CalculoPago.Linea Linea)>> LineasCobradasAsync(Guid businessId, DateTime desde, DateTime hasta,
            Guid? soloUsuario, BasesComision bases)
        {
            var pagos = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.PaidOn >= desde && p.PaidOn <= hasta
                            && p.Appointment.Status == AppointmentStatus.Completed && (soloUsuario == null || p.Appointment.UserId == soloUsuario))
                .Select(p => new
                {
                    p.PaymentId, p.AppointmentId, p.Appointment.UserId, Fecha = p.Appointment.DateTimeStart, Cliente = p.Appointment.Client.Name ?? "Cliente",
                    ServiceId = p.Appointment.serviceId, Servicio = p.Appointment.Service.Name, p.Appointment.ListPrice,
                    Precio = p.Appointment.Price ?? 0, p.Amount, p.Tip, p.TipStatus,
                    // P4: descuento que asume el negocio (se reparte en la proporción de cada pago)
                    Asumido = p.Appointment.Discounts.Where(d => d.VoidedAt == null && d.BusinessAbsorbs).Sum(d => (decimal?)d.Amount) ?? 0,
                    Ajustes = _context.FinancialAdjustments.Where(a => a.SourceId == p.PaymentId && a.VoidedAt == null).Sum(a => (decimal?)a.Amount) ?? 0
                })
                .ToListAsync();
            pagos = pagos.Where(p => BaseDe(bases, p.UserId, p.Fecha) == CommissionBases.Collected).ToList();
            if (pagos.Count == 0) return new();
            var citas = pagos.Select(p => p.AppointmentId).Distinct().ToList();
            var extras = (await _context.AppointmentExtras.AsNoTracking()
                    .Where(x => citas.Contains(x.AppointmentId) && x.VoidedAt == null).OrderBy(x => x.CreatedAt)
                    .Select(x => new { x.AppointmentId, x.Name, x.Quantity, Total = x.UnitPrice * x.Quantity, x.CommissionMode, x.CommissionPct }).ToListAsync())
                .GroupBy(x => x.AppointmentId).ToDictionary(g => g.Key, g => g.ToList());

            var r = new List<(Guid, CalculoPago.Linea)>();
            foreach (var p in pagos)
            {
                var susExtras = extras.GetValueOrDefault(p.AppointmentId) ?? new();
                var total = p.Precio + susExtras.Sum(x => x.Total);
                var basePago = Math.Max(0, p.Amount + p.Ajustes);
                var fr = total > 0 ? Math.Min(1, basePago / total) : 0;
                var entregada = p.TipStatus == TipStatuses.Delivered ? p.Tip : 0;
                // Reparto proporcional; el servicio se queda con el redondeo para que las partes sumen el pago
                var partesExtras = susExtras.Select(x => (x, Monto: Dinero.Redondear(x.Total * fr))).ToList();
                var montoServicio = total > 0 ? Math.Max(0, Math.Min(basePago, total) - partesExtras.Sum(x => x.Monto)) : 0;
                r.Add((p.UserId, new CalculoPago.Linea(p.AppointmentId, p.Fecha, p.Cliente, p.ServiceId, p.Servicio, montoServicio, p.Tip,
                    PropinaEntregada: entregada, Base: CommissionBases.Collected, Fraccion: fr, PagoId: p.PaymentId, PrecioLista: p.ListPrice,
                    Asumido: Dinero.Redondear(p.Asumido * fr))));
                foreach (var (x, monto) in partesExtras)
                    r.Add((p.UserId, new CalculoPago.Linea(p.AppointmentId, p.Fecha, p.Cliente, p.ServiceId,
                        (x.Quantity > 1 ? $"+ {x.Quantity} × " : "+ ") + x.Name, monto, 0, x.CommissionMode, x.CommissionPct,
                        Base: CommissionBases.Collected, Fraccion: fr, PagoId: p.PaymentId)));
            }
            return r;
        }

        private async Task<List<LiquidacionDto>> LiquidarInternoAsync(Guid businessId, DateTime from, DateTime to,
            List<Fila> filas, IReadOnlyList<AjusteDto>? ajustes, Guid? soloUsuario = null,
            List<CalculoPago.Vigencia>? vigenciasForzadas = null, (DateTime? Ingreso, DateTime? Retiro)? fechasForzadas = null,
            Guid? incluirDeCierre = null)
        {
            from = from.Date; to = to.Date;
            // T6: cada propina dice si quedó en custodia o se entregó en el momento. Las de custodia siempre se pagan
            // en la liquidación; las entregadas solo se informan. (TipsPaidInClosure ya solo es el valor por defecto al cobrar.)
            const bool propinasEnCierre = true;

            var perfiles = await _context.WorkerPayProfiles.AsNoTracking().Include(p => p.ServiceRates)
                .Where(p => p.BusinessId == businessId && (soloUsuario == null || p.UserId == soloUsuario))
                .ToDictionaryAsync(p => p.UserId);
            var vigencias = vigenciasForzadas == null ? await VigenciasAsync(businessId, soloUsuario) : null;

            // T12: anticipos con saldo pendiente hasta el fin del periodo (también los de antes, cuyo saldo pasó). Pendiente =
            // monto − lo aplicado en cierres vigentes (sin contar el cierre que se recalcula).
            var anticipos = (await _context.WorkerAdvances.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.VoidedAt == null && a.Date <= to && (soloUsuario == null || a.UserId == soloUsuario))
                .Select(a => new
                {
                    a.AdvanceId, a.UserId, a.Date, a.Amount, a.Note,
                    Aplicado = _context.WorkerAdvanceApplications.Where(x => x.AdvanceId == a.AdvanceId && x.ClosureId != incluirDeCierre
                            && _context.PayClosures.Any(c => c.ClosureId == x.ClosureId && c.VoidedAt == null && c.ReplacedByClosureId == null))
                        .Sum(x => (decimal?)x.Amount) ?? 0
                })
                .ToListAsync())
                .Where(a => a.Amount - a.Aplicado > 0).ToList();
            var tope = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.DeductionCap).FirstAsync();

            // T11: base de cada servicio por su fecha. Los de base "atendido" salen de la producción del periodo; los de base
            // "cobrado", de los pagos del periodo.
            var bases = await BasesAsync(businessId, soloUsuario);
            var cobradas = await LineasCobradasAsync(businessId, from, to, soloUsuario, bases);
            var conProduccion = filas.Select(f => f.UserId).Concat(cobradas.Select(c => c.UserId)).ToHashSet();
            var conBase = perfiles.Values.Where(p => p.BaseMonthly > 0).Select(p => p.UserId).ToHashSet();
            var conAnticipo = anticipos.Select(a => a.UserId).ToHashSet();

            var usuarios = await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == businessId && u.Role != Roles.PlatformAdmin
                            && (soloUsuario == null || u.UserId == soloUsuario))
                .Select(u => new { u.UserId, u.Name, u.PhotoUrl, u.Active })
                .ToListAsync();

            var lista = new List<LiquidacionDto>();
            foreach (var u in usuarios.OrderBy(u => u.Name))
            {
                var incluir = soloUsuario != null || conProduccion.Contains(u.UserId) || conAnticipo.Contains(u.UserId)
                              || (u.Active && conBase.Contains(u.UserId));
                if (!incluir) continue;

                perfiles.TryGetValue(u.UserId, out var perfil);
                var vig = vigenciasForzadas
                          ?? (vigencias!.TryGetValue(u.UserId, out var v) ? v : new List<CalculoPago.Vigencia>());
                // El esquema que rige al final del periodo (para el tipo y los textos)
                var esquema = vig.Where(x => x.Desde.Date <= to).OrderBy(x => x.Desde).Select(x => x.Esquema).LastOrDefault()
                              ?? CalculoPago.DesdePerfil(null);
                var (ingreso, retiro) = fechasForzadas ?? (perfil?.StartDate, perfil?.EndDate);
                var lineas = filas.Where(f => f.UserId == u.UserId && BaseDe(bases, u.UserId, f.Fecha) == CommissionBases.Attended)
                    .SelectMany(f => new[] { new CalculoPago.Linea(f.AppointmentId, f.Fecha, f.Cliente, f.ServiceId, f.Servicio, f.Precio, f.Propina,
                            PropinaEntregada: f.PropinaEntregada, Base: CommissionBases.Attended, PrecioLista: f.PrecioLista,
                            // La cortesía comisiona en cero (§5.1), aunque tuviera un descuento asumido
                            Asumido: f.EstadoCobro == ChargeStatuses.Courtesy ? 0 : f.Asumido) }
                        .Concat(f.Adicionales.Select(x => new CalculoPago.Linea(f.AppointmentId, f.Fecha, f.Cliente, f.ServiceId,
                            (x.Cantidad > 1 ? $"+ {x.Cantidad} × " : "+ ") + x.Nombre, x.Total, 0, x.Modo, x.Pct, Base: CommissionBases.Attended))))
                    .Concat(cobradas.Where(c => c.UserId == u.UserId).Select(c => c.Linea))
                    .ToList();
                // T12: cada descuento entra con su grupo (remuneración o cobro al trabajador)
                var susAjustesDto = (ajustes ?? Array.Empty<AjusteDto>()).Where(a => a.UserId == u.UserId).ToList();
                var susAjustes = susAjustesDto.Select(a => new CalculoPago.Ajuste(a.Type, a.Amount, a.Reason.Trim(),
                    DeductionKinds.GrupoDe(a.Kind, a.Group) == DeductionKinds.Recovery ? "Recuperacion" : "Remuneracion")).ToList();
                var susAnticipos = anticipos.Where(a => a.UserId == u.UserId)
                    .Select(a => new CalculoPago.Anticipo(a.AdvanceId, a.Date, a.Amount - a.Aplicado, a.Note)).ToList();

                var r = CalculoPago.CalcularVigencias(vig, from, to, ingreso, retiro, lineas, propinasEnCierre, susAjustes, susAnticipos, tope);
                lista.Add(new LiquidacionDto
                {
                    UserId = u.UserId,
                    Name = u.Name,
                    PhotoUrl = u.PhotoUrl,
                    Active = u.Active,
                    // T14: enmascarados (el cierre toma los completos del perfil; verlos exige permiso)
                    DocumentNumber = DatoPersonal.Enmascarar(perfil?.DocumentNumber),
                    PaymentAccount = DatoPersonal.Enmascarar(perfil?.PaymentAccount),
                    Scheme = esquema.Tipo,
                    SchemeText = CalculoPago.ResumenVigencias(vig, from, to),
                    CommissionBase = lineas.Select(l => l.Base).Distinct().Count() > 1 ? "Mixed"
                        : lineas.FirstOrDefault()?.Base ?? BaseDe(bases, u.UserId, to),
                    Configured = perfil != null || vigenciasForzadas != null,
                    Factor = r.Factor,
                    Services = r.Servicios,
                    Production = r.Produccion,
                    Base = r.Base,
                    BaseText = r.BaseTexto,
                    Variable = r.Variable,
                    VariableText = r.VariableTexto,
                    Tiers = r.Tramos.Select(t => new TramoLiquidacionDto { From = t.Desde, To = t.Hasta, Pct = t.Pct, Base = t.Base, Value = t.Valor }).ToList(),
                    Tips = r.Propinas,
                    TipsDelivered = r.PropinasEntregadas,
                    TipsIncluded = r.PropinasIncluidas,
                    Bonuses = r.Bonos,
                    Deductions = r.Descuentos,
                    Recoveries = r.Recuperaciones,
                    AbsorbedDiscounts = r.Asumidos,
                    AbsorbedCommission = r.ComisionAsumida,
                    Advances = r.Anticipos,
                    AdvancesCarried = r.AnticiposQuePasan,
                    Cost = r.Costo,
                    Total = r.Total,
                    Adjustments = susAjustesDto.Select(a => new AjusteDto { UserId = u.UserId, Type = a.Type, Amount = a.Amount, Reason = a.Reason.Trim(),
                        Kind = a.Type == "Descuento" ? a.Kind ?? DeductionKinds.Other : null, Group = a.Type == "Descuento" ? DeductionKinds.GrupoDe(a.Kind, a.Group) : null,
                        WorkerConsent = a.WorkerConsent, ConsentNote = a.ConsentNote }).ToList(),
                    AdvancesList = r.ListaAnticipos.Select(a => new AnticipoDto { AdvanceId = a.Id, UserId = u.UserId, Date = a.Fecha, Amount = a.Monto,
                        Pending = a.Monto, AppliedHere = a.Aplicado, Note = a.Nota }).ToList(),
                    Lines = r.Lineas.Select(l => new LineaLiquidacionDto
                    {
                        AppointmentId = l.AppointmentId, Date = l.Fecha, ClientName = l.Cliente, ServiceName = l.Servicio,
                        Price = l.Precio, Commission = l.Comision, RateText = l.Tasa, Tip = l.Propina,
                        Base = l.Origen?.Base ?? CommissionBases.Attended, PaymentId = l.Origen?.PagoId, ListPrice = l.Origen?.PrecioLista,
                        AbsorbedDiscount = l.Origen is { EsAdicional: false, Asumido: > 0 } o ? o.Asumido : null
                    }).ToList()
                });
            }
            return lista;
        }

        public async Task<List<LiquidacionDto>> LiquidarAsync(Guid businessId, DateTime from, DateTime to, IReadOnlyList<AjusteDto>? ajustes = null) =>
            await LiquidarInternoAsync(businessId, from, to, await ProduccionAsync(businessId, from, to), ajustes);

        // Con un esquema sin guardar: las versiones que ya existen hasta el día anterior a "desdeVersion" y la nueva desde ese día
        // (lo mismo que pasará al guardarlo), con el ingreso y el retiro que se están editando
        public async Task<LiquidacionDto?> SimularAsync(Guid businessId, Guid userId, DateTime from, DateTime to, CalculoPago.Esquema? esquema,
            DateTime? desdeVersion = null, DateTime? ingreso = null, DateTime? retiro = null)
        {
            var filas = await ProduccionAsync(businessId, from, to, userId);
            if (esquema == null) return (await LiquidarInternoAsync(businessId, from, to, filas, null, userId)).FirstOrDefault();
            var desde = (desdeVersion ?? CalculoPago.DesdeSiempre).Date;
            var previas = (await VigenciasAsync(businessId, userId)).GetValueOrDefault(userId) ?? new();
            var vig = previas.Where(x => x.Desde.Date < desde).Append(new CalculoPago.Vigencia(desde, esquema)).ToList();
            return (await LiquidarInternoAsync(businessId, from, to, filas, null, userId, vig, (ingreso, retiro))).FirstOrDefault();
        }

        // Totales y desgloses de un rango (recaudo, producción, gastos, costo del equipo y utilidad)
        private async Task<(TotalesCierreDto Totales, DesgloseCierreDto Desglose, List<LiquidacionDto> Equipo, int Abiertos)> PeriodoAsync(
            Guid businessId, DateTime from, DateTime to, IReadOnlyList<AjusteDto>? ajustes, Guid? incluirDeCierre = null)
        {
            from = from.Date; to = to.Date;
            var hasta = to.AddDays(1);
            var filas = await ProduccionAsync(businessId, from, to);
            var equipo = await LiquidarInternoAsync(businessId, from, to, filas, ajustes, incluirDeCierre: incluirDeCierre);

            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.PaidOn >= from && p.PaidOn <= to)
                .Select(p => new { p.Method, p.Amount, p.Tip, Servicio = p.Appointment.DateTimeStart, Regularizado = p.RegularizationNote != null,
                    SinCaja = p.WithoutCash && p.CashSessionId == null })
                .ToListAsync();

            var gastos = await _context.Expenses.AsNoTracking()
                .Where(e => e.BusinessId == businessId && e.VoidedAt == null && e.Date >= from && e.Date <= to)
                .Select(e => new { e.CategoryId, e.Category.Name, e.Category.Icon, e.Amount })
                .ToListAsync();

            var abiertos = await _context.Appointments.AsNoTracking().CountAsync(a => a.BusinessId == businessId
                && a.DateTimeStart >= from && a.DateTimeStart < hasta
                && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed
                    || a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.PendingOutOfHours));

            // T10: ajustes de periodos anteriores hechos en este rango (el original no cambia; la diferencia se explica aquí)
            var docsAjuste = await _context.FinancialAdjustments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.VoidedAt == null && a.Date >= from && a.Date <= to)
                .Select(a => new { a.Kind, a.Amount }).ToListAsync();
            var ajIngreso = docsAjuste.Where(a => a.Kind == AdjustmentKinds.Income).Sum(a => a.Amount);
            var ajGasto = docsAjuste.Where(a => a.Kind == AdjustmentKinds.Expense).Sum(a => a.Amount);

            // P5: tarjetas de regalo vendidas (las promocionales no son saldo: no entran)
            var regalos = await _context.GiftCardMovements.AsNoTracking()
                .Where(m => m.BusinessId == businessId && m.GiftCard.Origin == GiftCardOrigins.Sold && m.OccurredOn <= to)
                .Select(m => new { m.Kind, m.Amount, m.Money, m.OccurredOn, m.Decision }).ToListAsync();
            var enRango = regalos.Where(m => m.OccurredOn >= from).ToList();
            var ventaSaldo = enRango.Where(m => m.Kind == GiftMovementKinds.Sale).Sum(m => m.Money)
                             - enRango.Where(m => m.Kind == GiftMovementKinds.SaleVoid).Sum(m => m.Money);
            var devolSaldo = enRango.Where(m => m.Kind == GiftMovementKinds.Refund).Sum(m => m.Money);
            var vencidoIngreso = -enRango.Where(m => m.Kind == GiftMovementKinds.ExpireDecision && m.Decision == GiftDecisions.Breakage).Sum(m => m.Amount);
            var saldoClientes = regalos.Sum(m => m.Amount);
            var usoSaldo = cobros.Where(c => c.Method == GiftCardTerms.MetodoSaldo).Sum(c => c.Amount);

            var recaudo = cobros.Sum(c => c.Amount);
            var gastosTotal = gastos.Sum(g => g.Amount);
            var costo = equipo.Sum(e => e.Cost);
            // T12: los cobros al trabajador (compras, daños) entran al resultado como recuperación
            var recuperaciones = equipo.Sum(e => e.Recoveries);
            // P5: el saldo vencido que el dueño decidió reconocer es ingreso (StoredValueBreakage)
            var utilidad = recaudo + vencidoIngreso + ajIngreso - gastosTotal - ajGasto - costo + recuperaciones;
            var produccion = filas.Sum(f => f.Total);

            var totales = new TotalesCierreDto
            {
                Collected = recaudo,
                Production = produccion,
                Tips = cobros.Sum(c => c.Tip),
                Expenses = gastosTotal,
                Payroll = costo,
                NetPay = equipo.Sum(e => e.Total),
                Profit = utilidad,
                Margin = recaudo > 0 ? Math.Round(utilidad * 100 / recaudo, 1) : 0,
                Appointments = filas.Count,
                // Por cobrar (REGLAS §3): saldo de los servicios, sin cortesías (precio 0) ni "no pagó" (pérdida, aparte)
                UnpaidAppointments = filas.Count(f => f.Total - f.Pagado > 0 && f.EstadoCobro != ChargeStatuses.Unpaid),
                UnpaidAmount = filas.Where(f => f.EstadoCobro != ChargeStatuses.Unpaid).Sum(f => Math.Max(0, f.Total - f.Pagado)),
                WrittenOff = filas.Where(f => f.EstadoCobro == ChargeStatuses.Unpaid).Sum(f => Math.Max(0, f.Total - f.Pagado)),
                Courtesies = filas.Count(f => f.EstadoCobro == ChargeStatuses.Courtesy),
                // T7 (P-44): lo cobrado en el rango de servicios de antes del rango, y las regularizaciones (pagos de otro día registrados tarde)
                CollectedPriorPeriods = cobros.Where(c => c.Servicio < from).Sum(c => c.Amount),
                Regularized = cobros.Where(c => c.Regularizado).Sum(c => c.Amount),
                // T8: cobros sin caja (contingencia) que aún no pasan a una caja
                WithoutCashCount = cobros.Count(c => c.SinCaja),
                WithoutCashAmount = cobros.Where(c => c.SinCaja).Sum(c => c.Amount + c.Tip),
                Recoveries = recuperaciones,
                // P4: parte del costo del equipo que sale de descuentos que asumió el negocio (promociones)
                AbsorbedCommission = equipo.Sum(e => e.AbsorbedCommission),
                AbsorbedDiscounts = equipo.Sum(e => e.AbsorbedDiscounts),
                AdjustmentsIncome = ajIngreso,
                AdjustmentsExpense = ajGasto,
                Adjustments = docsAjuste.Count,
                StoredValueSold = ventaSaldo,
                StoredValueRedeemed = usoSaldo,
                StoredValueRefunded = devolSaldo,
                StoredValueBreakage = vencidoIngreso,
                CustomerBalanceAtEnd = saldoClientes
            };

            var desglose = new DesgloseCierreDto
            {
                ByService = filas.GroupBy(f => new { f.ServiceId, f.Servicio })
                    .Select(g => new ConceptoMontoDto { Key = g.Key.ServiceId.ToString(), Name = g.Key.Servicio, Count = g.Count(), Amount = g.Sum(x => x.Precio) })
                    .Concat(filas.Any(f => f.Adicionales.Count > 0)
                        ? new[] { new ConceptoMontoDto { Key = "adicionales", Name = "Adicionales", Count = filas.Sum(f => f.Adicionales.Sum(x => x.Cantidad)), Amount = filas.Sum(f => f.TotalAdicionales) } }
                        : Array.Empty<ConceptoMontoDto>())
                    .OrderByDescending(x => x.Amount).ThenByDescending(x => x.Count).ToList(),
                ByCategory = gastos.GroupBy(g => new { g.CategoryId, g.Name, g.Icon })
                    .Select(g => new ConceptoMontoDto { Key = g.Key.CategoryId.ToString(), Name = g.Key.Name, Icon = g.Key.Icon, Count = g.Count(), Amount = g.Sum(x => x.Amount) })
                    .OrderByDescending(x => x.Amount).ToList(),
                ByMethod = cobros.GroupBy(c => c.Method)
                    .Select(g => new ConceptoMontoDto { Key = g.Key, Name = g.Key, Count = g.Count(), Amount = g.Sum(x => x.Amount) })
                    .OrderByDescending(x => x.Amount).ToList()
            };
            Participacion(desglose.ByService);
            Participacion(desglose.ByCategory);
            Participacion(desglose.ByMethod);
            return (totales, desglose, equipo, abiertos);
        }

        private static void Participacion(List<ConceptoMontoDto> lista)
        {
            var total = lista.Sum(x => x.Amount);
            foreach (var x in lista) x.Share = total > 0 ? Math.Round(x.Amount * 100 / total, 1) : 0;
        }

        // ──────────────────────────────────────────── Resumen

        public async Task<ResumenContableDto> ResumenAsync(Guid businessId, DateTime from, DateTime to)
        {
            from = from.Date; to = to.Date;
            if (to < from) (from, to) = (to, from);
            if ((to - from).TotalDays > MaxDias) from = to.AddDays(-MaxDias);

            var (tot, desglose, equipo, abiertos) = await PeriodoAsync(businessId, from, to, null);

            // Si un cierre vigente cubre exactamente el rango, el costo del equipo es el del cierre (con sus ajustes)
            var cierre = await _context.PayClosures.AsNoTracking()
                .FirstOrDefaultAsync(c => c.BusinessId == businessId && c.VoidedAt == null && c.ReplacedByClosureId == null && c.From == from && c.To == to);
            if (cierre != null)
            {
                tot.Payroll = cierre.Payroll;
                // T15: la misma fórmula del periodo (con ajustes y recuperaciones); antes los omitía y el resumen no cuadraba
                tot.Profit = tot.Collected + tot.StoredValueBreakage + tot.AdjustmentsIncome - tot.Expenses - tot.AdjustmentsExpense - tot.Payroll + tot.Recoveries;
                tot.Margin = tot.Collected > 0 ? Math.Round(tot.Profit * 100 / tot.Collected, 1) : 0;
            }

            var dias = (to - from).Days + 1;
            var (prev, _, _, _) = await PeriodoAsync(businessId, from.AddDays(-dias), from.AddDays(-1), null);

            var codigos = await _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.VoidedAt == null && c.ReplacedByClosureId == null && c.From <= to && c.To >= from)
                .OrderBy(c => c.From).Select(c => c.Number).ToListAsync();

            var totalProd = equipo.Sum(e => e.Production);
            return new ResumenContableDto
            {
                From = from,
                To = to,
                Totals = tot,
                Previous = prev,
                PayrollFromClosures = cierre != null,
                Breakdown = desglose,
                ByWorker = equipo.Where(e => e.Services > 0 || e.Cost > 0)
                    .Select(e => new PersonaContableDto
                    {
                        UserId = e.UserId, Name = e.Name, PhotoUrl = e.PhotoUrl, Active = e.Active, Services = e.Services, Production = e.Production, Cost = e.Cost,
                        Share = totalProd > 0 ? Math.Round(e.Production * 100 / totalProd, 1) : 0
                    })
                    .OrderByDescending(e => e.Production).ToList(),
                ByMonth = await MesesAsync(businessId, to),
                OpenAppointments = abiertos,
                ClosuresInRange = codigos.Select(n => $"CIE-{n:0000}").ToList(),
                CommissionBasis = Basis(equipo),
                Reopened = await ReabiertosAsync(businessId, from, to, null)
            };
        }

        // T15: la base de la comisión que declara el reporte (si cada quien liquida con una distinta, "Mixed")
        private static string Basis(List<LiquidacionDto> equipo)
        {
            var bases = equipo.Where(e => e.Services > 0 || e.Cost > 0).Select(e => e.CommissionBase).Where(b => b != null).Distinct().ToList();
            return bases.Count == 0 ? CommissionBases.Collected : bases.Count == 1 ? bases[0]! : "Mixed";
        }

        // T15 (REGLAS §7): cierres anulados (no reemplazados) que cubrían parte del rango: el periodo estuvo cerrado y se reabrió
        private async Task<List<CierreReabiertoDto>> ReabiertosAsync(Guid businessId, DateTime from, DateTime to, Guid? excepto)
        {
            var filas = await _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.VoidedAt != null && c.ReplacedByClosureId == null && c.ClosureId != excepto
                            && c.From <= to && c.To >= from)
                .OrderByDescending(c => c.VoidedAt)
                .Select(c => new { c.Number, c.From, c.To, c.VoidedAt, c.VoidReason }).ToListAsync();
            return filas.Select(c => new CierreReabiertoDto
            {
                Code = $"CIE-{c.Number:0000}", From = c.From, To = c.To, VoidedAt = c.VoidedAt!.Value, VoidReason = c.VoidReason
            }).ToList();
        }

        // Últimos 12 meses hasta el mes de "to"
        private async Task<List<MesContableDto>> MesesAsync(Guid businessId, DateTime to)
        {
            var inicio = new DateTime(to.Year, to.Month, 1).AddMonths(-11);
            var fin = new DateTime(to.Year, to.Month, 1).AddMonths(1);

            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.PaidOn >= inicio && p.PaidOn < fin)
                .Select(p => new { p.PaidOn, p.Amount }).ToListAsync();
            var gastos = await _context.Expenses.AsNoTracking()
                .Where(e => e.BusinessId == businessId && e.VoidedAt == null && e.Date >= inicio && e.Date < fin)
                .Select(e => new { e.Date, e.Amount }).ToListAsync();
            var prod = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.Status == AppointmentStatus.Completed && a.DateTimeStart >= inicio && a.DateTimeStart < fin)
                .Select(a => new { a.DateTimeStart, Precio = (a.Price ?? 0)
                    + (a.Extras.Where(x => x.VoidedAt == null).Sum(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0) }).ToListAsync();

            var meses = new List<MesContableDto>();
            for (var m = inicio; m < fin; m = m.AddMonths(1))
            {
                var sig = m.AddMonths(1);
                meses.Add(new MesContableDto
                {
                    Month = m.ToString("yyyy-MM"),
                    Collected = cobros.Where(c => c.PaidOn >= m && c.PaidOn < sig).Sum(c => c.Amount),
                    Expenses = gastos.Where(g => g.Date >= m && g.Date < sig).Sum(g => g.Amount),
                    Production = prod.Where(p => p.DateTimeStart >= m && p.DateTimeStart < sig).Sum(p => p.Precio)
                });
            }
            return meses;
        }

        // ──────────────────────────────────────────── Cierres

        private async Task<string?> ValidarPedidoAsync(Guid businessId, CierrePedidoDto p, bool estricto)
        {
            var from = p.From.Date; var to = p.To.Date;
            // T12 (P-49): los descuentos de una persona no pasan el tope por liquidación del negocio
            var topeDesc = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.DeductionCap).FirstAsync();
            if (topeDesc is decimal td)
                foreach (var g in p.Adjustments.Where(a => a.Type == "Descuento").GroupBy(a => a.UserId))
                    if (g.Sum(a => a.Amount) > td)
                        return $"Los descuentos de una persona ({CalculoPago.Pesos(g.Sum(a => a.Amount))}) pasan el tope por liquidación ({CalculoPago.Pesos(td)}).";
            if (to < from) return "La fecha final debe ser igual o posterior a la inicial.";
            if ((to - from).TotalDays >= MaxDias) return "Un cierre puede cubrir hasta un año.";
            if (estricto && to > FechaColombia.Hoy) return "Solo se cierran días que ya pasaron o el día de hoy.";
            var minimo = await PrimerTurnoAsync(businessId);
            if (minimo != null && to < minimo.Value)
                return $"La empresa no tiene turnos antes del {minimo:dd/MM/yyyy}: no hay nada que cerrar en ese periodo.";
            foreach (var a in p.Adjustments)
            {
                if (a.Type is not ("Bono" or "Descuento")) return "Tipo de ajuste no válido.";
                if (a.Amount <= 0) return "Cada ajuste debe ser mayor a cero.";
                if (string.IsNullOrWhiteSpace(a.Reason) || a.Reason.Trim().Length < 3) return "Cada ajuste necesita su motivo.";
            }
            return null;
        }

        private async Task<PayClosure?> TraslapeAsync(Guid businessId, DateTime from, DateTime to, Guid? excepto = null) =>
            await _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.VoidedAt == null && c.ReplacedByClosureId == null
                            && c.ClosureId != excepto && c.From <= to.Date && c.To >= from.Date)
                .OrderBy(c => c.From).FirstOrDefaultAsync();

        // Primer turno de la empresa: antes de eso no hay nada que liquidar (F5)
        private async Task<DateTime?> PrimerTurnoAsync(Guid businessId) =>
            (await _context.Appointments.Where(a => a.BusinessId == businessId).MinAsync(a => (DateTime?)a.DateTimeStart))?.Date;

        // Desde cuándo la empresa registra su contabilidad (primer cobro, gasto o caja). Un cierre que termina antes es
        // "histórico": se reconstruye con los turnos y la versión inicial del esquema, sin cobros registrados (F5)
        private async Task<DateTime?> InicioContableAsync(Guid businessId)
        {
            var fechas = new[]
            {
                await _context.AppointmentPayments.Where(p => p.BusinessId == businessId).MinAsync(p => (DateTime?)p.PaidOn),
                await _context.Expenses.Where(e => e.BusinessId == businessId).MinAsync(e => (DateTime?)e.Date),
                await _context.CashDays.Where(x => x.BusinessId == businessId).MinAsync(x => (DateTime?)x.Date),
                await _context.CashSessions.Where(x => x.BusinessId == businessId).MinAsync(x => (DateTime?)x.BusinessDate)
            }.Where(f => f != null).Select(f => f!.Value.Date).ToList();
            return fechas.Count == 0 ? null : fechas.Min();
        }

        // Ajustes posteriores que entran en un cierre que empieza en "from": los pendientes de cierres que terminaron antes
        // (y, al rectificar, los que ya estaban aplicados en el cierre que se reemplaza)
        private record AjustePendiente(Guid Id, AjusteDto Ajuste);

        private async Task<List<AjustePendiente>> AjustesPendientesAsync(Guid businessId, DateTime desde, Guid? incluirDeCierre)
        {
            var filas = await (from a in _context.PayClosureAdjustments.AsNoTracking()
                               join o in _context.PayClosures on a.OriginClosureId equals o.ClosureId
                               where a.BusinessId == businessId && a.VoidedAt == null && o.To < desde
                                     && (a.AppliedInClosureId == null || a.AppliedInClosureId == incluirDeCierre)
                               orderby a.CreatedAt
                               select new { a.AdjustmentId, a.UserId, a.Type, a.Amount, a.Reason, o.Number, a.Kind, a.Group, a.WorkerConsent, a.ConsentNote })
                .ToListAsync();
            return filas.Select(x => new AjustePendiente(x.AdjustmentId, new AjusteDto
            {
                UserId = x.UserId, Type = x.Type, Amount = x.Amount, Reason = Cortar($"Ajuste posterior de CIE-{x.Number:0000}: {x.Reason}", 300),
                Kind = x.Kind, Group = x.Group, WorkerConsent = x.WorkerConsent, ConsentNote = x.ConsentNote
            })).ToList();
        }

        public Task<ServiceResult<CierreVistaDto>> VistaPreviaAsync(Guid businessId, CierrePedidoDto pedido) =>
            VistaPreviaInternaAsync(businessId, pedido, null);

        // Cierre como cuadre (REGLAS §6.7, 2026-11-21): lo que hay en la caja fuerte al final del día `hasta` (traslados por el
        // día de su caja − salidas por su fecha) y quién la tiene a cargo. El cierre exige que quede en cero.
        private async Task<(decimal Saldo, string? Responsable)> CajaFuerteAlAsync(Guid businessId, DateTime hasta)
        {
            var traslados = await _context.CashMovements.AsNoTracking()
                .Where(m => m.BusinessId == businessId && m.Place == CashPlaces.Safe && m.VoidedAt == null)
                .Join(_context.CashSessions, m => m.CashSessionId, x => x.CashSessionId, (m, x) => new { m.Type, m.Amount, x.BusinessDate })
                .Where(r => r.BusinessDate <= hasta)
                .SumAsync(r => r.Type == CashMovementTypes.Out ? r.Amount : -r.Amount);
            var salidas = await _context.SafeDeposits.AsNoTracking()
                .Where(d => d.BusinessId == businessId && d.VoidedAt == null && d.Date <= hasta).SumAsync(d => (decimal?)d.Amount) ?? 0;
            var responsable = await _context.SafeCustodyHandovers.AsNoTracking()
                .Where(h => h.BusinessId == businessId && h.Status == SafeCustodyStatus.Accepted).OrderByDescending(h => h.DecidedAt)
                .Join(_context.Users, h => h.ToUserId, u => u.UserId, (h, u) => u.Name).FirstOrDefaultAsync();
            return (traslados - salidas, responsable);
        }

        private static string AvisoCajaFuerte(decimal saldo, string? responsable, DateTime to) =>
            $"En la caja fuerte quedan {CalculoPago.Pesos(saldo)}{(responsable == null ? "" : $" (a cargo de {responsable})")}. " +
            "Entrégalos, consígnalos o retíralos antes de cerrar: el cierre es el cuadre y la caja fuerte queda en cero." +
            (to < FechaColombia.Hoy ? " La entrega queda con fecha de hoy: incluye hoy en el cierre." : "");

        private async Task<ServiceResult<CierreVistaDto>> VistaPreviaInternaAsync(Guid businessId, CierrePedidoDto pedido, Guid? reemplaza)
        {
            var error = await ValidarPedidoAsync(businessId, pedido, false);
            if (error != null) return ServiceResult<CierreVistaDto>.BadRequest(error);

            var from = pedido.From.Date; var to = pedido.To.Date;
            var posteriores = await AjustesPendientesAsync(businessId, from, reemplaza);
            var ajustes = pedido.Adjustments.Concat(posteriores.Select(p => p.Ajuste)).ToList();
            var (tot, desglose, equipo, abiertos) = await PeriodoAsync(businessId, from, to, ajustes, reemplaza);
            var traslape = await TraslapeAsync(businessId, from, to, reemplaza);
            var inicio = await InicioContableAsync(businessId);
            var historico = inicio == null || to < inicio.Value;
            var siguiente = (await _context.PayClosures.Where(c => c.BusinessId == businessId).MaxAsync(c => (int?)c.Number) ?? 0) + 1;

            var avisos = new List<string>();
            if (historico)
                avisos.Add(inicio == null
                    ? "Cierre reconstruido: la empresa aún no registra cobros ni gastos. Se liquida con los turnos finalizados y la versión inicial del esquema de pago; los servicios cobrados saldrán en cero."
                    : $"Cierre reconstruido: antes del {inicio:dd/MM/yyyy} no se registraban cobros ni gastos. Se liquida con los turnos finalizados y la versión del esquema de cada fecha; no se avisará al equipo.");
            if (posteriores.Count > 0)
                avisos.Add($"Incluye {posteriores.Count} ajuste(s) posterior(es) de cierres anteriores.");
            if (traslape != null)
                avisos.Add($"Se cruza con el cierre {traslape.Code} ({traslape.From:dd/MM/yyyy} a {traslape.To:dd/MM/yyyy}). Elige otro rango o anula ese cierre.");
            if (to > FechaColombia.Hoy)
                avisos.Add("El rango incluye días que aún no pasan: solo se puede cerrar hasta hoy.");
            else if (to == FechaColombia.Hoy)
                avisos.Add(AvisoIncluyeHoy);
            if (abiertos > 0)
                avisos.Add($"{abiertos} turno(s) del periodo siguen sin finalizar (pendientes, confirmados o en atención). Al cerrar ya no podrán finalizarse ni cobrarse.");
            if (tot.UnpaidAppointments > 0)
                avisos.Add($"{tot.UnpaidAppointments} servicio(s) atendidos quedan por cobrar ({CalculoPago.Pesos(tot.UnpaidAmount)}): no entran en lo cobrado del periodo y se cobran el día que el cliente pague. " +
                    "Su comisión sigue la base del negocio: sobre lo cobrado, se paga cuando el cliente pague; sobre lo atendido, en este cierre.");
            var cajaAbierta = await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Open && s.BusinessDate <= to)
                .Select(s => new { s.CashSessionId, s.Number }).FirstOrDefaultAsync();
            if (cajaAbierta != null)
                avisos.Add($"La caja CAJ-{cajaAbierta.Number:0000} sigue abierta: ciérrala para que su efectivo quede contado antes del cierre.");
            // Cierre como cuadre: la caja fuerte debe quedar en cero al final del periodo
            var (fuerte, responsable) = await CajaFuerteAlAsync(businessId, to);
            if (fuerte > 0) avisos.Add(AvisoCajaFuerte(fuerte, responsable, to));
            var ultimaCerrada = await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Closed && s.BusinessDate <= to)
                .OrderByDescending(s => s.Number).Select(s => s.RetainedForNext).FirstOrDefaultAsync();
            foreach (var e in equipo.Where(e => !e.Configured && e.Services > 0))
                avisos.Add($"{e.Name} no tiene esquema de pago: aparece con su producción, pero sin pago calculado.");

            return ServiceResult<CierreVistaDto>.Ok(new CierreVistaDto
            {
                From = from,
                To = to,
                Factor = CalculoPago.Factor(from, to),
                Overlap = traslape?.Code,
                OpenAppointments = abiertos,
                Warnings = avisos,
                Totals = tot,
                Breakdown = desglose,
                Workers = equipo,
                NextCode = $"CIE-{siguiente:0000}",
                Historical = historico,
                MinDate = await PrimerTurnoAsync(businessId),
                LaterAdjustments = posteriores.Count,
                Cash = new CuadreEfectivoDto
                {
                    OpenSessionId = cajaAbierta?.CashSessionId, OpenSessionCode = cajaAbierta == null ? null : $"CAJ-{cajaAbierta.Number:0000}",
                    SafeBalance = fuerte, SafeCustodian = responsable, CashRetained = cajaAbierta == null ? ultimaCerrada ?? 0 : 0
                }
            });
        }

        // El panel reconoce este aviso por su inicio ("Incluye hoy") para pedir la confirmación
        internal const string AvisoIncluyeHoy = "Incluye hoy: mientras el cierre esté vigente, hoy no se podrán reservar (ni en la web ni en el panel), mover, finalizar ni cobrar turnos. " +
            "Lo ideal es cerrar hasta ayer, o hacerlo hoy cuando termine la jornada.";

        public async Task<ServiceResult<CierreDetalleDto>> CrearAsync(Guid businessId, Guid byUserId, CierrePedidoDto pedido)
        {
            var error = await ValidarPedidoAsync(businessId, pedido, true);
            if (error != null) return ServiceResult<CierreDetalleDto>.BadRequest(error);
            var from = pedido.From.Date; var to = pedido.To.Date;

            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): el cierre toma el mismo candado de empresa que cada cobro, gasto,
            // anticipo, pago, adicional y operación de caja. Lo que esté en curso termina antes y queda en el cierre; lo que
            // llegue después ve el periodo cerrado y se rechaza. Un cierre a la vez (número consecutivo y traslapes).
            await using var b = await _bloqueo.EntrarAsync(businessId);

            var traslape = await TraslapeAsync(businessId, from, to);
            if (traslape != null)
                return ServiceResult<CierreDetalleDto>.Conflict($"Ese rango se cruza con el cierre {traslape.Code} ({traslape.From:dd/MM/yyyy} a {traslape.To:dd/MM/yyyy}).");

            // Una caja abierta del rango seguiría recibiendo movimientos con fecha dentro del periodo cerrado (REGLAS §6, §10.1)
            var caja = await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.Status == CashSessionStatus.Open && s.BusinessDate <= to)
                .Select(s => new { s.Number, s.BusinessDate }).FirstOrDefaultAsync();
            if (caja != null)
                return ServiceResult<CierreDetalleDto>.Conflict(
                    $"La caja CAJ-{caja.Number:0000} (del {caja.BusinessDate:dd/MM/yyyy}) sigue abierta. Ciérrala antes de cerrar el periodo: lo que entre a esa caja quedaría fuera del cierre.");

            // Cierre como cuadre (REGLAS §6.7): no se cierra con dinero en la caja fuerte al final del periodo
            var (enFuerte, aCargo) = await CajaFuerteAlAsync(businessId, to);
            if (enFuerte > 0) return ServiceResult<CierreDetalleDto>.Conflict(AvisoCajaFuerte(enFuerte, aCargo, to));

            // T8 (P-53): el cierre advierte si quedan cobros sin caja por regularizar en el rango; para cerrar igual, se confirma
            var sinCaja = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.WithoutCash && p.CashSessionId == null && p.VoidedAt == null && p.PaidOn >= from && p.PaidOn <= to)
                .Select(p => p.Amount + p.Tip).ToListAsync();
            if (sinCaja.Count > 0 && !pedido.ConfirmWithoutCash)
                return ServiceResult<CierreDetalleDto>.Conflict(
                    $"Cobros sin caja: hay {sinCaja.Count} cobro{(sinCaja.Count == 1 ? "" : "s")} del periodo ({CalculoPago.Pesos(sinCaja.Sum())}) hecho{(sinCaja.Count == 1 ? "" : "s")} en modo contingencia que no ha{(sinCaja.Count == 1 ? "" : "n")} pasado a una caja. Regularízalos o confirma el cierre.");

            // Un cierre congela su rango: si incluye hoy, el resto del día no se reserva, mueve ni cobra. Se confirma.
            if (to == FechaColombia.Hoy && !pedido.ConfirmIncludesToday)
                return ServiceResult<CierreDetalleDto>.Conflict(AvisoIncluyeHoy);

            // T12 (REGLAS §8.3): la liquidación nunca baja de cero; los descuentos que la dejarían negativa se rechazan
            var vista = await VistaPreviaInternaAsync(businessId, pedido, null);
            if (vista.Data?.Workers.FirstOrDefault(w => w.Total < 0) is { } negativa)
                return ServiceResult<CierreDetalleDto>.BadRequest($"Los descuentos de {negativa.Name} dejan su liquidación en {CalculoPago.Pesos(negativa.Total)}: nunca baja de cero. Reduce los descuentos o pásalos a la siguiente.");

            var cierre = await CrearInternoAsync(businessId, byUserId, pedido, null);
            _audit.Registrar(businessId, byUserId, AuditEntities.Closure, cierre.ClosureId, AuditActions.Create, cierre.Payroll, null, Foto(cierre),
                pedido.Adjustments.Count > 0 ? $"{pedido.Adjustments.Count} ajuste(s) en la revisión" : null);
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            _logger.LogInformation("Cierre {Code} de la empresa {Business} ({From:d}–{To:d}) por {By}.", cierre.Code, businessId, from, to, byUserId);
            return ServiceResult<CierreDetalleDto>.Ok((await DetalleAsync(businessId, cierre.ClosureId))!);
        }

        // Arma y agrega el cierre (con la transacción y el candado ya tomados). "reemplaza": el cierre que se rectifica
        // (sus anticipos y ajustes posteriores aplicados pasan al nuevo).
        private async Task<PayClosure> CrearInternoAsync(Guid businessId, Guid byUserId, CierrePedidoDto pedido, PayClosure? reemplaza)
        {
            var from = pedido.From.Date; var to = pedido.To.Date;
            var posteriores = await AjustesPendientesAsync(businessId, from, reemplaza?.ClosureId);
            var ajustes = pedido.Adjustments.Concat(posteriores.Select(p => p.Ajuste)).ToList();
            var (tot, desglose, equipo, _) = await PeriodoAsync(businessId, from, to, ajustes, reemplaza?.ClosureId);
            var numero = (await _context.PayClosures.Where(c => c.BusinessId == businessId).MaxAsync(c => (int?)c.Number) ?? 0) + 1;
            var inicio = await InicioContableAsync(businessId);
            var historico = inicio == null || to < inicio.Value;

            var cierre = new PayClosure
            {
                ClosureId = Guid.NewGuid(),
                BusinessId = businessId,
                Number = numero,
                From = from,
                To = to,
                Name = string.IsNullOrWhiteSpace(pedido.Name) ? null : pedido.Name.Trim(),
                Note = string.IsNullOrWhiteSpace(pedido.Note) ? null : pedido.Note.Trim(),
                Collected = tot.Collected,
                Production = tot.Production,
                Tips = tot.Tips,
                Expenses = tot.Expenses,
                Payroll = tot.Payroll,
                Profit = tot.Profit,
                Appointments = tot.Appointments,
                UnpaidAppointments = tot.UnpaidAppointments,
                SummaryJson = JsonSerializer.Serialize(new Resumen(tot, desglose,
                    await new FlujoDineroService(_context, this).CalcularAsync(businessId, from, to, tot)), CalculoPago.Json),
                CreatedByUserId = byUserId,
                CreatedAt = DateTime.UtcNow,
                IsHistorical = historico,
                ReplacesClosureId = reemplaza?.ClosureId
            };
            _context.PayClosures.Add(cierre);

            // T14: la copia del cierre guarda el documento y la cuenta completos (columnas cifradas), no la máscara
            var ids = equipo.Select(e => e.UserId).ToList();
            var datos = await _context.WorkerPayProfiles.AsNoTracking().Where(p => p.BusinessId == businessId && ids.Contains(p.UserId))
                .Select(p => new { p.UserId, p.DocumentNumber, p.PaymentAccount }).ToDictionaryAsync(p => p.UserId);
            var seq = 0;
            foreach (var e in equipo)
            {
                var w = new PayClosureWorker
                {
                    ClosureWorkerId = Guid.NewGuid(),
                    ClosureId = cierre.ClosureId,
                    BusinessId = businessId,
                    UserId = e.UserId,
                    Seq = ++seq,
                    WorkerName = e.Name,
                    DocumentNumber = datos.GetValueOrDefault(e.UserId)?.DocumentNumber,
                    PaymentAccount = datos.GetValueOrDefault(e.UserId)?.PaymentAccount,
                    Scheme = e.Scheme,
                    Services = e.Services,
                    Production = e.Production,
                    Base = e.Base,
                    Variable = e.Variable,
                    Tips = e.Tips,
                    Bonuses = e.Bonuses,
                    Deductions = e.Deductions,
                    Advances = e.Advances,
                    Total = e.Total,
                    DetailJson = JsonSerializer.Serialize(SinLineas(e), CalculoPago.Json)
                };
                foreach (var l in e.Lines)
                    w.Lines.Add(new PayClosureLine
                    {
                        LineId = Guid.NewGuid(), ClosureWorkerId = w.ClosureWorkerId, AppointmentId = l.AppointmentId, Date = l.Date,
                        ClientName = Cortar(l.ClientName, 150), ServiceName = Cortar(l.ServiceName, 150), Price = l.Price,
                        Commission = l.Commission, RateText = Cortar(l.RateText, 40), Tip = l.Tip,
                        Base = l.Base, PaymentId = l.PaymentId, ListPrice = l.ListPrice
                    });
                _context.PayClosureWorkers.Add(w);

                // T12: lo descontado de cada anticipo en este cierre queda en la tabla de aplicaciones; el que se descuenta completo
                // queda marcado en este cierre. Lo que no alcanzó sigue pendiente para la siguiente liquidación.
                foreach (var a in e.AdvancesList.Where(a => a.AppliedHere > 0))
                {
                    _context.WorkerAdvanceApplications.Add(new WorkerAdvanceApplication
                    {
                        ApplicationId = Guid.NewGuid(), BusinessId = businessId, AdvanceId = a.AdvanceId, ClosureId = cierre.ClosureId,
                        UserId = e.UserId, Amount = a.AppliedHere, CreatedAt = DateTime.UtcNow
                    });
                    if (a.AppliedHere >= a.Pending)
                        await _context.WorkerAdvances.Where(x => x.AdvanceId == a.AdvanceId)
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosureId, cierre.ClosureId));
                }

                // Rectificativo: avisa que el comprobante cambió. Histórico: no llena la campanita (decisión del usuario)
                if (reemplaza != null)
                    await _notify.NotifyAsync(businessId, new[] { e.UserId }, NotificationTypes.PayslipReplaced,
                        $"Tu comprobante del cierre {reemplaza.Code} se corrigió",
                        $"Ahora es {cierre.Code}-{w.Seq:00}: {CalculoPago.Pesos(e.Total)}. Motivo: {Cortar(pedido.Note ?? "corrección del cierre", 200)}",
                        $"mis-pagos?id={w.ClosureWorkerId}", null, byUserId);
                else if (!historico)
                    await _notify.NotifyAsync(businessId, new[] { e.UserId }, NotificationTypes.PayslipReady,
                        $"Tu comprobante de pago {cierre.Code}-{w.Seq:00} está listo",
                        $"Periodo del {from:dd/MM/yyyy} al {to:dd/MM/yyyy}: {CalculoPago.Pesos(e.Total)}.",
                        $"mis-pagos?id={w.ClosureWorkerId}", null, byUserId);
            }

            // Los ajustes posteriores que entraron quedan aplicados en este cierre
            var aplicados = posteriores.Select(p => p.Id).ToList();
            if (aplicados.Count > 0)
                await _context.PayClosureAdjustments.Where(a => aplicados.Contains(a.AdjustmentId))
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.AppliedInClosureId, cierre.ClosureId));

            cierre.Workers = _context.PayClosureWorkers.Local.Where(w => w.ClosureId == cierre.ClosureId).ToList();
            return cierre;
        }

        // ──────────────────────────────────────────── Ajustes posteriores (F5)

        public async Task<ServiceResult<AjustePosteriorDto>> CrearAjusteAsync(Guid businessId, Guid closureId, Guid byUserId, AjustePosteriorCrearDto dto)
        {
            if (dto.Type is not ("Bono" or "Descuento")) return ServiceResult<AjustePosteriorDto>.BadRequest("Tipo de ajuste no válido.");
            // 🔒 Protocolo de bloqueo: un ajuste no se cruza con anular o rectificar su cierre
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var c = await _context.PayClosures.AsNoTracking().Include(x => x.Workers)
                .FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (c == null) return ServiceResult<AjustePosteriorDto>.NotFound("Cierre no encontrado.");
            if (c.VoidedAt != null || c.ReplacedByClosureId != null)
                return ServiceResult<AjustePosteriorDto>.Conflict($"El cierre {c.Code} ya no está vigente: ajusta el cierre que lo reemplazó.");
            if (!c.Workers.Any(w => w.UserId == dto.UserId))
                return ServiceResult<AjustePosteriorDto>.BadRequest("Esa persona no tiene liquidación en este cierre.");
            var a = new PayClosureAdjustment
            {
                AdjustmentId = Guid.NewGuid(), BusinessId = businessId, OriginClosureId = closureId, UserId = dto.UserId, Type = dto.Type,
                Amount = Dinero.Redondear(dto.Amount), Reason = dto.Reason.Trim(), CreatedByUserId = byUserId, CreatedAt = DateTime.UtcNow,
                Kind = dto.Type == "Descuento" ? dto.Kind : null, Group = dto.Type == "Descuento" ? DeductionKinds.GrupoDe(dto.Kind, dto.Group) : null,
                WorkerConsent = dto.WorkerConsent, ConsentNote = dto.ConsentNote?.Trim()
            };
            _context.PayClosureAdjustments.Add(a);
            _audit.Registrar(businessId, byUserId, AuditEntities.ClosureAdjustment, a.AdjustmentId, AuditActions.Create, a.Amount, null,
                new { Closure = c.Code, a.UserId, a.Type, a.Amount, a.Reason, a.Kind, a.Group, a.WorkerConsent, a.ConsentNote });
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AjustePosteriorDto>.Ok((await AjustesDeAsync(businessId, closureId)).First(x => x.AdjustmentId == a.AdjustmentId));
        }

        public async Task<ServiceResult<AjustePosteriorDto>> AnularAjusteAsync(Guid businessId, Guid adjustmentId, Guid byUserId, string motivo)
        {
            // 🔒 Protocolo de bloqueo: un cierre no toma el ajuste mientras se anula
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var a = await _context.PayClosureAdjustments.FirstOrDefaultAsync(x => x.AdjustmentId == adjustmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AjustePosteriorDto>.NotFound("Ajuste no encontrado.");
            if (a.VoidedAt != null) return ServiceResult<AjustePosteriorDto>.Conflict("Ese ajuste ya estaba anulado.");
            if (a.AppliedInClosureId != null) return ServiceResult<AjustePosteriorDto>.Conflict("Ese ajuste ya se liquidó en un cierre: ya no se anula.");
            a.VoidedAt = DateTime.UtcNow;
            a.VoidReason = motivo.Trim();
            a.VoidedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.ClosureAdjustment, a.AdjustmentId, AuditActions.Void, a.Amount,
                new { a.UserId, a.Type, a.Amount, a.Reason }, null, a.VoidReason);
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<AjustePosteriorDto>.Ok((await AjustesDeAsync(businessId, a.OriginClosureId)).First(x => x.AdjustmentId == adjustmentId));
        }

        private async Task<List<AjustePosteriorDto>> AjustesDeAsync(Guid businessId, Guid closureId)
        {
            var filas = await _context.PayClosureAdjustments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.OriginClosureId == closureId).OrderBy(a => a.CreatedAt)
                .Select(a => new
                {
                    a,
                    Nombre = _context.Users.Where(u => u.UserId == a.UserId).Select(u => u.Name).FirstOrDefault(),
                    Por = _context.Users.Where(u => u.UserId == a.CreatedByUserId).Select(u => u.Name).FirstOrDefault(),
                    Aplicado = _context.PayClosures.Where(x => x.ClosureId == a.AppliedInClosureId).Select(x => (int?)x.Number).FirstOrDefault()
                }).ToListAsync();
            return filas.Select(x => new AjustePosteriorDto
            {
                AdjustmentId = x.a.AdjustmentId, UserId = x.a.UserId, WorkerName = x.Nombre, Type = x.a.Type, Amount = x.a.Amount, Reason = x.a.Reason,
                CreatedByName = x.Por, CreatedAt = x.a.CreatedAt, AppliedIn = x.Aplicado == null ? null : $"CIE-{x.Aplicado:0000}",
                VoidedAt = x.a.VoidedAt, VoidReason = x.a.VoidReason
            }).ToList();
        }

        // ──────────────────────────────────────────── Cierre rectificativo (F5)

        public async Task<ServiceResult<CierreVistaDto>> VistaPreviaReemplazoAsync(Guid businessId, Guid closureId, List<AjusteDto> ajustes)
        {
            var c = await _context.PayClosures.AsNoTracking().FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (c == null) return ServiceResult<CierreVistaDto>.NotFound("Cierre no encontrado.");
            if (c.VoidedAt != null || c.ReplacedByClosureId != null)
                return ServiceResult<CierreVistaDto>.Conflict($"El cierre {c.Code} ya no está vigente.");
            return await VistaPreviaInternaAsync(businessId, new CierrePedidoDto { From = c.From, To = c.To, Name = c.Name, Adjustments = ajustes }, c.ClosureId);
        }

        // El original no se anula ni cambia sus cifras: queda "Reemplazado por" el nuevo, que toma su periodo, sus anticipos,
        // sus ajustes posteriores aplicados y sus pagos ya registrados (cada pago pasa a la liquidación nueva de la misma persona)
        public async Task<ServiceResult<CierreDetalleDto>> ReemplazarAsync(Guid businessId, Guid closureId, Guid byUserId, ReemplazarCierreDto dto)
        {
            await using var b = await _bloqueo.EntrarAsync(businessId);

            var original = await _context.PayClosures.Include(x => x.Workers)
                .FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (original == null) return ServiceResult<CierreDetalleDto>.NotFound("Cierre no encontrado.");
            if (original.VoidedAt != null) return ServiceResult<CierreDetalleDto>.Conflict($"El cierre {original.Code} está anulado.");
            if (original.ReplacedByClosureId != null) return ServiceResult<CierreDetalleDto>.Conflict($"El cierre {original.Code} ya fue reemplazado.");
            if (!string.Equals((dto.Confirm ?? "").Trim(), original.Code, StringComparison.OrdinalIgnoreCase))
                return ServiceResult<CierreDetalleDto>.BadRequest($"Para confirmar, escribe el número del cierre: {original.Code}.");

            var pedido = new CierrePedidoDto { From = original.From, To = original.To, Name = original.Name, Note = dto.Note ?? dto.Reason, Adjustments = dto.Adjustments };
            var error = await ValidarPedidoAsync(businessId, pedido, true);
            if (error != null) return ServiceResult<CierreDetalleDto>.BadRequest(error);
            var traslape = await TraslapeAsync(businessId, original.From, original.To, original.ClosureId);
            if (traslape != null) return ServiceResult<CierreDetalleDto>.Conflict($"El periodo se cruza con el cierre {traslape.Code}.");

            var antes = Foto(original);
            var nuevo = await CrearInternoAsync(businessId, byUserId, pedido, original);

            // Anticipos descontados en el original que quedaron fuera del nuevo (p. ej. la persona ya no sale): vuelven a pendientes
            var tomados = nuevo.Workers.SelectMany(w => JsonSerializer.Deserialize<LiquidacionDto>(w.DetailJson, CalculoPago.Json)?.AdvancesList ?? new())
                .Select(a => a.AdvanceId).ToList();
            await _context.WorkerAdvances.Where(a => a.ClosureId == original.ClosureId && !tomados.Contains(a.AdvanceId))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ClosureId, (Guid?)null));

            // Pagos ya registrados: pasan a la liquidación nueva de la misma persona
            var liqOriginal = original.Workers.ToDictionary(w => w.ClosureWorkerId, w => w.UserId);
            var pagos = await _context.WorkerPayouts.Where(p => liqOriginal.Keys.Contains(p.ClosureWorkerId) && p.VoidedAt == null).ToListAsync();
            foreach (var p in pagos)
            {
                var destino = nuevo.Workers.FirstOrDefault(w => w.UserId == liqOriginal[p.ClosureWorkerId]);
                if (destino == null)
                    return ServiceResult<CierreDetalleDto>.Conflict("Una persona con pagos registrados ya no sale en el cierre corregido. Anula primero sus pagos.");
                _audit.Registrar(businessId, byUserId, AuditEntities.Payout, p.PayoutId, AuditActions.Update, p.Amount,
                    new { p.ClosureWorkerId }, new { destino.ClosureWorkerId }, $"Pasa de {original.Code} a {nuevo.Code} (cierre rectificativo)");
                p.ClosureWorkerId = destino.ClosureWorkerId;
            }

            original.ReplacedByClosureId = nuevo.ClosureId;
            original.ReplacedAt = DateTime.UtcNow;
            original.ReplaceReason = dto.Reason.Trim();
            original.ReplacedByUserId = byUserId;
            _audit.Registrar(businessId, byUserId, AuditEntities.Closure, original.ClosureId, AuditActions.Replace, original.Payroll, antes,
                new { ReplacedBy = nuevo.Code }, original.ReplaceReason);
            _audit.Registrar(businessId, byUserId, AuditEntities.Closure, nuevo.ClosureId, AuditActions.Create, nuevo.Payroll, null, Foto(nuevo),
                $"Rectifica {original.Code}: {original.ReplaceReason}");
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            _logger.LogWarning("Cierre {Original} reemplazado por {Nuevo} en la empresa {Business} por {By}: {Motivo}", original.Code, nuevo.Code, businessId, byUserId, original.ReplaceReason);
            return ServiceResult<CierreDetalleDto>.Ok((await DetalleAsync(businessId, nuevo.ClosureId))!);
        }

        // Caja fuerte T4: el cierre guarda también "¿Dónde está el dinero?" del periodo (los cierres anteriores no lo traen)
        private record Resumen(TotalesCierreDto Totals, DesgloseCierreDto Breakdown, FlujoDineroDto? MoneyFlow = null);

        // Lo pagado (vigente) de cada liquidación
        private async Task<Dictionary<Guid, decimal>> PagadoAsync(IEnumerable<Guid> closureWorkerIds)
        {
            var ids = closureWorkerIds.ToList();
            return await _context.WorkerPayouts.Where(p => ids.Contains(p.ClosureWorkerId) && p.VoidedAt == null)
                .GroupBy(p => p.ClosureWorkerId).Select(g => new { g.Key, Total = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.Key, x => x.Total);
        }

        private async Task<List<PagoNominaDto>> PagosDeAsync(Guid businessId, IEnumerable<Guid> closureWorkerIds)
        {
            var ids = closureWorkerIds.ToList();
            return await _context.WorkerPayouts.AsNoTracking().Where(p => p.BusinessId == businessId && ids.Contains(p.ClosureWorkerId))
                .OrderBy(p => p.PaidOn).ThenBy(p => p.CreatedAt)
                .Select(p => new PagoNominaDto
                {
                    PayoutId = p.PayoutId, ClosureWorkerId = p.ClosureWorkerId, Amount = p.Amount, Method = p.Method, Reference = p.Reference,
                    PaidOn = p.PaidOn, Note = p.Note, IsRetroactive = p.IsRetroactive, CreatedAt = p.CreatedAt, VoidedAt = p.VoidedAt, VoidReason = p.VoidReason,
                    RecordedByName = _context.Users.Where(u => u.UserId == p.RecordedByUserId).Select(u => u.Name).FirstOrDefault(),
                    CashSession = _context.CashSessions.Where(s => s.CashSessionId == p.CashSessionId).Select(s => "CAJ-" + s.Number.ToString().PadLeft(4, '0')).FirstOrDefault()
                }).ToListAsync();
        }

        private static LiquidacionDto SinLineas(LiquidacionDto e)
        {
            var json = JsonSerializer.Serialize(e, CalculoPago.Json);
            var copia = JsonSerializer.Deserialize<LiquidacionDto>(json, CalculoPago.Json)!;
            copia.Lines = new();
            copia.PhotoUrl = null;
            // T14: la copia en JSON no lleva el documento ni la cuenta (van cifrados en sus columnas)
            copia.DocumentNumber = null;
            copia.PaymentAccount = null;
            return copia;
        }

        private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max];

        public async Task<List<CierreResumenDto>> ListarAsync(Guid businessId)
        {
            var lista = await _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId)
                .OrderByDescending(c => c.From).ThenByDescending(c => c.Number)
                .Select(c => new
                {
                    c,
                    Workers = c.Workers.Count,
                    Creador = _context.Users.Where(u => u.UserId == c.CreatedByUserId).Select(u => u.Name).FirstOrDefault(),
                    Anulo = _context.Users.Where(u => u.UserId == c.VoidedByUserId).Select(u => u.Name).FirstOrDefault(),
                    Liqs = c.Workers.Select(w => new { w.ClosureWorkerId, w.Total }).ToList(),
                    Reemplaza = _context.PayClosures.Where(x => x.ClosureId == c.ReplacesClosureId).Select(x => (int?)x.Number).FirstOrDefault(),
                    Reemplazo = _context.PayClosures.Where(x => x.ClosureId == c.ReplacedByClosureId).Select(x => (int?)x.Number).FirstOrDefault()
                })
                .ToListAsync();
            var pagado = await PagadoAsync(lista.SelectMany(x => x.Liqs.Select(l => l.ClosureWorkerId)));
            return lista.Select(x =>
            {
                var r = Resumir(x.c, x.Workers, x.Creador, x.Anulo);
                r.ReplacesCode = x.Reemplaza == null ? null : $"CIE-{x.Reemplaza:0000}";
                r.ReplacedByCode = x.Reemplazo == null ? null : $"CIE-{x.Reemplazo:0000}";
                r.PayrollPaid = x.Liqs.Sum(l => pagado.GetValueOrDefault(l.ClosureWorkerId));
                r.PayrollPending = x.c.VoidedAt != null || x.c.ReplacedByClosureId != null ? 0
                    : x.Liqs.Sum(l => Math.Max(0, l.Total - pagado.GetValueOrDefault(l.ClosureWorkerId)));
                return r;
            }).ToList();
        }

        private static CierreResumenDto Resumir(PayClosure c, int workers, string? creador, string? anulo) => new()
        {
            ClosureId = c.ClosureId,
            Code = c.Code,
            Name = c.Name,
            From = c.From,
            To = c.To,
            Collected = c.Collected,
            Expenses = c.Expenses,
            Payroll = c.Payroll,
            Profit = c.Profit,
            Workers = workers,
            CreatedByName = creador,
            CreatedAt = c.CreatedAt,
            VoidedAt = c.VoidedAt,
            VoidReason = c.VoidReason,
            VoidedByName = anulo,
            IsHistorical = c.IsHistorical,
            ReplacesClosureId = c.ReplacesClosureId,
            ReplacedByClosureId = c.ReplacedByClosureId,
            ReplacedAt = c.ReplacedAt,
            ReplaceReason = c.ReplaceReason
        };

        public async Task<EmpresaDocDto> EmpresaDocAsync(Guid businessId) =>
            await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)
                .Select(b => new EmpresaDocDto { Name = b.Name, LogoUrl = b.LogoUrl, TaxId = b.TaxId, Address = b.Address, Phone = b.Phone, Email = b.Email })
                .FirstAsync();

        public async Task<CierreDetalleDto?> DetalleAsync(Guid businessId, Guid closureId)
        {
            var c = await _context.PayClosures.AsNoTracking()
                .Include(x => x.Workers).ThenInclude(w => w.Lines)
                .AsSplitQuery()
                .FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (c == null) return null;

            var nombres = await _context.Users.AsNoTracking()
                .Where(u => u.UserId == c.CreatedByUserId || u.UserId == c.VoidedByUserId)
                .ToDictionaryAsync(u => u.UserId, u => u.Name);
            var fotos = await _context.Users.AsNoTracking().Where(u => u.BusinessId == businessId)
                .ToDictionaryAsync(u => u.UserId, u => u.PhotoUrl);

            var resumen = JsonSerializer.Deserialize<Resumen>(c.SummaryJson, CalculoPago.Json);
            var r = Resumir(c, c.Workers.Count,
                c.CreatedByUserId is Guid cb ? nombres.GetValueOrDefault(cb) : null,
                c.VoidedByUserId is Guid vb ? nombres.GetValueOrDefault(vb) : null);

            var detalle = new CierreDetalleDto
            {
                Note = c.Note,
                Business = await EmpresaDocAsync(businessId),
                Totals = resumen?.Totals ?? new TotalesCierreDto(),
                Breakdown = resumen?.Breakdown ?? new DesgloseCierreDto(),
                MoneyFlow = resumen?.MoneyFlow,
                WorkerList = c.Workers.OrderBy(w => w.Seq).Select(w => Liquidacion(c, w, fotos.GetValueOrDefault(w.UserId))).ToList()
            };
            var pagos = await PagosDeAsync(businessId, c.Workers.Select(w => w.ClosureWorkerId));
            foreach (var l in detalle.WorkerList) ConPagos(l, pagos, c.VoidedAt != null || c.ReplacedByClosureId != null);
            r.PayrollPaid = detalle.WorkerList.Sum(l => l.Paid);
            r.PayrollPending = detalle.WorkerList.Sum(l => l.Pending);
            var codigos = await _context.PayClosures.AsNoTracking()
                .Where(x => x.ClosureId == c.ReplacesClosureId || x.ClosureId == c.ReplacedByClosureId)
                .ToDictionaryAsync(x => x.ClosureId, x => x.Code);
            r.ReplacesCode = c.ReplacesClosureId is Guid ra ? codigos.GetValueOrDefault(ra) : null;
            r.ReplacedByCode = c.ReplacedByClosureId is Guid rb ? codigos.GetValueOrDefault(rb) : null;
            detalle.LaterAdjustments = await AjustesDeAsync(businessId, c.ClosureId);
            // T15: anulados antes de este cierre que cubrían parte de su periodo
            detalle.Reopened = (await ReabiertosAsync(businessId, c.From, c.To, c.ClosureId)).Where(x => x.VoidedAt <= c.CreatedAt).ToList();
            // Solo las que se pueden escribir (T15 agregó nombres calculados, de solo lectura)
            foreach (var p in typeof(CierreResumenDto).GetProperties().Where(p => p.CanWrite)) p.SetValue(detalle, p.GetValue(r));
            return detalle;
        }

        private static void ConPagos(LiquidacionDto l, List<PagoNominaDto> pagos, bool anulado)
        {
            l.Payouts = pagos.Where(p => p.ClosureWorkerId == l.ClosureWorkerId).ToList();
            foreach (var p in l.Payouts) p.PayslipCode = l.Code;
            l.Paid = l.Payouts.Where(p => p.VoidedAt == null).Sum(p => p.Amount);
            l.Pending = anulado ? 0 : Math.Max(0, l.Total - l.Paid);
            l.PayStatus = PayStatuses.De(l.Total, l.Paid);
        }

        private static LiquidacionDto ConPagosDe(LiquidacionDto l, List<PagoNominaDto> pagos, bool anulado)
        {
            ConPagos(l, pagos, anulado);
            return l;
        }

        private static LiquidacionDto Liquidacion(PayClosure c, PayClosureWorker w, string? foto)
        {
            var l = JsonSerializer.Deserialize<LiquidacionDto>(w.DetailJson, CalculoPago.Json) ?? new LiquidacionDto();
            l.ClosureWorkerId = w.ClosureWorkerId;
            l.Code = $"{c.Code}-{w.Seq:00}";
            l.UserId = w.UserId;
            l.Name = w.WorkerName;
            l.PhotoUrl = foto;
            // T14: enmascarados (los cierres de antes de T14 también los traían en DetailJson)
            l.DocumentNumber = DatoPersonal.Enmascarar(w.DocumentNumber ?? l.DocumentNumber);
            l.PaymentAccount = DatoPersonal.Enmascarar(w.PaymentAccount ?? l.PaymentAccount);
            l.Lines = w.Lines.OrderBy(x => x.Date).Select(x => new LineaLiquidacionDto
            {
                AppointmentId = x.AppointmentId, Date = x.Date, ClientName = x.ClientName, ServiceName = x.ServiceName,
                Price = x.Price, Commission = x.Commission, RateText = x.RateText, Tip = x.Tip,
                Base = x.Base, PaymentId = x.PaymentId, ListPrice = x.ListPrice
            }).ToList();
            return l;
        }

        public async Task<ServiceResult<CierreDetalleDto>> AnularAsync(Guid businessId, Guid closureId, Guid byUserId, AnularCierreDto dto)
        {
            // Todo o nada: anular, liberar los anticipos, la bitácora y los avisos van en una sola transacción,
            // con el mismo candado por empresa que crear un cierre
            await using var b = await _bloqueo.EntrarAsync(businessId);

            var c = await _context.PayClosures.Include(x => x.Workers)
                .FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (c == null) return ServiceResult<CierreDetalleDto>.NotFound("Cierre no encontrado.");
            if (c.VoidedAt != null) return ServiceResult<CierreDetalleDto>.Conflict("Ese cierre ya estaba anulado.");
            if (c.ReplacedByClosureId != null)
                return ServiceResult<CierreDetalleDto>.Conflict("Este cierre ya fue reemplazado por un rectificativo: si hace falta, anula ese.");
            if (!string.Equals((dto.Confirm ?? "").Trim(), c.Code, StringComparison.OrdinalIgnoreCase))
                return ServiceResult<CierreDetalleDto>.BadRequest($"Para confirmar, escribe el número del cierre: {c.Code}.");
            if (await _context.PayClosureAdjustments.AnyAsync(a => a.OriginClosureId == closureId && a.VoidedAt == null && a.AppliedInClosureId != null))
                return ServiceResult<CierreDetalleDto>.Conflict("Este cierre tiene ajustes posteriores que ya se liquidaron en otro cierre: anula primero ese cierre.");
            var liqIds = c.Workers.Select(w => w.ClosureWorkerId).ToList();
            var pagosVigentes = await _context.WorkerPayouts.CountAsync(p => liqIds.Contains(p.ClosureWorkerId) && p.VoidedAt == null);
            if (pagosVigentes > 0)
                return ServiceResult<CierreDetalleDto>.Conflict($"El cierre {c.Code} tiene {pagosVigentes} pago(s) registrado(s) al equipo. Anúlalos primero (o corrige con un ajuste).");

            c.VoidedAt = DateTime.UtcNow;
            c.VoidReason = dto.Reason.Trim();
            c.VoidedByUserId = byUserId;
            await _context.WorkerAdvances.Where(a => a.ClosureId == closureId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ClosureId, (Guid?)null));
            // Ajustes posteriores: los que se liquidaron aquí vuelven a pendientes; los que nacieron aquí (sin liquidar) se anulan
            await _context.PayClosureAdjustments.Where(a => a.AppliedInClosureId == closureId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.AppliedInClosureId, (Guid?)null));
            var motivoAjustes = $"Se anuló el cierre {c.Code}";
            await _context.PayClosureAdjustments.Where(a => a.OriginClosureId == closureId && a.VoidedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.VoidedAt, DateTime.UtcNow).SetProperty(a => a.VoidReason, motivoAjustes)
                    .SetProperty(a => a.VoidedByUserId, byUserId));
            _audit.Registrar(businessId, byUserId, AuditEntities.Closure, c.ClosureId, AuditActions.Void, c.Payroll, Foto(c), null, c.VoidReason);

            foreach (var w in c.Workers)
                await _notify.NotifyAsync(businessId, new[] { w.UserId }, NotificationTypes.PayslipVoided,
                    $"Se anuló el cierre {c.Code}", $"Tu comprobante {c.Code}-{w.Seq:00} ya no es válido. Motivo: {c.VoidReason}",
                    $"mis-pagos?id={w.ClosureWorkerId}", null, byUserId);

            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            _logger.LogWarning("Cierre {Code} de la empresa {Business} anulado por {By}: {Motivo}", c.Code, businessId, byUserId, c.VoidReason);
            return ServiceResult<CierreDetalleDto>.Ok((await DetalleAsync(businessId, closureId))!);
        }

        // ──────────────────────────────────────────── Mis pagos

        public async Task<List<ComprobanteResumenDto>> ComprobantesAsync(Guid businessId, Guid userId)
        {
            var lista = await ComprobantesBaseAsync(businessId, userId);
            var pagado = await PagadoAsync(lista.Select(x => x.ClosureWorkerId));
            foreach (var x in lista)
            {
                x.Paid = pagado.GetValueOrDefault(x.ClosureWorkerId);
                x.Pending = x.VoidedAt != null || x.ReplacedBy != null ? 0 : Math.Max(0, x.Total - x.Paid);
                x.PayStatus = PayStatuses.De(x.Total, x.Paid);
            }
            return lista;
        }

        private async Task<List<ComprobanteResumenDto>> ComprobantesBaseAsync(Guid businessId, Guid userId) =>
            (await _context.PayClosureWorkers.AsNoTracking()
                .Where(w => w.BusinessId == businessId && w.UserId == userId)
                .Select(w => new { w, w.Closure,
                    Reemplazo = _context.PayClosures.Where(x => x.ClosureId == w.Closure.ReplacedByClosureId).Select(x => (int?)x.Number).FirstOrDefault() })
                .ToListAsync())
            .OrderByDescending(x => x.Closure.From)
            .Select(x => new ComprobanteResumenDto
            {
                ClosureWorkerId = x.w.ClosureWorkerId,
                ClosureId = x.Closure.ClosureId,
                Code = $"{x.Closure.Code}-{x.w.Seq:00}",
                ClosureCode = x.Closure.Code,
                ClosureName = x.Closure.Name,
                From = x.Closure.From,
                To = x.Closure.To,
                Services = x.w.Services,
                Production = x.w.Production,
                Total = x.w.Total,
                CreatedAt = x.Closure.CreatedAt,
                VoidedAt = x.Closure.VoidedAt,
                ReplacedBy = x.Reemplazo == null ? null : $"CIE-{x.Reemplazo:0000}"
            }).ToList();

        public async Task<ComprobanteDto?> ComprobanteAsync(Guid businessId, Guid closureWorkerId, Guid? soloDeUsuario)
        {
            var w = await _context.PayClosureWorkers.AsNoTracking().Include(x => x.Lines).Include(x => x.Closure)
                .FirstOrDefaultAsync(x => x.ClosureWorkerId == closureWorkerId && x.BusinessId == businessId
                                          && (soloDeUsuario == null || x.UserId == soloDeUsuario));
            if (w == null) return null;
            var c = w.Closure;
            var nombres = await _context.Users.AsNoTracking()
                .Where(u => u.UserId == c.CreatedByUserId || u.UserId == c.VoidedByUserId || u.UserId == w.UserId)
                .ToDictionaryAsync(u => u.UserId, u => new { u.Name, u.PhotoUrl });
            return new ComprobanteDto
            {
                Business = await EmpresaDocAsync(businessId),
                Closure = Resumir(c, 0,
                    c.CreatedByUserId is Guid cb ? nombres.GetValueOrDefault(cb)?.Name : null,
                    c.VoidedByUserId is Guid vb ? nombres.GetValueOrDefault(vb)?.Name : null),
                Payslip = ConPagosDe(Liquidacion(c, w, nombres.GetValueOrDefault(w.UserId)?.PhotoUrl), await PagosDeAsync(businessId, new[] { w.ClosureWorkerId }),
                    c.VoidedAt != null || c.ReplacedByClosureId != null)
            };
        }
    }
}
