using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Liquidación del equipo, resumen contable y cierres de periodo (docs/CONTABILIDAD.md)
    public interface ICierresService
    {
        Task<ResumenContableDto> ResumenAsync(Guid businessId, DateTime from, DateTime to);
        Task<ServiceResult<CierreVistaDto>> VistaPreviaAsync(Guid businessId, CierrePedidoDto pedido);
        Task<ServiceResult<CierreDetalleDto>> CrearAsync(Guid businessId, Guid byUserId, CierrePedidoDto pedido);
        Task<List<CierreResumenDto>> ListarAsync(Guid businessId);
        Task<CierreDetalleDto?> DetalleAsync(Guid businessId, Guid closureId);
        Task<ServiceResult<CierreDetalleDto>> AnularAsync(Guid businessId, Guid closureId, Guid byUserId, AnularCierreDto dto);
        Task<List<ComprobanteResumenDto>> ComprobantesAsync(Guid businessId, Guid userId);
        Task<ComprobanteDto?> ComprobanteAsync(Guid businessId, Guid closureWorkerId, Guid? soloDeUsuario);
        // Liquidación de una persona en un rango (simulador): con el esquema guardado o uno sin guardar
        Task<LiquidacionDto?> SimularAsync(Guid businessId, Guid userId, DateTime from, DateTime to, CalculoPago.Esquema? esquema);
        Task<List<LiquidacionDto>> LiquidarAsync(Guid businessId, DateTime from, DateTime to, IReadOnlyList<AjusteDto>? ajustes = null);
        Task<EmpresaDocDto> EmpresaDocAsync(Guid businessId);
    }

    public class CierresService : ICierresService
    {
        private const int MaxDias = 366;
        private readonly AgendaProDbContext _context;
        private readonly INotificationService _notify;
        private readonly ILogger<CierresService> _logger;

        public CierresService(AgendaProDbContext context, INotificationService notify, ILogger<CierresService> logger)
        {
            _context = context;
            _notify = notify;
            _logger = logger;
        }

        private record Fila(Guid AppointmentId, Guid UserId, DateTime Fecha, string Cliente, Guid ServiceId, string Servicio,
            decimal Precio, decimal Propina, decimal Pagado)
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
                    a.Price ?? a.Service.Price,
                    a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Tip) ?? 0,
                    a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0))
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

        private async Task<List<LiquidacionDto>> LiquidarInternoAsync(Guid businessId, DateTime from, DateTime to,
            List<Fila> filas, IReadOnlyList<AjusteDto>? ajustes, Guid? soloUsuario = null, CalculoPago.Esquema? esquemaForzado = null)
        {
            from = from.Date; to = to.Date;
            var propinasEnCierre = await _context.Businesses.Where(b => b.BusinessId == businessId)
                .Select(b => b.TipsPaidInClosure).FirstAsync();

            var perfiles = await _context.WorkerPayProfiles.AsNoTracking().Include(p => p.ServiceRates)
                .Where(p => p.BusinessId == businessId && (soloUsuario == null || p.UserId == soloUsuario))
                .ToDictionaryAsync(p => p.UserId);

            var anticipos = await _context.WorkerAdvances.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.VoidedAt == null && a.ClosureId == null
                            && a.Date >= from && a.Date <= to && (soloUsuario == null || a.UserId == soloUsuario))
                .ToListAsync();

            var conProduccion = filas.Select(f => f.UserId).ToHashSet();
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
                var esquema = esquemaForzado ?? CalculoPago.DesdePerfil(perfil);
                var lineas = filas.Where(f => f.UserId == u.UserId)
                    .SelectMany(f => new[] { new CalculoPago.Linea(f.AppointmentId, f.Fecha, f.Cliente, f.ServiceId, f.Servicio, f.Precio, f.Propina) }
                        .Concat(f.Adicionales.Select(x => new CalculoPago.Linea(f.AppointmentId, f.Fecha, f.Cliente, f.ServiceId,
                            (x.Cantidad > 1 ? $"+ {x.Cantidad} × " : "+ ") + x.Nombre, x.Total, 0, x.Modo, x.Pct))))
                    .ToList();
                var susAjustes = (ajustes ?? Array.Empty<AjusteDto>()).Where(a => a.UserId == u.UserId)
                    .Select(a => new CalculoPago.Ajuste(a.Type, a.Amount, a.Reason.Trim())).ToList();
                var susAnticipos = anticipos.Where(a => a.UserId == u.UserId)
                    .Select(a => new CalculoPago.Anticipo(a.AdvanceId, a.Date, a.Amount, a.Note)).ToList();

                var r = CalculoPago.Calcular(esquema, from, to, lineas, propinasEnCierre, susAjustes, susAnticipos);
                lista.Add(new LiquidacionDto
                {
                    UserId = u.UserId,
                    Name = u.Name,
                    PhotoUrl = u.PhotoUrl,
                    Active = u.Active,
                    DocumentNumber = perfil?.DocumentNumber,
                    PaymentAccount = perfil?.PaymentAccount,
                    Scheme = esquema.Tipo,
                    SchemeText = CalculoPago.Resumen(esquema),
                    Configured = perfil != null || esquemaForzado != null,
                    Factor = r.Factor,
                    Services = r.Servicios,
                    Production = r.Produccion,
                    Base = r.Base,
                    BaseText = r.BaseTexto,
                    Variable = r.Variable,
                    VariableText = r.VariableTexto,
                    Tiers = r.Tramos.Select(t => new TramoLiquidacionDto { From = t.Desde, To = t.Hasta, Pct = t.Pct, Base = t.Base, Value = t.Valor }).ToList(),
                    Tips = r.Propinas,
                    TipsIncluded = r.PropinasIncluidas,
                    Bonuses = r.Bonos,
                    Deductions = r.Descuentos,
                    Advances = r.Anticipos,
                    Cost = r.Costo,
                    Total = r.Total,
                    Adjustments = r.Ajustes.Select(a => new AjusteDto { UserId = u.UserId, Type = a.Tipo, Amount = a.Monto, Reason = a.Motivo }).ToList(),
                    AdvancesList = r.ListaAnticipos.Select(a => new AnticipoDto { AdvanceId = a.Id, UserId = u.UserId, Date = a.Fecha, Amount = a.Monto, Note = a.Nota }).ToList(),
                    Lines = r.Lineas.Select(l => new LineaLiquidacionDto
                    {
                        AppointmentId = l.AppointmentId, Date = l.Fecha, ClientName = l.Cliente, ServiceName = l.Servicio,
                        Price = l.Precio, Commission = l.Comision, RateText = l.Tasa, Tip = l.Propina
                    }).ToList()
                });
            }
            return lista;
        }

        public async Task<List<LiquidacionDto>> LiquidarAsync(Guid businessId, DateTime from, DateTime to, IReadOnlyList<AjusteDto>? ajustes = null) =>
            await LiquidarInternoAsync(businessId, from, to, await ProduccionAsync(businessId, from, to), ajustes);

        public async Task<LiquidacionDto?> SimularAsync(Guid businessId, Guid userId, DateTime from, DateTime to, CalculoPago.Esquema? esquema)
        {
            var filas = await ProduccionAsync(businessId, from, to, userId);
            return (await LiquidarInternoAsync(businessId, from, to, filas, null, userId, esquema)).FirstOrDefault();
        }

        // Totales y desgloses de un rango (recaudo, producción, gastos, costo del equipo y utilidad)
        private async Task<(TotalesCierreDto Totales, DesgloseCierreDto Desglose, List<LiquidacionDto> Equipo, int Abiertos)> PeriodoAsync(
            Guid businessId, DateTime from, DateTime to, IReadOnlyList<AjusteDto>? ajustes)
        {
            from = from.Date; to = to.Date;
            var hasta = to.AddDays(1);
            var filas = await ProduccionAsync(businessId, from, to);
            var equipo = await LiquidarInternoAsync(businessId, from, to, filas, ajustes);

            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.PaidOn >= from && p.PaidOn <= to)
                .Select(p => new { p.Method, p.Amount, p.Tip })
                .ToListAsync();

            var gastos = await _context.Expenses.AsNoTracking()
                .Where(e => e.BusinessId == businessId && e.VoidedAt == null && e.Date >= from && e.Date <= to)
                .Select(e => new { e.CategoryId, e.Category.Name, e.Category.Icon, e.Amount })
                .ToListAsync();

            var abiertos = await _context.Appointments.AsNoTracking().CountAsync(a => a.BusinessId == businessId
                && a.DateTimeStart >= from && a.DateTimeStart < hasta
                && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed
                    || a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.PendingOutOfHours));

            var recaudo = cobros.Sum(c => c.Amount);
            var gastosTotal = gastos.Sum(g => g.Amount);
            var costo = equipo.Sum(e => e.Cost);
            var utilidad = recaudo - gastosTotal - costo;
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
                UnpaidAppointments = filas.Count(f => f.Pagado <= 0),
                UnpaidAmount = filas.Sum(f => Math.Max(0, f.Total - f.Pagado))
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
                .FirstOrDefaultAsync(c => c.BusinessId == businessId && c.VoidedAt == null && c.From == from && c.To == to);
            if (cierre != null)
            {
                tot.Payroll = cierre.Payroll;
                tot.Profit = tot.Collected - tot.Expenses - tot.Payroll;
                tot.Margin = tot.Collected > 0 ? Math.Round(tot.Profit * 100 / tot.Collected, 1) : 0;
            }

            var dias = (to - from).Days + 1;
            var (prev, _, _, _) = await PeriodoAsync(businessId, from.AddDays(-dias), from.AddDays(-1), null);

            var codigos = await _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.VoidedAt == null && c.From <= to && c.To >= from)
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
                ClosuresInRange = codigos.Select(n => $"CIE-{n:0000}").ToList()
            };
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
                .Select(a => new { a.DateTimeStart, Precio = (a.Price ?? a.Service.Price)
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
            if (to < from) return "La fecha final debe ser igual o posterior a la inicial.";
            if ((to - from).TotalDays >= MaxDias) return "Un cierre puede cubrir hasta un año.";
            if (estricto && to > FechaColombia.Hoy) return "Solo se cierran días que ya pasaron o el día de hoy.";
            foreach (var a in p.Adjustments)
            {
                if (a.Type is not ("Bono" or "Descuento")) return "Tipo de ajuste no válido.";
                if (a.Amount <= 0) return "Cada ajuste debe ser mayor a cero.";
                if (string.IsNullOrWhiteSpace(a.Reason) || a.Reason.Trim().Length < 3) return "Cada ajuste necesita su motivo.";
            }
            return null;
        }

        private async Task<PayClosure?> TraslapeAsync(Guid businessId, DateTime from, DateTime to) =>
            await _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.VoidedAt == null && c.From <= to.Date && c.To >= from.Date)
                .OrderBy(c => c.From).FirstOrDefaultAsync();

        public async Task<ServiceResult<CierreVistaDto>> VistaPreviaAsync(Guid businessId, CierrePedidoDto pedido)
        {
            var error = await ValidarPedidoAsync(businessId, pedido, false);
            if (error != null) return ServiceResult<CierreVistaDto>.BadRequest(error);

            var from = pedido.From.Date; var to = pedido.To.Date;
            var (tot, desglose, equipo, abiertos) = await PeriodoAsync(businessId, from, to, pedido.Adjustments);
            var traslape = await TraslapeAsync(businessId, from, to);
            var siguiente = (await _context.PayClosures.Where(c => c.BusinessId == businessId).MaxAsync(c => (int?)c.Number) ?? 0) + 1;

            var avisos = new List<string>();
            if (traslape != null)
                avisos.Add($"Se cruza con el cierre {traslape.Code} ({traslape.From:dd/MM/yyyy} a {traslape.To:dd/MM/yyyy}). Elige otro rango o anula ese cierre.");
            if (to > FechaColombia.Hoy)
                avisos.Add("El rango incluye días que aún no pasan: solo se puede cerrar hasta hoy.");
            if (abiertos > 0)
                avisos.Add($"{abiertos} turno(s) del periodo siguen sin finalizar (pendientes, confirmados o en atención). Al cerrar ya no podrán finalizarse ni cobrarse.");
            if (tot.UnpaidAppointments > 0)
                avisos.Add($"{tot.UnpaidAppointments} turno(s) finalizados no tienen cobro registrado ({CalculoPago.Pesos(tot.UnpaidAmount)} por cobrar). El pago al equipo se calcula igual, pero el recaudo será menor.");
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
                NextCode = $"CIE-{siguiente:0000}"
            });
        }

        public async Task<ServiceResult<CierreDetalleDto>> CrearAsync(Guid businessId, Guid byUserId, CierrePedidoDto pedido)
        {
            var error = await ValidarPedidoAsync(businessId, pedido, true);
            if (error != null) return ServiceResult<CierreDetalleDto>.BadRequest(error);
            var from = pedido.From.Date; var to = pedido.To.Date;

            await using var tx = await _context.Database.BeginTransactionAsync();
            // 🔒 Un cierre a la vez por empresa (número consecutivo y traslapes)
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT BusinessId FROM Businesses WHERE BusinessId = {businessId} FOR UPDATE");

            var traslape = await TraslapeAsync(businessId, from, to);
            if (traslape != null)
                return ServiceResult<CierreDetalleDto>.Conflict($"Ese rango se cruza con el cierre {traslape.Code} ({traslape.From:dd/MM/yyyy} a {traslape.To:dd/MM/yyyy}).");

            var (tot, desglose, equipo, _) = await PeriodoAsync(businessId, from, to, pedido.Adjustments);
            var numero = (await _context.PayClosures.Where(c => c.BusinessId == businessId).MaxAsync(c => (int?)c.Number) ?? 0) + 1;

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
                SummaryJson = JsonSerializer.Serialize(new Resumen(tot, desglose), CalculoPago.Json),
                CreatedByUserId = byUserId,
                CreatedAt = DateTime.UtcNow
            };
            _context.PayClosures.Add(cierre);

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
                    DocumentNumber = e.DocumentNumber,
                    PaymentAccount = e.PaymentAccount,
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
                        Commission = l.Commission, RateText = Cortar(l.RateText, 40), Tip = l.Tip
                    });
                _context.PayClosureWorkers.Add(w);

                // Los anticipos quedan descontados en este cierre
                var ids = e.AdvancesList.Select(a => a.AdvanceId).ToList();
                if (ids.Count > 0)
                    await _context.WorkerAdvances.Where(a => ids.Contains(a.AdvanceId))
                        .ExecuteUpdateAsync(s => s.SetProperty(a => a.ClosureId, cierre.ClosureId));

                await _notify.NotifyAsync(businessId, new[] { e.UserId }, NotificationTypes.PayslipReady,
                    $"Tu comprobante de pago {cierre.Code}-{w.Seq:00} está listo",
                    $"Periodo del {from:dd/MM/yyyy} al {to:dd/MM/yyyy}: {CalculoPago.Pesos(e.Total)}.",
                    $"mis-pagos?id={w.ClosureWorkerId}", null, byUserId);
            }

            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            _logger.LogInformation("Cierre {Code} de la empresa {Business} ({From:d}–{To:d}) por {By}.", cierre.Code, businessId, from, to, byUserId);
            return ServiceResult<CierreDetalleDto>.Ok((await DetalleAsync(businessId, cierre.ClosureId))!);
        }

        private record Resumen(TotalesCierreDto Totals, DesgloseCierreDto Breakdown);

        private static LiquidacionDto SinLineas(LiquidacionDto e)
        {
            var json = JsonSerializer.Serialize(e, CalculoPago.Json);
            var copia = JsonSerializer.Deserialize<LiquidacionDto>(json, CalculoPago.Json)!;
            copia.Lines = new();
            copia.PhotoUrl = null;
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
                    Anulo = _context.Users.Where(u => u.UserId == c.VoidedByUserId).Select(u => u.Name).FirstOrDefault()
                })
                .ToListAsync();
            return lista.Select(x => Resumir(x.c, x.Workers, x.Creador, x.Anulo)).ToList();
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
            VoidedByName = anulo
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
                WorkerList = c.Workers.OrderBy(w => w.Seq).Select(w => Liquidacion(c, w, fotos.GetValueOrDefault(w.UserId))).ToList()
            };
            foreach (var p in typeof(CierreResumenDto).GetProperties()) p.SetValue(detalle, p.GetValue(r));
            return detalle;
        }

        private static LiquidacionDto Liquidacion(PayClosure c, PayClosureWorker w, string? foto)
        {
            var l = JsonSerializer.Deserialize<LiquidacionDto>(w.DetailJson, CalculoPago.Json) ?? new LiquidacionDto();
            l.ClosureWorkerId = w.ClosureWorkerId;
            l.Code = $"{c.Code}-{w.Seq:00}";
            l.UserId = w.UserId;
            l.Name = w.WorkerName;
            l.PhotoUrl = foto;
            l.Lines = w.Lines.OrderBy(x => x.Date).Select(x => new LineaLiquidacionDto
            {
                AppointmentId = x.AppointmentId, Date = x.Date, ClientName = x.ClientName, ServiceName = x.ServiceName,
                Price = x.Price, Commission = x.Commission, RateText = x.RateText, Tip = x.Tip
            }).ToList();
            return l;
        }

        public async Task<ServiceResult<CierreDetalleDto>> AnularAsync(Guid businessId, Guid closureId, Guid byUserId, AnularCierreDto dto)
        {
            var c = await _context.PayClosures.Include(x => x.Workers)
                .FirstOrDefaultAsync(x => x.ClosureId == closureId && x.BusinessId == businessId);
            if (c == null) return ServiceResult<CierreDetalleDto>.NotFound("Cierre no encontrado.");
            if (c.VoidedAt != null) return ServiceResult<CierreDetalleDto>.Conflict("Ese cierre ya estaba anulado.");
            if (!string.Equals((dto.Confirm ?? "").Trim(), c.Code, StringComparison.OrdinalIgnoreCase))
                return ServiceResult<CierreDetalleDto>.BadRequest($"Para confirmar, escribe el número del cierre: {c.Code}.");

            c.VoidedAt = DateTime.UtcNow;
            c.VoidReason = dto.Reason.Trim();
            c.VoidedByUserId = byUserId;
            await _context.WorkerAdvances.Where(a => a.ClosureId == closureId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ClosureId, (Guid?)null));

            foreach (var w in c.Workers)
                await _notify.NotifyAsync(businessId, new[] { w.UserId }, NotificationTypes.PayslipVoided,
                    $"Se anuló el cierre {c.Code}", $"Tu comprobante {c.Code}-{w.Seq:00} ya no es válido. Motivo: {c.VoidReason}",
                    $"mis-pagos?id={w.ClosureWorkerId}", null, byUserId);

            await _context.SaveChangesAsync();
            _logger.LogWarning("Cierre {Code} de la empresa {Business} anulado por {By}: {Motivo}", c.Code, businessId, byUserId, c.VoidReason);
            return ServiceResult<CierreDetalleDto>.Ok((await DetalleAsync(businessId, closureId))!);
        }

        // ──────────────────────────────────────────── Mis pagos

        public async Task<List<ComprobanteResumenDto>> ComprobantesAsync(Guid businessId, Guid userId) =>
            (await _context.PayClosureWorkers.AsNoTracking()
                .Where(w => w.BusinessId == businessId && w.UserId == userId)
                .Select(w => new { w, w.Closure })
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
                VoidedAt = x.Closure.VoidedAt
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
                Payslip = Liquidacion(c, w, nombres.GetValueOrDefault(w.UserId)?.PhotoUrl)
            };
        }
    }
}
