using AgendaApp.Context;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Services.Promociones
{
    // Motor puro de descuentos de un turno (REGLAS-CONTABLES §5.3 y §12.1; docs/PROMOCIONES.md).
    // Recibe el precio de lista, el % de Horas Valle ya cotizado y las promociones que aplican (el llamador ya
    // filtró vigencia, canal, alcance y cupo) y devuelve las líneas de descuento y el neto. Sin base de datos.
    //
    // Reglas:
    // - Todo descuento se calcula sobre el precio de lista, cada línea en pesos enteros (Dinero.Redondear).
    // - Horas Valle: lista − Redondear(lista × (100 − %) / 100), igual que antes del motor (el neto no cambia).
    // - Una sola promoción por turno: entre las candidatas gana la de mayor descuento (empate: la primera).
    // - Promoción combinable con Valle: se suman, con el total topado al precio de lista.
    //   No combinable: se aplica el mayor de los dos; en empate queda Horas Valle (la promoción no gasta su cupo).
    // - El neto nunca es negativo. El precio comisionable suma al neto los descuentos que asume el negocio (§8.2).
    public static class MotorDescuentos
    {
        public const string Porcentaje = "Percent";
        public const string Monto = "Amount";

        public sealed record Promocion(Guid Id, string Tipo, decimal Valor, decimal? Tope = null,
            bool CombinaConValle = false, bool NegocioAsume = false, decimal? PrecioMinimo = null);

        public sealed record Linea(string Origen, Guid? PromocionId, int? Pct, decimal Monto, bool NegocioAsume);

        public sealed record Resultado(decimal PrecioLista, decimal Neto, IReadOnlyList<Linea> Lineas, decimal PrecioComisionable)
        {
            public int? PctValle => Lineas.FirstOrDefault(l => l.Origen == DiscountOrigins.Valley)?.Pct;
            public Guid? PromocionAplicada => Lineas.FirstOrDefault(l => l.Origen == DiscountOrigins.Promotion)?.PromocionId;
            public decimal TotalDescuentos => Lineas.Sum(l => l.Monto);
        }

        public static Resultado Calcular(decimal precioLista, int? pctValle, IEnumerable<Promocion>? promociones = null)
        {
            if (precioLista < 0) throw new ArgumentOutOfRangeException(nameof(precioLista));
            var lista = Dinero.Redondear(precioLista);

            Linea? valle = null;
            if (pctValle is > 0 && lista > 0)
            {
                var pct = Math.Min(pctValle.Value, 100);
                var monto = lista - Dinero.Redondear(lista * (100 - pct) / 100m);
                if (monto > 0) valle = new Linea(DiscountOrigins.Valley, null, pct, monto, false);
            }

            // La mejor promoción candidata
            (Promocion P, decimal Monto)? mejor = null;
            foreach (var p in promociones ?? Enumerable.Empty<Promocion>())
            {
                var monto = MontoPromocion(p, lista);
                if (monto <= 0) continue;
                if (mejor == null || monto > mejor.Value.Monto) mejor = (p, monto);
            }

            var lineas = new List<Linea>();
            if (mejor is { } m)
            {
                var pct = m.P.Tipo == Porcentaje ? (int?)decimal.ToInt32(decimal.Truncate(m.P.Valor)) : null;
                if (m.P.CombinaConValle)
                {
                    if (valle != null) lineas.Add(valle);
                    var cabe = Math.Min(m.Monto, lista - (valle?.Monto ?? 0));
                    if (cabe > 0) lineas.Add(new Linea(DiscountOrigins.Promotion, m.P.Id, cabe == m.Monto ? pct : null, cabe, m.P.NegocioAsume));
                }
                else if (valle == null || m.Monto > valle.Monto)
                    lineas.Add(new Linea(DiscountOrigins.Promotion, m.P.Id, pct, m.Monto, m.P.NegocioAsume));
                else
                    lineas.Add(valle);
            }
            else if (valle != null) lineas.Add(valle);

            var neto = Math.Max(0, lista - lineas.Sum(l => l.Monto));
            var comisionable = neto + lineas.Where(l => l.NegocioAsume).Sum(l => l.Monto);
            return new Resultado(lista, neto, lineas, comisionable);
        }

        // Descuento de una promoción sobre el precio de lista: % redondeado o monto fijo, con su tope y sin pasar
        // de la lista. 0 si no aplica (precio mínimo no alcanzado, valor no válido).
        public static decimal MontoPromocion(Promocion p, decimal lista)
        {
            if (lista <= 0 || p.Valor <= 0) return 0;
            if (p.PrecioMinimo is { } min && lista < min) return 0;
            var monto = p.Tipo switch
            {
                Porcentaje => Dinero.Redondear(lista * Math.Min(p.Valor, 100) / 100m),
                Monto => Dinero.Redondear(p.Valor),
                _ => throw new ArgumentException($"Tipo de descuento no válido: {p.Tipo}")
            };
            if (p.Tope is { } tope && tope > 0) monto = Math.Min(monto, Dinero.Redondear(tope));
            return Math.Min(monto, lista);
        }
    }
}
