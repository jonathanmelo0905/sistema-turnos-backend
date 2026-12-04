using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AgendaApp.Context;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Finanzas 2 T16 (REGLAS-CONTABLES §11, decisión 15; OpenIA §8): exportación para el contador. Un ZIP con:
    //   - LEEME.md (ficha de la exportación), GUIA_CONTADOR.md (guía v1, recurso incrustado),
    //   - 15 CSV con una fila por hecho y su identificador de origen (los anulados van marcados, no se omiten),
    //   - diccionario_datos.csv (sale de las mismas definiciones de columnas que escriben los CSV: no se desfasa),
    //   - manifiesto.csv con filas, bytes y SHA-256 de cada archivo.
    // Formato: UTF-8 con BOM, ";" de separador, fechas ISO, horas en UTC con "Z", montos en pesos enteros sin símbolos ni
    // miles (los porcentajes con "." decimal), fórmulas neutralizadas (P-21). La exportación queda en la bitácora con el
    // hash del manifiesto. Sin datos personales: clientes por su identificador; documento y cuenta del equipo, enmascarados.
    public interface IExportacionContable
    {
        Task<(byte[] Zip, string Nombre, string HashManifiesto)> GenerarAsync(Guid businessId, Guid userId, DateTime from, DateTime to);
    }

    public class ExportacionContable : IExportacionContable
    {
        public const string VersionEsquema = "1.9";   // 1.9: servicios_produccion.turno_corregido (§5.6); 1.8: descuentos_turnos.motivo y registrado_por (cobro menor al valor, §5.5); 1.7: servicios_produccion.a_cotizar y precio_base; 1.6: servicio_corregido
        public const int MaxDias = 366;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly AgendaProDbContext _db;
        private readonly ICierresService _cierres;
        private readonly IAuditoria _audit;

        public ExportacionContable(AgendaProDbContext db, ICierresService cierres, IAuditoria audit)
        {
            _db = db;
            _cierres = cierres;
            _audit = audit;
        }

        // ── Definición de un archivo: columnas con su descripción (el diccionario) y cómo se llena cada una
        private sealed record Col<T>(string Nombre, string Descripcion, Func<T, object?> Valor);

        private sealed class Archivo
        {
            public string Nombre = "";
            public string Descripcion = "";
            public List<(string Col, string Desc)> Columnas = new();
            public List<List<object?>> Filas = new();
        }

        private static Archivo Tabla<T>(string nombre, string descripcion, IEnumerable<T> filas, params Col<T>[] columnas) => new()
        {
            Nombre = nombre,
            Descripcion = descripcion,
            Columnas = columnas.Select(c => (c.Nombre, c.Descripcion)).ToList(),
            Filas = filas.Select(f => columnas.Select(c => c.Valor(f)).ToList()).ToList()
        };

        public async Task<(byte[] Zip, string Nombre, string HashManifiesto)> GenerarAsync(Guid businessId, Guid userId, DateTime from, DateTime to)
        {
            from = from.Date; to = to.Date;
            if (to < from) (from, to) = (to, from);
            if ((to - from).TotalDays >= MaxDias) from = to.AddDays(-(MaxDias - 1));
            var hasta = to.AddDays(1);
            var desdeUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(from, DateTimeKind.Unspecified), FechaColombia.Zona);
            var hastaUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(hasta, DateTimeKind.Unspecified), FechaColombia.Zona);

            var empresa = await _db.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)
                .Select(b => new { b.Name, b.TaxId }).FirstAsync();
            var personas = await _db.Users.AsNoTracking().Where(u => u.BusinessId == businessId).ToDictionaryAsync(u => u.UserId, u => u.Name);
            string? Nombre(Guid? id) => id is Guid g ? personas.GetValueOrDefault(g) : null;
            var categorias = await _db.ExpenseCategories.AsNoTracking().Where(c => c.BusinessId == businessId).ToDictionaryAsync(c => c.CategoryId, c => c.Name);
            var sesiones = await _db.CashSessions.AsNoTracking().Where(s => s.BusinessId == businessId)
                .Select(s => new { s.CashSessionId, s.Number }).ToDictionaryAsync(s => s.CashSessionId, s => $"CAJ-{s.Number:0000}");
            string? Caja(Guid? id) => id is Guid g ? sesiones.GetValueOrDefault(g) : null;
            var cierresTodos = await _db.PayClosures.AsNoTracking().Where(c => c.BusinessId == businessId)
                .Select(c => new { c.ClosureId, c.Number, c.From, c.To, c.VoidedAt, c.ReplacedByClosureId }).ToListAsync();
            var codCierre = cierresTodos.ToDictionary(c => c.ClosureId, c => $"CIE-{c.Number:0000}");
            string? Cierre(Guid? id) => id is Guid g ? codCierre.GetValueOrDefault(g) : null;
            var vigentes = cierresTodos.Where(c => c.VoidedAt == null && c.ReplacedByClosureId == null).Select(c => c.ClosureId).ToHashSet();
            static string Estado(DateTime? anulado) => anulado == null ? "vigente" : "anulado";

            var archivos = new List<Archivo>();

            // 1. Resumen del periodo (concilia con los detalles: la columna "concilia_con" dice contra qué archivo y filtro)
            var r = await _cierres.ResumenAsync(businessId, from, to);
            var t = r.Totals;
            var resumen = new List<(string Concepto, object? Valor, string Formula, string Concilia)>
            {
                ("Producción (servicios atendidos)", t.Production, "Precio neto + adicionales vigentes de los servicios finalizados, por fecha del servicio", "servicios_produccion.csv: suma de total"),
                ("Servicios cobrados", t.ServicesCollected, "Importe vigente de los cobros, por fecha del pago (sin propinas)", "cobros.csv: suma de importe con estado vigente"),
                ("Propinas", t.Tips, "Propinas vigentes de los cobros, por fecha del pago (son del equipo, no ingreso)", "cobros.csv: suma de propina con estado vigente"),
                ("Dinero recibido", t.MoneyReceived, "Servicios cobrados − cobrado con saldo de tarjetas + venta neta de tarjetas de regalo − devoluciones de saldo + propinas", "cobros.csv (importe + propina vigentes, sin medio Saldo) + movimientos_saldo.csv (dinero de Sale − SaleVoid − Refund)"),
                ("Venta de tarjetas de regalo (saldo emitido)", t.StoredValueSold, "Ventas menos ventas anuladas, por fecha de la venta. Es un pasivo, no un ingreso", "movimientos_saldo.csv: dinero de tipo Sale − SaleVoid"),
                ("Servicios cobrados con saldo", t.StoredValueRedeemed, "Parte de los servicios cobrados pagada con tarjeta de regalo (medio Saldo): no es dinero nuevo", "cobros.csv: medio Saldo vigente"),
                ("Devoluciones de saldo", t.StoredValueRefunded, "Saldo no usado devuelto en dinero, por fecha", "movimientos_saldo.csv: dinero de tipo Refund"),
                ("Ingreso por saldo vencido", t.StoredValueBreakage, "Saldo vencido que el dueño decidió reconocer como ingreso (nunca automático)", "movimientos_saldo.csv: ExpireDecision con decisión Breakage"),
                ("Saldo de clientes por redimir", t.CustomerBalance, "Saldo de las tarjetas de regalo vendidas al final del periodo (pasivo). Las promocionales no cuentan", "movimientos_saldo.csv: suma de monto de las tarjetas vendidas hasta el fin del periodo"),
                ("Ajustes de ingresos de periodos anteriores", t.AdjustmentsIncome, "Documentos de ajuste de ingreso vigentes, por su fecha", "ajustes_y_rectificaciones.csv: tipo Ajuste de ingreso vigente"),
                ("Gastos", t.Expenses, "Gastos vigentes, por fecha del gasto", "gastos.csv: suma de valor con estado vigente"),
                ("Ajustes de gastos de periodos anteriores", t.AdjustmentsExpense, "Documentos de ajuste de gasto vigentes, por su fecha", "ajustes_y_rectificaciones.csv: tipo Ajuste de gasto vigente"),
                ("Costo del equipo" + (r.PayrollFromClosures ? "" : " (estimado)"), t.Payroll,
                    r.PayrollFromClosures ? "El del cierre que cubre exactamente el periodo" : "Estimado con los esquemas de pago vigentes de cada fecha (no hay un cierre que cubra exactamente el periodo)",
                    r.PayrollFromClosures ? "liquidaciones_personal.csv: costo de las del cierre vigente" : "costo_equipo_periodo.csv: suma de costo"),
                ("Cobros al trabajador (recuperaciones)", t.Recoveries, "Compras y daños descontados al trabajador", "—"),
                ("Resultado operativo (base caja)", t.OperatingResult, "Servicios cobrados + ingreso por saldo vencido + ajustes de ingreso − gastos − ajustes de gasto − costo del equipo + recuperaciones. Antes de impuestos, seguridad social, depreciación y costo de ventas", "—"),
                ("Margen operativo %", t.OperatingMargin, "Resultado operativo ÷ servicios cobrados × 100", "—"),
                ("Por cobrar a clientes", t.UnpaidAmount, "Saldo de los servicios del periodo sin cortesías ni 'no pagó'", "servicios_produccion.csv: total − cobrado"),
                ("Total de cartera pendiente", t.ReceivablesTotal, "Por cobrar a clientes + marcados como no pagó: los dos siguen siendo cuentas por cobrar", "servicios_produccion.csv: total − cobrado, sin cortesías"),
                ("Marcados como no pagó (cartera)", t.WrittenOff, "Saldo de los servicios que el negocio marcó 'no pagó'. Sigue siendo cartera: el deterioro o castigo lo decide el contador", "servicios_produccion.csv: estado_cobro Unpaid"),
                ("Cobros de servicios de periodos anteriores", t.CollectedPriorPeriods, "Parte de los servicios cobrados cuyo servicio es de antes del periodo", "cobros.csv: fecha_servicio anterior al periodo"),
                ("Regularizaciones", t.Regularized, "Parte de los servicios cobrados registrada tarde con motivo y autorización", "cobros.csv: regularizacion = sí"),
                ("Base de la comisión", Es_(r.CommissionBasis), "Sobre lo cobrado, sobre lo atendido o Mixta (según la fecha o la persona)", "—"),
                ("Periodo reabierto", r.Reopened.Count == 0 ? "no" : string.Join(", ", r.Reopened.Select(x => x.Code)), "Cierres anulados que cubrían parte del periodo", "ajustes_y_rectificaciones.csv: tipo Anulación de cierre")
            };
            archivos.Add(Tabla("resumen_periodo.csv", "Las cifras del periodo con su fórmula y contra qué detalle concilian (REGLAS-CONTABLES §3).", resumen,
                new Col<(string Concepto, object? Valor, string Formula, string Concilia)>("concepto", "Nombre de la cifra", x => x.Concepto),
                new("valor", "Valor en pesos (el margen en porcentaje)", x => x.Valor),
                new("formula", "Cómo se calcula y qué fecha decide el periodo", x => x.Formula),
                new("concilia_con", "Archivo y filtro cuya suma da este valor", x => x.Concilia)));

            // 2. Servicios (producción): finalizados con fecha del servicio en el periodo
            var servicios = await _db.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.Status == AppointmentStatus.Completed && a.DateTimeStart >= from && a.DateTimeStart < hasta)
                .OrderBy(a => a.DateTimeStart)
                .Select(a => new
                {
                    a.AppointmentId, a.DateTimeStart, a.UserId, a.ClientId, Servicio = a.Service.Name, a.ListPrice, a.ValleyDiscountPct, a.Price,
                    a.ChargeStatus, a.ChargeNote, a.IsQuoted, a.QuoteBasePrice,
                    Adicionales = a.Extras.Where(x => x.VoidedAt == null).Sum(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0,
                    Cobrado = a.Payments.Where(p => p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0,
                    Corregido = _db.AppointmentHistory.Any(h => h.AppointmentId == a.AppointmentId && h.Action == "ServiceCorrected"),
                    TurnoCorregido = _db.AppointmentHistory.Any(h => h.AppointmentId == a.AppointmentId && h.Action == "PastCorrected")
                }).ToListAsync();
            archivos.Add(Tabla("servicios_produccion.csv", "Servicios finalizados del periodo (por fecha del servicio): la producción.", servicios,
                new("cita_id", "Identificador del servicio (cita) en Azuenda", x => x.AppointmentId),
                new("fecha_servicio", "Fecha del servicio (hora de Colombia)", x => Fecha(x.DateTimeStart)),
                new("hora_servicio", "Hora de inicio (Colombia)", x => x.DateTimeStart.ToString("HH:mm", Inv)),
                new("persona_id", "Quien atendió", x => x.UserId),
                new("persona", "Nombre de quien atendió", x => Nombre(x.UserId)),
                new("cliente_id", "Identificador del cliente (sin datos personales)", x => x.ClientId),
                new("servicio", "Servicio", x => x.Servicio),
                new("precio_lista", "Precio de lista congelado al reservar", x => x.ListPrice),
                new("descuento_valle_pct", "Descuento de Horas Valle aplicado, en %", x => x.ValleyDiscountPct),
                new("precio_neto", "Precio neto congelado (vacío = precio histórico no disponible, cuenta 0)", x => x.Price),
                new("adicionales", "Adicionales vigentes vendidos en el servicio", x => x.Adicionales),
                new("total", "precio_neto + adicionales", x => (x.Price ?? 0) + x.Adicionales),
                new("cobrado", "Importe vigente cobrado de este servicio (de cualquier fecha)", x => x.Cobrado),
                new("estado_cobro", "Decisión sobre el saldo: Queda pendiente (el cliente debe), Cortesía, No pagó (sigue siendo cartera) o vacío", x => Es_(x.ChargeStatus)),
                new("nota_cobro", "Motivo de la decisión", x => x.ChargeNote),
                new("servicio_corregido", "Sí si el servicio se corrigió después de finalizar (motivo en bitacora.csv, entidad Appointment, acción Correct)", x => x.Corregido ? "Sí" : "No"),
                new("a_cotizar", "Sí si el servicio era a cotizar: el valor se fijó al cobrar (entidad Appointment, acción Quote en bitacora.csv)", x => x.IsQuoted ? "Sí" : "No"),
                new("precio_base", "Precio base (mínimo) de un servicio a cotizar; vacío si no lo era", x => x.QuoteBasePrice),
                new("turno_corregido", "Sí si después de atendido se corrigió quién lo atendió, la fecha o si se atendió (REGLAS §5.6; motivo en bitacora.csv, entidad Appointment, acción Correct)", x => x.TurnoCorregido ? "Sí" : "No")));

            // 3. Cobros: por fecha del pago, vigentes y anulados
            var cobros = await _db.AppointmentPayments.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.PaidOn >= from && p.PaidOn <= to)
                .OrderBy(p => p.PaidOn).ThenBy(p => p.CreatedAt)
                .Select(p => new
                {
                    p.PaymentId, p.AppointmentId, Servicio = p.Appointment.DateTimeStart, PersonaServicio = p.Appointment.UserId, p.PaidOn, p.CreatedAt,
                    p.Method, p.Amount, p.Tip, p.TipStatus, p.Reference, p.CashSessionId, p.CountedInSessionId, p.WithoutCash,
                    p.RegularizationNote, p.RecordedByUserId, p.VoidedAt, p.VoidReason,
                    Tarjeta = _db.GiftCards.Where(g => g.GiftCardId == p.GiftCardId).Select(g => g.Code).FirstOrDefault()
                }).ToListAsync();
            archivos.Add(Tabla("cobros.csv", "Cobros de servicios por fecha del pago, vigentes y anulados.", cobros,
                new("cobro_id", "Identificador del cobro", x => x.PaymentId),
                new("cita_id", "Servicio cobrado (servicios_produccion.cita_id si es del periodo)", x => x.AppointmentId),
                new("fecha_servicio", "Fecha del servicio (Colombia)", x => Fecha(x.Servicio)),
                new("fecha_pago", "Fecha real del pago: decide el periodo", x => Fecha(x.PaidOn)),
                new("registrado_utc", "Cuándo se registró (hora del servidor, UTC)", x => Utc(x.CreatedAt)),
                new("medio", "Medio de pago", x => x.Method),
                new("importe", "Importe aplicado al servicio (sin propina)", x => x.Amount),
                new("propina", "Propina del cobro", x => x.Tip),
                new("estado_propina", "En custodia (se paga en la liquidación) o Entregada en el momento", x => x.Tip > 0 ? Es_(x.TipStatus) : null),
                new("referencia", "Referencia de la transacción", x => x.Reference),
                new("sesion_caja", "Caja donde quedó el dinero (CAJ-0000)", x => Caja(x.CashSessionId)),
                new("contado_en_caja", "Regularización ya contada en una caja cerrada", x => Caja(x.CountedInSessionId)),
                new("sin_caja", "Cobrado en modo contingencia sin caja abierta", x => SiNo(x.WithoutCash)),
                new("regularizacion", "Pago de otro día registrado tarde, con motivo", x => SiNo(x.RegularizationNote != null)),
                new("persona_servicio", "Quien atendió el servicio", x => Nombre(x.PersonaServicio)),
                new("registrado_por", "Quien registró el cobro", x => Nombre(x.RecordedByUserId)),
                new("estado", "vigente o anulado", x => Estado(x.VoidedAt)),
                new("anulado_utc", "Cuándo se anuló", x => Utc(x.VoidedAt)),
                new("motivo_anulacion", "Motivo de la anulación", x => x.VoidReason),
                new("tarjeta_regalo", "Con medio Saldo: código de la tarjeta de regalo usada (tarjetas_regalo.csv)", x => x.Tarjeta)));

            // 3b. Tarjetas de regalo (P5): todas las de la empresa con su saldo actual, y su libro de movimientos del periodo
            var tarjetas = await _db.GiftCards.AsNoTracking().Where(g => g.BusinessId == businessId).OrderBy(g => g.CreatedAt)
                .Select(g => new { g.GiftCardId, g.Code, g.Kind, g.Origin, g.ServiceName, g.FaceValue, g.Balance, g.Status, g.SoldOn, g.ExpiresOn,
                    g.BuyerClientId, g.HolderClientId, g.CreatedAt, g.TermsVersion }).ToListAsync();
            archivos.Add(Tabla("tarjetas_regalo.csv", "Tarjetas de regalo con su estado y saldo actuales. Las vendidas son saldo de clientes (pasivo); las promocionales no.", tarjetas,
                new("tarjeta_id", "Identificador de la tarjeta", x => x.GiftCardId),
                new("codigo", "Código impreso (XXXX-XXXX-XXXX)", x => x.Code),
                new("tipo", "Value (monto) o Service (un servicio por su valor congelado)", x => x.Kind),
                new("origen", "Sold (vendida: pasivo) o Promotional (regalo sin venta: descuento al usarse)", x => x.Origin),
                new("servicio", "Servicio que cubre (tipo Service)", x => x.ServiceName),
                new("valor", "Valor al venderla o entregarla", x => x.FaceValue),
                new("saldo_actual", "Saldo hoy (suma de sus movimientos)", x => x.Balance),
                new("estado", "Available, Active, PartiallyUsed, Used, Expired (pendiente de decisión), Breakage, Refunded, Voided o Cancelled", x => x.Status),
                new("fecha_venta", "Día de la venta o entrega", x => x.SoldOn is DateTime d ? Fecha(d) : null),
                new("vence", "Último día de uso", x => x.ExpiresOn is DateTime d ? Fecha(d) : null),
                new("comprador_id", "Cliente que la compró (si se registró)", x => x.BuyerClientId),
                new("titular_id", "Nominativa: único cliente que la puede usar (vacío = al portador)", x => x.HolderClientId),
                new("creada_utc", "Cuándo se creó (UTC)", x => Utc(x.CreatedAt)),
                new("version_terminos", "Versión de los términos aceptados", x => x.TermsVersion)));

            var movsSaldo = await _db.GiftCardMovements.AsNoTracking().Where(m => m.BusinessId == businessId && m.OccurredOn >= from && m.OccurredOn <= to)
                .OrderBy(m => m.CreatedAt)
                .Select(m => new { m.MovementId, m.GiftCardId, Codigo = m.GiftCard.Code, Origen = m.GiftCard.Origin, m.Kind, m.Amount, m.BalanceAfter, m.Money,
                    m.Method, m.Reference, m.CashSessionId, m.PaymentId, m.AppointmentId, m.Decision, m.ReversesMovementId, m.OccurredOn, m.CreatedAt, m.ByUserId, m.Reason })
                .ToListAsync();
            archivos.Add(Tabla("movimientos_saldo.csv", "Libro del saldo de las tarjetas de regalo (solo inserción), por fecha del hecho. Las correcciones son filas nuevas.", movsSaldo,
                new("movimiento_id", "Identificador del movimiento", x => x.MovementId),
                new("tarjeta_id", "Tarjeta (tarjetas_regalo.csv)", x => x.GiftCardId),
                new("codigo", "Código de la tarjeta", x => x.Codigo),
                new("origen", "Sold o Promotional (solo las Sold son saldo de clientes)", x => x.Origen),
                new("tipo", "Issue, Sale, Deliver, Redeem, RedeemReversal, Refund, SaleVoid, Expire, ExpireDecision o Cancel", x => x.Kind),
                new("monto", "Cambio del saldo (+ suma, − resta)", x => x.Amount),
                new("saldo_resultante", "Saldo que quedó", x => x.BalanceAfter),
                new("dinero", "Dinero que entró (Sale) o salió (Refund, SaleVoid)", x => x.Money),
                new("medio", "Medio del dinero", x => x.Method),
                new("referencia", "Referencia", x => x.Reference),
                new("sesion_caja", "Caja donde quedó el dinero (CAJ-0000)", x => Caja(x.CashSessionId)),
                new("cobro_id", "Uso: el cobro con medio Saldo (cobros.csv)", x => x.PaymentId),
                new("cita_id", "Uso: el servicio", x => x.AppointmentId),
                new("decision", "Vencimiento: Breakage (ingreso) o Reactivate", x => x.Decision),
                new("revierte", "Movimiento que este revierte", x => x.ReversesMovementId),
                new("fecha", "Fecha del hecho (Colombia): decide el periodo", x => Fecha(x.OccurredOn)),
                new("registrado_utc", "Cuándo se registró (UTC)", x => Utc(x.CreatedAt)),
                new("registrado_por", "Quién", x => Nombre(x.ByUserId)),
                new("motivo", "Motivo", x => x.Reason)));

            // 3c. Descuentos de los servicios del periodo (una línea por descuento, REGLAS §5.3)
            var descuentos = await _db.AppointmentDiscounts.AsNoTracking()
                .Where(d => d.BusinessId == businessId && d.Appointment.DateTimeStart >= from && d.Appointment.DateTimeStart < hasta)
                .OrderBy(d => d.CreatedAt)
                .Select(d => new { d.AppointmentDiscountId, d.AppointmentId, Servicio = d.Appointment.DateTimeStart, d.Origin, d.Pct, d.Amount, d.BusinessAbsorbs,
                    Promo = _db.Promotions.Where(x => x.PromotionId == d.PromotionId).Select(x => x.Name).FirstOrDefault(),
                    Tarjeta = _db.GiftCards.Where(x => x.GiftCardId == d.GiftCardId).Select(x => x.Code).FirstOrDefault(),
                    d.CreatedAt, d.VoidedAt, d.VoidReason, d.Note, d.CreatedByUserId }).ToListAsync();
            archivos.Add(Tabla("descuentos_turnos.csv", "Descuentos de los servicios del periodo (por fecha del servicio): precio de lista − descuentos vigentes = precio neto.", descuentos,
                new("descuento_id", "Identificador de la línea", x => x.AppointmentDiscountId),
                new("cita_id", "Servicio (servicios_produccion.cita_id)", x => x.AppointmentId),
                new("fecha_servicio", "Fecha del servicio (Colombia)", x => Fecha(x.Servicio)),
                new("origen", "Valley (Horas Valle), Promotion, GiftPromo (regalo promocional) o Manual", x => x.Origin),
                new("porcentaje", "% aplicado, si es por porcentaje", x => x.Pct),
                new("monto", "Descuento en pesos", x => x.Amount),
                new("asume_negocio", "El negocio asume el descuento: la comisión va sobre el precio de lista", x => SiNo(x.BusinessAbsorbs)),
                new("promocion", "Promoción aplicada", x => x.Promo),
                new("tarjeta_regalo", "Tarjeta promocional usada", x => x.Tarjeta),
                new("motivo", "Manual (cobro menor al valor del servicio, REGLAS §5.5): por qué el servicio valió menos", x => x.Note),
                new("registrado_por", "Quién aplicó el descuento manual", x => x.Origin == DiscountOrigins.Manual ? Nombre(x.CreatedByUserId) : null),
                new("estado", "vigente o anulado (al recotizar el turno o al quitar el descuento manual)", x => Estado(x.VoidedAt)),
                new("motivo_anulacion", "Por qué se anuló", x => x.VoidReason)));

            // 4. Propinas (una fila por cobro con propina)
            var lineasPropina = await _db.PayClosureLines.AsNoTracking()
                .Where(l => l.Worker.BusinessId == businessId && l.Tip > 0)
                .Select(l => new { l.AppointmentId, l.PaymentId, l.Worker.ClosureId }).ToListAsync();
            Guid? CierrePropina(Guid pago, Guid cita) =>
                lineasPropina.FirstOrDefault(l => vigentes.Contains(l.ClosureId) && (l.PaymentId == pago || (l.PaymentId == null && l.AppointmentId == cita)))?.ClosureId;
            archivos.Add(Tabla("propinas.csv", "Propinas por cobro: de quién son, si quedaron en custodia o se entregaron, y en qué cierre se pagaron.",
                cobros.Where(c => c.Tip > 0),
                new("cobro_id", "Cobro que trajo la propina (cobros.cobro_id)", x => x.PaymentId),
                new("cita_id", "Servicio", x => x.AppointmentId),
                new("fecha_pago", "Fecha del pago", x => Fecha(x.PaidOn)),
                new("persona_id", "A quién pertenece (quien atendió)", x => x.PersonaServicio),
                new("persona", "Nombre", x => Nombre(x.PersonaServicio)),
                new("propina", "Valor", x => x.Tip),
                new("medio", "Medio", x => x.Method),
                new("estado_propina", "Entregada en el momento; En custodia (pendiente de pagar); o Pagada en la liquidación (en custodia y ya incluida en un cierre vigente)", x =>
                    x.TipStatus == TipStatuses.Delivered ? Es_(x.TipStatus) : CierrePropina(x.PaymentId, x.AppointmentId) != null ? "Pagada en la liquidación" : Es_(x.TipStatus)),
                new("pagada_en_cierre", "Cierre vigente cuya liquidación incluyó la propina", x => Cierre(CierrePropina(x.PaymentId, x.AppointmentId))),
                new("estado", "vigente o anulado (el del cobro)", x => Estado(x.VoidedAt))));

            // 5. Gastos
            var gastos = await _db.Expenses.AsNoTracking().Where(e => e.BusinessId == businessId && e.Date >= from && e.Date <= to)
                .OrderBy(e => e.Date).ThenBy(e => e.CreatedAt).ToListAsync();
            archivos.Add(Tabla("gastos.csv", "Gastos por fecha del gasto, vigentes y anulados.", gastos,
                new("gasto_id", "Identificador del gasto", x => x.ExpenseId),
                new("fecha", "Fecha del gasto: decide el periodo", x => Fecha(x.Date)),
                new("registrado_utc", "Cuándo se registró (UTC)", x => Utc(x.CreatedAt)),
                new("categoria", "Categoría", x => categorias.GetValueOrDefault(x.CategoryId)),
                new("concepto", "Concepto", x => x.Concept),
                new("proveedor", "Proveedor", x => x.Supplier),
                new("valor", "Valor", x => x.Amount),
                new("medio", "Medio de pago", x => x.Method),
                new("referencia", "Referencia o número de factura", x => x.Reference),
                new("sesion_caja", "Caja de la que salió (si fue en efectivo)", x => Caja(x.CashSessionId)),
                new("soporte", "Azuenda no guarda el soporte (factura): el negocio lo conserva aparte", _ => "no adjunto"),
                new("nota", "Nota", x => x.Note),
                new("editado_utc", "Última edición (si la hubo)", x => Utc(x.UpdatedAt)),
                new("registrado_por", "Quien lo registró", x => Nombre(x.RecordedByUserId)),
                new("estado", "vigente o anulado", x => Estado(x.VoidedAt)),
                new("motivo_anulacion", "Motivo de la anulación", x => x.VoidReason)));

            // 6. Liquidaciones del personal: de los cierres que se cruzan con el periodo (todos sus estados)
            var cierresRango = cierresTodos.Where(c => c.From <= to && c.To >= from).Select(c => c.ClosureId).ToList();
            var liquidaciones = await _db.PayClosureWorkers.AsNoTracking().Where(w => cierresRango.Contains(w.ClosureId))
                .OrderBy(w => w.Closure.Number).ThenBy(w => w.Seq)
                .Select(w => new
                {
                    w.ClosureWorkerId, w.ClosureId, w.Closure.Number, w.Closure.From, w.Closure.To, w.Closure.VoidedAt, w.Closure.ReplacedByClosureId,
                    w.Closure.ReplacesClosureId, w.Closure.IsHistorical, w.Seq, w.UserId, w.WorkerName, w.Scheme, w.Services, w.Production, w.DetailJson,
                    w.Base, w.Variable, w.Tips, w.Bonuses, w.Deductions, w.Advances, w.Total,
                    Pagado = _db.WorkerPayouts.Where(p => p.ClosureWorkerId == w.ClosureWorkerId && p.VoidedAt == null).Sum(p => (decimal?)p.Amount) ?? 0
                }).ToListAsync();
            archivos.Add(Tabla("liquidaciones_personal.csv", "Liquidación del periodo de cada persona en los cierres que se cruzan con el periodo (vigentes, anulados y reemplazados).", liquidaciones,
                new("comprobante", "Comprobante de liquidación (interno): CIE-0000-00", x => $"CIE-{x.Number:0000}-{x.Seq:00}"),
                new("liquidacion_id", "Identificador de la liquidación", x => x.ClosureWorkerId),
                new("cierre", "Cierre de periodo", x => $"CIE-{x.Number:0000}"),
                new("cierre_desde", "Inicio del periodo del cierre", x => Fecha(x.From)),
                new("cierre_hasta", "Fin del periodo del cierre", x => Fecha(x.To)),
                new("estado_cierre", "vigente, anulado o reemplazado (por un cierre rectificativo)", x => x.VoidedAt != null ? "anulado" : x.ReplacedByClosureId != null ? "reemplazado" : "vigente"),
                new("rectifica_a", "Cierre que este rectifica", x => Cierre(x.ReplacesClosureId)),
                new("reemplazado_por", "Cierre que lo reemplazó", x => Cierre(x.ReplacedByClosureId)),
                new("reconstruido", "Cierre de antes de registrar cobros y gastos (histórico)", x => SiNo(x.IsHistorical)),
                new("persona_id", "Persona", x => x.UserId),
                new("persona", "Nombre al cerrar", x => x.WorkerName),
                new("esquema", "Tipo de esquema de pago aplicado", x => Es_(x.Scheme)),
                new("esquema_detalle", "El esquema con sus valores (base mensual, porcentajes) y sus cambios por fecha", x => Detalle(x.DetailJson)?.SchemeText),
                new("servicios", "Servicios liquidados", x => x.Services),
                new("produccion", "Producción liquidada", x => x.Production),
                new("base", "Base prorrateada", x => x.Base),
                new("calculo_base", "Cómo se llegó a la base (base mensual × parte del mes)", x => Detalle(x.DetailJson)?.BaseText),
                new("variable", "Comisión o variable", x => x.Variable),
                new("calculo_variable", "Cómo se llegó a la comisión o variable", x => Detalle(x.DetailJson)?.VariableText),
                new("propinas", "Propinas en custodia que se pagan aquí", x => x.Tips),
                new("bonos", "Bonos", x => x.Bonuses),
                new("descuentos", "Descuentos de remuneración (multas y otros); los cobros al trabajador (compras, daños) van aparte, en el comprobante", x => x.Deductions),
                new("anticipos", "Anticipos aplicados en esta liquidación", x => x.Advances),
                new("costo", "Costo del equipo de esta persona: base + variable + bonos − descuentos de remuneración", x => x.Base + x.Variable + x.Bonuses - x.Deductions),
                new("total", "Total a pagar (nunca menor que cero)", x => x.Total),
                new("pagado", "Pagos vigentes registrados (pagos_personal.csv)", x => x.Pagado),
                new("pendiente", "Total − pagado (0 si el cierre está anulado o reemplazado)", x => x.VoidedAt != null || x.ReplacedByClosureId != null ? 0 : Math.Max(0, x.Total - x.Pagado))));

            // 6b. Costo del equipo del periodo, persona por persona (cómo se llega al costo estimado del resumen)
            var estimado = (await _cierres.LiquidarAsync(businessId, from, to)).Where(e => e.Services > 0 || e.Cost != 0).OrderBy(e => e.Name).ToList();
            var usaCierre = r.PayrollFromClosures;
            archivos.Add(Tabla("costo_equipo_periodo.csv",
                "Cálculo del costo del equipo del periodo exportado, persona por persona: base prorrateada por los días del periodo y comisión sobre su producción. " +
                "Si el periodo coincide con un cierre, el resumen usa el costo del cierre (liquidaciones_personal.csv) y esta tabla queda como referencia.", estimado,
                new("persona_id", "Persona", x => x.UserId),
                new("persona", "Nombre", x => x.Name),
                new("esquema", "Esquema de pago vigente en el periodo (con sus cambios por fecha)", x => x.SchemeText),
                new("base_comision", "Sobre lo cobrado, Sobre lo atendido o Mixta (cambió de base dentro del periodo)", x => Es_(x.CommissionBase)),
                new("factor_prorrateo", "Proporción del mes que cubre el periodo (días del periodo ÷ días del mes)", x => x.Factor),
                new("base_prorrateada", "Base fija del periodo", x => x.Base),
                new("calculo_base", "Cómo se prorrateó la base", x => x.BaseText),
                new("servicios", "Servicios del periodo", x => x.Services),
                new("produccion", "Producción de la persona en el periodo", x => x.Production),
                new("variable", "Comisión o variable", x => x.Variable),
                new("calculo_variable", "Cómo se calculó la comisión (porcentajes y tramos)", x => x.VariableText),
                new("bonos", "Bonos", x => x.Bonuses),
                new("descuentos", "Descuentos de remuneración", x => x.Deductions),
                new("costo", "base_prorrateada + variable + bonos − descuentos", x => x.Cost),
                new("usado_en_resumen", "sí: la suma de esta columna es el costo del equipo del resumen; no: el resumen usa el cierre", _ => SiNo(!usaCierre))));

            // 7. Anticipos
            var anticipos = await _db.WorkerAdvances.AsNoTracking().Where(a => a.BusinessId == businessId && a.Date >= from && a.Date <= to)
                .OrderBy(a => a.Date).ThenBy(a => a.CreatedAt)
                .Select(a => new
                {
                    a.AdvanceId, a.Date, a.CreatedAt, a.UserId, a.Amount, a.Method, a.Note, a.CashSessionId, a.WorkerConsent, a.ConsentNote,
                    a.RecordedByUserId, a.VoidedAt, a.VoidReason,
                    Aplicado = _db.WorkerAdvanceApplications.Where(x => x.AdvanceId == a.AdvanceId
                        && _db.PayClosures.Any(c => c.ClosureId == x.ClosureId && c.VoidedAt == null && c.ReplacedByClosureId == null)).Sum(x => (decimal?)x.Amount) ?? 0
                }).ToListAsync();
            archivos.Add(Tabla("anticipos.csv", "Anticipos al equipo por fecha, con lo ya descontado en liquidaciones vigentes.", anticipos,
                new("anticipo_id", "Identificador", x => x.AdvanceId),
                new("fecha", "Fecha del anticipo", x => Fecha(x.Date)),
                new("registrado_utc", "Cuándo se registró (UTC)", x => Utc(x.CreatedAt)),
                new("persona_id", "Persona", x => x.UserId),
                new("persona", "Nombre", x => Nombre(x.UserId)),
                new("valor", "Valor", x => x.Amount),
                new("medio", "Medio", x => x.Method),
                new("sesion_caja", "Caja de la que salió (efectivo)", x => Caja(x.CashSessionId)),
                new("autorizacion_trabajador", "La persona autorizó descontarlo de su pago", x => SiNo(x.WorkerConsent)),
                new("aplicado", "Descontado en liquidaciones de cierres vigentes", x => x.Aplicado),
                new("pendiente", "Lo que falta descontar (pasa a la siguiente liquidación)", x => x.VoidedAt != null ? 0 : Math.Max(0, x.Amount - x.Aplicado)),
                new("nota", "Nota", x => x.Note),
                new("registrado_por", "Quien lo registró", x => Nombre(x.RecordedByUserId)),
                new("estado", "vigente o anulado", x => Estado(x.VoidedAt)),
                new("motivo_anulacion", "Motivo", x => x.VoidReason)));

            // 8. Pagos al personal (pagos de las liquidaciones)
            var pagos = await _db.WorkerPayouts.AsNoTracking().Where(p => p.BusinessId == businessId && p.PaidOn >= from && p.PaidOn <= to)
                .OrderBy(p => p.PaidOn).ThenBy(p => p.CreatedAt)
                .Select(p => new
                {
                    p.PayoutId, p.ClosureWorkerId, Numero = _db.PayClosureWorkers.Where(w => w.ClosureWorkerId == p.ClosureWorkerId).Select(w => w.Closure.Number).FirstOrDefault(),
                    Seq = _db.PayClosureWorkers.Where(w => w.ClosureWorkerId == p.ClosureWorkerId).Select(w => w.Seq).FirstOrDefault(),
                    p.UserId, p.PaidOn, p.CreatedAt, p.Amount, p.Method, p.Reference, p.IsRetroactive, p.CashSessionId, p.Note, p.RecordedByUserId, p.VoidedAt, p.VoidReason, p.Source
                }).ToListAsync();
            archivos.Add(Tabla("pagos_personal.csv", "Pagos de las liquidaciones por fecha del pago.", pagos,
                new("pago_id", "Identificador", x => x.PayoutId),
                new("comprobante", "Comprobante de liquidación que paga", x => $"CIE-{x.Numero:0000}-{x.Seq:00}"),
                new("liquidacion_id", "liquidaciones_personal.liquidacion_id", x => x.ClosureWorkerId),
                new("persona_id", "Persona", x => x.UserId),
                new("persona", "Nombre", x => Nombre(x.UserId)),
                new("fecha_pago", "Fecha del pago", x => Fecha(x.PaidOn)),
                new("registrado_utc", "Cuándo se registró (UTC)", x => Utc(x.CreatedAt)),
                new("valor", "Valor", x => x.Amount),
                new("medio", "Medio", x => x.Method),
                new("referencia", "Referencia", x => x.Reference),
                new("retroactivo", "Pago hecho antes de usar Azuenda, registrado después", x => SiNo(x.IsRetroactive)),
                new("sesion_caja", "Caja de la que salió (efectivo de hoy)", x => Caja(x.CashSessionId)),
                new("origen", "De dónde salió la plata: la dueña (de lo que recibió en el cuadre), la caja o las cuentas de la empresa", x => PayoutSources.Nombre(x.Source)),
                new("nota", "Nota", x => x.Note),
                new("registrado_por", "Quien lo registró", x => Nombre(x.RecordedByUserId)),
                new("estado", "vigente o anulado", x => Estado(x.VoidedAt)),
                new("motivo_anulacion", "Motivo", x => x.VoidReason)));

            // 9. Sesiones de caja
            var primeraCaja = await _db.CashSessions.AsNoTracking().Where(s => s.BusinessId == businessId).MinAsync(s => (int?)s.Number) ?? 0;
            var cajas = await _db.CashSessions.AsNoTracking().Where(s => s.BusinessId == businessId && s.BusinessDate >= from && s.BusinessDate <= to)
                .OrderBy(s => s.Number)
                .Select(s => new
                {
                    s.CashSessionId, s.Number, s.BusinessDate, s.Status, s.OpenedAt, s.OpenedByUserId, s.ResponsibleUserId, s.OpeningBase, s.OpeningSuggested,
                    s.OpeningNote, s.ClosedAt, s.ClosedByUserId, s.Expected, s.Counted, s.Difference, s.RetainedForNext, s.CloseNote,
                    Relevos = _db.CashHandovers.Count(h => h.CashSessionId == s.CashSessionId)
                }).ToListAsync();
            // H-36 (sexta revisión de Claudia): gastos y anticipos en efectivo de los días de una caja cerrada, registrados
            // después de su cierre y sin caja. No cambian el arqueo cerrado, pero pueden explicar su faltante: van en la misma fila.
            var sinCaja = (await _db.Expenses.AsNoTracking().Where(e => e.BusinessId == businessId && e.Method == "Efectivo" && e.CashSessionId == null && e.VoidedAt == null && e.Date >= from)
                    .Select(e => new { e.Date, e.CreatedAt, e.Amount }).ToListAsync())
                .Concat(await _db.WorkerAdvances.AsNoTracking().Where(a => a.BusinessId == businessId && a.Method == "Efectivo" && a.CashSessionId == null && a.VoidedAt == null && a.Date >= from)
                    .Select(a => new { a.Date, a.CreatedAt, a.Amount }).ToListAsync())
                .ToList();
            decimal? Posteriores(DateTime dia, DateTime? cerrada)
            {
                if (cerrada is not DateTime c) return null;
                var hasta = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(c, DateTimeKind.Utc), FechaColombia.Zona).Date;
                return sinCaja.Where(x => x.Date.Date >= dia.Date && x.Date.Date <= hasta && x.CreatedAt > c).Sum(x => x.Amount);
            }
            archivos.Add(Tabla("sesiones_caja.csv", "Sesiones de caja por fecha operativa (el acta completa de cada una está en el panel).", cajas,
                new("caja", "Consecutivo CAJ-0000", x => $"CAJ-{x.Number:0000}"),
                new("caja_id", "Identificador", x => x.CashSessionId),
                new("fecha_operativa", "Día contable de la caja", x => Fecha(x.BusinessDate)),
                new("estado", "Abierta o Cerrada", x => Es_(x.Status)),
                new("abierta_utc", "Apertura (UTC)", x => Utc(x.OpenedAt)),
                new("abrio", "Quien la abrió", x => Nombre(x.OpenedByUserId)),
                new("responsable", "Responsable al cierre", x => Nombre(x.ResponsibleUserId)),
                new("base_apertura", "Base de caja con la que abrió", x => x.OpeningBase),
                new("base_sugerida", "Lo que quedó de la caja anterior", x => x.OpeningSuggested),
                new("origen_base", "De dónde sale la base: la caja anterior o, en la primera caja, un saldo inicial o aporte", x =>
                    x.OpeningSuggested == null ? "Primera caja: saldo inicial o aporte (sin caja anterior)"
                    : x.Number == primeraCaja ? "Cuadre del sistema anterior (antes de las cajas por turno)"
                    : x.OpeningBase == x.OpeningSuggested ? "Lo que quedó de la caja anterior"
                    : "Distinta de lo que quedó de la caja anterior (ver nota_apertura)"),
                new("nota_apertura", "Explicación si abrió con otra base", x => x.OpeningNote),
                new("cerrada_utc", "Cierre (UTC)", x => Utc(x.ClosedAt)),
                new("cerro", "Quien la cerró", x => Nombre(x.ClosedByUserId)),
                new("esperado", "Efectivo esperado", x => x.Expected),
                new("contado", "Efectivo contado", x => x.Counted),
                new("diferencia", "Contado − esperado", x => x.Difference),
                new("queda_para_siguiente", "Base que queda para la siguiente caja", x => x.RetainedForNext),
                new("nota_cierre", "Explicación de la diferencia", x => x.CloseNote),
                new("salidas_efectivo_despues_del_cierre", "Gastos y anticipos en efectivo de los días de esta caja registrados después de su cierre (no cambian el arqueo; pueden explicar un faltante)", x => Posteriores(x.BusinessDate, x.ClosedAt)),
                new("relevos", "Cantidad de relevos de responsable", x => x.Relevos)));

            // 10. Movimientos de caja (manuales y lo que sale al cerrar) y consignaciones de la caja fuerte
            var idsCaja = cajas.Select(c => c.CashSessionId).ToList();
            var movimientos = await _db.CashMovements.AsNoTracking().Where(m => idsCaja.Contains(m.CashSessionId)).OrderBy(m => m.At).ToListAsync();
            var consignaciones = await _db.SafeDeposits.AsNoTracking().Where(d => d.BusinessId == businessId && d.Date >= from && d.Date <= to).OrderBy(d => d.Date).ToListAsync();
            var filasMov = movimientos.Select(m => new FilaMov(m.MovementId, Caja(m.CashSessionId), Utc(m.At), m.Type, m.Nature, m.Amount, m.Place, m.ReceiverName,
                    m.Reference, m.Reason, m.AtClose, Nombre(m.RecordedByUserId), Estado(m.VoidedAt), m.VoidReason))
                .Concat(consignaciones.Select(d => new FilaMov(d.DepositId, null, Fecha(d.Date), "Out",
                    d.Kind switch { SafeOutKinds.Person => "Entrega desde la caja fuerte (traslado a persona)", SafeOutKinds.OwnerWithdrawal => "Retiro del dueño desde la caja fuerte", _ => "Consignación (caja fuerte → banco)" },
                    d.Amount, d.Kind switch { SafeOutKinds.Person => "Persona", SafeOutKinds.OwnerWithdrawal => null, _ => "Banco" }, d.ReceiverName,
                    d.Reference, d.Note ?? "", false, Nombre(d.RecordedByUserId), Estado(d.VoidedAt), d.VoidReason)));
            archivos.Add(Tabla("movimientos_caja.csv", "Movimientos manuales de las cajas del periodo, lo que salió al cerrar y las salidas de la caja fuerte (consignaciones, entregas a personas y retiros del dueño).", filasMov,
                new("movimiento_id", "Identificador", x => x.Id),
                new("caja", "Caja (vacío en las salidas de la caja fuerte)", x => x.Caja),
                new("fecha", "Hora (UTC) del movimiento o fecha de la salida de la caja fuerte", x => x.Fecha),
                new("tipo", "Entra o Sale", x => Es_(x.Tipo)),
                new("naturaleza", "Traslado de efectivo, aporte o retiro del dueño, otro, consignación, entrega o retiro desde la caja fuerte", x => Es_(x.Naturaleza)),
                new("valor", "Valor", x => x.Valor),
                new("lugar", "A dónde fue (caja fuerte, banco, una persona)", x => Es_(x.Lugar)),
                new("recibe", "Quién recibió", x => x.Recibe),
                new("referencia", "Referencia", x => x.Referencia),
                new("motivo", "Motivo", x => x.Motivo),
                new("al_cerrar", "Salió al cerrar la caja (no entra en el esperado)", x => SiNo(x.AlCerrar)),
                new("registrado_por", "Quien lo registró", x => x.Por),
                new("estado", "vigente o anulado", x => x.Estado),
                new("motivo_anulacion", "Motivo", x => x.MotivoAnulacion)));

            // 11. Ajustes y rectificaciones: documentos de ajuste, ajustes posteriores, rectificativos y anulaciones de cierres
            var ajustes = await _db.FinancialAdjustments.AsNoTracking().Where(a => a.BusinessId == businessId && a.Date >= from && a.Date <= to).OrderBy(a => a.Number).ToListAsync();
            var posteriores = await _db.PayClosureAdjustments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.CreatedAt >= desdeUtc && a.CreatedAt < hastaUtc).OrderBy(a => a.CreatedAt).ToListAsync();
            var cierresEventos = await _db.PayClosures.AsNoTracking().Where(c => c.BusinessId == businessId
                    && ((c.VoidedAt >= desdeUtc && c.VoidedAt < hastaUtc) || (c.ReplacedAt >= desdeUtc && c.ReplacedAt < hastaUtc)))
                .Select(c => new { c.ClosureId, c.Number, c.From, c.To, c.Payroll, c.VoidedAt, c.VoidReason, c.VoidedByUserId, c.ReplacedAt, c.ReplaceReason, c.ReplacedByUserId, c.ReplacedByClosureId })
                .ToListAsync();
            var filasAj = ajustes.Select(a => new FilaAjuste(a.Kind == AdjustmentKinds.Income ? "Ajuste de ingreso" : "Ajuste de gasto", $"AJU-{a.Number:0000}", a.AdjustmentId,
                    Fecha(a.Date), a.SourceType, a.SourceId, Fecha(a.SourceDate), a.Amount, a.Reason, Nombre(a.RecordedByUserId), Nombre(a.AuthorizedByUserId),
                    SiNo(a.SelfAuthorized), a.CashEffect ? $"sí ({a.Method}, {Caja(a.CashSessionId)})" : "no", null, Estado(a.VoidedAt)))
                .Concat(posteriores.Select(a => new FilaAjuste($"Ajuste posterior ({a.Type})", Cierre(a.OriginClosureId) ?? "", a.AdjustmentId,
                    Utc(a.CreatedAt), "Closure", a.OriginClosureId, null, a.Amount, a.Reason, Nombre(a.CreatedByUserId), null, null, "no",
                    a.AppliedInClosureId is Guid ap ? $"Persona: {Nombre(a.UserId)} · aplicado en {Cierre(ap)}" : $"Persona: {Nombre(a.UserId)} · pendiente", Estado(a.VoidedAt))))
                .Concat(cierresEventos.Where(c => c.VoidedAt >= desdeUtc && c.VoidedAt < hastaUtc).Select(c => new FilaAjuste("Anulación de cierre", $"CIE-{c.Number:0000}", c.ClosureId,
                    Utc(c.VoidedAt), "Closure", c.ClosureId, $"{Fecha(c.From)} a {Fecha(c.To)}", c.Payroll, c.VoidReason ?? "", Nombre(c.VoidedByUserId), Nombre(c.VoidedByUserId), "sí (solo el dueño)", "no",
                    "El periodo queda reabierto", "anulado")))
                .Concat(cierresEventos.Where(c => c.ReplacedAt >= desdeUtc && c.ReplacedAt < hastaUtc).Select(c => new FilaAjuste("Cierre rectificativo", $"CIE-{c.Number:0000}", c.ClosureId,
                    Utc(c.ReplacedAt), "Closure", c.ClosureId, $"{Fecha(c.From)} a {Fecha(c.To)}", c.Payroll, c.ReplaceReason ?? "", Nombre(c.ReplacedByUserId), Nombre(c.ReplacedByUserId), "sí (solo el dueño)", "no",
                    $"Reemplazado por {Cierre(c.ReplacedByClosureId)}", "reemplazado")));
            archivos.Add(Tabla("ajustes_y_rectificaciones.csv", "Correcciones del periodo: documentos de ajuste (por su fecha), ajustes posteriores, anulaciones de cierres y rectificativos (por cuándo se hicieron).", filasAj,
                new("tipo", "Ajuste de ingreso, Ajuste de gasto, Ajuste posterior (Bono o Descuento), Anulación de cierre o Cierre rectificativo", x => x.Tipo),
                new("codigo", "AJU-0000 o el cierre al que se refiere", x => x.Codigo),
                new("id", "Identificador", x => x.Id),
                new("fecha", "Fecha del documento o hora (UTC) en que se hizo", x => x.Fecha),
                new("origen_tipo", "Qué corrige: Payment, Expense o Closure", x => x.OrigenTipo),
                new("origen_id", "Identificador de lo que corrige", x => x.OrigenId),
                new("origen_fecha", "Fecha o periodo de lo que corrige", x => x.OrigenFecha),
                new("valor", "Valor (en un ajuste, positivo suma y negativo resta; en un cierre, su costo del equipo)", x => x.Valor),
                new("motivo", "Motivo", x => x.Motivo),
                new("registrado_por", "Quien lo hizo", x => x.Por),
                new("autorizado_por", "Quien lo autorizó", x => x.Autoriza),
                new("autoautorizado", "El dueño se autorizó a sí mismo con motivo (decisión 17). Anular un cierre o hacer un rectificativo solo lo puede el dueño: siempre sale \"sí (solo el dueño)\"", x => x.Auto),
                new("efecto_caja", "Si movió efectivo de la caja abierta", x => x.Caja),
                new("detalle", "Detalle", x => x.Detalle),
                new("estado", "vigente, anulado o reemplazado", x => x.Estado)));

            // 12. Bitácora del periodo (enmascarada; sin IP)
            var bitacora = await _db.AuditLogs.AsNoTracking().Where(a => a.BusinessId == businessId && a.At >= desdeUtc && a.At < hastaUtc)
                .OrderBy(a => a.AuditId).ToListAsync();
            archivos.Add(Tabla("bitacora.csv", "Bitácora financiera del periodo (solo inserción, encadenada con SHA-256). Antes y después en JSON, con el documento y la cuenta enmascarados.", bitacora,
                new("registro_id", "Consecutivo de la bitácora", x => x.AuditId),
                new("fecha_utc", "Cuándo (UTC)", x => Utc(x.At)),
                new("usuario", "Quién", x => Nombre(x.UserId)),
                new("entidad", "Qué tipo de registro (Payment, Expense, Closure…)", x => x.Entity),
                new("entidad_id", "Identificador del registro (cruza con los otros archivos)", x => x.EntityId),
                new("accion", "Create, Update, Void, Close, Open, Config, Replace, View…", x => x.Action),
                new("monto", "Monto del hecho", x => x.Amount),
                new("antes", "Cómo estaba (JSON)", x => DatoPersonal.EnmascararJson(x.BeforeJson)),
                new("despues", "Cómo quedó (JSON)", x => DatoPersonal.EnmascararJson(x.AfterJson)),
                new("motivo", "Motivo", x => x.Reason),
                new("clave_operacion", "Clave de idempotencia de la petición", x => x.RequestKey),
                new("version_hash", "Versión del cálculo del hash (1 o 2)", x => x.HashVersion),
                new("hash_anterior", "Hash del registro anterior de la empresa", x => x.PrevHash),
                new("hash", "Hash de este registro", x => x.Hash)));

            // ── Escribir: CSV, diccionario, LEEME, guía y manifiesto
            var generado = DateTime.UtcNow;
            var contenido = new List<(string Nombre, byte[] Bytes, int Filas)>();
            foreach (var a in archivos) contenido.Add((a.Nombre, Csv(a.Columnas.Select(c => c.Col).ToList(), a.Filas), a.Filas.Count));

            var dicc = archivos.SelectMany(a => a.Columnas.Select(c => new List<object?> { a.Nombre, a.Descripcion, c.Col, c.Desc })).ToList();
            contenido.Add(("diccionario_datos.csv", Csv(new List<string> { "archivo", "descripcion_archivo", "columna", "descripcion_columna" }, dicc), dicc.Count));

            var cadena = await AgendaApp.Services.Auditoria.Auditoria.VerificarAsync(_db, businessId);
            var ancla = await _db.AuditAnchors.AsNoTracking().Where(a => a.BusinessId == businessId).OrderByDescending(a => a.AnchorId).FirstOrDefaultAsync();
            var leeme = Leeme(empresa.Name, empresa.TaxId, businessId, from, to, generado, Nombre(userId), archivos, cadena, ancla);
            contenido.Add(("LEEME.md", Encoding.UTF8.GetBytes(leeme), 0));
            contenido.Add(("GUIA_CONTADOR.md", Guia(), 0));

            var manifiesto = contenido.Select(c => new List<object?> { c.Nombre, c.Filas, c.Bytes.Length, Sha(c.Bytes) }).ToList();
            var bytesManifiesto = Csv(new List<string> { "archivo", "filas", "bytes", "sha256" }, manifiesto);
            var hashManifiesto = Sha(bytesManifiesto);

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                foreach (var (nombre, bytes, _) in contenido.Append(("manifiesto.csv", bytesManifiesto, manifiesto.Count)))
                {
                    var e = zip.CreateEntry(nombre, CompressionLevel.Optimal);
                    e.LastWriteTime = new DateTimeOffset(generado);
                    using var s = e.Open();
                    s.Write(bytes);
                }
            }

            // Queda en la bitácora quién exportó qué, con el hash del manifiesto (evidencia de que el archivo no cambió)
            _audit.Registrar(businessId, userId, AuditEntities.Export, null, AuditActions.Create, null, null,
                new { From = Fecha(from), To = Fecha(to), Schema = VersionEsquema, Files = contenido.Count + 1, Manifest = hashManifiesto });
            await _db.SaveChangesAsync();

            return (ms.ToArray(), $"contabilidad-{Fecha(from)}-a-{Fecha(to)}.zip", hashManifiesto);
        }

        private sealed record FilaMov(Guid Id, string? Caja, string? Fecha, string Tipo, string Naturaleza, decimal Valor, string? Lugar, string? Recibe,
            string? Referencia, string Motivo, bool AlCerrar, string? Por, string Estado, string? MotivoAnulacion);
        private sealed record FilaAjuste(string Tipo, string Codigo, Guid Id, string? Fecha, string OrigenTipo, Guid OrigenId, string? OrigenFecha,
            decimal Valor, string Motivo, string? Por, string? Autoriza, string? Auto, string Caja, string? Detalle, string Estado);

        // ── Formato

        // Códigos internos → español en los CSV (el diccionario los describe en español)
        private static readonly Dictionary<string, string> Es = new()
        {
            ["Held"] = "En custodia", ["Delivered"] = "Entregada en el momento",
            ["Pending"] = "Queda pendiente", ["Courtesy"] = "Cortesía", ["Unpaid"] = "No pagó",
            ["Open"] = "Abierta", ["Closed"] = "Cerrada", ["In"] = "Entra", ["Out"] = "Sale",
            ["CashTransfer"] = "Traslado de efectivo", ["OwnerContribution"] = "Aporte del dueño", ["OwnerWithdrawal"] = "Retiro del dueño", ["Other"] = "Otro",
            ["Safe"] = "Caja fuerte", ["Bank"] = "Banco", ["Person"] = "Una persona",
            ["None"] = "Solo base", ["Commission"] = "Comisión", ["FixedPerService"] = "Monto por servicio", ["OverThreshold"] = "Comisión sobre un tope", ["Tiered"] = "Por tramos",
            ["Collected"] = "Sobre lo cobrado", ["Attended"] = "Sobre lo atendido", ["Mixed"] = "Mixta (según la fecha o la persona)"
        };
        private static string? Es_(string? codigo) => codigo == null ? null : Es.GetValueOrDefault(codigo, codigo);

        private static AgendaApp.Dtos.LiquidacionDto? Detalle(string? json)
        {
            try { return string.IsNullOrEmpty(json) ? null : System.Text.Json.JsonSerializer.Deserialize<AgendaApp.Dtos.LiquidacionDto>(json, CalculoPago.Json); }
            catch (System.Text.Json.JsonException) { return null; }
        }

        private static string Fecha(DateTime d) => d.ToString("yyyy-MM-dd", Inv);
        private static string? Utc(DateTime? d) => d is DateTime x ? DateTime.SpecifyKind(x, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", Inv) : null;
        private static string SiNo(bool b) => b ? "sí" : "no";

        public static string Celda(object? v)
        {
            var t = v switch
            {
                null => "",
                decimal d => d.ToString(d == decimal.Truncate(d) ? "0" : "0.##", Inv),
                double f => f.ToString("0.##", Inv),
                int or long => Convert.ToString(v, Inv)!,
                Guid g => g.ToString("D"),
                bool b => SiNo(b),
                _ => v.ToString() ?? ""
            };
            // P-21: un texto que empieza por =, +, -, @, tabulador o retorno no se ejecuta como fórmula en Excel
            if (v is string && t.Length > 0 && "=+-@\t\r".Contains(t[0])) t = "'" + t;
            return t.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + t.Replace("\"", "\"\"") + "\"" : t;
        }

        private static byte[] Csv(List<string> cabecera, List<List<object?>> filas)
        {
            var sb = new StringBuilder();
            sb.Append(string.Join(';', cabecera)).Append("\r\n");
            foreach (var f in filas) sb.Append(string.Join(';', f.Select(Celda))).Append("\r\n");
            return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        }

        private static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

        private static byte[] Guia()
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AgendaApp.Recursos.GuiaContador.md");
            if (s == null) return Encoding.UTF8.GetBytes("# Guía para el contador\n\nNo se encontró la guía en esta versión.\n");
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }

        private static string Leeme(string empresa, string? nit, Guid businessId, DateTime from, DateTime to, DateTime generado, string? usuario,
            List<Archivo> archivos, AgendaApp.Services.Auditoria.Auditoria.ResultadoCadena cadena, AuditAnchor? ancla)
        {
            var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
                          ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "—";
            var sb = new StringBuilder();
            sb.AppendLine($"# Exportación contable · {empresa}");
            sb.AppendLine();
            sb.AppendLine("**Documento interno, no es factura ni nómina electrónica.** Lee primero `GUIA_CONTADOR.md`.");
            sb.AppendLine();
            sb.AppendLine("> **Alcance.** Contabilidad de Azuenda es una herramienta de apoyo para registrar y controlar las cuentas del negocio. No es un software");
            sb.AppendLine("> contable y no constituye contabilidad oficial, estados financieros, facturación electrónica ni nómina electrónica. Este paquete reúne,");
            sb.AppendLine("> organizada y trazable, la información operativa que el negocio registró en Azuenda; para cerrar la contabilidad del periodo el");
            sb.AppendLine("> contador puede necesitar información adicional (facturas, extractos bancarios, nómina, impuestos). Si encuentras un error, escríbenos a");
            sb.AppendLine("> soporte@azuenda.com: el equipo lo revisará.");
            sb.AppendLine();
            sb.AppendLine("## Ficha");
            sb.AppendLine();
            sb.AppendLine("| Dato | Valor |");
            sb.AppendLine("|---|---|");
            sb.AppendLine($"| Negocio | {empresa} |");
            sb.AppendLine($"| NIT o identificación | {(string.IsNullOrWhiteSpace(nit) ? "no configurado" : nit)} |");
            sb.AppendLine($"| Identificador en Azuenda | {businessId:D} |");
            sb.AppendLine($"| Periodo | {Fecha(from)} a {Fecha(to)}, ambos incluidos, en días de Colombia (America/Bogota, UTC−5) |");
            sb.AppendLine($"| Generado | {Utc(generado)} (UTC) · {TimeZoneInfo.ConvertTimeFromUtc(generado, FechaColombia.Zona):yyyy-MM-dd HH:mm} hora de Colombia |");
            sb.AppendLine("| Moneda | COP, pesos enteros |");
            sb.AppendLine($"| Versión del esquema de exportación | {VersionEsquema} |");
            sb.AppendLine($"| Versión de Azuenda | {version} |");
            sb.AppendLine($"| Generado por | {usuario ?? "—"} |");
            sb.AppendLine();
            sb.AppendLine("## Archivos");
            sb.AppendLine();
            sb.AppendLine("| Archivo | Filas | Qué tiene |");
            sb.AppendLine("|---|---|---|");
            foreach (var a in archivos) sb.AppendLine($"| `{a.Nombre}` | {a.Filas.Count} | {a.Descripcion} |");
            sb.AppendLine("| `diccionario_datos.csv` | — | Cada columna de cada archivo con su descripción |");
            sb.AppendLine("| `GUIA_CONTADOR.md` | — | Guía v1: qué es Azuenda, cifras, ejemplo, correcciones, límites |");
            sb.AppendLine("| `manifiesto.csv` | — | Filas, bytes y SHA-256 de cada archivo |");
            sb.AppendLine();
            sb.AppendLine("## Formato");
            sb.AppendLine();
            sb.AppendLine("- UTF-8 con BOM, separador `;` (Excel en español), una fila por hecho y un identificador de origen estable en cada fila.");
            sb.AppendLine("- Fechas `AAAA-MM-DD` (días de Colombia); horas en UTC con `Z`. La fecha del servicio, la del pago y la del registro van en columnas distintas.");
            sb.AppendLine("- Montos en pesos enteros, sin símbolo ni separador de miles; los porcentajes usan punto decimal.");
            sb.AppendLine("- Los anulados se exportan marcados, no se omiten. Para las cifras, filtre por el campo de estado de cada archivo:");
            sb.AppendLine();
            sb.AppendLine("| Archivo | Para sumar, filtre |");
            sb.AppendLine("|---|---|");
            sb.AppendLine("| `cobros.csv`, `propinas.csv`, `gastos.csv`, `anticipos.csv`, `pagos_personal.csv`, `movimientos_caja.csv`, `descuentos_turnos.csv` | `estado = vigente` |");
            sb.AppendLine("| `movimientos_saldo.csv` | sin filtro: es un libro; una corrección es otra fila (RedeemReversal, SaleVoid). El saldo de clientes suma solo `origen = Sold` |");
            sb.AppendLine("| `liquidaciones_personal.csv` | `estado_cierre = vigente` (no sume las de cierres anulados ni reemplazados) |");
            sb.AppendLine("| `ajustes_y_rectificaciones.csv` | `estado = vigente` para los ajustes; las anulaciones y rectificativos son eventos |");
            sb.AppendLine("| `sesiones_caja.csv` | `estado = Cerrada` (una caja abierta todavía no tiene arqueo) |");
            sb.AppendLine("| `servicios_produccion.csv`, `costo_equipo_periodo.csv`, `bitacora.csv` | sin filtro (solo trae lo que cuenta, o es un registro) |");
            sb.AppendLine();
            sb.AppendLine("- Un texto que empieza por `=`, `+`, `-` o `@` lleva un apóstrofo delante para que la hoja de cálculo no lo ejecute.");
            sb.AppendLine("- **Datos personales limitados:** los clientes se identifican por código; los nombres del equipo y de quienes registran se incluyen para conciliar;");
            sb.AppendLine("  el documento y la cuenta de pago del equipo van enmascarados; no se exportan direcciones IP. Maneje este archivo según la Ley 1581 de 2012.");
            sb.AppendLine();
            sb.AppendLine("## Integridad");
            sb.AppendLine();
            sb.AppendLine($"- Bitácora al generar: {cadena.Filas} registro(s), {(cadena.Integra ? "íntegra" : "ALTERADA: " + cadena.Problema)}.");
            if (ancla != null) sb.AppendLine($"- Último sello diario enviado al dueño: {Utc(ancla.SentAt)}, {ancla.Count} registros, hash `{ancla.LastHash}`.");
            sb.AppendLine("- `manifiesto.csv` trae el SHA-256 de cada archivo. Para comprobar uno: `certutil -hashfile cobros.csv SHA256` (Windows) o `sha256sum cobros.csv`.");
            sb.AppendLine("- La exportación quedó registrada en la bitácora de Azuenda con el SHA-256 de `manifiesto.csv`: si coincide, ningún archivo cambió después de generarse.");
            sb.AppendLine("  Ese registro no puede venir en este mismo paquete (se escribe al terminarlo): se ve en Contabilidad › Actividad (\"Exportación para el contador\")");
            sb.AppendLine("  o en `bitacora.csv` de la siguiente exportación.");
            return sb.ToString();
        }
    }
}
