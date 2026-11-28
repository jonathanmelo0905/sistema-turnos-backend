using AgendaApp.Context;
using AgendaApp.Services;

namespace AgendaApp.Tests
{
    // Jornadas en que la web deja reservar un servicio (2026-11-28): Mañana < 12:00, Tarde 12:00–18:00, Noche desde 18:00
    public class JornadasServicioTests
    {
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);

        private static string[] Horas(List<TimeSpan> l) => l.Select(t => t.ToString(@"hh\:mm")).ToArray();

        [Theory]
        [InlineData(5, 0, JornadasServicio.Manana)]
        [InlineData(11, 59, JornadasServicio.Manana)]
        [InlineData(12, 0, JornadasServicio.Tarde)]
        [InlineData(17, 45, JornadasServicio.Tarde)]
        [InlineData(18, 0, JornadasServicio.Noche)]
        [InlineData(22, 30, JornadasServicio.Noche)]
        public void DeQueJornada(int h, int m, byte esperada) => Assert.Equal(esperada, JornadasServicio.De(H(h, m)));

        [Fact]
        public void PermiteSoloLasElegidas()
        {
            const byte mananaYTarde = JornadasServicio.Manana | JornadasServicio.Tarde;
            Assert.True(JornadasServicio.Permite(mananaYTarde, H(9)));
            Assert.True(JornadasServicio.Permite(mananaYTarde, H(17, 30)));
            Assert.False(JornadasServicio.Permite(mananaYTarde, H(18)));
            Assert.True(JornadasServicio.Permite(JornadasServicio.Noche, H(19)));
            Assert.False(JornadasServicio.Permite(JornadasServicio.Noche, H(11)));
            // Un valor inválido guardado se toma como todas
            Assert.True(JornadasServicio.Permite(0, H(20)));
        }

        [Theory]
        [InlineData(null, true, 7)]
        [InlineData(1, true, 1)]
        [InlineData(6, true, 6)]
        [InlineData(7, true, 7)]
        [InlineData(0, false, 7)]
        [InlineData(8, false, 7)]
        public void Normalizar(int? valor, bool ok, int esperado)
        {
            Assert.Equal(ok, JornadasServicio.Normalizar(valor, out var b));
            Assert.Equal((byte)esperado, b);
        }

        [Fact]
        public void TextoDeLasJornadas()
        {
            Assert.Equal("la mañana y la tarde", JornadasServicio.Texto(3));
            Assert.Equal("la noche", JornadasServicio.Texto(4));
            Assert.Equal("la mañana, la tarde y la noche", JornadasServicio.Texto(7));
        }

        [Fact]
        public void TodasConElMismoPasoEsIgualQueSiempre()
        {
            var huecos = new[] { (H(9), H(20)) };
            Assert.Equal(Horas(IntervaloReservas.Inicios(huecos, 60, 30)),
                Horas(IntervaloReservas.IniciosPorJornadas(huecos, 60, JornadasServicio.Todas, _ => 30)));
        }

        [Fact]
        public void SinNocheNoOfreceDesdeLasSeis()
        {
            var huecos = new[] { (H(16), H(21)) };
            var horas = Horas(IntervaloReservas.IniciosPorJornadas(huecos, 30, JornadasServicio.Manana | JornadasServicio.Tarde, _ => 30));
            Assert.Equal(new[] { "16:00", "16:30", "17:00", "17:30" }, horas);
        }

        [Fact]
        public void SoloNocheEmpiezaALasSeis()
        {
            var huecos = new[] { (H(16), H(20)) };
            var horas = Horas(IntervaloReservas.IniciosPorJornadas(huecos, 60, JornadasServicio.Noche, _ => 60));
            Assert.Equal(new[] { "18:00", "19:00" }, horas);
        }

        [Fact]
        public void CadaJornadaConSuPaso()
        {
            // El servicio corto de 30 min no se reserva de noche: la noche va de a 60 (el siguiente más corto)
            var huecos = new[] { (H(17), H(20)) };
            var horas = Horas(IntervaloReservas.IniciosPorJornadas(huecos, 60, JornadasServicio.Todas,
                j => j == JornadasServicio.Noche ? 60 : 30));
            Assert.Equal(new[] { "17:00", "17:30", "18:00", "19:00" }, horas);
        }

        [Fact]
        public void ElTurnoPuedeTerminarEnLaJornadaSiguiente()
        {
            // Empieza a las 11:30 (mañana) y termina a las 12:30: se ofrece aunque la tarde no esté permitida
            var huecos = new[] { (H(11), H(13)) };
            var horas = Horas(IntervaloReservas.IniciosPorJornadas(huecos, 60, JornadasServicio.Manana, _ => 30));
            Assert.Equal(new[] { "11:00", "11:30" }, horas);
        }
    }

    // Intercambiar dos turnos que se cruzan (2026-11-28)
    public class IntercambioTurnosTests
    {
        private static DateTime T(int h, int m = 0) => new(2026, 12, 1, h, m, 0);

        [Theory]
        [InlineData(9, 0, 10, 0, 9, 0, 11, 0, true)]     // misma hora de inicio
        [InlineData(9, 0, 10, 0, 9, 30, 10, 30, true)]   // se pisan
        [InlineData(9, 30, 10, 30, 9, 0, 10, 0, true)]
        [InlineData(9, 0, 10, 0, 10, 0, 11, 0, false)]   // seguidos: no se cruzan
        [InlineData(9, 0, 10, 0, 14, 0, 15, 0, false)]
        public void SeCruzan(int h1, int m1, int h2, int m2, int h3, int m3, int h4, int m4, bool esperado) =>
            Assert.Equal(esperado, IntercambioTurnos.SeCruzan(T(h1, m1), T(h2, m2), T(h3, m3), T(h4, m4)));

        [Theory]
        [InlineData(AppointmentStatus.Pending, true)]
        [InlineData(AppointmentStatus.Confirmed, true)]
        [InlineData(AppointmentStatus.PendingOutOfHours, true)]
        [InlineData(AppointmentStatus.InProgress, false)]
        [InlineData(AppointmentStatus.Completed, false)]
        [InlineData(AppointmentStatus.Cancelled, false)]
        public void SoloAntesDeEmpezar(string estado, bool esperado) => Assert.Equal(esperado, IntercambioTurnos.Admite(estado));
    }
}
