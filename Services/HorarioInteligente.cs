namespace AgendaApp.Services
{
    /// <summary>
    /// Horario inteligente: ofrece las horas en fila según la duración del servicio, desde el comienzo de
    /// cada hueco libre, para que quepa la mayor cantidad de turnos. Con un servicio de 1 h y el día libre
    /// de 9 a 12: 9, 10 y 11. "Ver más horarios" usa el paso del servicio más corto de la persona (con uno
    /// de 30 min: 9:30, 10:30). El resto de inicios cada 15 min dejan huecos sueltos y la web no los ofrece.
    /// Lógica pura: recibe los huecos libres del día (ya sin jornada, pausa, ausencias, turnos, margen ni
    /// lo que ya pasó: para hoy, el hueco empieza en "ahora" y la fila arranca en la hora más cercana).
    /// </summary>
    public static class HorarioInteligente
    {
        public enum Nivel
        {
            /// <summary>En la fila de la duración del servicio: se ofrece primero.</summary>
            Recomendada,
            /// <summary>En la fila del servicio más corto: "Ver más horarios".</summary>
            Aceptable,
            /// <summary>Fuera de las dos filas: la web no la ofrece (el panel sí).</summary>
            Muerta
        }

        public readonly record struct Hueco(TimeSpan Inicio, TimeSpan Fin);

        /// <summary>
        /// Inicios cada <paramref name="pasoMin"/> min de cada hueco donde cabe el servicio, con su nivel.
        /// </summary>
        /// <param name="duracionMin">Duración del servicio que se reserva.</param>
        /// <param name="duracionesPersona">Duraciones de los servicios activos que presta la persona
        /// (el más corto marca el paso de "Ver más horarios").</param>
        /// <param name="margenMin">Margen de la empresa entre turnos (se suma al paso de cada fila).</param>
        public static List<(TimeSpan Inicio, Nivel Nivel)> Clasificar(
            IEnumerable<Hueco> huecos, int duracionMin, IEnumerable<int> duracionesPersona, int margenMin, int pasoMin = AvailabilityService.SlotStepMin)
        {
            var dur = TimeSpan.FromMinutes(duracionMin);
            var margen = Math.Max(0, margenMin);
            var minDur = duracionesPersona.Where(d => d > 0).DefaultIfEmpty(duracionMin).Min();
            var pasoFila = TimeSpan.FromMinutes(duracionMin + margen);
            var pasoMas = TimeSpan.FromMinutes(Math.Min(minDur, duracionMin) + margen);

            var resultado = new List<(TimeSpan, Nivel)>();
            foreach (var h in huecos.OrderBy(h => h.Inicio))
            {
                var inicio = RedondearArriba(h.Inicio, pasoMin);
                for (var t = inicio; t + dur <= h.Fin; t += TimeSpan.FromMinutes(pasoMin))
                {
                    var desde = t - inicio;
                    var nivel = EnFila(desde, pasoFila) ? Nivel.Recomendada
                        : EnFila(desde, pasoMas) ? Nivel.Aceptable
                        : Nivel.Muerta;
                    resultado.Add((t, nivel));
                }
            }
            return resultado;
        }

        private static bool EnFila(TimeSpan desde, TimeSpan paso) =>
            paso > TimeSpan.Zero && (long)desde.TotalMinutes % (long)paso.TotalMinutes == 0;

        private static TimeSpan RedondearArriba(TimeSpan t, int pasoMin) =>
            TimeSpan.FromMinutes((int)Math.Ceiling(t.TotalMinutes / pasoMin) * pasoMin);
    }
}
