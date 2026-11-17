using AgendaApp.Context;
using AgendaApp.Services.Contabilidad;
using AgendaApp.Services.Promociones;
using static AgendaApp.Services.Promociones.MotorDescuentos;

namespace AgendaApp.Tests
{
    // Promociones P1: motor de descuentos (REGLAS-CONTABLES §5.3 y §12.1, docs/PROMOCIONES.md)
    public class MotorDescuentosTests
    {
        private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

        [Fact]
        public void Sin_descuentos_el_neto_es_la_lista()
        {
            var r = Calcular(45000, null);
            Assert.Equal(45000, r.Neto);
            Assert.Empty(r.Lineas);
            Assert.Null(r.PctValle);
            Assert.Equal(45000, r.PrecioComisionable);
        }

        // Compatibilidad: el neto de Horas Valle es idéntico al de antes del motor
        [Theory]
        [InlineData(45000, 15)]
        [InlineData(33333, 7)]
        [InlineData(10050, 25)]
        [InlineData(3, 50)]
        public void Valle_da_el_mismo_neto_que_antes(int lista, int pct)
        {
            var antes = Dinero.Redondear(lista * (100 - pct) / 100m);
            var r = Calcular(lista, pct);
            Assert.Equal(antes, r.Neto);
            Assert.Equal(pct, r.PctValle);
            var l = Assert.Single(r.Lineas);
            Assert.Equal(DiscountOrigins.Valley, l.Origen);
            Assert.Equal(lista - antes, l.Monto);
            Assert.Equal(r.Neto, r.PrecioComisionable);   // Valle comisiona sobre el neto
        }

        [Fact]
        public void Valle_en_cero_o_negativo_no_crea_linea()
        {
            Assert.Empty(Calcular(45000, 0).Lineas);
            Assert.Empty(Calcular(45000, -5).Lineas);
            Assert.Empty(Calcular(0, 20).Lineas);
            Assert.Empty(Calcular(1, 50).Lineas);   // 0,5 redondea a 1: no hay descuento real
        }

        [Fact]
        public void Porcentaje_redondea_lejos_del_cero()
        {
            // 10 % de 45.005 = 4.500,5 → 4.501
            var r = Calcular(45005, null, new[] { new Promocion(A, Porcentaje, 10) });
            Assert.Equal(4501, r.Lineas[0].Monto);
            Assert.Equal(40504, r.Neto);
            Assert.Equal(10, r.Lineas[0].Pct);
            Assert.Equal(A, r.PromocionAplicada);
        }

        [Fact]
        public void Monto_fijo_y_tope_al_precio_de_lista()
        {
            Assert.Equal(35000, Calcular(45000, null, new[] { new Promocion(A, Monto, 10000) }).Neto);
            var r = Calcular(8000, null, new[] { new Promocion(A, Monto, 10000) });
            Assert.Equal(0, r.Neto);
            Assert.Equal(8000, r.Lineas[0].Monto);
            Assert.Null(r.Lineas[0].Pct);
        }

        [Fact]
        public void Tope_en_pesos_del_porcentaje()
        {
            var r = Calcular(200000, null, new[] { new Promocion(A, Porcentaje, 50, Tope: 30000) });
            Assert.Equal(30000, r.Lineas[0].Monto);
            Assert.Equal(170000, r.Neto);
        }

        [Fact]
        public void Precio_minimo_no_alcanzado_no_aplica()
        {
            var r = Calcular(30000, null, new[] { new Promocion(A, Monto, 5000, PrecioMinimo: 40000) });
            Assert.Empty(r.Lineas);
            Assert.Null(r.PromocionAplicada);
        }

        [Fact]
        public void Gana_la_promocion_de_mayor_descuento()
        {
            var r = Calcular(50000, null, new[] { new Promocion(A, Porcentaje, 10), new Promocion(B, Monto, 8000) });
            Assert.Equal(B, r.PromocionAplicada);
            Assert.Single(r.Lineas);
            Assert.Equal(42000, r.Neto);
        }

        [Fact]
        public void No_combinable_aplica_la_mayor_y_en_empate_queda_valle()
        {
            var mayor = Calcular(50000, 10, new[] { new Promocion(A, Porcentaje, 20) });
            Assert.Equal(A, mayor.PromocionAplicada);
            Assert.Null(mayor.PctValle);
            Assert.Equal(40000, mayor.Neto);

            var menor = Calcular(50000, 20, new[] { new Promocion(A, Porcentaje, 10) });
            Assert.Null(menor.PromocionAplicada);
            Assert.Equal(20, menor.PctValle);

            var empate = Calcular(50000, 10, new[] { new Promocion(A, Monto, 5000) });
            Assert.Null(empate.PromocionAplicada);
            Assert.Equal(10, empate.PctValle);
        }

        [Fact]
        public void Combinable_suma_las_dos_sobre_la_lista_con_tope()
        {
            var r = Calcular(50000, 10, new[] { new Promocion(A, Porcentaje, 20, CombinaConValle: true) });
            Assert.Equal(2, r.Lineas.Count);
            Assert.Equal(15000, r.TotalDescuentos);   // 5.000 de Valle + 10.000 de la promoción
            Assert.Equal(35000, r.Neto);

            var tope = Calcular(50000, 30, new[] { new Promocion(A, Monto, 45000, CombinaConValle: true) });
            Assert.Equal(0, tope.Neto);
            Assert.Equal(35000, tope.Lineas.Single(l => l.Origen == DiscountOrigins.Promotion).Monto);
            Assert.Null(tope.Lineas.Single(l => l.Origen == DiscountOrigins.Promotion).Pct);
        }

        [Fact]
        public void Negocio_asume_comisiona_sobre_la_lista_y_valle_no()
        {
            var asume = Calcular(50000, null, new[] { new Promocion(A, Porcentaje, 20, NegocioAsume: true) });
            Assert.Equal(40000, asume.Neto);
            Assert.Equal(50000, asume.PrecioComisionable);

            var mixto = Calcular(50000, 10, new[] { new Promocion(A, Monto, 10000, CombinaConValle: true, NegocioAsume: true) });
            Assert.Equal(35000, mixto.Neto);
            Assert.Equal(45000, mixto.PrecioComisionable);   // asume la promoción, no Valle
        }

        [Fact]
        public void Tipo_invalido_falla()
        {
            Assert.Throws<ArgumentException>(() => Calcular(50000, null, new[] { new Promocion(A, "Raro", 10) }));
        }
    }
}
