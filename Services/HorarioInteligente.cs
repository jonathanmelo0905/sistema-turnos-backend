namespace AgendaApp.Services
{
    /// <summary>
    /// Horario inteligente: clasifica los inicios posibles de un servicio para que la agenda se llene sin
    /// huecos muertos. Para cada inicio calcula cuántos minutos de servicio caben en el hueco (el que se
    /// reserva más lo que todavía quepa a cada lado con los servicios de la persona); un inicio que baja
    /// esa cifra frente al mejor posible deja tiempo que ya nadie puede reservar.
    /// Lógica pura: recibe los huecos libres del día (ya sin jornada, pausa, ausencias, turnos ni margen).
    /// </summary>
    public static class HorarioInteligente
    {
        public enum Nivel
        {
            /// <summary>Llena el hueco al máximo y queda pegada a un borde: se ofrece primero.</summary>
            Recomendada,
            /// <summary>Llena el hueco al máximo pero en medio: "Ver más horarios".</summary>
            Aceptable,
            /// <summary>Deja tiempo donde ya no cabe ningún servicio: la web no la ofrece.</summary>
            Muerta
        }

        /// <param name="DesdeAhora">El borde izquierdo es la hora actual (reservas para hoy).</param>
        public readonly record struct Hueco(TimeSpan Inicio, TimeSpan Fin, bool DesdeAhora = false);

        /// <summary>
        /// Inicios cada <paramref name="pasoMin"/> min de cada hueco donde cabe el servicio, con su nivel.
        /// </summary>
        /// <param name="duracionMin">Duración del servicio que se reserva.</param>
        /// <param name="duracionesPersona">Duraciones de los servicios activos que presta la persona
        /// (con qué se puede llenar lo que sobre).</param>
        /// <param name="margenMin">Margen de la empresa entre turnos.</param>
        public static List<(TimeSpan Inicio, Nivel Nivel)> Clasificar(
            IEnumerable<Hueco> huecos, int duracionMin, IEnumerable<int> duracionesPersona, int margenMin, int pasoMin = AvailabilityService.SlotStepMin)
        {
            var paso = TimeSpan.FromMinutes(pasoMin);
            var dur = TimeSpan.FromMinutes(duracionMin);
            var lista = huecos.OrderBy(h => h.Inicio).ToList();
            var maxHueco = lista.Count == 0 ? 0 : (int)lista.Max(h => (h.Fin - h.Inicio).TotalMinutes);
            var cabe = Capacidad(duracionesPersona, Math.Max(0, margenMin), maxHueco);

            var resultado = new List<(TimeSpan, Nivel)>();
            foreach (var h in lista)
            {
                // Minutos de servicio que quedan en el hueco con cada inicio
                var inicios = new List<(TimeSpan Inicio, int Ocupado, bool Pegada)>();
                for (var t = RedondearArriba(h.Inicio, pasoMin); t + dur <= h.Fin; t += paso)
                {
                    var izq = t - h.Inicio;
                    var der = h.Fin - (t + dur);
                    var ocupado = duracionMin + cabe[(int)izq.TotalMinutes] + cabe[(int)der.TotalMinutes];
                    inicios.Add((t, ocupado, izq < paso || der < paso));
                }
                if (inicios.Count == 0) continue;

                var mejor = inicios.Max(x => x.Ocupado);
                for (var i = 0; i < inicios.Count; i++)
                {
                    var (t, ocupado, pegada) = inicios[i];
                    var nivel = ocupado < mejor ? Nivel.Muerta : pegada ? Nivel.Recomendada : Nivel.Aceptable;
                    // Mismo día: la hora más cercana a "ahora" siempre se ofrece (quien reserva para ya la busca)
                    if (h.DesdeAhora && i == 0) nivel = Nivel.Recomendada;
                    resultado.Add((t, nivel));
                }
            }
            return resultado;
        }

        /// <summary>
        /// cabe[x] = máximo de minutos de servicio que entran en una franja libre de x minutos junto al turno
        /// que se reserva: cada servicio necesita su margen del lado del turno o del servicio vecino.
        /// </summary>
        private static int[] Capacidad(IEnumerable<int> duraciones, int margenMin, int max)
        {
            var durs = duraciones.Where(d => d > 0).Distinct().ToList();
            var cabe = new int[max + 1];
            for (var x = 1; x <= max; x++)
            {
                var mejor = cabe[x - 1];
                foreach (var d in durs)
                {
                    var u = d + margenMin;
                    if (u <= x && cabe[x - u] + d > mejor) mejor = cabe[x - u] + d;
                }
                cabe[x] = mejor;
            }
            return cabe;
        }

        private static TimeSpan RedondearArriba(TimeSpan t, int pasoMin) =>
            TimeSpan.FromMinutes((int)Math.Ceiling(t.TotalMinutes / pasoMin) * pasoMin);
    }
}
