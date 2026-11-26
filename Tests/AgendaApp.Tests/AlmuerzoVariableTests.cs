using AgendaApp.Context;
using AgendaApp.Services;

namespace AgendaApp.Tests
{
    // Almuerzo variable: regla del almuerzo de un día y cómo reemplaza la pausa semanal
    public class AlmuerzoVariableTests
    {
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);

        [Fact]
        public void ValidoDentroDeJornadaYFranja()
        {
            Assert.Null(AlmuerzoVariable.Validar(H(15), H(16), H(8), H(19), 60, 120, H(12), H(17)));
        }

        [Fact]
        public void FueraDeLaJornada()
        {
            Assert.Contains("jornada", AlmuerzoVariable.Validar(H(18, 30), H(19, 30), H(8), H(19), null, null, null, null));
        }

        [Fact]
        public void FueraDeLaFranja()
        {
            Assert.Contains("entre", AlmuerzoVariable.Validar(H(11), H(12), H(8), H(19), null, null, H(12), H(17)));
        }

        [Theory]
        [InlineData(30, "al menos")]   // más corto que el mínimo
        [InlineData(150, "máximo")]    // más largo que el máximo
        public void Duracion(int minutos, string esperado)
        {
            var r = AlmuerzoVariable.Validar(H(13), H(13) + TimeSpan.FromMinutes(minutos), H(8), H(19), 60, 120, null, null);
            Assert.Contains(esperado, r);
        }

        [Fact]
        public void FinAntesDeInicio()
        {
            Assert.NotNull(AlmuerzoVariable.Validar(H(14), H(13), H(8), H(19), null, null, null, null));
        }

        [Theory]
        [InlineData(null, null, 60)]
        [InlineData(45, null, 45)]
        [InlineData(null, 30, 30)]
        [InlineData(90, 60, 60)]
        public void DuracionSugerida(int? min, int? max, int esperado)
        {
            Assert.Equal(esperado, AlmuerzoVariable.DuracionSugerida(min, max));
        }

        [Fact]
        public void ReemplazaLaPausaSemanal()
        {
            var h = new UserSchedule { IsAvailable = true, StartTime = "08:00", EndTime = "18:00", BreakStart = "12:00", BreakEnd = "13:00" };
            // Fijo: tal cual
            Assert.Same(h, AlmuerzoVariable.Aplicar(h, false, (H(15), H(16))));
            // Variable con almuerzo del día: ese
            var v = AlmuerzoVariable.Aplicar(h, true, (H(15), H(16)))!;
            Assert.Equal(("15:00", "16:00", "08:00"), (v.BreakStart, v.BreakEnd, v.StartTime));
            Assert.Equal("12:00", h.BreakStart); // no toca el original
            // Variable sin marcar: sin pausa
            var sin = AlmuerzoVariable.Aplicar(h, true, null)!;
            Assert.Null(sin.BreakStart);
        }

        [Fact]
        public void JornadaConElAlmuerzoDelDia()
        {
            var dia = DiaEmpresa.Armar(new DateTime(2026, 11, 26), new BusinessSchedule { IsOpen = true, OpenTime = "08:00", CloseTime = "19:00" }, null, null, false);
            var h = AlmuerzoVariable.Aplicar(null, true, (H(15), H(17)));
            var j = dia.Jornada(Guid.NewGuid(), true, h);
            Assert.Equal((H(8), H(19), (TimeSpan?)H(15), (TimeSpan?)H(17)), j);
        }

        [Fact]
        public void VariablePorDefectoSinPausaFija()
        {
            var conPausa = new UserSchedule { BreakStart = "12:00", BreakEnd = "13:00" };
            var sinPausa = new UserSchedule { BreakStart = null, BreakEnd = null };
            Assert.False(AlmuerzoVariable.EsVariable(false, true, sinPausa));   // la empresa no lo permite
            Assert.True(AlmuerzoVariable.EsVariable(true, false, sinPausa));    // sin pausa fija: variable por defecto
            Assert.True(AlmuerzoVariable.EsVariable(true, false, null));
            Assert.False(AlmuerzoVariable.EsVariable(true, false, conPausa));   // con pausa fija: fijo
            Assert.True(AlmuerzoVariable.EsVariable(true, true, conPausa));     // lo eligió
        }

        [Theory]
        [InlineData(null, true, null)]      // como su categoría
        [InlineData("", true, null)]
        [InlineData("all", true, "All")]    // para todos aunque la categoría diga otra cosa
        [InlineData("women", true, "Women")]
        [InlineData("Men", true, "Men")]
        [InlineData("Niños", false, null)]
        public void ParaQuienEsElServicio(string? valor, bool valido, string? esperado)
        {
            Assert.Equal(valido, ServiceAudience.Normalizar(valor, out var a));
            Assert.Equal(esperado, a);
        }

        [Theory]
        [InlineData("All", null)]
        [InlineData("", null)]
        [InlineData("Men", "Men")]
        public void ParaQuienDeLaCategoria(string? valor, string? esperado)
        {
            Assert.True(ServiceAudience.NormalizarCategoria(valor, out var a));
            Assert.Equal(esperado, a);
        }

        [Theory]
        [InlineData(null, "Women", "Women")]   // sigue a su categoría
        [InlineData(null, null, null)]
        [InlineData("All", "Women", null)]     // para todos aunque la categoría sea de mujer
        [InlineData("Men", "Women", "Men")]    // el servicio manda
        public void ParaQuienEfectivo(string? servicio, string? categoria, string? esperado)
        {
            Assert.Equal(esperado, ServiceAudience.Efectivo(servicio, categoria));
        }
    }
}
