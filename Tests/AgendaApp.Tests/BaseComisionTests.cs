using AgendaApp.Context;
using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Base de la comisión "cobrado" (Finanzas 2 T11, REGLAS-CONTABLES §8.2): cada pago es una línea con la parte pagada
    // (Precio) y la proporción del servicio (Fraccion); la fecha de la línea es la del servicio (define el porcentaje).
    public class BaseComisionTests
    {
        private static readonly Guid Cita = Guid.Parse("00000000-0000-0000-0000-0000000000c1");

        private static Linea Pago(decimal parte, decimal fraccion, DateTime servicio, decimal propina = 0) =>
            new(Cita, servicio, "Cliente", Corte, "Servicio", parte, propina, Base: CommissionBases.Collected, Fraccion: fraccion, PagoId: Guid.NewGuid());

        [Fact]
        public void P33_pago_de_60_y_luego_de_40_comisiona_24_y_16()
        {
            // Cita de $100.000 al 40 %: en un periodo paga 60.000 y en el siguiente 40.000
            var primero = Noviembre(Comision(40), new[] { Pago(60000, 0.6m, Dia(10)) });
            var segundo = Calcular(Comision(40), Dia(1, 12), Dia(31, 12), new[] { Pago(40000, 0.4m, Dia(10)) }, true);
            Assert.Equal(24000m, primero.Variable);
            Assert.Equal(16000m, segundo.Variable);
            Assert.Equal(40000m, primero.Variable + segundo.Variable);
        }

        [Fact]
        public void P33_la_propina_no_entra_a_la_comision()
        {
            var r = Noviembre(Comision(40), new[] { Pago(60000, 0.6m, Dia(10), propina: 5000) }, propinasEnCierre: true);
            Assert.Equal(24000m, r.Variable);
            Assert.Equal(5000m, r.Propinas);
        }

        [Fact]
        public void Dos_pagos_del_mismo_servicio_en_el_periodo_cuentan_un_servicio()
        {
            var r = Noviembre(Comision(40), new[] { Pago(60000, 0.6m, Dia(10)), Pago(40000, 0.4m, Dia(10)) });
            Assert.Equal(1, r.Servicios);
            Assert.Equal(40000m, r.Variable);
        }

        [Fact]
        public void Fijo_por_servicio_se_paga_en_la_proporcion_del_pago()
        {
            var r = Noviembre(Esq(PaySchemes.FixedPerService, fijo: 10000), new[] { Pago(30000, 0.25m, Dia(10)) });
            Assert.Equal(2500m, r.Variable);
        }

        [Fact]
        public void P32_servicio_de_antes_del_periodo_comisiona_con_el_porcentaje_de_su_fecha()
        {
            // Hasta el 15/11 rige 40 %; desde el 16/11, 50 %. Liquidación de diciembre: un pago de un servicio del 10/11
            // (40 %) y uno de un servicio del 2/12 (50 %).
            var vig = new List<Vigencia> { new(DesdeSiempre, Comision(40, 1_000_000)), new(Dia(16), Comision(50, 1_000_000)) };
            var lineas = new[]
            {
                new Linea(Cita, Dia(10), "A", Corte, "Servicio", 10000, 0, Base: CommissionBases.Collected),
                new Linea(Guid.NewGuid(), Dia(2, 12), "B", Corte, "Servicio", 10000, 0, Base: CommissionBases.Collected)
            };
            var r = CalcularVigencias(vig, Dia(1, 12), Dia(31, 12), null, null, lineas, true);
            Assert.Equal(4000m + 5000m, r.Variable);
            Assert.Equal(1_000_000m, r.Base);           // la base fija se paga una sola vez
        }

        [Fact]
        public void Servicio_de_antes_con_el_mismo_esquema_va_en_la_misma_parte()
        {
            var vig = new List<Vigencia> { new(DesdeSiempre, Comision(40, 1_000_000)) };
            var lineas = new[] { new Linea(Cita, Dia(20), "A", Corte, "Servicio", 10000, 0, Base: CommissionBases.Collected) };
            var r = CalcularVigencias(vig, Dia(1, 12), Dia(31, 12), null, null, lineas, true);
            Assert.Equal(4000m, r.Variable);
            Assert.Equal(1_000_000m, r.Base);
            Assert.Single(r.Lineas);
        }
    }
}
