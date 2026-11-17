using AgendaApp.Services;
using Xunit;

namespace AgendaApp.Tests
{
    // Terminó antes: la agenda queda libre desde la hora redondeada hacia arriba a 5 min, nunca antes de 5 min del inicio
    public class FinAnticipadoTests
    {
        private static readonly DateTime Inicio = new(2026, 11, 17, 15, 0, 0);

        [Theory]
        [InlineData(15, 32, 0, 15, 35)]   // 3:32 → 3:35
        [InlineData(15, 30, 0, 15, 30)]   // justo en un múltiplo de 5: no se mueve
        [InlineData(15, 30, 20, 15, 35)]  // 3:30:20 → 3:35 (los segundos cuentan)
        [InlineData(15, 57, 0, 16, 0)]    // pasa a la hora siguiente
        [InlineData(15, 1, 0, 15, 5)]     // muy al comienzo: nunca antes de inicio + 5 min
        public void RedondeaHaciaArriba(int h, int m, int s, int eh, int em)
        {
            var r = AppointmentService.FinAnticipado(new DateTime(2026, 11, 17, h, m, s), Inicio);
            Assert.Equal(new DateTime(2026, 11, 17, eh, em, 0), r);
        }

        [Fact]
        public void NuncaAntesDeCincoMinutosDelInicio()
        {
            var r = AppointmentService.FinAnticipado(Inicio.AddSeconds(30), Inicio);
            Assert.Equal(Inicio.AddMinutes(5), r);
        }
    }
}
