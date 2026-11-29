using AgendaApp.Services;
using static AgendaApp.Services.Itinerarios;

namespace AgendaApp.Tests
{
    // Experiencia completa: itinerarios de servicios seguidos con una o varias personas
    public class ItinerariosTests
    {
        private static readonly Guid X = Guid.NewGuid(), Y = Guid.NewGuid();
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);
        private static Dictionary<Guid, List<(TimeSpan, TimeSpan)>> Huecos(params (Guid p, int desde, int hasta)[] l) =>
            l.GroupBy(x => x.p).ToDictionary(g => g.Key, g => g.Select(x => (H(x.desde), H(x.hasta))).ToList());
        private static readonly Dictionary<Guid, int> SinLimite = new();

        [Fact]
        public void OrdenElegido_SiCabe()
        {
            var pasos = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { X }), new Paso(2, 60, new[] { Y }) };
            var o = Buscar(pasos, Huecos((X, 8, 10), (Y, 10, 11)), SinLimite, new[] { H(8) });
            Assert.Single(o);
            Assert.False(o[0].Reordenado);
            Assert.Equal(new[] { H(8), H(9), H(10) }, o[0].Tramos.Select(t => t.Ini));
            Assert.Equal(H(11), o[0].Fin);
        }

        [Fact]
        public void Reordena_ParaQueQuepa()
        {
            // Y solo puede de 8 a 9 y X de 9 a 11: Y primero y luego los dos con X
            var pasos = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { X }), new Paso(2, 60, new[] { Y }) };
            var o = Buscar(pasos, Huecos((X, 9, 11), (Y, 8, 9)), SinLimite, new[] { H(8) });
            Assert.Single(o);
            Assert.True(o[0].Reordenado);
            Assert.Equal(new[] { Y, X, X }, o[0].Tramos.Select(t => t.Persona));
        }

        [Fact]
        public void SoloOrdenElegido_NoReordena()
        {
            // Mismo caso de Reordena_ParaQueQuepa: en el orden elegido no cabe, y el cliente pidió no cambiarlo
            var pasos = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { X }), new Paso(2, 60, new[] { Y }) };
            Assert.Empty(Buscar(pasos, Huecos((X, 9, 11), (Y, 8, 9)), SinLimite, new[] { H(8) }, soloOrdenElegido: true));
            Assert.Single(Buscar(pasos, Huecos((X, 8, 10), (Y, 10, 11)), SinLimite, new[] { H(8) }, soloOrdenElegido: true));
        }

        [Fact]
        public void MaximoSeguidos_IntercalaOtraPersona()
        {
            // X hace máximo 2 seguidos: con 3 servicios de X y uno de Y, Y debe quedar en medio
            var pasos = new[] { new Paso(0, 30, new[] { X }), new Paso(1, 30, new[] { X }), new Paso(2, 30, new[] { X }), new Paso(3, 30, new[] { Y }) };
            var o = Buscar(pasos, Huecos((X, 8, 12), (Y, 8, 12)), new Dictionary<Guid, int> { [X] = 2 }, new[] { H(8) });
            Assert.Single(o);
            var personas = o[0].Tramos.Select(t => t.Persona).ToList();
            for (var i = 2; i < personas.Count; i++) Assert.False(personas[i] == X && personas[i - 1] == X && personas[i - 2] == X);
        }

        [Fact]
        public void MaximoSeguidos_SinSalida()
        {
            var pasos = new[] { new Paso(0, 30, new[] { X }), new Paso(1, 30, new[] { X }), new Paso(2, 30, new[] { X }) };
            Assert.Empty(Buscar(pasos, Huecos((X, 8, 12)), new Dictionary<Guid, int> { [X] = 2 }, new[] { H(8) }));
        }

        [Fact]
        public void Cualquiera_UsaQuienTieneHueco()
        {
            var pasos = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { X, Y }) };
            var o = Buscar(pasos, Huecos((X, 8, 9), (Y, 9, 10)), SinLimite, new[] { H(8) });
            Assert.Equal(new[] { X, Y }, o.Single().Tramos.Select(t => t.Persona));
        }

        [Fact]
        public void PrefiereLaMismaPersona()
        {
            var pasos = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { Y, X }) };
            var o = Buscar(pasos, Huecos((X, 8, 10), (Y, 8, 10)), SinLimite, new[] { H(8) });
            Assert.Equal(new[] { X, X }, o.Single().Tramos.Select(t => t.Persona));
        }

        [Fact]
        public void SinHueco_NoHayOpcion()
        {
            var pasos = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { Y }) };
            Assert.Empty(Buscar(pasos, Huecos((X, 8, 9), (Y, 10, 11)), SinLimite, new[] { H(8) }));
        }

        [Fact]
        public void UnaOpcionPorInicio()
        {
            var pasos = new[] { new Paso(0, 30, new[] { X }), new Paso(1, 30, new[] { Y }) };
            var o = Buscar(pasos, Huecos((X, 8, 10), (Y, 8, 10)), SinLimite, new[] { H(8), H(8, 30), H(9), H(9, 30) });
            Assert.Equal(new[] { H(8), H(8, 30), H(9) }, o.Select(x => x.Inicio));   // a las 9:30 ya no cabe el segundo
        }
    }
}
