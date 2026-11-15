using AgendaApp.Context;
using AgendaApp.Services.Contabilidad;
using static AgendaApp.Services.Contabilidad.CalculoPago;

namespace AgendaApp.Tests
{
    // Constructores cortos para armar esquemas y líneas en las pruebas del motor de pago
    internal static class Ayuda
    {
        public static readonly Guid Corte = Guid.Parse("00000000-0000-0000-0000-00000000000a");
        public static readonly Guid Tinte = Guid.Parse("00000000-0000-0000-0000-00000000000b");

        public static DateTime Dia(int dia, int mes = 11, int anio = 2026) => new(anio, mes, dia);

        public static Esquema Esq(string tipo, decimal baseMensual = 0, decimal pct = 0, decimal fijo = 0,
            decimal tope = 0, decimal pctSobreTope = 0, IReadOnlyList<Tramo>? tramos = null,
            IReadOnlyDictionary<Guid, Tarifa>? porServicio = null) =>
            new(baseMensual, tipo, pct, fijo, tope, pctSobreTope, tramos ?? Array.Empty<Tramo>(),
                porServicio ?? new Dictionary<Guid, Tarifa>());

        public static Esquema Comision(decimal pct, decimal baseMensual = 0) =>
            Esq(PaySchemes.Commission, baseMensual, pct);

        public static Linea Servicio(decimal precio, DateTime fecha, Guid? servicio = null, decimal propina = 0) =>
            new(Guid.NewGuid(), fecha, "Cliente", servicio ?? Corte, "Servicio", precio, propina);

        public static Linea Adicional(decimal precio, DateTime fecha, string modo, decimal? pct = null, Guid? servicio = null) =>
            new(Guid.NewGuid(), fecha, "Cliente", servicio ?? Corte, "Adicional", precio, 0, modo, pct);

        // Mes completo de noviembre de 2026 (30 días)
        public static Resultado Noviembre(Esquema e, IReadOnlyList<Linea> lineas, bool propinasEnCierre = false,
            IReadOnlyList<Ajuste>? ajustes = null, IReadOnlyList<Anticipo>? anticipos = null, decimal? tope = null) =>
            Calcular(e, Dia(1), Dia(30), lineas, propinasEnCierre, ajustes, anticipos, tope);
    }
}
