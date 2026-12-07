using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;

namespace AgendaApp.Tests
{
    // Almuerzo del equipo (2026-12-07): regla de un almuerzo (fijo o del día), quién puede marcarlo en Inicio, cómo la
    // marca del día reemplaza al fijo, desde dónde se sugiere y el aviso al agendar encima desde el panel
    public class AlmuerzoTests
    {
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);
        private static UserSchedule Dia(string? p1 = null, string? p2 = null) =>
            new() { IsAvailable = true, StartTime = "08:00", EndTime = "19:00", BreakStart = p1, BreakEnd = p2 };

        [Fact]
        public void ValidoDentroDeJornadaYRango()
        {
            Assert.Null(Almuerzo.Validar(H(15), H(16), H(8), H(19), 60, 120, H(12), H(17)));
        }

        [Fact]
        public void FueraDeLaJornada()
        {
            Assert.Contains("jornada", Almuerzo.Validar(H(18, 30), H(19, 30), H(8), H(19), null, null, null, null));
        }

        [Fact]
        public void FueraDelRangoDeLaEmpresa()
        {
            Assert.Contains("entre", Almuerzo.Validar(H(11), H(12), H(8), H(19), null, null, H(12), H(17)));
            Assert.Contains("entre", Almuerzo.FueraDelRango(H(16, 30), H(17, 30), H(12), H(17)));
            Assert.Null(Almuerzo.FueraDelRango(H(16, 30), H(17, 30), null, null));
        }

        [Theory]
        [InlineData(30, true)]
        [InlineData(60, false)]
        [InlineData(150, true)]
        public void Duracion(int minutos, bool error)
        {
            var r = Almuerzo.Validar(H(13), H(13) + TimeSpan.FromMinutes(minutos), H(8), H(19), 60, 120, null, null);
            Assert.Equal(error, r != null);
        }

        [Fact]
        public void RegresoAntesDeSalir()
        {
            Assert.NotNull(Almuerzo.Validar(H(14), H(13), H(8), H(19), null, null, null, null));
        }

        [Theory]
        [InlineData(null, null, 60)]
        [InlineData(45, null, 45)]
        [InlineData(null, 30, 30)]
        [InlineData(90, 60, 60)]
        public void DuracionSugerida(int? min, int? max, int esperado)
        {
            Assert.Equal(esperado, Almuerzo.DuracionSugerida(min, max));
        }

        [Fact]
        public void LaMarcaDelDiaMandaSobreLaFija()
        {
            var h = Dia("12:00", "13:00");
            Assert.Same(h, Almuerzo.Aplicar(h, null));             // sin marca: la fija tal cual
            var v = Almuerzo.Aplicar(h, (H(15), H(16)))!;
            Assert.Equal("15:00", v.BreakStart);
            Assert.Equal("12:00", h.BreakStart);                   // no toca la fila
            Assert.Equal("08:00", v.StartTime);
            Assert.Null(Almuerzo.SinAlmuerzo(h)!.BreakStart);
        }

        [Fact]
        public void PuedeMarcarEnInicio()
        {
            var conFija = Dia("12:00", "13:00");
            var sinFija = Dia();
            Assert.True(Almuerzo.PuedeMarcar(true, conFija, false));    // modo Libre: siempre
            Assert.False(Almuerzo.PuedeMarcar(false, conFija, false));  // Obligatorio con hora fija: no
            Assert.True(Almuerzo.PuedeMarcar(false, sinFija, false));   // día sin hora fija: sí
            Assert.True(Almuerzo.PuedeMarcar(false, null, false));
            Assert.True(Almuerzo.PuedeMarcar(false, conFija, true));    // una cita quedó encima: sí
        }

        [Fact]
        public void SugerenciasDesdeLasOnceODesdeElRango()
        {
            Assert.Equal((H(11), H(19)), Almuerzo.VentanaSugerencias(H(8), H(19), null, null));
            Assert.Equal((H(13), H(19)), Almuerzo.VentanaSugerencias(H(13), H(19), null, null));   // entra después de las 11
            Assert.Equal((H(10), H(15)), Almuerzo.VentanaSugerencias(H(8), H(19), H(10), H(15)));  // el rango manda
            Assert.Equal((H(12), H(14)), Almuerzo.VentanaSugerencias(H(12), H(14), H(10), H(15)));
        }

        [Fact]
        public void AvisoAlAgendarEncima()
        {
            var hoy = new DateTime(2026, 12, 7);
            var antes = AlmuerzoCruzado.De("Ana", hoy, H(13), H(14), hoy.AddHours(10));
            Assert.False(antes.InProgress);
            Assert.Contains("almuerzo de Ana", antes.Message);
            var durante = AlmuerzoCruzado.De("Ana", hoy, H(13), H(14), hoy.AddHours(13).AddMinutes(20));
            Assert.True(durante.InProgress);
            Assert.Contains("local", durante.Message);
            Assert.False(AlmuerzoCruzado.De("Ana", hoy.AddDays(1), H(13), H(14), hoy.AddHours(13).AddMinutes(20)).InProgress);
        }
    }
}
