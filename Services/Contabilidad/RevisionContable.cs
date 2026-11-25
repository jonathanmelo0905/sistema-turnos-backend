using System.Security.Cryptography;
using System.Text;
using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // "dotnet AgendaApp.dll revisar-contabilidad [--salida <archivo>]" (docs/FINANZAS.md, F0).
    // Solo lee: revisa la consistencia de la contabilidad de cada empresa y saca una "huella" (conteos, sumas y
    // un hash de cada cierre) para comparar antes y después de una migración. No escribe nada en la base.
    public static class RevisionContable
    {
        private const string Efectivo = "Efectivo";

        // conBitacora = false con migraciones pendientes (la base aún no tiene la bitácora): se revisa lo demás
        public static async Task<int> RunAsync(AgendaProDbContext db, string[] args, bool conBitacora = true)
        {
            // La huella debe salir igual en cualquier servidor (Railway y Windows formatean distinto los decimales)
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            var reporte = new StringBuilder();
            var huella = new StringBuilder();
            void R(string s) { reporte.AppendLine(s); }

            var empresas = await db.Businesses.AsNoTracking()
                .Where(b => b.Status != BusinessStatus.Internal)
                .OrderBy(b => b.Name)
                .Select(b => new { b.BusinessId, b.Name, b.Status })
                .ToListAsync();

            R($"Revisión contable · {FechaColombia.Ahora:yyyy-MM-dd HH:mm} · {empresas.Count} empresa(s)");
            var hallazgosTotales = 0;
            var vacias = 0;

            foreach (var e in empresas)
            {
                var hallazgos = new List<string>();
                var b = e.BusinessId;

                var turnos = await db.Appointments.AsNoTracking().Where(a => a.BusinessId == b)
                    .Select(a => new
                    {
                        a.AppointmentId, a.Status, a.DateTimeStart, a.Price, a.Notes,
                        Extras = a.Extras.Where(x => x.VoidedAt == null).Sum(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0
                    }).ToListAsync();
                var porTurno = turnos.ToDictionary(t => t.AppointmentId);
                var pagos = await db.AppointmentPayments.AsNoTracking().Where(p => p.BusinessId == b)
                    .Select(p => new { p.AppointmentId, p.Amount, p.Tip, p.Method, p.PaidOn, p.CreatedAt, p.VoidedAt }).ToListAsync();
                // Solo columnas que existen desde la migración Contabilidad (sirve también antes de migrar)
                var gastos = await db.Expenses.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Date, x.Method, x.Amount, x.VoidedAt, x.UpdatedAt }).ToListAsync();
                var cuadres = await db.CashDays.AsNoTracking().Where(x => x.BusinessId == b).OrderBy(x => x.Date).ToListAsync();
                var anticipos = await db.WorkerAdvances.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Date, x.Method, x.Amount, x.VoidedAt, x.ClosureId }).ToListAsync();
                // Solo columnas que existen desde la migración Contabilidad (sirve también antes de migrar)
                var cierres = await db.PayClosures.AsNoTracking().Where(x => x.BusinessId == b).OrderBy(c => c.Number)
                    .Select(c => new PayClosure
                    {
                        ClosureId = c.ClosureId, BusinessId = c.BusinessId, Number = c.Number, From = c.From, To = c.To,
                        Collected = c.Collected, Production = c.Production, Tips = c.Tips, Expenses = c.Expenses, Payroll = c.Payroll,
                        Profit = c.Profit, SummaryJson = c.SummaryJson, VoidedAt = c.VoidedAt,
                        Workers = c.Workers.Select(w => new PayClosureWorker
                        {
                            ClosureWorkerId = w.ClosureWorkerId, Seq = w.Seq, UserId = w.UserId, Total = w.Total, DetailJson = w.DetailJson,
                            Base = w.Base, Variable = w.Variable, Bonuses = w.Bonuses, Deductions = w.Deductions,
                            Lines = w.Lines.Select(l => new PayClosureLine { LineId = l.LineId, AppointmentId = l.AppointmentId, Date = l.Date,
                                Price = l.Price, Commission = l.Commission, Tip = l.Tip }).ToList()
                        }).ToList()
                    }).AsSplitQuery().ToListAsync();
                // Reemplazados por un rectificativo (F5): ya no cuentan como vigentes (la columna existe solo después de migrar)
                var reemplazados = conBitacora
                    ? (await db.PayClosures.Where(x => x.BusinessId == b && x.ReplacedByClosureId != null).Select(x => x.ClosureId).ToListAsync()).ToHashSet()
                    : new HashSet<Guid>();
                var perfiles = await db.WorkerPayProfiles.AsNoTracking().Where(x => x.BusinessId == b).CountAsync();
                // Finanzas 2: cajas por turno, sus movimientos, pagos al equipo, ajustes y ajustes posteriores (solo con la base al día)
                var sesiones = conBitacora ? await db.CashSessions.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Number, x.Status, x.Counted, x.Difference, x.CloseNote }).ToListAsync() : new();
                var movs = conBitacora ? await db.CashMovements.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Type, x.Amount, x.VoidedAt }).ToListAsync() : new();
                var payouts = conBitacora ? await db.WorkerPayouts.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Amount, x.VoidedAt }).ToListAsync() : new();
                var docsAjuste = conBitacora ? await db.FinancialAdjustments.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Kind, x.Amount, x.VoidedAt }).ToListAsync() : new();
                var posteriores = conBitacora ? await db.PayClosureAdjustments.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.Type, x.Amount, x.VoidedAt }).ToListAsync() : new();
                if (turnos.Count == 0 && pagos.Count == 0 && gastos.Count == 0 && cuadres.Count == 0 && anticipos.Count == 0 && cierres.Count == 0
                    && !(conBitacora && await db.AuditLogs.AnyAsync(x => x.BusinessId == b)))
                {
                    vacias++;
                    continue;
                }
                var vigentes = cierres.Where(c => c.VoidedAt == null && !reemplazados.Contains(c.ClosureId)).ToList();
                var pagosVig = pagos.Where(p => p.VoidedAt == null).ToList();

                // 1. Cobros por encima del total del turno (servicio + adicionales)
                foreach (var g in pagosVig.GroupBy(p => p.AppointmentId))
                {
                    if (!porTurno.TryGetValue(g.Key, out var t)) { hallazgos.Add($"Cobro de un turno que no existe ({g.Key})."); continue; }
                    var total = (t.Price ?? 0) + t.Extras;
                    var cobrado = g.Sum(p => p.Amount);
                    if (cobrado > total)
                        hallazgos.Add($"Turno {t.DateTimeStart:yyyy-MM-dd HH:mm} ({g.Key}): cobrado {cobrado:N0} > total {total:N0}.");
                }

                // 2. Cobros vigentes en turnos que no están en atención ni finalizados
                foreach (var p in pagosVig)
                    if (porTurno.TryGetValue(p.AppointmentId, out var t) && t.Status is not (AppointmentStatus.Completed or AppointmentStatus.InProgress))
                        hallazgos.Add($"Cobro vigente {p.Amount:N0} del {p.PaidOn:yyyy-MM-dd} en un turno {t.Status} ({p.AppointmentId}).");

                // 3. Cuadres de caja: recálculo con lo vigente hoy y cobros en efectivo registrados después del cuadre
                foreach (var c in cuadres)
                {
                    var entra = pagosVig.Where(p => p.PaidOn == c.Date && p.Method == Efectivo).Sum(p => p.Amount + p.Tip);
                    var sale = gastos.Where(x => x.VoidedAt == null && x.Date == c.Date && x.Method == Efectivo).Sum(x => x.Amount)
                               + anticipos.Where(x => x.VoidedAt == null && x.Date == c.Date && x.Method == Efectivo).Sum(x => x.Amount);
                    if (entra != c.CashIn || sale != c.CashOut)
                        hallazgos.Add($"Cuadre del {c.Date:yyyy-MM-dd}: guardado entra {c.CashIn:N0} / sale {c.CashOut:N0}, hoy da entra {entra:N0} / sale {sale:N0}.");
                    var tardios = pagos.Where(p => p.PaidOn == c.Date && p.Method == Efectivo && p.CreatedAt > c.ClosedAt).ToList();
                    if (tardios.Count > 0)
                        hallazgos.Add($"Cuadre del {c.Date:yyyy-MM-dd}: {tardios.Count} cobro(s) en efectivo registrados después de cuadrar ({tardios.Sum(p => p.Amount + p.Tip):N0}).");
                }

                // 4. Cierres vigentes que se cruzan
                for (var i = 0; i < vigentes.Count; i++)
                    for (var j = i + 1; j < vigentes.Count; j++)
                        if (vigentes[i].From <= vigentes[j].To && vigentes[i].To >= vigentes[j].From)
                            hallazgos.Add($"Los cierres {vigentes[i].Code} y {vigentes[j].Code} se cruzan.");

                // 5. Anticipos: descontados en un cierre anulado, o sin descontar en un hueco ya pasado por los cierres
                var anulados = cierres.Where(c => c.VoidedAt != null).Select(c => c.ClosureId).ToHashSet();
                foreach (var a in anticipos.Where(a => a.ClosureId != null && anulados.Contains(a.ClosureId.Value)))
                    hallazgos.Add($"Anticipo del {a.Date:yyyy-MM-dd} ({a.Amount:N0}) quedó ligado a un cierre anulado.");
                var ultimoFin = vigentes.Count > 0 ? vigentes.Max(c => c.To) : (DateTime?)null;
                foreach (var a in anticipos.Where(a => a.VoidedAt == null && a.ClosureId == null && ultimoFin != null && a.Date <= ultimoFin
                                                       && !vigentes.Any(c => c.From <= a.Date && c.To >= a.Date)))
                    hallazgos.Add($"Anticipo del {a.Date:yyyy-MM-dd} ({a.Amount:N0}) cae en un hueco entre cierres: ningún cierre lo descontará.");

                // 6. Cierres: el total del equipo guardado coincide con la suma de sus liquidaciones
                foreach (var c in vigentes)
                {
                    if (c.Workers.Count > 0 && c.Workers.Sum(w => w.Base + w.Variable + w.Bonuses - w.Deductions) != c.Payroll)
                        hallazgos.Add($"Cierre {c.Code}: el costo del equipo guardado ({c.Payroll:N0}) no coincide con sus liquidaciones.");
                }

                // 7. Bitácora financiera: la cadena de hashes no tiene huecos ni cambios
                var cadena = conBitacora ? await AgendaApp.Services.Auditoria.Auditoria.VerificarAsync(db, b)
                    : new AgendaApp.Services.Auditoria.Auditoria.ResultadoCadena(0, true, null);
                if (!cadena.Integra) hallazgos.Add($"Bitácora alterada: {cadena.Problema}");

                // 9–12 (P5): tarjetas de regalo, promociones y líneas de descuento (solo con la base al día)
                var tarjetas = conBitacora ? await db.GiftCards.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.GiftCardId, x.Code, x.Balance, x.Origin, x.Status }).ToListAsync() : new();
                var movsSaldo = conBitacora ? await db.GiftCardMovements.AsNoTracking().Where(x => x.BusinessId == b)
                    .Select(x => new { x.GiftCardId, x.Kind, x.Amount, x.Money, x.PaymentId, x.ReversesMovementId, x.MovementId }).ToListAsync() : new();
                if (conBitacora)
                {
                    // 9. El saldo de cada tarjeta es la suma de sus movimientos y nunca es negativo
                    var sumas = movsSaldo.GroupBy(m => m.GiftCardId).ToDictionary(g => g.Key, g => g.Sum(m => m.Amount));
                    foreach (var t in tarjetas)
                    {
                        var suma = sumas.GetValueOrDefault(t.GiftCardId);
                        if (suma != t.Balance) hallazgos.Add($"Tarjeta {t.Code}: saldo guardado {t.Balance:N0} y sus movimientos suman {suma:N0}.");
                        if (t.Balance < 0) hallazgos.Add($"Tarjeta {t.Code}: saldo negativo ({t.Balance:N0}).");
                    }
                    // 10. Cada cobro con "Saldo" tiene su uso (Redeem) y cada uso con cobro tiene el cobro, con el mismo monto;
                    // un cobro anulado tiene su RedeemReversal
                    var pagosSaldo = await db.AppointmentPayments.AsNoTracking().Where(p => p.BusinessId == b && p.Method == GiftCardTerms.MetodoSaldo)
                        .Select(p => new { p.PaymentId, p.Amount, p.VoidedAt, p.GiftCardId }).ToListAsync();
                    var usos = movsSaldo.Where(m => m.Kind == GiftMovementKinds.Redeem && m.PaymentId != null).ToDictionary(m => m.PaymentId!.Value);
                    var reversos = movsSaldo.Where(m => m.Kind == GiftMovementKinds.RedeemReversal && m.PaymentId != null).Select(m => m.PaymentId!.Value).ToHashSet();
                    foreach (var ps in pagosSaldo)
                    {
                        if (!usos.TryGetValue(ps.PaymentId, out var u)) hallazgos.Add($"Cobro con saldo {ps.PaymentId} ({ps.Amount:N0}) sin su uso en la tarjeta.");
                        else if (-u.Amount != ps.Amount) hallazgos.Add($"Cobro con saldo {ps.PaymentId}: cobrado {ps.Amount:N0} y la tarjeta restó {-u.Amount:N0}.");
                        if (ps.VoidedAt != null && !reversos.Contains(ps.PaymentId)) hallazgos.Add($"Cobro con saldo {ps.PaymentId} anulado sin devolver el saldo a la tarjeta.");
                        if (ps.VoidedAt == null && reversos.Contains(ps.PaymentId)) hallazgos.Add($"Cobro con saldo {ps.PaymentId} vigente con el saldo ya devuelto.");
                    }
                    var idsSaldo = pagosSaldo.Select(p => p.PaymentId).ToHashSet();
                    foreach (var u in usos.Keys.Where(k => !idsSaldo.Contains(k)))
                        hallazgos.Add($"Uso de tarjeta enlazado a un cobro que no existe o no es con saldo ({u}).");

                    // 11. El contador de usos de cada promoción coincide con sus usos vigentes
                    var promos = await db.Promotions.AsNoTracking().Where(x => x.BusinessId == b)
                        .Select(x => new { x.Name, x.UsesCount, Activos = db.PromotionRedemptions.Count(r => r.PromotionId == x.PromotionId && r.Status == RedemptionStatuses.Active) })
                        .ToListAsync();
                    foreach (var pr in promos.Where(x => x.UsesCount != x.Activos))
                        hallazgos.Add($"Promoción \"{pr.Name}\": contador de usos {pr.UsesCount} y usos vigentes {pr.Activos}.");

                    // 12. Precio de lista − descuentos vigentes = precio neto (turnos con líneas, sin cortesía ni Horas Valle sin línea)
                    var conLineas = await db.Appointments.AsNoTracking()
                        .Where(a => a.BusinessId == b && a.ListPrice != null && a.Price != null && a.ChargeStatus != ChargeStatuses.Courtesy
                                    && a.Discounts.Any(d => d.VoidedAt == null))
                        .Select(a => new { a.AppointmentId, a.DateTimeStart, a.ListPrice, a.Price, a.ValleyDiscountPct,
                            Lineas = a.Discounts.Where(d => d.VoidedAt == null).Sum(d => d.Amount),
                            ConValle = a.Discounts.Any(d => d.VoidedAt == null && d.Origin == DiscountOrigins.Valley) })
                        .ToListAsync();
                    foreach (var a in conLineas.Where(a => (a.ConValle || (a.ValleyDiscountPct ?? 0) == 0) && a.ListPrice - a.Lineas != a.Price))
                        hallazgos.Add($"Turno {a.DateTimeStart:yyyy-MM-dd HH:mm} ({a.AppointmentId}): lista {a.ListPrice:N0} − descuentos {a.Lineas:N0} ≠ neto {a.Price:N0}.");

                    // 13. A cotizar (§5.4): el valor nunca queda por debajo del precio base (salvo una cortesía)
                    var cotizados = await db.Appointments.AsNoTracking()
                        .Where(a => a.BusinessId == b && a.IsQuoted && a.Price != null && a.QuoteBasePrice != null
                                    && a.ChargeStatus != ChargeStatuses.Courtesy && a.Price < a.QuoteBasePrice)
                        .Select(a => new { a.AppointmentId, a.DateTimeStart, a.Price, a.QuoteBasePrice }).ToListAsync();
                    foreach (var a in cotizados)
                        hallazgos.Add($"Turno {a.DateTimeStart:yyyy-MM-dd HH:mm} ({a.AppointmentId}): servicio a cotizar con valor {a.Price:N0} menor al precio base {a.QuoteBasePrice:N0}.");
                }

                // 8. Datos que el cálculo en vivo toma de valores actuales
                var completados = turnos.Where(t => t.Status == AppointmentStatus.Completed).ToList();
                // T13: sin precio congelado = "precio histórico no disponible" (cuenta como 0; nunca el precio del catálogo)
                var sinPrecio = completados.Count(t => t.Price == null);
                foreach (var t in turnos.Where(t => t.Price == null && t.Status is AppointmentStatus.Completed or AppointmentStatus.InProgress))
                    hallazgos.Add($"Turno {t.DateTimeStart:yyyy-MM-dd HH:mm} ({t.AppointmentId}, {t.Status}): precio histórico no disponible (cuenta como 0).");
                var sinPrecioTodos = turnos.Count(t => t.Price == null);
                var demo = turnos.Count(t => t.Notes != null && t.Notes.Contains("[historial-demo]"));

                R("");
                R($"── {e.Name} ({e.Status}) · {b}");
                R($"   Turnos: {turnos.Count} (finalizados {completados.Count}, sin precio congelado {sinPrecio}, demo {demo})");
                R($"   Cobros: {pagosVig.Count} vigentes ({pagosVig.Sum(p => p.Amount):N0} + propinas {pagosVig.Sum(p => p.Tip):N0}), {pagos.Count - pagosVig.Count} anulados");
                R($"   Gastos: {gastos.Count(x => x.VoidedAt == null)} vigentes ({gastos.Where(x => x.VoidedAt == null).Sum(x => x.Amount):N0}), {gastos.Count(x => x.VoidedAt != null)} anulados, {gastos.Count(x => x.UpdatedAt != null)} editados");
                R($"   Cuadres de caja: {cuadres.Count} · Anticipos: {anticipos.Count(x => x.VoidedAt == null)} vigentes · Esquemas de pago: {perfiles}");
                if (conBitacora)
                    R($"   Cajas: {sesiones.Count} ({sesiones.Count(x => x.Status == CashSessionStatus.Closed)} cerradas) · Movimientos de caja: {movs.Count(x => x.VoidedAt == null)} vigentes · Pagos al equipo: {payouts.Count(x => x.VoidedAt == null)} vigentes · Ajustes: {docsAjuste.Count(x => x.VoidedAt == null)} vigentes · Ajustes posteriores: {posteriores.Count(x => x.VoidedAt == null)} vigentes");
                // Observación (no es hallazgo: el arqueo cerrado no cambia): cajas cerradas con diferencia y sin una explicación concreta
                foreach (var x in sesiones.Where(x => x.Status == CashSessionStatus.Closed && (x.Difference ?? 0) != 0
                                                      && (x.CloseNote?.Trim().Length ?? 0) < CajaService.MinNotaDiferencia).OrderBy(x => x.Number))
                    R($"   · Observación: CAJ-{x.Number:0000} cerró con diferencia {x.Difference:N0} y la nota \"{x.CloseNote}\" no la explica.");
                if (tarjetas.Count > 0)
                    R($"   Tarjetas de regalo: {tarjetas.Count} · saldo de clientes por redimir {tarjetas.Where(t => t.Origin == GiftCardOrigins.Sold).Sum(t => t.Balance):N0}");
                R(conBitacora ? $"   Bitácora: {cadena.Filas} registro(s), {(cadena.Integra ? "íntegra" : "ALTERADA")}" : "   Bitácora: aún no existe en esta base");
                R($"   Cierres: {vigentes.Count} vigentes ({string.Join(", ", vigentes.Select(c => $"{c.Code} {c.From:yyyy-MM-dd}→{c.To:yyyy-MM-dd}"))}), {cierres.Count - vigentes.Count} anulados");
                if (hallazgos.Count == 0) R("   Sin hallazgos.");
                foreach (var h in hallazgos) R($"   ⚠ {h}");
                hallazgosTotales += hallazgos.Count;

                // Huella: igual antes y después de una migración que no debe tocar datos
                huella.AppendLine($"empresa {b}");
                huella.AppendLine($"  turnos {turnos.Count} finalizados {completados.Count} produccion {completados.Sum(t => (t.Price ?? 0) + t.Extras):F0} sinprecio {sinPrecioTodos}");
                huella.AppendLine($"  cobros {pagos.Count} vigentes {pagosVig.Count} monto {pagosVig.Sum(p => p.Amount):F0} propina {pagosVig.Sum(p => p.Tip):F0}");
                huella.AppendLine($"  gastos {gastos.Count} vigentes {gastos.Count(x => x.VoidedAt == null)} anulados {gastos.Count(x => x.VoidedAt != null)} monto {gastos.Where(x => x.VoidedAt == null).Sum(x => x.Amount):F0}");
                huella.AppendLine($"  cuadres {cuadres.Count} contado {cuadres.Sum(c => c.Counted):F0} diferencia {cuadres.Sum(c => c.Difference):F0}");
                huella.AppendLine($"  anticipos {anticipos.Count} vigentes {anticipos.Count(x => x.VoidedAt == null)} monto {anticipos.Where(x => x.VoidedAt == null).Sum(x => x.Amount):F0}");
                if (conBitacora)
                {
                    huella.AppendLine($"  cajas {sesiones.Count} cerradas {sesiones.Count(x => x.Status == CashSessionStatus.Closed)} contado {sesiones.Sum(x => x.Counted ?? 0):F0} diferencia {sesiones.Sum(x => x.Difference ?? 0):F0}");
                    huella.AppendLine($"  movimientos {movs.Count} vigentes {movs.Count(x => x.VoidedAt == null)} entra {movs.Where(x => x.VoidedAt == null && x.Type == "In").Sum(x => x.Amount):F0} sale {movs.Where(x => x.VoidedAt == null && x.Type == "Out").Sum(x => x.Amount):F0}");
                    huella.AppendLine($"  pagos-equipo {payouts.Count} vigentes {payouts.Count(x => x.VoidedAt == null)} monto {payouts.Where(x => x.VoidedAt == null).Sum(x => x.Amount):F0}");
                    huella.AppendLine($"  ajustes {docsAjuste.Count} vigentes {docsAjuste.Count(x => x.VoidedAt == null)} ingreso {docsAjuste.Where(x => x.VoidedAt == null && x.Kind == AdjustmentKinds.Income).Sum(x => x.Amount):F0} gasto {docsAjuste.Where(x => x.VoidedAt == null && x.Kind == AdjustmentKinds.Expense).Sum(x => x.Amount):F0}");
                    huella.AppendLine($"  ajustes-posteriores {posteriores.Count} vigentes {posteriores.Count(x => x.VoidedAt == null)} monto {posteriores.Where(x => x.VoidedAt == null).Sum(x => x.Type == "Bono" ? x.Amount : -x.Amount):F0}");
                }
                // P5: solo si hay tarjetas (así la huella de los datos anteriores no cambia)
                if (tarjetas.Count > 0)
                    huella.AppendLine($"  tarjetas {tarjetas.Count} movimientos {movsSaldo.Count} saldo-clientes {tarjetas.Where(t => t.Origin == GiftCardOrigins.Sold).Sum(t => t.Balance):F0} vendido {movsSaldo.Where(m => m.Kind == GiftMovementKinds.Sale).Sum(m => m.Money):F0}");
                foreach (var c in cierres)
                    huella.AppendLine($"  {c.Code} {(c.VoidedAt == null ? "vigente" : "anulado")} {Hash(c)}");
            }

            R("");
            if (vacias > 0) R($"{vacias} empresa(s) sin turnos ni movimientos contables (no se listan).");
            R(hallazgosTotales == 0 ? "Resultado: sin hallazgos." : $"Resultado: {hallazgosTotales} hallazgo(s) para revisar (no se corrigió nada).");
            R("");
            R("Huella (para comparar antes y después de una migración):");
            reporte.Append(huella);

            Console.WriteLine(reporte.ToString());
            var iSalida = Array.IndexOf(args, "--salida");
            if (iSalida >= 0 && iSalida + 1 < args.Length)
            {
                await File.WriteAllTextAsync(args[iSalida + 1], huella.ToString());
                Console.WriteLine($"Huella guardada en {args[iSalida + 1]}");
            }
            return 0;
        }

        // Hash de la copia fija del cierre: totales, resumen, liquidaciones y líneas
        private static string Hash(PayClosure c)
        {
            var sb = new StringBuilder();
            sb.Append(c.Number).Append('|').Append(c.From.ToString("yyyy-MM-dd")).Append('|').Append(c.To.ToString("yyyy-MM-dd"))
              .Append('|').Append(c.Collected).Append('|').Append(c.Production).Append('|').Append(c.Tips).Append('|').Append(c.Expenses)
              .Append('|').Append(c.Payroll).Append('|').Append(c.Profit).Append('|').Append(c.SummaryJson);
            foreach (var w in c.Workers.OrderBy(w => w.Seq))
            {
                sb.Append("|W").Append(w.Seq).Append(w.UserId).Append(w.Total).Append(w.DetailJson);
                foreach (var l in w.Lines.OrderBy(l => l.Date).ThenBy(l => l.LineId))
                    sb.Append("|L").Append(l.AppointmentId).Append(l.Price).Append(l.Commission).Append(l.Tip);
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16].ToLowerInvariant();
        }
    }
}
