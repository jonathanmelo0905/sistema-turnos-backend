using AgendaApp.Services;
using static AgendaApp.Services.CorrimientoTurnos;

namespace AgendaApp.Tests
{
    // Reprogramar corriendo los turnos del mismo cliente (2026-11-28)
    public class CorrimientoTurnosTests
    {
        private static readonly Guid Ana = Guid.NewGuid();
        private static readonly Guid Juan = Guid.NewGuid();
        private static DateTime T(int h, int m = 0) => new(2026, 12, 1, h, m, 0);
        private static Turno Tu(int h1, int m1, int h2, int m2, Guid cliente, bool movible = true) =>
            new(Guid.NewGuid(), T(h1, m1), T(h2, m2), cliente, movible);
        // Jornada hasta las 21:00
        private static bool HastaLas9(DateTime i, DateTime f) => f <= T(21);

        [Fact]
        public void CabeSinTocarANadie()
        {
            var p = Planear(T(19), T(20, 30), Ana, 10, new[] { Tu(17, 0, 18, 0, Juan) }, HastaLas9);
            Assert.True(p.Ok);
            Assert.Empty(p.Corridos);
        }

        [Fact]
        public void CorreElSiguienteDelMismoCliente()
        {
            // Ana: 7:00–8:30 (el que se mueve) y 8:30–9:00 seguido. Pasa a 7:30–9:00: el de 8:30 va a 9:00–9:30
            var b = Tu(8, 30, 9, 0, Ana);
            var p = Planear(T(7, 30), T(9), Ana, 10, new[] { b }, HastaLas9);
            Assert.True(p.Ok);
            var c = Assert.Single(p.Corridos);
            Assert.Equal(b.Id, c.Id);
            Assert.Equal(T(9), c.Ini);
            Assert.Equal(T(9, 30), c.Fin);
            Assert.Equal(30, c.Minutos);
        }

        [Fact]
        public void CorreDosEnCadena()
        {
            var p = Planear(T(7, 30), T(9), Ana, 10, new[] { Tu(8, 30, 9, 0, Ana), Tu(9, 0, 10, 0, Ana) }, HastaLas9);
            Assert.True(p.Ok);
            Assert.Equal(new[] { T(9), T(9, 30) }, p.Corridos.Select(c => c.Ini));
        }

        [Fact]
        public void UnTerceroDeOtroClienteLoImpide()
        {
            var juan = Tu(9, 15, 10, 15, Juan);   // Ana corrida quedaría 9:00–9:30, encima de Juan
            var p = Planear(T(7, 30), T(9), Ana, 0, new[] { Tu(8, 30, 9, 0, Ana), juan }, HastaLas9);
            Assert.False(p.Ok);
            Assert.Equal(juan.Id, p.Bloquea!.Id);
            Assert.False(p.SoloMargen);
            Assert.Empty(p.Corridos);
        }

        [Fact]
        public void SoloPorElMargen()
        {
            // Termina a las 9:00 y el de Juan empieza a las 9:05: no se pisan, pero la empresa deja 10 min
            var p = Planear(T(7, 30), T(9), Ana, 10, new[] { Tu(9, 5, 10, 0, Juan) }, HastaLas9);
            Assert.False(p.Ok);
            Assert.True(p.SoloMargen);
        }

        [Fact]
        public void PasaDelCierre()
        {
            var p = Planear(T(19, 30), T(20, 45), Ana, 0, new[] { Tu(20, 30, 21, 0, Ana) }, HastaLas9);
            Assert.False(p.Ok);
            Assert.NotNull(p.FueraDeHorario);
            Assert.Equal(T(21, 15), p.FueraDeHorario!.Fin);
        }

        [Fact]
        public void UnoEnAtencionLoImpide()
        {
            var p = Planear(T(7, 30), T(9), Ana, 0, new[] { Tu(8, 30, 9, 0, Ana, movible: false) }, HastaLas9);
            Assert.False(p.Ok);
            Assert.NotNull(p.Bloquea);
        }

        [Fact]
        public void AlAdelantarNoArrastra()
        {
            // Pasa de 8:00 a 7:00 (dura 1 h): el de Ana de 9:00 queda donde está
            var p = Planear(T(7), T(8), Ana, 0, new[] { Tu(9, 0, 9, 30, Ana) }, HastaLas9);
            Assert.True(p.Ok);
            Assert.Empty(p.Corridos);
        }

        [Fact]
        public void UnoAnteriorQueSeCruzaLoImpide()
        {
            var p = Planear(T(7), T(8), Ana, 0, new[] { Tu(6, 30, 7, 30, Juan) }, HastaLas9);
            Assert.False(p.Ok);
        }

        [Fact]
        public void TextosClaros()
        {
            Assert.Contains("Primero ajusta el turno de Juan", TextoBloqueo("Juan", "Corte", T(8, 30), T(9, 30), "Laura", false, 10));
            Assert.Contains("deja 10 min", TextoBloqueo("Juan", "Corte", T(8, 30), T(9, 30), "Laura", true, 10));
            Assert.Contains("Laura atiende hasta", TextoCierre("Corte", T(21, 15), "Laura", T(21)));
        }
    }
}
