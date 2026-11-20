namespace AgendaApp.Services
{
    /// <summary>
    /// Intervalo de horas en la web: cada cuánto se ofrecen los inicios, en fila desde el comienzo de cada hueco
    /// libre (apertura, fin de la pausa, fin de un turno o, hoy, la hora más cercana a "ahora"). Así no se
    /// ofrecen horas sueltas que dejan huecos donde no cabe nada. El panel sigue cada 15 min.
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
        /// Inicios de cada hueco donde cabe el servicio: desde su comienzo redondeado a 15 min, de a <paramref name="pasoMin"/>.
        /// </summary>
        public static List<TimeSpan> Inicios(IEnumerable<(TimeSpan Start, TimeSpan End)> huecos, int duracionMin, int pasoMin)
        {
            var dur = TimeSpan.FromMinutes(duracionMin);
            var paso = TimeSpan.FromMinutes(Math.Max(AvailabilityService.SlotStepMin, pasoMin));
            var inicios = new List<TimeSpan>();
            foreach (var (ini, fin) in huecos.OrderBy(h => h.Start))
                for (var t = TimeSpan.FromMinutes(Techo15((int)Math.Ceiling(ini.TotalMinutes))); t + dur <= fin; t += paso)
                    inicios.Add(t);
            return inicios;
        }

        // Siguiente múltiplo de 15 (10:07 → 10:15; 25 min → 30)
        private static int Techo15(int minutos)
        {
            var paso = AvailabilityService.SlotStepMin;
            return (minutos + paso - 1) / paso * paso;
        }
    }
}
