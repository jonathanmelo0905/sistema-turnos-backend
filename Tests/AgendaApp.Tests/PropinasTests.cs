using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Propinas por custodia (Finanzas 2 T6, REGLAS-CONTABLES §9): la propina entregada en el momento ya la tiene la
    // persona, así que la liquidación solo paga la que quedó en custodia (P-45 en el comprobante).
    public class PropinasTests
    {
        private static Linea ConPropina(decimal precio, int dia, decimal propina, decimal entregada) =>
            Servicio(precio, Dia(dia), propina: propina) with { PropinaEntregada = entregada };

        [Fact]
        public void Solo_la_propina_en_custodia_entra_al_total()
        {
            var r = Noviembre(Comision(40), new[] { ConPropina(50000, 2, 5000, 5000), ConPropina(50000, 3, 3000, 0) }, propinasEnCierre: true);
            Assert.Equal(8000m, r.Propinas);
            Assert.Equal(5000m, r.PropinasEntregadas);
            Assert.Equal(3000m, r.PropinasEnCustodia);
            Assert.Equal(40000m + 3000m, r.Total);
        }

        [Fact]
        public void Todas_entregadas_no_suman_nada_y_el_costo_no_cambia()
        {
            var r = Noviembre(Comision(40), new[] { ConPropina(50000, 2, 5000, 5000) }, propinasEnCierre: true);
            Assert.Equal(0m, r.PropinasEnCustodia);
            Assert.Equal(20000m, r.Total);
            Assert.Equal(r.Costo, r.Total);
        }

        [Fact]
        public void La_propina_no_entra_a_la_produccion_ni_a_la_comision()
        {
            var con = Noviembre(Comision(40), new[] { ConPropina(50000, 2, 9000, 0) }, propinasEnCierre: true);
            var sin = Noviembre(Comision(40), new[] { Servicio(50000, Dia(2)) }, propinasEnCierre: true);
            Assert.Equal(sin.Produccion, con.Produccion);
            Assert.Equal(sin.Variable, con.Variable);
        }

        [Fact]
        public void Con_cambio_de_esquema_en_el_mes_la_custodia_se_suma_una_sola_vez()
        {
            var vig = new List<Vigencia> { new(DesdeSiempre, Comision(40)), new(Dia(15), Comision(50)) };
            var lineas = new[] { ConPropina(10000, 5, 2000, 2000), ConPropina(10000, 20, 1000, 0) };
            var r = CalcularVigencias(vig, Dia(1), Dia(30), null, null, lineas, true);
            Assert.Equal(3000m, r.Propinas);
            Assert.Equal(2000m, r.PropinasEntregadas);
            Assert.Equal(4000m + 5000m + 1000m, r.Total);
        }
    }
}
