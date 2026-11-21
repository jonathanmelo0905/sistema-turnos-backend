using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Caja fuerte T4 (docs/historico/CAJA-FUERTE.md): "¿Dónde está el dinero?" de un periodo. Solo lee.
    //
    // Efectivo: se arma con las mismas piezas que el acta de cada caja (CajaService.ArmarAsync), para las cajas cuyo día está
    // en el rango, más la caja fuerte (traslados por el día de su caja y salidas por su fecha). La cuenta es:
    //   guardado al empezar (caja + caja fuerte) + lo que entró − lo que salió para operar − lo que salió a un destino
    //   ± diferencias de arqueo y de apertura = guardado al final (caja + caja fuerte)
    // Los traslados entre la caja y la caja fuerte no entran ni salen: el dinero sigue guardado. Si algo no cuadra, se muestra
    // la diferencia (nunca se esconde).
    // Medios digitales: lo cobrado, lo gastado y lo pagado al equipo por fecha real, por medio ("entró directo a las cuentas").
    // Resultado del periodo: el del resumen (servicios cobrados, gastos, costo del equipo, resultado operativo).
    public interface IFlujoDinero
    {
        // totales: los del periodo si ya se calcularon (el cierre de periodo los pasa: su resultado es el del cierre)
        Task<FlujoDineroDto> CalcularAsync(Guid businessId, DateTime from, DateTime to, TotalesCierreDto? totales = null);
    }

    public class FlujoDineroService : IFlujoDinero
    {
        private const string Efectivo = "Efectivo";
        private const string Saldo = "Saldo";
        private readonly AgendaProDbContext _context;
        private readonly ICierresService _cierres;

        public FlujoDineroService(AgendaProDbContext context, ICierresService cierres)
        {
            _context = context;
            _cierres = cierres;
        }

        private sealed class Acumulado
        {
            private readonly Dictionary<string, decimal> _v = new();
            private readonly List<string> _orden = new();
            public void Sumar(string concepto, decimal monto)
            {
                if (monto == 0) return;
                if (!_v.ContainsKey(concepto)) { _v[concepto] = 0; _orden.Add(concepto); }
                _v[concepto] += monto;
            }
            public decimal Total => _v.Values.Sum();
            public List<LineaFlujoDto> Lista() => _orden.Where(k => _v[k] != 0).Select(k => new LineaFlujoDto { Concept = k, Amount = _v[k] }).ToList();
        }

        // Entregas a personas agrupadas por quién recibió
        private sealed class Entregas
        {
            private readonly Dictionary<string, EntregaPersonaDto> _v = new();
            public void Sumar(Guid? userId, Guid? recipientId, string? nombre, string? documento, decimal monto)
            {
                var clave = userId?.ToString() ?? recipientId?.ToString() ?? $"{nombre?.Trim().ToLowerInvariant()}|{documento}";
                if (!_v.TryGetValue(clave, out var e))
                    _v[clave] = e = new EntregaPersonaDto
                    {
                        Name = string.IsNullOrWhiteSpace(nombre) ? "Sin nombre" : nombre.Trim(),
                        Kind = TiposDestinatario.De(userId, recipientId, documento), Document = DatoPersonal.Enmascarar(documento)
                    };
                e.Amount += monto;
                e.Count++;
            }
            public List<EntregaPersonaDto> Lista() => _v.Values.Where(e => e.Amount != 0).OrderByDescending(e => e.Amount).ToList();
            public decimal Total => _v.Values.Sum(e => e.Amount);
        }

        public async Task<FlujoDineroDto> CalcularAsync(Guid businessId, DateTime from, DateTime to, TotalesCierreDto? totales = null)
        {
            from = from.Date; to = to.Date;
            if (to < from) (from, to) = (to, from);
            var dto = new FlujoDineroDto { From = from, To = to };

            // ── Resultado del periodo (el del resumen)
            var t = totales ?? (await _cierres.ResumenAsync(businessId, from, to)).Totals;
            dto.Result = new ResultadoFlujoDto
            {
                ServicesCollected = t.ServicesCollected, Expenses = t.Expenses + t.AdjustmentsExpense,
                TeamCost = t.Payroll, OperatingResult = t.OperatingResult, Receivables = t.UnpaidAmount,
                WithoutCash = t.WithoutCashAmount
            };

            var entra = new Acumulado();
            var operar = new Acumulado();
            var entregas = new Entregas();
            var retiros = new Entregas();
            decimal consignado = 0, otrasSalidas = 0, difArqueo = 0, difApertura = 0, posteriores = 0;

            // ── Cajas del periodo (por su día), en orden
            var cajas = await _context.CashSessions.AsNoTracking()
                .Where(s => s.BusinessId == businessId && s.BusinessDate >= from && s.BusinessDate <= to)
                .OrderBy(s => s.Number).ToListAsync();
            var ids = cajas.Select(s => s.CashSessionId).ToList();
            var cobros = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.CashSessionId != null && ids.Contains(p.CashSessionId.Value) && p.VoidedAt == null && p.Method == Efectivo)
                .Select(p => new { S = p.CashSessionId!.Value, p.Amount, p.Tip, p.TipStatus }).ToListAsync();
            var gastos = await _context.Expenses.AsNoTracking()
                .Where(e => e.CashSessionId != null && ids.Contains(e.CashSessionId.Value) && e.VoidedAt == null)
                .Select(e => new { S = e.CashSessionId!.Value, e.Amount }).ToListAsync();
            var anticipos = await _context.WorkerAdvances.AsNoTracking()
                .Where(a => a.CashSessionId != null && ids.Contains(a.CashSessionId.Value) && a.VoidedAt == null)
                .Select(a => new { S = a.CashSessionId!.Value, a.Amount }).ToListAsync();
            var nomina = await _context.WorkerPayouts.AsNoTracking()
                .Where(p => p.CashSessionId != null && ids.Contains(p.CashSessionId.Value) && p.VoidedAt == null)
                .Select(p => new { S = p.CashSessionId!.Value, p.Amount }).ToListAsync();
            var manuales = await _context.CashMovements.AsNoTracking()
                .Where(m => ids.Contains(m.CashSessionId) && m.VoidedAt == null).ToListAsync();
            var ajustes = await _context.FinancialAdjustments.AsNoTracking()
                .Where(a => a.CashSessionId != null && ids.Contains(a.CashSessionId.Value) && a.VoidedAt == null)
                .Select(a => new { S = a.CashSessionId!.Value, Efecto = a.Kind == AdjustmentKinds.Income ? a.Amount : -a.Amount }).ToListAsync();
            var regalos = await _context.GiftCardMovements.AsNoTracking()
                .Where(m => m.CashSessionId != null && ids.Contains(m.CashSessionId.Value) && m.Money > 0 && m.Method == Efectivo)
                .Select(m => new { S = m.CashSessionId!.Value, m.Kind, m.Money }).ToListAsync();

            // Una salida a un destino (movimiento manual o lo que salió al cerrar)
            void Destino(CashMovement m)
            {
                if (m.Nature == CashNatures.OwnerWithdrawal) { retiros.Sumar(m.RecipientUserId, null, m.ReceiverName ?? "Retiro del dueño", null, m.Amount); return; }
                if (m.Nature == CashNatures.CashTransfer)
                {
                    switch (m.Place)
                    {
                        case CashPlaces.Safe: return;   // sigue guardado: pasa a la caja fuerte
                        case CashPlaces.Bank: consignado += m.Amount; return;
                        case CashPlaces.Person: entregas.Sumar(m.RecipientUserId, m.RecipientId, m.ReceiverName, m.RecipientDocument, m.Amount); return;
                    }
                }
                otrasSalidas += m.Amount;
            }

            decimal cajaInicio = 0, cajaFin = 0;
            for (var i = 0; i < cajas.Count; i++)
            {
                var s = cajas[i];
                var id = s.CashSessionId;
                // Al abrir: lo que había (lo que quedó en la anterior) y la diferencia si se abrió con otra base
                var habia = s.OpeningSuggested ?? 0;
                if (i == 0) cajaInicio = habia;
                difApertura += s.OpeningBase - habia;

                decimal vivo = s.OpeningBase;
                void E(string c, decimal v) { entra.Sumar(c, v); vivo += v; }
                void O(string c, decimal v) { operar.Sumar(c, v); vivo -= v; }

                E("Cobros en efectivo (servicios y propinas que quedan en la caja)",
                    cobros.Where(c => c.S == id).Sum(c => c.Amount + (c.TipStatus == TipStatuses.Delivered ? 0 : c.Tip)));
                E("Tarjetas de regalo vendidas en efectivo", regalos.Where(r => r.S == id && r.Kind == GiftMovementKinds.Sale).Sum(r => r.Money));
                O("Devoluciones de tarjetas de regalo", regalos.Where(r => r.S == id && r.Kind != GiftMovementKinds.Sale).Sum(r => r.Money));
                E("Ajustes que entran a la caja", ajustes.Where(a => a.S == id && a.Efecto > 0).Sum(a => a.Efecto));
                O("Ajustes que salen de la caja", ajustes.Where(a => a.S == id && a.Efecto < 0).Sum(a => -a.Efecto));
                O("Gastos pagados con la caja", gastos.Where(g => g.S == id).Sum(g => g.Amount));
                O("Pagos y anticipos al equipo en efectivo", anticipos.Where(a => a.S == id).Sum(a => a.Amount) + nomina.Where(p => p.S == id).Sum(p => p.Amount));

                foreach (var m in manuales.Where(m => m.CashSessionId == id && !m.AtClose))
                {
                    if (m.Type == CashMovementTypes.In)
                    {
                        vivo += m.Amount;
                        if (m.Nature == CashNatures.OwnerContribution) entra.Sumar("Aportes de la dueña", m.Amount);
                        else if (m.Nature == CashNatures.CashTransfer && m.Place == CashPlaces.Safe) { /* volvió de la caja fuerte: sigue guardado */ }
                        else if (m.Nature == CashNatures.CashTransfer && m.Place == CashPlaces.Bank) entra.Sumar("Traído del banco", m.Amount);
                        else if (m.Nature == CashNatures.CashTransfer && m.Place == CashPlaces.Person) entra.Sumar("Traído por una persona", m.Amount);
                        else entra.Sumar("Otros ingresos de efectivo", m.Amount);
                    }
                    else { vivo -= m.Amount; Destino(m); }
                }

                if (s.Status == CashSessionStatus.Closed)
                {
                    // El acta manda: si algo cambió después del cierre (no debería), se muestra aparte
                    posteriores += (s.Expected ?? vivo) - vivo;
                    difArqueo += s.Difference ?? 0;
                    var traslado = manuales.FirstOrDefault(m => m.CashSessionId == id && m.AtClose);
                    if (traslado != null) Destino(traslado);
                    cajaFin = s.RetainedForNext ?? s.Counted ?? 0;
                }
                else cajaFin = vivo;
            }
            dto.Sessions = cajas.Count;

            // ── Caja fuerte: lo que había antes del rango, lo que entró y salió por las cajas del rango y sus salidas
            var trasladosFuerte = await _context.CashMovements.AsNoTracking()
                .Where(m => m.BusinessId == businessId && m.Place == CashPlaces.Safe && m.VoidedAt == null)
                .Join(_context.CashSessions, m => m.CashSessionId, x => x.CashSessionId, (m, x) => new { m.Type, m.Amount, x.BusinessDate })
                .ToListAsync();
            var salidasFuerte = await _context.SafeDeposits.AsNoTracking()
                .Where(d => d.BusinessId == businessId && d.VoidedAt == null && d.Date <= to).ToListAsync();
            decimal Fuerte(DateTime hasta, bool incluye) =>
                trasladosFuerte.Where(t => incluye ? t.BusinessDate <= hasta : t.BusinessDate < hasta).Sum(t => t.Type == CashMovementTypes.Out ? t.Amount : -t.Amount)
                - salidasFuerte.Where(d => incluye ? d.Date <= hasta : d.Date < hasta).Sum(d => d.Amount);
            var fuerteInicio = Fuerte(from, false);
            var fuerteFin = Fuerte(to, true);
            foreach (var d in salidasFuerte.Where(d => d.Date >= from))
            {
                switch (d.Kind)
                {
                    case SafeOutKinds.Person: entregas.Sumar(d.RecipientUserId, d.RecipientId, d.ReceiverName, d.RecipientDocument, d.Amount); break;
                    case SafeOutKinds.OwnerWithdrawal: retiros.Sumar(d.RecipientUserId, null, d.ReceiverName ?? "Retiro del dueño", null, d.Amount); break;
                    default: consignado += d.Amount; break;
                }
            }
            // Sin cajas en el rango: la caja no cambió; se toma lo que quedó en la última anterior (o la abierta)
            if (cajas.Count == 0)
            {
                var previa = await _context.CashSessions.AsNoTracking().Where(s => s.BusinessId == businessId && s.BusinessDate < from)
                    .OrderByDescending(s => s.Number).FirstOrDefaultAsync();
                cajaInicio = cajaFin = previa == null ? 0 : previa.Status == CashSessionStatus.Closed ? previa.RetainedForNext ?? previa.Counted ?? 0 : previa.OpeningBase;
            }

            // ── El cuadre
            dto.CashIn = entra.Lista();
            dto.CashOperating = operar.Lista();
            dto.Deposited = consignado;
            dto.Delivered = entregas.Lista();
            dto.OwnerWithdrawals = retiros.Lista();
            dto.OtherOut = otrasSalidas;
            dto.CountDifferences = difArqueo;
            dto.OpeningDifferences = difApertura;
            dto.AfterCloseChanges = posteriores;
            dto.CashStart = cajaInicio;
            dto.CashEnd = cajaFin;
            dto.SafeStart = fuerteInicio;
            dto.SafeEnd = fuerteFin;
            var calculado = cajaInicio + fuerteInicio + entra.Total - operar.Total - consignado - entregas.Total - retiros.Total - otrasSalidas
                            + difArqueo + difApertura + posteriores;
            dto.Gap = Dinero.Redondear((cajaFin + fuerteFin) - calculado);
            var hoy = FechaColombia.Hoy;
            var custodia = await _context.SafeCustodyHandovers.AsNoTracking()
                .Where(h => h.BusinessId == businessId && h.Status == SafeCustodyStatus.Accepted).OrderByDescending(h => h.DecidedAt)
                .Select(h => h.ToUserId).FirstOrDefaultAsync();
            if (custodia != Guid.Empty && to >= hoy)
                dto.SafeCustodian = await _context.Users.AsNoTracking().Where(u => u.UserId == custodia).Select(u => u.Name).FirstOrDefaultAsync();
            dto.HasOpenCash = cajas.Any(s => s.Status == CashSessionStatus.Open);

            // ── Medios digitales (por fecha real): entró directo a las cuentas y lo que salió de ellas
            var desdeUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(from, DateTimeKind.Unspecified), FechaColombia.Zona);
            var hastaUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(to.AddDays(1), DateTimeKind.Unspecified), FechaColombia.Zona);
            var digital = await _context.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.PaidOn >= from && p.PaidOn <= to && p.Method != Efectivo && p.Method != Saldo)
                .GroupBy(p => p.Method).Select(g => new { Method = g.Key, Amount = g.Sum(p => p.Amount + p.Tip) }).ToListAsync();
            var regalosDigital = await _context.GiftCardMovements.AsNoTracking()
                .Where(m => m.BusinessId == businessId && m.Money > 0 && m.Method != null && m.Method != Efectivo && m.CreatedAt >= desdeUtc && m.CreatedAt < hastaUtc)
                .Select(m => new { m.Method, Money = m.Kind == GiftMovementKinds.Sale ? m.Money : -m.Money }).ToListAsync();
            var porMedio = new Acumulado();
            foreach (var d in digital) porMedio.Sumar(d.Method, d.Amount);
            foreach (var r in regalosDigital) porMedio.Sumar(r.Method!, r.Money);
            dto.DigitalIn = porMedio.Lista().OrderByDescending(x => x.Amount).ToList();
            dto.DigitalExpenses = await _context.Expenses.AsNoTracking()
                .Where(e => e.BusinessId == businessId && e.VoidedAt == null && e.Date >= from && e.Date <= to && e.Method != Efectivo).SumAsync(e => (decimal?)e.Amount) ?? 0;
            dto.DigitalTeam = (await _context.WorkerAdvances.AsNoTracking()
                    .Where(a => a.BusinessId == businessId && a.VoidedAt == null && a.Date >= from && a.Date <= to && a.Method != Efectivo).SumAsync(a => (decimal?)a.Amount) ?? 0)
                + (await _context.WorkerPayouts.AsNoTracking()
                    .Where(p => p.BusinessId == businessId && p.VoidedAt == null && p.PaidOn >= from && p.PaidOn <= to && p.Source == PayoutSources.Accounts).SumAsync(p => (decimal?)p.Amount) ?? 0);

            // ── Avisos para leerlo bien
            var sinCaja = await _context.Expenses.AsNoTracking()
                .Where(e => e.BusinessId == businessId && e.VoidedAt == null && e.Date >= from && e.Date <= to && e.Method == Efectivo && e.CashSessionId == null)
                .SumAsync(e => (decimal?)e.Amount) ?? 0;
            if (sinCaja > 0)
                dto.Notes.Add($"Hay {CalculoPago.Pesos(sinCaja)} en gastos en efectivo registrados después de cerrar su caja: no salen aquí porque ya están dentro de la diferencia del arqueo de ese día.");
            if (dto.Result.WithoutCash > 0)
                dto.Notes.Add($"Hay {CalculoPago.Pesos(dto.Result.WithoutCash)} cobrados sin caja (contingencia) que aún no se pasan a una caja: no están en el efectivo de este informe.");
            if (dto.HasOpenCash)
                dto.Notes.Add("La caja abierta se cuenta con lo que debería haber ahora (todavía no se ha contado).");
            return dto;
        }
    }
}
