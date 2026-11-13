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
        public record Linea(Guid AppointmentId, DateTime Fecha, string Cliente, Guid ServiceId, string Servicio, decimal Precio, decimal Propina,
            string? ExtraModo = null, decimal? ExtraPct = null)
        {
            public bool EsAdicional => ExtraModo != null;
            // Suma a la producción del trabajador (tope, tramos y % de comisión)
            public bool Comisionable => ExtraModo is null or ExtraCommission.Service;
        }
        public record Tramo(decimal? Hasta, decimal Pct);
        public record Tarifa(decimal? Pct, decimal? Fijo);
        public record Esquema(decimal BaseMensual, string Tipo, decimal ComisionPct, decimal FijoPorServicio,
            decimal Tope, decimal PctSobreTope, IReadOnlyList<Tramo> Tramos, IReadOnlyDictionary<Guid, Tarifa> PorServicio);
        public record Ajuste(string Tipo, decimal Monto, string Motivo);           // Tipo: Bono | Descuento
        public record Anticipo(Guid Id, DateTime Fecha, decimal Monto, string? Nota);

        public record LineaCalculada(Guid AppointmentId, DateTime Fecha, string Cliente, string Servicio, decimal Precio,
            decimal Comision, string Tasa, decimal Propina);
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
            public decimal Propinas { get; init; }
            public bool PropinasIncluidas { get; init; }
            public decimal Bonos { get; init; }
            public decimal Descuentos { get; init; }
            public decimal Anticipos { get; init; }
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
            return Math.Round(f, 4);
        }

        public static string TextoFactor(decimal f) =>
            f == Math.Round(f) ? (f == 1 ? "1 mes" : $"{f:0} meses") : $"{f.ToString("0.####", Co)} de mes";

        public static Resultado Calcular(Esquema e, DateTime desde, DateTime hasta, IReadOnlyList<Linea> lineas,
            bool propinasEnCierre, IReadOnlyList<Ajuste>? ajustes = null, IReadOnlyList<Anticipo>? anticipos = null)
        {
            var factor = Factor(desde, hasta);
            var produccion = lineas.Where(l => l.Comisionable).Sum(l => l.Precio);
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
                        calculadas.Add(new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, valor, tasa, l.Propina));
                    }
                    variableTexto = e.Tipo == PaySchemes.Commission
                        ? $"Comisión del {Pct(e.ComisionPct)} sobre lo producido" + (e.PorServicio.Count > 0 ? " (con tarifas por servicio)" : "")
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
                        new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, 0, "Sobre tope", l.Propina)));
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
                        new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, 0, "Por tramos", l.Propina)));
                    break;
                }

                default:
                    variableTexto = "Sin variable: solo la base fija";
                    calculadas.AddRange(porEsquema.OrderBy(x => x.Fecha).Select(l =>
                        new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, 0, "—", l.Propina)));
                    break;
            }

            foreach (var l in aparte)
            {
                var valor = l.ExtraModo == ExtraCommission.Own ? R(l.Precio * (l.ExtraPct ?? 0) / 100m) : 0;
                var tasa = l.ExtraModo == ExtraCommission.Own ? $"{Pct(l.ExtraPct ?? 0)} del adicional" : "Para la empresa";
                variable += valor;
                calculadas.Add(new LineaCalculada(l.AppointmentId, l.Fecha, l.Cliente, l.Servicio, l.Precio, valor, tasa, l.Propina));
            }
            if (aparte.Any(l => l.ExtraModo == ExtraCommission.Own))
                variableTexto += ". Incluye la comisión propia de los adicionales";
            calculadas = calculadas.OrderBy(c => c.Fecha).ThenBy(c => c.AppointmentId).ToList();

            variable = R(variable);
            var listaAjustes = (ajustes ?? Array.Empty<Ajuste>()).ToList();
            var bonos = R(listaAjustes.Where(a => a.Tipo == "Bono").Sum(a => a.Monto));
            var descuentos = R(listaAjustes.Where(a => a.Tipo == "Descuento").Sum(a => a.Monto));
            var listaAnticipos = (anticipos ?? Array.Empty<Anticipo>()).ToList();
            var totalAnticipos = R(listaAnticipos.Sum(a => a.Monto));
            var propinasR = R(propinas);

            var total = baseP + variable + (propinasEnCierre ? propinasR : 0) + bonos - descuentos - totalAnticipos;

            return new Resultado
            {
                Factor = factor,
                Servicios = servicios.Count,
                Produccion = R(produccion),
                Base = baseP,
                BaseTexto = baseTexto,
                Variable = variable,
                VariableTexto = variableTexto,
                Tramos = tramos,
                Propinas = propinasR,
                PropinasIncluidas = propinasEnCierre,
                Bonos = bonos,
                Descuentos = descuentos,
                Anticipos = totalAnticipos,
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
            if (t?.Fijo is decimal fijo) return (R(fijo), Pesos(fijo));
            if (t?.Pct is decimal pct) return (R(l.Precio * pct / 100m), Pct(pct));
            return e.Tipo == PaySchemes.FixedPerService
                ? (R(e.FijoPorServicio), Pesos(e.FijoPorServicio))
                : (R(l.Precio * e.ComisionPct / 100m), Pct(e.ComisionPct));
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

        private static decimal R(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
    }
}
