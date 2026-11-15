using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Services.Contabilidad
{
    // Regla única de dinero (docs/REGLAS-CONTABLES.md §10.3): todo se registra en pesos enteros y se redondea
    // "lejos del cero" (502,5 → 503; −502,5 → −503). Se redondea cada línea y el total es la suma de las líneas.
    // Nunca usar Math.Round(x, 0) directo con dinero: por defecto .NET redondea al par (502,5 → 502).
    public static class Dinero
    {
        public static decimal Redondear(decimal valor) => Math.Round(valor, 0, MidpointRounding.AwayFromZero);

        public static decimal? Redondear(decimal? valor) => valor.HasValue ? Redondear(valor.Value) : null;

        public static bool EsPesoEntero(decimal valor) => valor == decimal.Truncate(valor);
    }

    // Rechaza (400) un monto con centavos en el cuerpo de una petición: las columnas decimal(x,2) los aceptarían
    // y el sistema trabaja en pesos enteros. Va en las propiedades de dinero de los DTO que crean o cambian montos.
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
    public sealed class PesosEnterosAttribute : ValidationAttribute
    {
        public PesosEnterosAttribute() : base("El valor debe ser en pesos enteros, sin centavos.") { }

        public override bool IsValid(object? value) => value switch
        {
            null => true,
            decimal d => Dinero.EsPesoEntero(d),
            _ => true
        };
    }
}
