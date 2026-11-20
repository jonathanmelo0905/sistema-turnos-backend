using AgendaApp.Services;

namespace AgendaApp.Tests
{
    // Intervalo de horas en la web: en fila desde el comienzo de cada hueco, de a lo que dura el servicio más corto
    public class IntervaloReservasTests
    {
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);

        private static string[] Horas(IEnumerable<(TimeSpan, TimeSpan)> huecos, int dur, int paso) =>
            IntervaloReservas.Inicios(huecos, dur, paso).Select(t => t.ToString(@"hh\:mm")).ToArray();

        [Theory]
        [InlineData(10, 0, 15)]   // menos de 15 → 15
        [InlineData(18, 0, 30)]
        [InlineData(25, 0, 30)]
        [InlineData(30, 0, 30)]
        [InlineData(40, 0, 45)]
        [InlineData(50, 0, 60)]
        [InlineData(60, 0, 60)]
        [InlineData(30, 10, 45)]  // el margen se suma antes de redondear
        public void PasoAutomatico(int masCorto, int margen, int esperado)
        {
            Assert.Equal(esperado, IntervaloReservas.PasoAutomatico(new[] { masCorto, 120 }, margen));
        }

        [Theory]
        [InlineData(0, 30)]    // Automático
        [InlineData(15, 15)]
        [InlineData(60, 60)]
        public void PasoWeb(int configurado, int esperado)
        {
            Assert.Equal(esperado, IntervaloReservas.PasoWeb(configurado, new[] { 25, 60 }, 0));
        }

        [Fact]
        public void UnaHoraConElDiaLibre()
        {
            var r = Horas(new[] { (H(9), H(12)), (H(13), H(19)) }, 60, 60);
            Assert.Equal(new[] { "09:00", "10:00", "11:00", "13:00", "14:00", "15:00", "16:00", "17:00", "18:00" }, r);
        }

        [Fact]
        public void CadaMediaHora()
        {
            Assert.Equal(new[] { "09:00", "09:30", "10:00", "10:30", "11:00", "11:30" }, Horas(new[] { (H(9), H(12)) }, 30, 30));
            // Un servicio de 1 h con paso de 30: la última que cabe es 11:00
            Assert.Equal(new[] { "09:00", "09:30", "10:00", "10:30", "11:00" }, Horas(new[] { (H(9), H(12)) }, 60, 30));
        }

        [Fact]
        public void DosHoras()
        {
            Assert.Equal(new[] { "08:00", "10:00" }, Horas(new[] { (H(8), H(12)) }, 120, 120));
        }

        [Fact]
        public void MismoDiaArrancaEnLaMasCercana()
        {
            // Son la 1:20: el hueco empieza a la 1:20 y la primera hora es la 1:30
            Assert.Equal(new[] { "13:30", "14:30", "15:30", "16:30", "17:30" }, Horas(new[] { (H(13, 20), H(19)) }, 60, 60));
        }

        [Fact]
        public void HuecoFueraDeLaGrilla()
        {
            // Un turno terminó antes y liberó desde las 10:05
            Assert.Equal(new[] { "10:15" }, Horas(new[] { (H(10, 5), H(12)) }, 60, 60));
        }

        [Fact]
        public void HorasExtraDesdeMedianoche()
        {
            Assert.Equal(new[] { "00:00", "01:00" }, Horas(new[] { (TimeSpan.Zero, H(2)) }, 60, 60));
        }
    }
}
