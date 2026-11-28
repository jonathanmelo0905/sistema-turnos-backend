namespace AgendaApp.Services
{
    /// <summary>
    /// Intervalo de horas: cada cuánto se ofrecen los inicios dentro de cada hueco libre (apertura, fin de la pausa,
    /// fin de un turno o, hoy, "ya mismo"). Cada hueco ofrece además su hora exacta y la que lo deja pegado al
    /// siguiente, para no dejar minutos sin usar. La web va de a su intervalo; el panel, cada 15 min.
    /// Lógica pura: recibe los huecos libres del día ya calculados.
    /// </summary>
    public static class IntervaloReservas
    {
        /// <summary>Valores de <c>Businesses.SlotIntervalMin</c>; 0 = Automático.</summary>
        public static readonly int[] Permitidos = { 0, 15, 30, 60 };

        /// <summary>
        /// Automático: lo que dura el servicio más corto de la persona más el margen, redondeado hacia arriba a
        /// múltiplo de 15 (18 o 25 min → 30; 40 → 45) y nunca menos de 15.
        /// </summary>
        public static int PasoAutomatico(IEnumerable<int> duracionesPersona, int margenMin)
        {
            var minimo = duracionesPersona.Where(d => d > 0).DefaultIfEmpty(AvailabilityService.SlotStepMin).Min();
            return Math.Max(AvailabilityService.SlotStepMin, Techo15(minimo + Math.Max(0, margenMin)));
        }

        /// <summary>Paso de la web según la configuración de la empresa (0 = Automático).</summary>
        public static int PasoWeb(int configurado, IEnumerable<int> duracionesPersona, int margenMin) =>
            configurado > 0 ? Math.Max(AvailabilityService.SlotStepMin, Techo15(configurado)) : PasoAutomatico(duracionesPersona, margenMin);

        /// <summary>
        /// Inicios de cada hueco donde cabe el servicio (2026-11-26, huecos exactos):
        /// 1) la hora exacta en que queda libre (redondeada a 5 min: fin de un turno, de uno acortado, de una ausencia o
        ///    de la pausa; hoy, "ya mismo"), para no dejar sin usar los minutos hasta la siguiente hora redonda;
        /// 2) luego las horas de siempre, de a <paramref name="pasoMin"/> (en la grilla del día si el paso divide la hora:
        ///    6:10 → 6:30, 7:00…), sin las que caen a menos de 10 min de la anterior;
        /// 3) y la hora que deja el turno pegado al final del hueco (al siguiente turno o al cierre).
        /// </summary>
        public static List<TimeSpan> Inicios(IEnumerable<(TimeSpan Start, TimeSpan End)> huecos, int duracionMin, int pasoMin)
        {
            var dur = TimeSpan.FromMinutes(duracionMin);
            var pasoM = Math.Max(AvailabilityService.SlotStepMin, pasoMin);
            var paso = TimeSpan.FromMinutes(pasoM);
            var cerca = TimeSpan.FromMinutes(MinEntreInicios);
            var inicios = new List<TimeSpan>();
            foreach (var (ini, fin) in huecos.OrderBy(h => h.Start))
            {
                var exacto = TimeSpan.FromMinutes(Techo((int)Math.Ceiling(ini.TotalMinutes), 5));
                if (exacto + dur > fin) continue;
                var delHueco = new List<TimeSpan> { exacto };

                // Grilla: múltiplos del paso en el día (15, 30, 60) o, si no divide la hora (45), en fila desde el hueco
                var primero = 60 % pasoM == 0
                    ? TimeSpan.FromMinutes(Techo((int)exacto.TotalMinutes, pasoM))
                    : TimeSpan.FromMinutes(Techo15((int)exacto.TotalMinutes));
                for (var t = primero; t + dur <= fin; t += paso)
                    if (t - delHueco[^1] >= cerca) delHueco.Add(t);

                // Pegado al final del hueco
                var pegado = TimeSpan.FromMinutes(Math.Floor((fin - dur).TotalMinutes / 5) * 5);
                if (pegado - delHueco[^1] >= cerca) delHueco.Add(pegado);

                inicios.AddRange(delHueco);
            }
            return inicios;
        }

        /// <summary>
        /// Inicios de la web con las jornadas del servicio (2026-11-28): solo los que empiezan en una jornada permitida
        /// (<see cref="AgendaApp.Context.JornadasServicio"/>) y, en cada jornada, de a su propio paso (con Automático, el
        /// servicio más corto que se puede reservar en esa jornada). Cada jornada arranca su grilla en su inicio (12:00,
        /// 18:00) si el hueco viene de antes. Con las tres jornadas y el mismo paso es igual que <see cref="Inicios"/>.
        /// </summary>
        public static List<TimeSpan> IniciosPorJornadas(IReadOnlyCollection<(TimeSpan Start, TimeSpan End)> huecos, int duracionMin,
            byte jornadas, Func<byte, int> pasoDe)
        {
            jornadas = AgendaApp.Context.JornadasServicio.Normal(jornadas);
            var lista = AgendaApp.Context.JornadasServicio.Lista.Where(j => (jornadas & j.Bandera) != 0).ToList();
            var pasos = lista.Select(j => pasoDe(j.Bandera)).ToList();
            if (lista.Count == 3 && pasos.Distinct().Count() == 1) return Inicios(huecos, duracionMin, pasos[0]);

            var res = new SortedSet<TimeSpan>();
            for (var k = 0; k < lista.Count; k++)
            {
                var (_, desde, hasta) = lista[k];
                // El hueco se recorta solo por el inicio: el turno puede terminar en la jornada siguiente
                var recortados = huecos.Where(h => h.End > desde && h.Start < hasta)
                    .Select(h => (h.Start < desde ? desde : h.Start, h.End)).ToList();
                foreach (var t in Inicios(recortados, duracionMin, pasos[k]))
                    if (t >= desde && t < hasta) res.Add(t);
            }
            return res.ToList();
        }

        /// <summary>Dos inicios ofrecidos del mismo hueco quedan al menos a esta distancia (6:10 y 6:15 no salen juntas).</summary>

        public const int MinEntreInicios = 10;

        private static int Techo(int minutos, int paso) => (minutos + paso - 1) / paso * paso;

        // Siguiente múltiplo de 15 (10:07 → 10:15; 25 min → 30)
        private static int Techo15(int minutos)
        {
            var paso = AvailabilityService.SlotStepMin;
            return (minutos + paso - 1) / paso * paso;
        }
    }
}
