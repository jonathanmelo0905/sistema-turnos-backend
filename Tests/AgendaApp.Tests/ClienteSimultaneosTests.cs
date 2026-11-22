using AgendaApp.Services;

namespace AgendaApp.Tests
{
    // Servicio compartido: máximo 2 turnos a la vez por cliente
    public class ClienteSimultaneosTests
    {
        private static readonly DateTime Dia = new(2026, 12, 1);
        private static DateTime H(int h, int m = 0) => Dia.AddHours(h).AddMinutes(m);

        [Fact]
        public void UnoExistente_NoSonTres()
        {
            Assert.Null(ClienteSimultaneos.Tres(new[] { (H(10), H(11)) }, H(10), H(11)));
        }

        [Fact]
        public void SeguidosMasUnoCompartido_NoSonTres()
        {
            // Manicure 10–11 y pedicure 11–12 con Andrea; cabello 10–12 con Laura: nunca hay más de 2 a la vez
            Assert.Null(ClienteSimultaneos.Tres(new[] { (H(10), H(11)), (H(11), H(12)) }, H(10), H(12)));
        }

        [Fact]
        public void DosALaVezMasOtro_SonTres()
        {
            Assert.Equal((0, 1), ClienteSimultaneos.Tres(new[] { (H(10), H(11)), (H(10), H(11)) }, H(10, 30), H(11, 30)));
        }

        [Fact]
        public void DosQueSeCruzanFueraDelNuevo_NoSonTres()
        {
            // Los dos existentes se cruzan de 9:00 a 9:30, pero el nuevo empieza a las 9:30
            Assert.Null(ClienteSimultaneos.Tres(new[] { (H(9), H(10)), (H(8, 30), H(9, 30)) }, H(9, 30), H(10, 30)));
        }
    }
}
