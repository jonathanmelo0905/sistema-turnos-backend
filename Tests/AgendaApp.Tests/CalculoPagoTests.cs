using AgendaApp.Context;
using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Motor de liquidación (CalculoPago.Calcular). Casos de las auditorías: P-02, P-14, P-15 y P-31 (Claudia).
    public class CalculoPagoTests
    {
        // ── Comisión por línea

        [Fact]
        public void Comision_general_por_linea_y_la_suma_de_lineas_es_la_variable()
        {
            var r = Noviembre(Comision(40), new[] { Servicio(50000, Dia(3)), Servicio(35000, Dia(4)) });
            Assert.Equal(34000m, r.Variable);
            Assert.Equal(r.Variable, r.Lineas.Sum(l => l.Comision));
            Assert.Equal(85000m, r.Produccion);
            Assert.Equal(2, r.Servicios);
        }

        [Fact]
        public void P31_comision_con_medio_peso_redondea_por_linea_lejos_del_cero()
        {
            // 15 % de 3.350 = 502,5 → 503 en cada línea; el total es la suma de líneas ya redondeadas
            var r = Noviembre(Comision(15), new[] { Servicio(3350, Dia(3)), Servicio(3350, Dia(4)) });
            Assert.All(r.Lineas, l => Assert.Equal(503m, l.Comision));
            Assert.Equal(1006m, r.Variable);
        }

        [Fact]
        public void P31_base_prorrateada_17_de_30_dias()
        {
            // 1.250.000 × 0,5666666667 = 708.333,3333… → 708.333
            var r = Calcular(Comision(0, 1_250_000), Dia(1), Dia(17), Array.Empty<Linea>(), false);
            Assert.Equal(708333m, r.Base);
        }

        [Fact]
        public void P02_comision_de_33_33_y_basico_prorrateado_suman_el_total()
        {
            var r = Calcular(Comision(33.33m, 1_000_000), Dia(1), Dia(17), new[] { Servicio(100000, Dia(5)) }, false);
            Assert.Equal(33330m, r.Variable);
            Assert.Equal(566667m, r.Base);                         // 1.000.000 × 0,5666666667 = 566.666,67
            Assert.Equal(r.Base + r.Variable, r.Total);
        }

        [Fact]
        public void Tarifa_por_servicio_reemplaza_la_general()
        {
            var tarifas = new Dictionary<Guid, Tarifa> { [Corte] = new(null, 10000), [Tinte] = new(50, null) };
            var e = Esq(PaySchemes.Commission, pct: 40, porServicio: tarifas);
            var otro = Guid.NewGuid();
            var r = Noviembre(e, new[]
            {
                Servicio(30000, Dia(2), Corte),   // fijo 10.000
                Servicio(80000, Dia(3), Tinte),   // 50 % = 40.000
                Servicio(20000, Dia(4), otro)     // general 40 % = 8.000
            });
            Assert.Equal(58000m, r.Variable);
            Assert.Equal(r.Variable, r.Lineas.Sum(l => l.Comision));
        }

        [Fact]
        public void Valor_fijo_por_servicio()
        {
            var r = Noviembre(Esq(PaySchemes.FixedPerService, fijo: 8000),
                new[] { Servicio(30000, Dia(2)), Servicio(45000, Dia(3)), Servicio(25000, Dia(4)) });
            Assert.Equal(24000m, r.Variable);
        }

        // ── Adicionales (P-14: lo atendido con adicionales de distinto modo)

        [Fact]
        public void P14_adicionales_comisionan_segun_su_modo()
        {
            var r = Noviembre(Comision(30), new[]
            {
                Servicio(100000, Dia(2)),                                   // 30 % = 30.000
                Adicional(20000, Dia(2), ExtraCommission.Service),          // como el servicio: 30 % = 6.000
                Adicional(10000, Dia(2), ExtraCommission.Own, 10),          // propio 10 % = 1.000
                Adicional(15000, Dia(2), ExtraCommission.None)              // para la empresa = 0
            });
            Assert.Equal(37000m, r.Variable);
            Assert.Equal(r.Variable, r.Lineas.Sum(l => l.Comision));
            // Solo lo comisionable cuenta como producción (servicio + adicional "como el servicio")
            Assert.Equal(120000m, r.Produccion);
            Assert.Equal(1, r.Servicios);
        }

        [Fact]
        public void Adicional_como_servicio_no_suma_cuando_el_servicio_paga_fijo()
        {
            var r = Noviembre(Esq(PaySchemes.FixedPerService, fijo: 8000),
                new[] { Servicio(30000, Dia(2)), Adicional(20000, Dia(2), ExtraCommission.Service) });
            Assert.Equal(8000m, r.Variable);
        }

        // ── Sobre tope y escalonado

        [Fact]
        public void Sobre_tope_mes_completo()
        {
            var r = Noviembre(Esq(PaySchemes.OverThreshold, tope: 2_000_000, pctSobreTope: 20),
                new[] { Servicio(2_500_000, Dia(10)) });
            Assert.Equal(100000m, r.Variable);   // (2.500.000 − 2.000.000) × 20 %
        }

        [Fact]
        public void Sobre_tope_prorratea_el_tope_en_medio_mes()
        {
            var r = Calcular(Esq(PaySchemes.OverThreshold, tope: 2_000_000, pctSobreTope: 20), Dia(1), Dia(15),
                new[] { Servicio(1_500_000, Dia(10)) }, false);
            Assert.Equal(100000m, r.Variable);   // tope 1.000.000 → (1.500.000 − 1.000.000) × 20 %
        }

        [Fact]
        public void Sobre_tope_sin_superarlo_no_paga_variable()
        {
            var r = Noviembre(Esq(PaySchemes.OverThreshold, tope: 2_000_000, pctSobreTope: 20),
                new[] { Servicio(1_800_000, Dia(10)) });
            Assert.Equal(0m, r.Variable);
        }

        [Fact]
        public void P15_escalonado_cada_tramo_paga_su_porcentaje()
        {
            // 0–2 M al 30 % y lo que sobra al 40 %, con 3.000.000: 600.000 + 400.000
            var tramos = new[] { new Tramo(2_000_000, 30), new Tramo(null, 40) };
            var r = Noviembre(Esq(PaySchemes.Tiered, tramos: tramos), new[] { Servicio(3_000_000, Dia(10)) });
            Assert.Equal(1_000_000m, r.Variable);
            Assert.Equal(new[] { 600000m, 400000m }, r.Tramos.Select(t => t.Valor));
            Assert.Equal(r.Variable, r.Tramos.Sum(t => t.Valor));
        }

        // ── Propinas, ajustes, anticipos y costo

        [Fact]
        public void Propinas_solo_suman_al_total_si_se_pagan_en_el_cierre()
        {
            var lineas = new[] { Servicio(50000, Dia(2), propina: 5000) };
            var sin = Noviembre(Comision(40), lineas, propinasEnCierre: false);
            var con = Noviembre(Comision(40), lineas, propinasEnCierre: true);
            Assert.Equal(20000m, sin.Total);
            Assert.Equal(25000m, con.Total);
            Assert.Equal(5000m, sin.Propinas);
            // La propina nunca es costo de la empresa
            Assert.Equal(sin.Costo, con.Costo);
        }

        [Fact]
        public void Total_con_bonos_descuentos_y_anticipos_y_costo_sin_anticipos()
        {
            var r = Noviembre(Comision(40, 1_000_000), new[] { Servicio(100000, Dia(2)) },
                ajustes: new[] { new Ajuste("Bono", 50000, "Meta"), new Ajuste("Descuento", 20000, "Daño") },
                anticipos: new[] { new Anticipo(Guid.NewGuid(), Dia(5), 30000, null) });
            Assert.Equal(1_000_000m + 40000 + 50000 - 20000 - 30000, r.Total);
            // Costo = base + variable + bonos − descuentos (sin anticipos: ya salieron, no son costo)
            Assert.Equal(1_000_000m + 40000 + 50000 - 20000, r.Costo);
        }

        [Fact]
        public void Ajustes_con_medio_peso_se_redondean_lejos_del_cero()
        {
            var r = Noviembre(Comision(0), Array.Empty<Linea>(),
                ajustes: new[] { new Ajuste("Bono", 1000.5m, "x"), new Ajuste("Descuento", 500.5m, "y") });
            Assert.Equal(1001m, r.Bonos);
            Assert.Equal(501m, r.Descuentos);
            Assert.Equal(500m, r.Total);
        }

        [Fact]
        public void Solo_base_sin_variable()
        {
            var r = Noviembre(Esq(PaySchemes.None, baseMensual: 1_300_000), new[] { Servicio(80000, Dia(2)) });
            Assert.Equal(1_300_000m, r.Base);
            Assert.Equal(0m, r.Variable);
            Assert.Equal(1_300_000m, r.Total);
        }
    }
}
