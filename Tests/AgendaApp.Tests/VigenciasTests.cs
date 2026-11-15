using AgendaApp.Context;
using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Liquidación con versiones del esquema e ingreso/retiro (CalcularVigencias). P-17 de Claudia y P-07 de OpenIA.
    public class VigenciasTests
    {
        private static Resultado Nov(IReadOnlyList<Vigencia> v, IReadOnlyList<Linea> l, DateTime? ingreso = null, DateTime? retiro = null) =>
            CalcularVigencias(v, Dia(1), Dia(30), ingreso, retiro, l, false);

        [Fact]
        public void Una_sola_version_da_lo_mismo_que_Calcular()
        {
            var e = Comision(40, 1_000_000);
            var lineas = new[] { Servicio(50000, Dia(3)), Servicio(70000, Dia(20)) };
            var v = Nov(new[] { new Vigencia(DesdeSiempre, e) }, lineas);
            var c = Noviembre(e, lineas);
            Assert.Equal(c.Total, v.Total);
            Assert.Equal(c.Base, v.Base);
            Assert.Equal(c.Variable, v.Variable);
        }

        [Fact]
        public void P17_cambio_de_esquema_el_dia_16_cada_tramo_con_su_version()
        {
            var vig = new[]
            {
                new Vigencia(DesdeSiempre, Comision(40, 1_000_000)),
                new Vigencia(Dia(16), Comision(45, 1_200_000))
            };
            var r = Nov(vig, new[] { Servicio(100000, Dia(10)), Servicio(100000, Dia(20)) });
            Assert.Equal(500000m + 600000m, r.Base);      // medio mes de cada base
            Assert.Equal(40000m + 45000m, r.Variable);    // cada servicio con la versión de su fecha
            Assert.Equal(r.Variable, r.Lineas.Sum(l => l.Comision));
            Assert.Equal(1_185_000m, r.Total);
        }

        [Fact]
        public void P17_sobre_tope_con_cambio_prorratea_el_tope_por_tramo()
        {
            var vig = new[]
            {
                new Vigencia(DesdeSiempre, Esq(PaySchemes.OverThreshold, tope: 2_000_000, pctSobreTope: 20)),
                new Vigencia(Dia(16), Esq(PaySchemes.OverThreshold, tope: 2_000_000, pctSobreTope: 30))
            };
            // 1–15: tope 1.000.000, produjo 1.500.000 → 100.000. 16–30: tope 1.000.000, produjo 800.000 → 0
            var r = Nov(vig, new[] { Servicio(1_500_000, Dia(5)), Servicio(800_000, Dia(20)) });
            Assert.Equal(100000m, r.Variable);
        }

        [Fact]
        public void Dos_versiones_iguales_no_parten_el_periodo()
        {
            var e = Esq(PaySchemes.OverThreshold, tope: 2_000_000, pctSobreTope: 20);
            var lineas = new[] { Servicio(1_500_000, Dia(5)), Servicio(800_000, Dia(20)) };
            var r = Nov(new[] { new Vigencia(DesdeSiempre, e), new Vigencia(Dia(16), e with { }) }, lineas);
            // Sin partir: tope completo 2.000.000, produjo 2.300.000 → 300.000 × 20 %
            Assert.Equal(60000m, r.Variable);
        }

        [Fact]
        public void Ingreso_a_mitad_de_mes_prorratea_la_base()
        {
            var r = Nov(new[] { new Vigencia(DesdeSiempre, Comision(40, 1_000_000)) },
                new[] { Servicio(100000, Dia(20)) }, ingreso: Dia(16));
            Assert.Equal(500000m, r.Base);
            Assert.Equal(40000m, r.Variable);
            Assert.Contains("ingreso", r.BaseTexto);
        }

        [Fact]
        public void Retiro_a_mitad_de_mes_prorratea_la_base()
        {
            var r = Nov(new[] { new Vigencia(DesdeSiempre, Comision(0, 1_000_000)) }, Array.Empty<Linea>(), retiro: Dia(10));
            Assert.Equal(333333m, r.Base);               // 1.000.000 × 10/30
        }

        [Fact]
        public void Ajustes_y_anticipos_se_aplican_una_sola_vez_con_varias_versiones()
        {
            var vig = new[] { new Vigencia(DesdeSiempre, Comision(40)), new Vigencia(Dia(16), Comision(50)) };
            var r = CalcularVigencias(vig, Dia(1), Dia(30), null, null,
                new[] { Servicio(100000, Dia(10)), Servicio(100000, Dia(20)) }, false,
                new[] { new Ajuste("Bono", 10000, "x") }, new[] { new Anticipo(Guid.NewGuid(), Dia(5), 20000, null) });
            Assert.Equal(10000m, r.Bonos);
            Assert.Equal(20000m, r.Anticipos);
            Assert.Equal(40000m + 50000m + 10000m - 20000m, r.Total);
        }
    }
}
