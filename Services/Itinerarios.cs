namespace AgendaApp.Services
{
    /// <summary>
    /// Experiencia completa (web): busca itinerarios donde varios servicios quedan seguidos, uno tras otro, con una o
    /// varias personas. Puede cambiar el orden de los servicios para que todo quepa (prefiere el orden elegido y menos
    /// cambios de persona) y respeta cuántos servicios seguidos hace cada persona con la misma clienta.
    /// Lógica pura: recibe los huecos libres de cada persona ese día, ya calculados (AvailabilityService).
    /// </summary>
    public static class Itinerarios
    {
        /// <summary>Un servicio del paquete: su posición elegida, duración y quiénes pueden hacerlo.</summary>
        public sealed record Paso(int Indice, int DurMin, IReadOnlyList<Guid> Personas);

        public sealed record Tramo(int Indice, Guid Persona, TimeSpan Ini, TimeSpan Fin);

        /// <summary>Un itinerario: inicio, fin, tramos en orden y si se cambió el orden elegido.</summary>
        public sealed record Opcion(TimeSpan Inicio, TimeSpan Fin, IReadOnlyList<Tramo> Tramos, bool Reordenado);

        /// <summary>
        /// Un itinerario por cada inicio candidato donde todo encaja.
        /// </summary>
        /// <param name="huecos">Huecos libres de cada persona ese día.</param>
        /// <param name="maxSeguidos">Máximo de servicios seguidos de cada persona con la misma clienta (sin dato = sin límite).</param>
        /// <param name="inicios">Inicios a probar (en fila según el intervalo de la web).</param>
        /// <param name="permite">¿El servicio del paso (por su índice) puede empezar a esa hora? (jornadas del servicio en la
        /// web; sin dato, siempre). Si no, se prueba otro orden.</param>
        /// <param name="soloOrdenElegido">El cliente pidió los servicios en su orden: no se prueba otro.</param>
        public static List<Opcion> Buscar(IReadOnlyList<Paso> pasos, IReadOnlyDictionary<Guid, List<(TimeSpan Start, TimeSpan End)>> huecos,
            IReadOnlyDictionary<Guid, int> maxSeguidos, IEnumerable<TimeSpan> inicios, Func<int, TimeSpan, bool>? permite = null, bool soloOrdenElegido = false)
        {
            var opciones = new List<Opcion>();
            if (pasos.Count == 0) return opciones;
            // La primera es el orden elegido
            var ordenes = soloOrdenElegido ? new List<int[]> { Enumerable.Range(0, pasos.Count).ToArray() } : Permutaciones(pasos.Count).ToList();
            foreach (var t in inicios.Distinct().OrderBy(x => x))
            {
                foreach (var orden in ordenes)
                {
                    var tramos = new List<Tramo>();
                    if (!Asignar(pasos, orden, 0, t, huecos, maxSeguidos, tramos, permite)) continue;
                    var reordenado = !orden.SequenceEqual(Enumerable.Range(0, pasos.Count));
                    opciones.Add(new Opcion(t, tramos[^1].Fin, tramos.ToList(), reordenado));
                    break;
                }
            }
            return opciones;
        }

        // Búsqueda en profundidad: el paso k del orden empieza en t; primero con la misma persona del tramo anterior
        // (menos cambios), luego con las demás en el orden recibido
        private static bool Asignar(IReadOnlyList<Paso> pasos, int[] orden, int k, TimeSpan t,
            IReadOnlyDictionary<Guid, List<(TimeSpan Start, TimeSpan End)>> huecos, IReadOnlyDictionary<Guid, int> maxSeguidos, List<Tramo> tramos,
            Func<int, TimeSpan, bool>? permite)
        {
            if (k == orden.Length) return true;
            var paso = pasos[orden[k]];
            if (permite != null && !permite(paso.Indice, t)) return false;
            var fin = t + TimeSpan.FromMinutes(paso.DurMin);
            var anterior = tramos.Count > 0 ? tramos[^1].Persona : (Guid?)null;
            var candidatas = anterior is Guid a && paso.Personas.Contains(a)
                ? paso.Personas.Where(p => p == a).Concat(paso.Personas.Where(p => p != a))
                : paso.Personas;
            foreach (var p in candidatas)
            {
                if (!Cabe(huecos, p, t, fin)) continue;
                // La misma persona en servicios seguidos: no más de su máximo
                var racha = 1;
                for (var i = tramos.Count - 1; i >= 0 && tramos[i].Persona == p; i--) racha++;
                if (maxSeguidos.TryGetValue(p, out var max) && racha > max) continue;
                // La misma persona no puede tener dos tramos que se crucen (no pasa: van seguidos)
                tramos.Add(new Tramo(paso.Indice, p, t, fin));
                if (Asignar(pasos, orden, k + 1, fin, huecos, maxSeguidos, tramos, permite)) return true;
                tramos.RemoveAt(tramos.Count - 1);
            }
            return false;
        }

        private static bool Cabe(IReadOnlyDictionary<Guid, List<(TimeSpan Start, TimeSpan End)>> huecos, Guid persona, TimeSpan ini, TimeSpan fin) =>
            huecos.TryGetValue(persona, out var l) && l.Any(h => ini >= h.Start && fin <= h.End);

        // Todas las permutaciones de 0..n-1, empezando por el orden original (luego en orden lexicográfico)
        public static IEnumerable<int[]> Permutaciones(int n)
        {
            var a = Enumerable.Range(0, n).ToArray();
            yield return (int[])a.Clone();
            while (true)
            {
                var i = n - 2;
                while (i >= 0 && a[i] >= a[i + 1]) i--;
                if (i < 0) yield break;
                var j = n - 1;
                while (a[j] <= a[i]) j--;
                (a[i], a[j]) = (a[j], a[i]);
                Array.Reverse(a, i + 1, n - i - 1);
                yield return (int[])a.Clone();
            }
        }
    }
}
