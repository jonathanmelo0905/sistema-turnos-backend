using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Tests
{
    // R-02 (OpenIA v0.4 y v0.5): un gasto o anticipo en efectivo sale de la caja abierta solo si esa caja ya estaba
    // abierta el día del gasto. Con fechas fijas, sin depender del reloj: incluye la caja abierta desde ayer.
    public class ReglasCajaTests
    {
        private static readonly DateTime Hoy = new(2026, 11, 16);

        [Theory]
        [InlineData("2026-11-16", "2026-11-16", true)]   // caja de hoy, gasto de hoy
        [InlineData("2026-11-15", "2026-11-15", true)]   // caja abierta desde ayer, gasto de ayer: sale de ella
        [InlineData("2026-11-15", "2026-11-16", true)]   // caja abierta desde ayer, gasto de hoy
        [InlineData("2026-11-14", "2026-11-15", true)]   // caja abierta hace dos días, gasto de ayer
        [InlineData("2026-11-16", "2026-11-15", false)]  // caja abierta hoy, gasto de ayer: no salió de ella
        [InlineData("2026-11-16", "2026-11-10", false)]  // gasto de hace días, caja de hoy
        [InlineData("2026-11-15", "2026-11-17", false)]  // gasto con fecha futura: nunca
        public void SaleDeLaCajaAbiertaSoloSiYaEstabaAbiertaEseDia(string abiertaDesde, string fecha, bool sale) =>
            Assert.Equal(sale, ContabilidadService.SaleDeLaCajaAbierta(DateTime.Parse(abiertaDesde), DateTime.Parse(fecha), Hoy));
    }
}
