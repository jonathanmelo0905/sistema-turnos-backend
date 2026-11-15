using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Tests
{
    // REGLAS-CONTABLES §10.3: pesos enteros y redondeo "lejos del cero" (P-31 y P-50 de la auditoría)
    public class DineroTests
    {
        [Theory]
        [InlineData("502.5", "503")]      // el caso de la auditoría: .NET por defecto daría 502
        [InlineData("503.5", "504")]
        [InlineData("-502.5", "-503")]    // ajustes negativos: también lejos del cero
        [InlineData("502.4999", "502")]
        [InlineData("502.5001", "503")]
        [InlineData("0.5", "1")]
        [InlineData("1000", "1000")]
        public void Redondea_lejos_del_cero(string valor, string esperado) =>
            Assert.Equal(decimal.Parse(esperado, System.Globalization.CultureInfo.InvariantCulture),
                Dinero.Redondear(decimal.Parse(valor, System.Globalization.CultureInfo.InvariantCulture)));

        [Fact]
        public void Redondear_nulo_sigue_nulo() => Assert.Null(Dinero.Redondear((decimal?)null));

        [Theory]
        [InlineData("1000", true)]
        [InlineData("0", true)]
        [InlineData("-5000", true)]
        [InlineData("1000.5", false)]
        [InlineData("0.01", false)]
        public void Detecta_centavos(string valor, bool entero) =>
            Assert.Equal(entero, Dinero.EsPesoEntero(decimal.Parse(valor, System.Globalization.CultureInfo.InvariantCulture)));

        [Fact]
        public void El_atributo_rechaza_centavos_y_acepta_pesos_y_nulos()
        {
            var a = new PesosEnterosAttribute();
            Assert.True(a.IsValid(85000m));
            Assert.True(a.IsValid(null));
            Assert.True(a.IsValid((decimal?)null));
            Assert.False(a.IsValid(85000.5m));
            Assert.False(a.IsValid((decimal?)0.01m));
        }
    }
}
