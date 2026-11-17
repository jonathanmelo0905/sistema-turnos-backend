using System.Globalization;
using System.Text.Json;
using AgendaApp.Context;

namespace AgendaApp.Services.Contabilidad
{
    // Motor del pago al equipo (funciones puras, sin base de datos). Pago = base prorrateada + variable del
    // esquema + propinas (si se entregan en el cierre) + bonos − descuentos − anticipos. Todo en pesos enteros.
    public static class CalculoPago
    {
        public static readonly CultureInfo Co = new("es-CO");
        public static string Pesos(decimal v) => v.ToString("C0", Co);
        public static string Pct(decimal v) => $"{v.ToString("0.##", Co)} %";

        // Una línea por turno; los adicionales vendidos van como líneas aparte del mismo turno con su modo de comisión
        // (ExtraModo: null = servicio; Service = igual que el servicio; Own = ExtraPct propio; None = todo para la empresa)
        // PropinaEntregada: la parte de Propina que se entregó en el momento (T6); el resto queda en custodia y se paga aquí
        // T11 (base de la comisión): Base = "Attended" (por la fecha del servicio) o "Collected" (por cada pago: Precio es la
        // parte pagada y Fraccion la proporción del servicio que cubre ese pago; un fijo por servicio se paga en esa proporción).
        // Fecha es siempre la del servicio (define el porcentaje); PagoId y PrecioLista quedan en el comprobante.
        // P4 (REGLAS §8.2): Asumido = descuento que el negocio asume en esta línea (promoción con BusinessAbsorbs; con base
        // "cobrado", en la proporción del pago). La comisión y la producción del trabajador van sobre Precio + Asumido.
        public record Linea(Guid AppointmentId, DateTime Fecha, string Cliente, Guid ServiceId, string Servicio, decimal Precio, decimal Propina,
            string? ExtraModo = null, decimal? ExtraPct = null, decimal PropinaEntregada = 0,
            string? Base = null, decimal Fraccion = 1, Guid? PagoId = null, decimal? PrecioLista = null, decimal Asumido = 0)
        {
            public bool EsAdicional => ExtraModo != null;
            // Precio sobre el que comisiona: lo cobrado (o atendido) más el descuento que asume el negocio (solo el servicio)
            public decimal PrecioComision => Precio + (EsAdicional ? 0 : Asumido);
            // Suma a la producción del trabajador (tope, tramos y % de comisión)
            public bool Comisionable => ExtraModo is null or ExtraCommission.Service;
        }
        public record Tramo(decimal? Hasta, decimal Pct);
        public record Tarifa(decimal? Pct, decimal? Fijo);
        public record Esquema(decimal BaseMensual, string Tipo, decimal ComisionPct, decimal FijoPorServicio,
            decimal Tope, decimal PctSobreTope, IReadOnlyList<Tramo> Tramos, IReadOnlyDictionary<Guid, Tarifa> PorServicio);
        // Tipo: Bono | Descuento. T12: un descuento es del grupo "Remuneracion" (multa, corrección: reduce el costo) o
        // "Recuperacion" (compra, daño: cobro al trabajador, línea propia que no reduce el costo)
        public record Ajuste(string Tipo, decimal Monto, string Motivo, string Grupo = "Remuneracion");
        // Monto = lo que falta descontar del anticipo; Aplicado = lo que se descuenta en esta liquidación (T12)
        public record Anticipo(Guid Id, DateTime Fecha, decimal Monto, string? Nota, decimal Aplicado = 0);

        public record LineaCalculada(Guid AppointmentId, DateTime Fecha, string Cliente, string Servicio, decimal Precio,
            decimal Comision, string Tasa, decimal Propina, Linea? Origen = null);
        public record TramoCalculado(decimal Desde, decimal? Hasta, decimal Pct, decimal Base, decimal Valor);

        public class Resultado
        {
            public decimal Factor { get; init; }
            public int Servicios { get; init; }
            public decimal Produccion { get; init; }
            public decimal Base { get; init; }
            public string BaseTexto { get; init; } = "";
            public decimal Variable { get; init; }
            public string VariableTexto { get; init; } = "";
            public List<TramoCalculado> Tramos { get; init; } = new();
            public decimal Propinas { get; init; }                 // recibidas (todas)
            public decimal PropinasEntregadas { get; init; }       // entregadas en el momento (ya no se deben)
            public decimal PropinasEnCustodia => Propinas - PropinasEntregadas;   // las que se pagan en la liquidación
            public bool PropinasIncluidas { get; init; }
            public decimal Bonos { get; init; }
            public decimal Descuentos { get; init; }                // reducen la remuneración (y el costo)
            public decimal Recuperaciones { get; init; }            // T12: cobros al trabajador (no reducen el costo)
            public decimal Asumidos { get; init; }                  // P4: descuentos que asumió el negocio (suman a la producción)
            public decimal ComisionAsumida { get; init; }           // P4: la parte de la variable que sale de esos descuentos
            public decimal Anticipos { get; init; }                 // aplicados en esta liquidación
            public decimal AnticiposQuePasan { get; init; }         // T12: lo que no alcanzó y pasa a la siguiente
            public List<Ajuste> Ajustes { get; init; } = new();
            public List<Anticipo> ListaAnticipos { get; init; } = new();
            public List<LineaCalculada> Lineas { get; init; } = new();
            // Lo que le cuesta a la empresa (sin propinas, que pone el cliente, ni anticipos, que ya salieron)
            public decimal Costo => Base + Variable + Bonos - Descuentos;
            public decimal Total { get; init; }
        }

        // Fracción de mes que cubre el periodo: suma por cada mes (días del periodo en ese mes / días del mes).
        // 1–30 de noviembre = 1; 1–15 = 0,5; un mes calendario completo siempre da 1 exacto.
        public static decimal Factor(DateTime desde, DateTime hasta)
        {
            desde = desde.Date; hasta = hasta.Date;
            if (hasta < desde) return 0;
            decimal f = 0;
            var cursor = desde;
            while (cursor <= hasta)
            {
                var diasMes = DateTime.DaysInMonth(cursor.Year, cursor.Month);
                var finMes = new DateTime(cursor.Year, cursor.Month, diasMes);
                var fin = hasta < finMes ? hasta : finMes;
                var dias = (fin - cursor).Days + 1;
                f += dias == diasMes ? 1m : (decimal)dias / diasMes;
                cursor = fin.AddDays(1);
            }
            // 10 decimales: con 4, 10 días de 30 (0,3333) daban $999.900 de una base de $3.000.000
            return Math.Round(f, 10);
        }

        public static string TextoFactor(decimal f) =>
            f == Math.Round(f) ? (f == 1 ? "1 mes" : $"{f:0} meses") : $"{f.ToString("0.####", Co)} de mes";

        public static Resultado Calcular(Esquema e, DateTime desde, DateTime hasta, IReadOnlyList<Linea> lineas,
            bool propinasEnCierre, IReadOnlyList<Ajuste>? ajustes = null, IReadOnlyList<Anticipo>? anticipos = null, decimal? topeDescuentos = null)
        {
            var factor = Factor(desde, hasta);
            var produccion = lineas.Where(l => l.Comisionable).Sum(l => l.PrecioComision);
            var servicios = lineas.Where(l => !l.EsAdicional).ToList();
            // Adicionales con % propio o sin comisión: se calculan aparte, en cualquier esquema
            var aparte = lineas.Where(l => l.EsAdicional && !l.Comisionable).ToList();
            var porEsquema = lineas.Where(l => l.Comisionable).ToList();
            var propinas = lineas.Sum(l => l.Propina);

            var baseP = R(e.BaseMensual * factor);
            var baseTexto = e.BaseMensual <= 0 ? "Sin base fija"
                : factor == 1 ? $"Base mensual {Pesos(e.BaseMensual)}"
                : $"Base mensual {Pesos(e.BaseMensual)} × {TextoFactor(factor)} = {Pesos(baseP)}";

            var calculadas = new List<LineaCalculada>();
            var tramos = new List<TramoCalculado>();
            decimal variable = 0;
            string variableTexto;

            switch (e.Tipo)
            {
                case PaySchemes.Commission:
                case PaySchemes.FixedPerService:
                    foreach (var l in porEsquema.OrderBy(x => x.Fecha))
                    {
                        var (valor, tasa) = l.EsAdicional ? AdicionalComoServicio(e, l) : PorLinea(e, l);
                        variable += valor;
                        calculadas.Add(new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, valor, tasa, l.Propina, l));
                    }
                    variableTexto = e.Tipo == PaySchemes.Commission
                        ? $"Comisión del {Pct(e.ComisionPct)} sobre cada servicio liquidado" + (e.PorServicio.Count > 0 ? " (con tarifas por servicio)" : "")
                        : $"{Pesos(e.FijoPorServicio)} por servicio atendido" + (e.PorServicio.Count > 0 ? " (con tarifas por servicio)" : "");
                    break;

                case PaySchemes.OverThreshold:
                {
                    var tope = R(e.Tope * factor);
                    var exceso = Math.Max(0, produccion - tope);
                    variable = R(exceso * e.PctSobreTope / 100m);
                    variableTexto = exceso > 0
                        ? $"Producción {Pesos(produccion)} − tope {Pesos(tope)} = {Pesos(exceso)} × {Pct(e.PctSobreTope)} = {Pesos(variable)}"
                        : $"No superó el tope de {Pesos(tope)} (produjo {Pesos(produccion)})";
                    if (factor != 1 && e.Tope > 0) variableTexto += $". Tope mensual {Pesos(e.Tope)} × {TextoFactor(factor)}";
                    calculadas.AddRange(porEsquema.OrderBy(x => x.Fecha).Select(l =>
                        new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, 0, "Sobre tope", l.Propina, l)));
                    break;
                }

                case PaySchemes.Tiered:
                {
                    decimal desdeT = 0;
                    foreach (var t in e.Tramos)
                    {
                        decimal? hastaT = t.Hasta.HasValue ? R(t.Hasta.Value * factor) : null;
                        var techo = hastaT ?? decimal.MaxValue;
                        var enTramo = Math.Max(0, Math.Min(produccion, techo) - desdeT);
                        var valor = R(enTramo * t.Pct / 100m);
                        tramos.Add(new TramoCalculado(desdeT, hastaT, t.Pct, enTramo, valor));
                        variable += valor;
                        if (hastaT == null) break;
                        desdeT = techo;
                    }
                    variableTexto = "Escalonado: cada tramo de la producción paga su porcentaje"
                        + (factor != 1 ? $" (tramos ajustados a {TextoFactor(factor)})" : "");
                    calculadas.AddRange(porEsquema.OrderBy(x => x.Fecha).Select(l =>
                        new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, 0, "Por tramos", l.Propina, l)));
                    break;
                }

                default:
                    variableTexto = "Sin variable: solo la base fija";
                    calculadas.AddRange(porEsquema.OrderBy(x => x.Fecha).Select(l =>
                        new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, 0, "—", l.Propina, l)));
                    break;
            }

            foreach (var l in aparte)
            {
                var valor = l.ExtraModo == ExtraCommission.Own ? R(l.Precio * (l.ExtraPct ?? 0) / 100m) : 0;
                var tasa = l.ExtraModo == ExtraCommission.Own ? $"{Pct(l.ExtraPct ?? 0)} del adicional" : "Para la empresa";
                variable += valor;
                calculadas.Add(new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, valor, tasa, l.Propina, l));
            }
            if (aparte.Any(l => l.ExtraModo == ExtraCommission.Own))
                variableTexto += ". Incluye la comisión propia de los adicionales";
            calculadas = calculadas.OrderBy(c => c.Fecha).ThenBy(c => c.AppointmentId).ToList();

            variable = R(variable);
            // P4: cuánto de la variable sale de los descuentos asumidos (la misma cuenta sin ellos, para el comprobante)
            var asumidos = R(lineas.Where(l => !l.EsAdicional).Sum(l => l.Asumido));
            var comisionAsumida = asumidos > 0
                ? variable - Calcular(e, desde, hasta, lineas.Select(l => l with { Asumido = 0 }).ToList(), propinasEnCierre).Variable
                : 0;
            var listaAjustes = (ajustes ?? Array.Empty<Ajuste>()).ToList();
            var bonos = R(listaAjustes.Where(a => a.Tipo == "Bono").Sum(a => a.Monto));
            var (descuentos, recuperaciones) = Descuentos(listaAjustes);
            var propinasR = R(propinas);
            var entregadasR = R(lineas.Sum(l => l.PropinaEntregada));

            // Solo las propinas en custodia se pagan en la liquidación: las entregadas en el momento ya las tiene la persona
            var antes = baseP + variable + (propinasEnCierre ? propinasR - entregadasR : 0) + bonos - descuentos - recuperaciones;
            var (listaAnticipos, totalAnticipos, pasan) = AplicarAnticipos(anticipos, antes, descuentos + recuperaciones, topeDescuentos);
            var total = antes - totalAnticipos;

            return new Resultado
            {
                Factor = factor,
                // Un servicio pagado en varias partes cuenta una vez
                Servicios = servicios.Select(l => l.AppointmentId).Distinct().Count(),
                Produccion = R(produccion),
                Base = baseP,
                BaseTexto = baseTexto,
                Variable = variable,
                VariableTexto = variableTexto,
                Tramos = tramos,
                Propinas = propinasR,
                PropinasEntregadas = entregadasR,
                PropinasIncluidas = propinasEnCierre,
                Bonos = bonos,
                Descuentos = descuentos,
                Recuperaciones = recuperaciones,
                Asumidos = asumidos,
                ComisionAsumida = comisionAsumida,
                Anticipos = totalAnticipos,
                AnticiposQuePasan = pasan,
                Ajustes = listaAjustes,
                ListaAnticipos = listaAnticipos,
                Lineas = calculadas,
                Total = total
            };
        }

        // Adicional "igual que el servicio": el % que esa persona tiene para el servicio del turno (o su % general).
        // Si al servicio le paga un valor fijo, el adicional no suma (el fijo ya cubre el servicio).
        private static (decimal Valor, string Tasa) AdicionalComoServicio(Esquema e, Linea l)
        {
            e.PorServicio.TryGetValue(l.ServiceId, out var t);
            if (t?.Pct is decimal pct) return (R(l.Precio * pct / 100m), Pct(pct));
            if (t?.Fijo != null || e.Tipo == PaySchemes.FixedPerService) return (0, "Fijo por servicio");
            return (R(l.Precio * e.ComisionPct / 100m), Pct(e.ComisionPct));
        }

        private static (decimal Valor, string Tasa) PorLinea(Esquema e, Linea l)
        {
            e.PorServicio.TryGetValue(l.ServiceId, out var t);
            // Base "cobrado": un fijo por servicio se paga en la proporción que cubre este pago
            var fr = l.Fraccion;
            string Fijo(decimal f) => fr == 1 ? Pesos(f) : $"{Pesos(f)} × {(fr * 100).ToString("0.#", Co)} %";
            if (t?.Fijo is decimal fijo) return (R(fijo * fr), Fijo(fijo));
            if (t?.Pct is decimal pct) return (R(l.PrecioComision * pct / 100m), Pct(pct));
            return e.Tipo == PaySchemes.FixedPerService
                ? (R(e.FijoPorServicio * fr), Fijo(e.FijoPorServicio))
                : (R(l.PrecioComision * e.ComisionPct / 100m), Pct(e.ComisionPct));
        }

        // Texto corto del esquema para listas y comprobantes
        public static string Resumen(Esquema e)
        {
            var partes = new List<string>();
            if (e.BaseMensual > 0) partes.Add($"Base {Pesos(e.BaseMensual)}");
            switch (e.Tipo)
            {
                case PaySchemes.Commission: partes.Add($"{Pct(e.ComisionPct)} de comisión"); break;
                case PaySchemes.FixedPerService: partes.Add($"{Pesos(e.FijoPorServicio)} por servicio"); break;
                case PaySchemes.OverThreshold: partes.Add($"{Pct(e.PctSobreTope)} sobre {Pesos(e.Tope)}"); break;
                case PaySchemes.Tiered: partes.Add($"Escalonado en {e.Tramos.Count} tramos"); break;
            }
            if (e.PorServicio.Count > 0 && e.Tipo is PaySchemes.Commission or PaySchemes.FixedPerService)
                partes.Add($"{e.PorServicio.Count} tarifa(s) por servicio");
            return partes.Count == 0 ? "Sin configurar" : string.Join(" + ", partes);
        }

        // ── Vigencias (docs/FINANZAS.md, F2): el periodo se parte por las versiones del esquema y por el ingreso/retiro

        // Fecha "desde siempre" de la versión inicial (implícita o escrita)
        public static readonly DateTime DesdeSiempre = new(2000, 1, 1);

        public record Vigencia(DateTime Desde, Esquema Esquema);

        public static Esquema DesdeVersion(EsquemaVersionado v) => new(v.BaseMonthly, v.Scheme, v.CommissionPct, v.FixedPerService,
            v.Threshold, v.OverThresholdPct, LeerTramos(v.TiersJson),
            v.ServiceRates.ToDictionary(r => r.ServiceId, r => new Tarifa(r.Pct, r.Fixed)));

        private static string Dia(DateTime d) => d.ToString("dd/MM", Co);

        // Liquidación de un periodo con varias versiones del esquema y fechas de ingreso/retiro.
        // Con una sola versión y sin ingreso/retiro dentro del periodo da exactamente lo mismo que Calcular.
        // Cada tramo se calcula aparte (base, tope y tramos prorrateados por sus días; las líneas por su fecha) y se suman;
        // los ajustes y anticipos se aplican una sola vez al total.
        public static Resultado CalcularVigencias(IReadOnlyList<Vigencia> vigencias, DateTime desde, DateTime hasta,
            DateTime? ingreso, DateTime? retiro, IReadOnlyList<Linea> lineas, bool propinasEnCierre,
            IReadOnlyList<Ajuste>? ajustes = null, IReadOnlyList<Anticipo>? anticipos = null, decimal? topeDescuentos = null)
        {
            desde = desde.Date; hasta = hasta.Date;
            var orden = vigencias.OrderBy(v => v.Desde).ToList();
            var vacio = DesdePerfil(null);
            var tramos = new List<(DateTime Ini, DateTime Fin, Esquema E)>();
            if (orden.Count == 0 || orden[0].Desde.Date > desde)
            {
                var fin = orden.Count == 0 ? hasta : Min(hasta, orden[0].Desde.Date.AddDays(-1));
                if (fin >= desde) tramos.Add((desde, fin, vacio));
            }
            for (var i = 0; i < orden.Count; i++)
            {
                var ini = Max(desde, orden[i].Desde.Date);
                var fin = i + 1 < orden.Count ? Min(hasta, orden[i + 1].Desde.Date.AddDays(-1)) : hasta;
                if (ini <= fin) tramos.Add((ini, fin, orden[i].Esquema));
            }

            // Dos tramos seguidos con el mismo esquema son uno solo (partirlos cambiaría el tope y los tramos del escalonado)
            for (var i = tramos.Count - 1; i > 0; i--)
                if (MismoEsquema(tramos[i - 1].E, tramos[i].E))
                {
                    tramos[i - 1] = (tramos[i - 1].Ini, tramos[i].Fin, tramos[i - 1].E);
                    tramos.RemoveAt(i);
                }

            // Cada tramo, recortado por el ingreso y el retiro (para la base, el tope y los tramos del escalonado)
            var partes = new List<(DateTime Ini, DateTime Fin, Esquema E, List<Linea> L, string? Nota)>();
            foreach (var (ini, fin, e) in tramos)
            {
                var susLineas = lineas.Where(l => l.Fecha.Date >= ini && l.Fecha.Date <= fin).ToList();
                var efIni = ingreso.HasValue && ingreso.Value.Date > ini ? ingreso.Value.Date : ini;
                var efFin = retiro.HasValue && retiro.Value.Date < fin ? retiro.Value.Date : fin;
                if (efIni > efFin)
                {
                    // Fuera de su tiempo en la empresa: sin base; si atendió algo igual se le paga su variable
                    if (susLineas.Count > 0) partes.Add((ini, fin, e with { BaseMensual = 0 }, susLineas, null));
                    continue;
                }
                string? nota = null;
                if (efIni > ini) nota = $"Desde su ingreso el {Dia(efIni)}";
                if (efFin < fin) nota = (nota == null ? "" : nota + " y ") + $"hasta su retiro el {Dia(efFin)}";
                partes.Add((efIni, efFin, e, susLineas, nota));
            }
            if (partes.Count == 0) partes.Add((desde, hasta, orden.Count > 0 ? orden[^1].Esquema with { BaseMensual = 0 } : vacio, new List<Linea>(), null));

            // T11: líneas de servicios de fuera del periodo (base "cobrado": el servicio fue antes y se paga ahora). El porcentaje
            // lo fija la fecha del servicio: van con la parte que tenga ese mismo esquema o en una parte propia, sin base fija.
            Esquema EsquemaDe(DateTime f) => orden.LastOrDefault(v => v.Desde.Date <= f.Date)?.Esquema ?? vacio;
            var fuera = lineas.Where(l => l.Fecha.Date < desde || l.Fecha.Date > hasta).ToList();
            foreach (var g in fuera.GroupBy(l => EsquemaDe(l.Fecha)))
            {
                var i = partes.FindIndex(p => MismoEsquema(p.E with { BaseMensual = 0 }, g.Key with { BaseMensual = 0 }));
                if (i >= 0) partes[i].L.AddRange(g);
                else partes.Add((desde, hasta, g.Key with { BaseMensual = 0 }, g.ToList(), "Servicios de antes del periodo"));
            }

            if (partes.Count == 1)
            {
                var p = partes[0];
                var r = Calcular(p.E, p.Ini, p.Fin, p.L, propinasEnCierre, ajustes, anticipos, topeDescuentos);
                if (p.Nota == null) return r;
                return Copiar(r, baseTexto: $"{p.Nota}: {r.BaseTexto}");
            }

            var calculos = partes.Select(p => (p, R: Calcular(p.E, p.Ini, p.Fin, p.L, propinasEnCierre))).ToList();
            string Etiqueta((DateTime Ini, DateTime Fin, Esquema E, List<Linea> L, string? Nota) p) =>
                $"{Dia(p.Ini)}–{Dia(p.Fin)}" + (p.Nota != null ? $" ({p.Nota.ToLowerInvariant()})" : "");

            var listaAjustes = (ajustes ?? Array.Empty<Ajuste>()).ToList();
            var bonos = R(listaAjustes.Where(a => a.Tipo == "Bono").Sum(a => a.Monto));
            var (descuentos, recuperaciones) = Descuentos(listaAjustes);
            var baseT = calculos.Sum(c => c.R.Base);
            var variable = calculos.Sum(c => c.R.Variable);
            var propinas = calculos.Sum(c => c.R.Propinas);
            var entregadas = calculos.Sum(c => c.R.PropinasEntregadas);
            var antes = baseT + variable + (propinasEnCierre ? propinas - entregadas : 0) + bonos - descuentos - recuperaciones;
            var (listaAnticipos, totalAnticipos, pasan) = AplicarAnticipos(anticipos, antes, descuentos + recuperaciones, topeDescuentos);
            return new Resultado
            {
                Factor = calculos.Sum(c => c.R.Factor),
                Servicios = calculos.Sum(c => c.R.Servicios),
                Produccion = calculos.Sum(c => c.R.Produccion),
                Base = baseT,
                BaseTexto = string.Join(" · ", calculos.Select(c => $"{Etiqueta(c.p)}: {c.R.BaseTexto}")),
                Variable = variable,
                VariableTexto = string.Join(" · ", calculos.Select(c => $"{Etiqueta(c.p)}: {c.R.VariableTexto}")),
                Tramos = calculos.SelectMany(c => c.R.Tramos).ToList(),
                Propinas = propinas,
                PropinasEntregadas = entregadas,
                PropinasIncluidas = propinasEnCierre,
                Bonos = bonos,
                Descuentos = descuentos,
                Recuperaciones = recuperaciones,
                Asumidos = calculos.Sum(c => c.R.Asumidos),
                ComisionAsumida = calculos.Sum(c => c.R.ComisionAsumida),
                Anticipos = totalAnticipos,
                AnticiposQuePasan = pasan,
                Ajustes = listaAjustes,
                ListaAnticipos = listaAnticipos,
                Lineas = calculos.SelectMany(c => c.R.Lineas).OrderBy(l => l.Fecha).ThenBy(l => l.AppointmentId).ToList(),
                Total = antes - totalAnticipos
            };
        }

        // Texto del esquema de un periodo con varias versiones ("40 % de comisión hasta 14/11 · 45 % de comisión desde 15/11")
        public static string ResumenVigencias(IReadOnlyList<Vigencia> vigencias, DateTime desde, DateTime hasta)
        {
            var en = vigencias.OrderBy(v => v.Desde).Where((v, i) =>
            {
                var sig = vigencias.OrderBy(x => x.Desde).Skip(i + 1).FirstOrDefault();
                return v.Desde.Date <= hasta.Date && (sig == null || sig.Desde.Date > desde.Date);
            }).ToList();
            for (var i = en.Count - 1; i > 0; i--)
                if (MismoEsquema(en[i - 1].Esquema, en[i].Esquema)) en.RemoveAt(i);
            if (en.Count == 0) return "Sin configurar";
            if (en.Count == 1) return Resumen(en[0].Esquema);
            return string.Join(" · ", en.Select((v, i) => i == 0
                ? $"{Resumen(v.Esquema)} hasta {Dia(en[1].Desde.AddDays(-1))}"
                : $"{Resumen(v.Esquema)} desde {Dia(v.Desde)}"));
        }

        // Igualdad por valores (los records comparan listas y diccionarios por referencia)
        private static bool MismoEsquema(Esquema a, Esquema b) =>
            JsonSerializer.Serialize(Normal(a), Json) == JsonSerializer.Serialize(Normal(b), Json);

        private static object Normal(Esquema e) => new
        {
            e.BaseMensual, e.Tipo, e.ComisionPct, e.FijoPorServicio, e.Tope, e.PctSobreTope, e.Tramos,
            PorServicio = e.PorServicio.OrderBy(x => x.Key).Select(x => new { x.Key, x.Value.Pct, x.Value.Fijo }).ToList()
        };

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

        private static Resultado Copiar(Resultado r, string baseTexto) => new()
        {
            Factor = r.Factor, Servicios = r.Servicios, Produccion = r.Produccion, Base = r.Base, BaseTexto = baseTexto,
            Variable = r.Variable, VariableTexto = r.VariableTexto, Tramos = r.Tramos, Propinas = r.Propinas,
            PropinasEntregadas = r.PropinasEntregadas, PropinasIncluidas = r.PropinasIncluidas, Bonos = r.Bonos, Descuentos = r.Descuentos,
            Recuperaciones = r.Recuperaciones, Asumidos = r.Asumidos, ComisionAsumida = r.ComisionAsumida,
            Anticipos = r.Anticipos, AnticiposQuePasan = r.AnticiposQuePasan,
            Ajustes = r.Ajustes, ListaAnticipos = r.ListaAnticipos, Lineas = r.Lineas, Total = r.Total
        };

        // T12: descuentos que reducen la remuneración y cobros al trabajador (recuperaciones), por separado
        private static (decimal Descuentos, decimal Recuperaciones) Descuentos(IReadOnlyList<Ajuste> ajustes) => (
            R(ajustes.Where(a => a.Tipo == "Descuento" && a.Grupo != "Recuperacion").Sum(a => a.Monto)),
            R(ajustes.Where(a => a.Tipo == "Descuento" && a.Grupo == "Recuperacion").Sum(a => a.Monto)));

        // T12 (REGLAS §8.3, decisión 12): los anticipos se descuentan, del más viejo al más nuevo, solo hasta donde alcance
        // el pago (la liquidación nunca baja de cero) y el tope de descuentos por liquidación, si hay. El resto pasa.
        private static (List<Anticipo> Lista, decimal Aplicado, decimal Pasa) AplicarAnticipos(IReadOnlyList<Anticipo>? anticipos,
            decimal antes, decimal yaDescontado, decimal? tope)
        {
            var lugar = Math.Max(0, antes);
            if (tope is decimal t) lugar = Math.Min(lugar, Math.Max(0, t - yaDescontado));
            var lista = new List<Anticipo>();
            foreach (var a in (anticipos ?? Array.Empty<Anticipo>()).OrderBy(x => x.Fecha))
            {
                var ap = Math.Min(R(a.Monto), lugar);
                lugar -= ap;
                lista.Add(a with { Aplicado = ap });
            }
            var aplicado = lista.Sum(a => a.Aplicado);
            return (lista, aplicado, R(lista.Sum(a => a.Monto)) - aplicado);
        }

        public static Esquema DesdePerfil(WorkerPayProfile? p) => p == null
            ? new Esquema(0, PaySchemes.None, 0, 0, 0, 0, Array.Empty<Tramo>(), new Dictionary<Guid, Tarifa>())
            : new Esquema(p.BaseMonthly, p.Scheme, p.CommissionPct, p.FixedPerService, p.Threshold, p.OverThresholdPct,
                LeerTramos(p.TiersJson), p.ServiceRates.ToDictionary(r => r.ServiceId, r => new Tarifa(r.Pct, r.Fixed)));

        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public static List<Tramo> LeerTramos(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<Tramo>>(json, Json) ?? new(); }
            catch (JsonException) { return new(); }
        }

        // null si los tramos sirven; si no, el motivo
        public static string? ValidarTramos(IReadOnlyList<Tramo> tramos)
        {
            if (tramos.Count == 0) return "Agrega al menos un tramo.";
            if (tramos.Count > 8) return "Máximo 8 tramos.";
            decimal anterior = 0;
            for (var i = 0; i < tramos.Count; i++)
            {
                var t = tramos[i];
                if (t.Pct < 0 || t.Pct > 100) return "Cada porcentaje debe estar entre 0 y 100.";
                var ultimo = i == tramos.Count - 1;
                if (ultimo && t.Hasta != null) return "El último tramo no lleva tope (aplica a todo lo que sobre).";
                if (!ultimo && (t.Hasta == null || t.Hasta <= anterior)) return "Los topes de los tramos deben ir de menor a mayor.";
                anterior = t.Hasta ?? anterior;
            }
            return null;
        }

        private static decimal R(decimal v) => Dinero.Redondear(v);
    }
}
