using AgendaApp.Services;
using static AgendaApp.Services.HorarioInteligente;

namespace AgendaApp.Tests
{
    // Horario inteligente: primero las horas que llenan la agenda, después las aceptables, nunca las que dejan huecos muertos
    public class HorarioInteligenteTests
    {
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);

        private static (string[] Rec, string[] Acept, string[] Muertas) Niveles(IEnumerable<Hueco> huecos, int dur, int[] servicios, int margen = 0)
        {
            var r = Clasificar(huecos, dur, servicios, margen);
            string[] De(Nivel n) => r.Where(x => x.Nivel == n).Select(x => x.Inicio.ToString(@"hh\:mm")).ToArray();
            return (De(Nivel.Recomendada), De(Nivel.Aceptable), De(Nivel.Muerta));
        }

        [Fact]
        public void ServicioDeDosHorasEnLaManana()
        {
            // Abre 8, almuerzo a las 12; servicios de 1 h y 2 h
            var (rec, acept, muertas) = Niveles(new[] { new Hueco(H(8), H(12)) }, 120, new[] { 60, 120 });
            Assert.Equal(new[] { "08:00", "10:00" }, rec);
            Assert.Equal(new[] { "09:00" }, acept);
            Assert.Contains("08:45", muertas);
            Assert.Contains("09:30", muertas);
        }

        [Fact]
        public void MismoDiaOfreceLaMasCercana()
        {
            // Son las 8:35: el hueco empieza a las 8:45 y lo de antes ya pasó
            var (rec, acept, _) = Niveles(new[] { new Hueco(H(8, 45), H(12), DesdeAhora: true) }, 120, new[] { 60, 120 });
            Assert.Equal(new[] { "08:45", "10:00" }, rec);
            Assert.Contains("09:00", acept);
            Assert.DoesNotContain("09:15", acept);   // dejaría 30 y 45 min: ahí no cabe nada
        }

        [Fact]
        public void HuecoJustoOfreceLosExtremos()
        {
            // 2 h 15 para un servicio de 2 h: todo inicio deja 15 min; no se pierde la venta
            var (rec, acept, muertas) = Niveles(new[] { new Hueco(H(8), H(10, 15)) }, 120, new[] { 60, 120 });
            Assert.Equal(new[] { "08:00", "08:15" }, rec);
            Assert.Empty(acept);
            Assert.Empty(muertas);
        }

        [Fact]
        public void ServicioIgualAlMinimo()
        {
            var (rec, acept, muertas) = Niveles(new[] { new Hueco(H(8), H(12)) }, 60, new[] { 60 });
            Assert.Equal(new[] { "08:00", "11:00" }, rec);
            Assert.Equal(new[] { "09:00", "10:00" }, acept);
            Assert.Contains("09:30", muertas);   // dejaría 8:00–9:30: cabe 1 h y sobran 30 min
        }

        [Fact]
        public void ConServiciosCortosSeAprovechaMas()
        {
            // Con uno de 30 min, dejar 1 h 30 sí se llena (1 h + 30 min)
            var (_, acept, _) = Niveles(new[] { new Hueco(H(8), H(12)) }, 60, new[] { 30, 60 });
            Assert.Contains("09:30", acept);
        }

        [Fact]
        public void ElMargenCuentaAlLlenar()
        {
            // Margen de 15 min: para que quepa 1 h a la izquierda hacen falta 1 h 15
            var (_, acept, muertas) = Niveles(new[] { new Hueco(H(8), H(12)) }, 60, new[] { 60 }, margen: 15);
            Assert.Contains("09:00", muertas);
            Assert.Contains("09:15", acept);
        }

        [Fact]
        public void VariosHuecosSeClasificanPorSeparado()
        {
            var (rec, _, _) = Niveles(new[] { new Hueco(H(13), H(15)), new Hueco(H(8), H(10)) }, 120, new[] { 60, 120 });
            Assert.Equal(new[] { "08:00", "13:00" }, rec);
        }
    }
}
