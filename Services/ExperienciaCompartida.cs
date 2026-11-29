namespace AgendaApp.Services
{
    /// <summary>
    /// Experiencia compartida (web): quien reserva y sus acompañantes, cada persona con uno o varios servicios
    /// seguidos, todas empezando a la misma hora y sin que una profesional atienda a dos a la vez.
    /// Para cada inicio arma el itinerario de cada persona con Itinerarios.Buscar, quitando de los huecos lo que ya
    /// tomaron las anteriores; si no cabe, prueba otro orden de personas (la primera opción respeta el orden recibido).
    /// Lógica pura (pruebas en ExperienciaCompartidaTests).
    /// </summary>
    public static class ExperienciaCompartida
    {
        /// <summary>Una opción: inicio común, fin de la última persona y el itinerario de cada una (en el orden recibido).</summary>
        public sealed record Opcion(TimeSpan Inicio, TimeSpan Fin, IReadOnlyList<Itinerarios.Opcion> Personas);

        /// <param name="personas">Los pasos de cada persona (índices propios de esa persona).</param>
        /// <param name="permite">¿El paso (persona, índice) puede empezar a esa hora? (jornadas del servicio).</param>
        public static List<Opcion> Buscar(IReadOnlyList<IReadOnlyList<Itinerarios.Paso>> personas,
            IReadOnlyDictionary<Guid, List<(TimeSpan Start, TimeSpan End)>> huecos, IReadOnlyDictionary<Guid, int> maxSeguidos,
            IEnumerable<TimeSpan> inicios, Func<int, int, TimeSpan, bool>? permite = null, bool soloOrdenElegido = false)
        {
            var opciones = new List<Opcion>();
            if (personas.Count == 0 || personas.Any(p => p.Count == 0)) return opciones;
            var ordenes = Itinerarios.Permutaciones(personas.Count).ToList();
            foreach (var t in inicios.Distinct().OrderBy(x => x))
            {
                foreach (var orden in ordenes)
                {
                    var libres = huecos.ToDictionary(h => h.Key, h => h.Value.ToList());
                    var itinerarios = new Itinerarios.Opcion?[personas.Count];
                    var ok = true;
                    foreach (var p in orden)
                    {
                        var permiteP = permite == null ? (Func<int, TimeSpan, bool>?)null : (i, ini) => permite(p, i, ini);
                        var o = Itinerarios.Buscar(personas[p], libres, maxSeguidos, new[] { t }, permiteP, soloOrdenElegido).FirstOrDefault();
                        if (o == null) { ok = false; break; }
                        itinerarios[p] = o;
                        foreach (var tr in o.Tramos) Quitar(libres, tr.Persona, tr.Ini, tr.Fin);
                    }
                    if (!ok) continue;
                    var lista = itinerarios.Select(x => x!).ToList();
                    opciones.Add(new Opcion(t, lista.Max(x => x.Fin), lista));
                    break;
                }
            }
            return opciones;
        }

        // Quita [ini, fin) de los huecos de la persona (lo deja partido en dos si cae en medio)
        public static void Quitar(Dictionary<Guid, List<(TimeSpan Start, TimeSpan End)>> huecos, Guid persona, TimeSpan ini, TimeSpan fin)
        {
            if (!huecos.TryGetValue(persona, out var l)) return;
            var nueva = new List<(TimeSpan Start, TimeSpan End)>();
            foreach (var h in l)
            {
                if (fin <= h.Start || ini >= h.End) { nueva.Add(h); continue; }
                if (h.Start < ini) nueva.Add((h.Start, ini));
                if (fin < h.End) nueva.Add((fin, h.End));
            }
            huecos[persona] = nueva;
        }
    }
}
