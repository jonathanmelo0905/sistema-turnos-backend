using AgendaApp.Context;
using AgendaApp.Services;
using Xunit;

namespace AgendaApp.Tests
{
    // Turnos de días anteriores sin cerrar: qué se permite al cerrarlos tarde y qué horas quedan
    public class CierreTardioTests
    {
        private static readonly DateTime Hoy = new(2026, 12, 1, 9, 0, 0);
        private static readonly DateTime Ayer = new(2026, 11, 30, 15, 0, 0);

        [Theory]
        [InlineData(AppointmentStatus.Pending, true)]
        [InlineData(AppointmentStatus.Confirmed, true)]
        [InlineData(AppointmentStatus.InProgress, false)]   // ese ya va por la transición normal
        [InlineData(AppointmentStatus.PendingOutOfHours, false)]
        [InlineData(AppointmentStatus.Cancelled, false)]
        public void RegistraAtendidoSoloSinIniciar(string desde, bool esperado) =>
            Assert.Equal(esperado, CierreTardio.RegistraAtendido(desde, AppointmentStatus.Completed, Ayer, Hoy));

        [Fact]
        public void HoyNoSeRegistraEnUnPaso() =>
            Assert.False(CierreTardio.RegistraAtendido(AppointmentStatus.Confirmed, AppointmentStatus.Completed, Hoy.AddHours(-2), Hoy));

        [Fact]
        public void SoloHaciaFinalizado() =>
            Assert.False(CierreTardio.RegistraAtendido(AppointmentStatus.Confirmed, AppointmentStatus.InProgress, Ayer, Hoy));

        [Fact]
        public void SinIniciarQuedanLasHorasAgendadas()
        {
            var (inicio, fin) = CierreTardio.Horas(null, Ayer, Ayer.AddMinutes(45));
            Assert.Equal(Ayer, inicio);
            Assert.Equal(Ayer.AddMinutes(45), fin);
        }

        [Fact]
        public void IniciadoConservaSuInicio()
        {
            var (inicio, fin) = CierreTardio.Horas(Ayer.AddMinutes(10), Ayer, Ayer.AddMinutes(45));
            Assert.Equal(Ayer.AddMinutes(10), inicio);
            Assert.Equal(Ayer.AddMinutes(45), fin);
        }

        [Fact]
        public void IniciadoDespuesDelFinNoTerminaAntesDeEmpezar()
        {
            var (inicio, fin) = CierreTardio.Horas(Ayer.AddMinutes(60), Ayer, Ayer.AddMinutes(45));
            Assert.Equal(inicio, fin);
        }

        [Theory]
        [InlineData(AppointmentStatus.Pending, 0, null, CierreTardio.SinCerrar)]
        [InlineData(AppointmentStatus.InProgress, 0, null, CierreTardio.SinCerrar)]
        [InlineData(AppointmentStatus.Completed, 30000, null, CierreTardio.SinCobro)]
        [InlineData(AppointmentStatus.Completed, 30000, ChargeStatuses.Pending, CierreTardio.PorRegistrar)]
        [InlineData(AppointmentStatus.Completed, 30000, ChargeStatuses.Unpaid, null)]
        [InlineData(AppointmentStatus.Completed, 0, null, null)]
        [InlineData(AppointmentStatus.NoShow, 0, null, null)]
        [InlineData(AppointmentStatus.Cancelled, 0, null, null)]
        public void Tipo(string estado, int saldo, string? cobro, string? esperado) =>
            Assert.Equal(esperado, CierreTardio.Tipo(estado, saldo, cobro));
    }
}
