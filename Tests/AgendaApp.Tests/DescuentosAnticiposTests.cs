using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Descuentos al trabajador y anticipos con saldo (Finanzas 2 T12, REGLAS-CONTABLES §8.3): la liquidación nunca baja de
    // cero, el anticipo se descuenta hasta donde alcance y el resto pasa; los cobros al trabajador no reducen el costo.
    public class DescuentosAnticiposTests
    {
        private static Anticipo Ant(decimal monto, int dia = 5) => new(Guid.NewGuid(), Dia(dia), monto, null);

        [Fact]
        public void P16_anticipo_de_200_con_liquidacion_de_150_descuenta_150_y_pasan_50()
        {
            // Base fija de 150.000 en el mes, sin variable
            var r = Noviembre(Comision(0, 150_000), Array.Empty<Linea>(), anticipos: new[] { Ant(200_000) });
            Assert.Equal(150_000m, r.Anticipos);
            Assert.Equal(50_000m, r.AnticiposQuePasan);
            Assert.Equal(0m, r.Total);
            Assert.Equal(150_000m, r.ListaAnticipos.Single().Aplicado);
        }

        [Fact]
        public void P38_el_saldo_que_paso_se_descuenta_en_la_siguiente()
        {
            // Siguiente liquidación de 120.000 con el saldo de 50.000 del anticipo anterior
            var r = Noviembre(Comision(0, 120_000), Array.Empty<Linea>(), anticipos: new[] { Ant(50_000) });
            Assert.Equal(50_000m, r.Anticipos);
            Assert.Equal(0m, r.AnticiposQuePasan);
            Assert.Equal(70_000m, r.Total);
        }

        [Fact]
        public void Varios_anticipos_se_descuentan_del_mas_viejo_al_mas_nuevo()
        {
            var viejo = Ant(80_000, 2);
            var nuevo = Ant(80_000, 20);
            var r = Noviembre(Comision(0, 100_000), Array.Empty<Linea>(), anticipos: new[] { nuevo, viejo });
            Assert.Equal(80_000m, r.ListaAnticipos.Single(a => a.Id == viejo.Id).Aplicado);
            Assert.Equal(20_000m, r.ListaAnticipos.Single(a => a.Id == nuevo.Id).Aplicado);
            Assert.Equal(60_000m, r.AnticiposQuePasan);
        }

        [Fact]
        public void P48_compra_y_dano_son_recuperaciones_y_la_multa_reduce_el_costo()
        {
            var ajustes = new[]
            {
                new Ajuste("Descuento", 10_000, "Compra de producto", "Recuperacion"),
                new Ajuste("Descuento", 5_000, "Daño", "Recuperacion"),
                new Ajuste("Descuento", 20_000, "Multa", "Remuneracion")
            };
            var r = Noviembre(Comision(0, 500_000), Array.Empty<Linea>(), ajustes: ajustes);
            Assert.Equal(15_000m, r.Recuperaciones);
            Assert.Equal(20_000m, r.Descuentos);
            Assert.Equal(500_000m - 20_000m, r.Costo);              // la multa reduce el costo; las recuperaciones no
            Assert.Equal(500_000m - 20_000m - 15_000m, r.Total);    // las dos salen del pago
        }

        [Fact]
        public void El_tope_de_descuentos_limita_el_anticipo_y_el_resto_pasa()
        {
            var ajustes = new[] { new Ajuste("Descuento", 30_000, "Compra", "Recuperacion") };
            var r = Noviembre(Comision(0, 500_000), Array.Empty<Linea>(), ajustes: ajustes, anticipos: new[] { Ant(100_000) }, tope: 50_000);
            Assert.Equal(20_000m, r.Anticipos);                     // 50.000 de tope − 30.000 ya descontados
            Assert.Equal(80_000m, r.AnticiposQuePasan);
        }
    }
}
