using AgendaApp.Services;
using static AgendaApp.Services.HorarioInteligente;

namespace AgendaApp.Tests
{
    // Horario inteligente: horas en fila según la duración del servicio; "Ver más" con el paso del servicio más corto
    public class HorarioInteligenteTests
    {
        private static TimeSpan H(int h, int m = 0) => new(h, m, 0);

        private static (string[] Rec, string[] Mas) Niveles(IEnumerable<Hueco> huecos, int dur, int[] servicios, int margen = 0)
        {
            var r = Clasificar(huecos, dur, servicios, margen);
            string[] De(Nivel n) => r.Where(x => x.Nivel == n).Select(x => x.Inicio.ToString(@"hh\:mm")).ToArray();
            return (De(Nivel.Recomendada), De(Nivel.Aceptable));
        }

        [Fact]
        public void UnaHoraConElDiaLibre()
        {
            // Abre 9, almuerzo de 12 a 13, sale a las 19
            var (rec, mas) = Niveles(new[] { new Hueco(H(9), H(12)), new Hueco(H(13), H(19)) }, 60, new[] { 60 });
            Assert.Equal(new[] { "09:00", "10:00", "11:00", "13:00", "14:00", "15:00", "16:00", "17:00", "18:00" }, rec);
            Assert.Empty(mas);   // el elegido ya es el más corto: no hay "Ver más horarios"
        }

        [Fact]
        public void VerMasConServicioMasCorto()
        {
            var (rec, mas) = Niveles(new[] { new Hueco(H(9), H(12)) }, 60, new[] { 30, 60 });
            Assert.Equal(new[] { "09:00", "10:00", "11:00" }, rec);
            Assert.Equal(new[] { "09:30", "10:30" }, mas);
        }

        [Fact]
        public void DosHorasEnLaManana()
        {
            var (rec, mas) = Niveles(new[] { new Hueco(H(8), H(12)) }, 120, new[] { 60, 120 });
            Assert.Equal(new[] { "08:00", "10:00" }, rec);
            Assert.Equal(new[] { "09:00" }, mas);
        }

        [Fact]
        public void MismoDiaArrancaEnLaMasCercana()
        {
            // Son la 1:20: la primera es la 1:30 y la fila sigue de a una hora
            var (rec, _) = Niveles(new[] { new Hueco(H(13, 20), H(19)) }, 60, new[] { 60 });
            Assert.Equal(new[] { "13:30", "14:30", "15:30", "16:30", "17:30" }, rec);
        }

        [Fact]
        public void ElMargenSeSumaAlPaso()
        {
            var (rec, _) = Niveles(new[] { new Hueco(H(9), H(12)) }, 60, new[] { 60 }, margen: 15);
            Assert.Equal(new[] { "09:00", "10:15" }, rec);
        }

        [Fact]
        public void HuecoFueraDeLaGrilla()
        {
            // Un turno terminó antes y liberó desde las 10:05
            var (rec, _) = Niveles(new[] { new Hueco(H(10, 5), H(12)) }, 60, new[] { 60 });
            Assert.Equal(new[] { "10:15" }, rec);
        }
    }
}
