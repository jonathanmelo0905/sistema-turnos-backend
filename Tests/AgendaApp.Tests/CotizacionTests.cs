using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Tests
{
    // Servicio a cotizar (REGLAS-CONTABLES §5.4): el valor nunca baja del precio base ni de lo ya cobrado
    public class CotizacionTests
    {
        [Fact]
        public void IgualAlBase_Sirve() => Assert.Null(Cotizacion.Validar(80_000, 80_000, 0, 0));

        [Fact]
        public void MayorAlBase_Sirve() => Assert.Null(Cotizacion.Validar(150_000, 80_000, 0, 0));

        [Fact]
        public void MenorAlBase_SeRechaza() => Assert.Contains("precio base", Cotizacion.Validar(79_000, 80_000, 0, 0));

        [Fact]
        public void Cero_SeRechaza() => Assert.NotNull(Cotizacion.Validar(0, 0, 0, 0));

        [Fact]
        public void PorDebajoDeLoCobrado_SeRechaza() =>
            Assert.Contains("Ya se cobraron", Cotizacion.Validar(100_000, 80_000, 120_000, 0));

        [Fact]
        public void LoCobradoCabeConLosAdicionales_Sirve() =>
            Assert.Null(Cotizacion.Validar(100_000, 80_000, 120_000, 20_000));
    }
}
