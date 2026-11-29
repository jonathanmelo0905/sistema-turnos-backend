using AgendaApp.Dtos;
using AgendaApp.Services;
using static AgendaApp.Services.Itinerarios;

namespace AgendaApp.Tests
{
    // Experiencia compartida: varias personas a la misma hora, cada una con sus servicios seguidos
    public class ExperienciaCompartidaTests
    {
        private static readonly Guid X = Guid.NewGuid(), Y = Guid.NewGuid(), Z = Guid.NewGuid();
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);
        private static Dictionary<Guid, List<(TimeSpan, TimeSpan)>> Huecos(params (Guid p, int desde, int hasta)[] l) =>
            l.GroupBy(x => x.p).ToDictionary(g => g.Key, g => g.Select(x => (H(x.desde), H(x.hasta))).ToList());
        private static readonly Dictionary<Guid, int> SinLimite = new();
        private static IReadOnlyList<Paso> Uno(int min, params Guid[] quienes) => new[] { new Paso(0, min, quienes) };

        [Fact]
        public void MismoServicio_DosPersonas_ProfesionalesDistintas()
        {
            // Las dos piden lo mismo y lo hacen X o Y: a las 8, una con cada una
            var personas = new[] { Uno(60, X, Y), Uno(60, X, Y) };
            var o = ExperienciaCompartida.Buscar(personas, Huecos((X, 8, 12), (Y, 8, 12)), SinLimite, new[] { H(8) });
            Assert.Single(o);
            Assert.Equal(H(8), o[0].Inicio);
            Assert.All(o[0].Personas, p => Assert.Equal(H(8), p.Inicio));
            Assert.NotEqual(o[0].Personas[0].Tramos[0].Persona, o[0].Personas[1].Tramos[0].Persona);
        }

        [Fact]
        public void UnaSolaProfesional_NoAtiendeADosALaVez()
        {
            var personas = new[] { Uno(60, X), Uno(60, X) };
            Assert.Empty(ExperienciaCompartida.Buscar(personas, Huecos((X, 8, 12)), SinLimite, new[] { H(8), H(9) }));
        }

        [Fact]
        public void OtroOrdenDePersonas_SiElPrimeroNoDeja()
        {
            // La 1.ª puede con X o Y; la 2.ª solo con X. En orden, la 1.ª tomaría X y la 2.ª no cabría:
            // se prueba otro orden y la 1.ª queda con Y
            var personas = new[] { Uno(60, X, Y), Uno(60, X) };
            var o = ExperienciaCompartida.Buscar(personas, Huecos((X, 8, 12), (Y, 8, 12)), SinLimite, new[] { H(8) });
            Assert.Single(o);
            Assert.Equal(Y, o[0].Personas[0].Tramos[0].Persona);
            Assert.Equal(X, o[0].Personas[1].Tramos[0].Persona);
        }

        [Fact]
        public void VariosServiciosPorPersona_SeguidosYSinCruces()
        {
            // Persona 1: dos servicios con X; persona 2: uno con Y y otro con X (X ocupada de 8 a 10 por la 1.ª)
            var p1 = new[] { new Paso(0, 60, new[] { X }), new Paso(1, 60, new[] { X }) };
            var p2 = new[] { new Paso(0, 60, new[] { Y }), new Paso(1, 60, new[] { X, Z }) };
            var o = ExperienciaCompartida.Buscar(new IReadOnlyList<Paso>[] { p1, p2 }, Huecos((X, 8, 12), (Y, 8, 12), (Z, 8, 12)), SinLimite, new[] { H(8) });
            Assert.Single(o);
            Assert.Equal(new[] { H(8), H(9) }, o[0].Personas[0].Tramos.Select(t => t.Ini));
            var segunda = o[0].Personas[1].Tramos;
            Assert.Equal(H(8), segunda[0].Ini);
            Assert.Equal(Z, segunda.First(t => t.Indice == 1).Persona);   // X está con la 1.ª de 9 a 10
            Assert.Equal(H(10), o[0].Fin);
        }

        [Fact]
        public void SinHueco_ParaUna_NoHayOpcion()
        {
            var personas = new[] { Uno(60, X), Uno(60, Y) };
            Assert.Empty(ExperienciaCompartida.Buscar(personas, Huecos((X, 8, 12), (Y, 10, 12)), SinLimite, new[] { H(8) }));
            Assert.Single(ExperienciaCompartida.Buscar(personas, Huecos((X, 8, 12), (Y, 10, 12)), SinLimite, new[] { H(8), H(10) }));
        }

        [Fact]
        public void Jornadas_PorPersonaYServicio()
        {
            // El servicio de la 2.ª persona no se reserva antes de las 9
            var personas = new[] { Uno(60, X), Uno(60, Y) };
            var o = ExperienciaCompartida.Buscar(personas, Huecos((X, 8, 12), (Y, 8, 12)), SinLimite, new[] { H(8), H(9) },
                (persona, i, ini) => persona == 0 || ini >= H(9));
            Assert.Single(o);
            Assert.Equal(H(9), o[0].Inicio);
        }

        [Fact]
        public void Quitar_PartElHueco()
        {
            var h = new Dictionary<Guid, List<(TimeSpan Start, TimeSpan End)>> { [X] = new() { (H(8), H(12)) } };
            ExperienciaCompartida.Quitar(h, X, H(9), H(10));
            Assert.Equal(new[] { (H(8), H(9)), (H(10), H(12)) }, h[X]);
        }
    }

    // Turnos para otra persona: la clave compara personas sin tildes ni mayúsculas; null = la titular
    public class AcompanantesTests
    {
        [Theory]
        [InlineData("Mamá", "mama")]
        [InlineData("  Ana   María ", "ana maria")]
        [InlineData(null, null)]
        [InlineData("   ", null)]
        public void Clave(string? nombre, string? clave) => Assert.Equal(clave, Acompanantes.Clave(nombre));

        [Fact]
        public void MismaPersona()
        {
            Assert.True(Acompanantes.MismaPersona(null, null));
            Assert.True(Acompanantes.MismaPersona("Ana", "ANA"));
            Assert.False(Acompanantes.MismaPersona(null, "Ana"));
            Assert.False(Acompanantes.MismaPersona("Ana", "Mamá"));
        }

        [Fact]
        public void Validar()
        {
            var g = new GuestDto { Name = "  Ana  ", Relation = "Mamá", Phone = "+57 300 123 4567" };
            Assert.Null(Acompanantes.Validar(g));
            Assert.Equal("Ana", g.Name);
            Assert.Equal("3001234567", g.Phone);
            Assert.NotNull(Acompanantes.Validar(new GuestDto { Name = "A" }));
            Assert.NotNull(Acompanantes.Validar(new GuestDto { Name = "Ana", Phone = "12" }));
            Assert.Null(Acompanantes.Validar(null));
        }

        [Fact]
        public void Texto()
        {
            Assert.Equal("Ana (Mamá)", Acompanantes.Texto("Ana", "Mamá"));
            Assert.Equal("Mamá", Acompanantes.Texto("Mamá", "Mamá"));
            Assert.Equal("Ana", Acompanantes.Texto("Ana", null));
        }
    }
}
