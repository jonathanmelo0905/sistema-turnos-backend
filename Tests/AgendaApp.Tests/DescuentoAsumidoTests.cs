using AgendaApp.Context;
using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Promociones P4 (REGLAS-CONTABLES §8.2): cuando el negocio asume el descuento de una promoción, la comisión y la
    // producción del trabajador van sobre el precio de lista (neto + asumido). Sin asumido, todo queda como antes.
    public class DescuentoAsumidoTests
    {
        private static Linea ConAsumido(decimal neto, decimal asumido, DateTime fecha, Guid? servicio = null) =>
            new(Guid.NewGuid(), fecha, "Cliente", servicio ?? Corte, "Servicio", neto, 0, Asumido: asumido);

        [Fact]
        public void Sin_asumido_nada_cambia()
        {
            var r = Noviembre(Comision(40), new[] { Servicio(40000, Dia(10)) });
            Assert.Equal(16000m, r.Variable);
            Assert.Equal(0m, r.Asumidos);
            Assert.Equal(0m, r.ComisionAsumida);
        }

        [Fact]
        public void Comision_sobre_lista_cuando_el_negocio_asume()
        {
            // Servicio de $50.000 con 20 % de promoción asumida: cobra 40.000, comisiona sobre 50.000
            var r = Noviembre(Comision(40), new[] { ConAsumido(40000, 10000, Dia(10)) });
            Assert.Equal(20000m, r.Variable);
            Assert.Equal(50000m, r.Produccion);
            Assert.Equal(10000m, r.Asumidos);
            Assert.Equal(4000m, r.ComisionAsumida);
            Assert.Equal(40000m, r.Lineas.Single().Precio);   // la línea sigue mostrando lo cobrado
        }

        [Fact]
        public void Pago_parcial_con_base_cobrado_asume_en_proporcion()
        {
            // $50.000 con 10.000 asumidos: paga la mitad del neto (20.000) → asumido de la línea 5.000
            var linea = new Linea(Guid.NewGuid(), Dia(10), "Cliente", Corte, "Servicio", 20000, 0,
                Base: CommissionBases.Collected, Fraccion: 0.5m, PagoId: Guid.NewGuid(), Asumido: 5000);
            var r = Noviembre(Comision(40), new[] { linea });
            Assert.Equal(10000m, r.Variable);
            Assert.Equal(2000m, r.ComisionAsumida);
        }

        [Fact]
        public void Fijo_por_servicio_no_cambia_con_el_asumido()
        {
            var r = Noviembre(Esq(PaySchemes.FixedPerService, fijo: 8000), new[] { ConAsumido(40000, 10000, Dia(10)) });
            Assert.Equal(8000m, r.Variable);
            Assert.Equal(0m, r.ComisionAsumida);
        }

        [Fact]
        public void Tope_cuenta_la_produccion_con_el_asumido()
        {
            // Tope 100.000, 30 % sobre el tope: produce 90.000 netos + 20.000 asumidos = 110.000 → 3.000
            var r = Noviembre(Esq(PaySchemes.OverThreshold, tope: 100000, pctSobreTope: 30),
                new[] { ConAsumido(50000, 10000, Dia(5)), ConAsumido(40000, 10000, Dia(6)) });
            Assert.Equal(110000m, r.Produccion);
            Assert.Equal(3000m, r.Variable);
            Assert.Equal(3000m, r.ComisionAsumida);   // sin el asumido no pasaba del tope
        }

        [Fact]
        public void Adicionales_no_llevan_asumido()
        {
            var adicional = new Linea(Guid.NewGuid(), Dia(10), "Cliente", Corte, "Adicional", 10000, 0, ExtraCommission.Service, Asumido: 5000);
            var r = Noviembre(Comision(40), new[] { adicional });
            Assert.Equal(4000m, r.Variable);
            Assert.Equal(0m, r.Asumidos);
        }

        [Fact]
        public void Con_varias_vigencias_se_suman_los_asumidos()
        {
            var vig = new List<Vigencia> { new(DesdeSiempre, Comision(40)), new(Dia(15), Comision(50)) };
            var r = CalcularVigencias(vig, Dia(1), Dia(30), null, null,
                new[] { ConAsumido(40000, 10000, Dia(10)), ConAsumido(40000, 10000, Dia(20)) }, false);
            Assert.Equal(20000m + 25000m, r.Variable);
            Assert.Equal(20000m, r.Asumidos);
            Assert.Equal(4000m + 5000m, r.ComisionAsumida);
        }
    }
}
