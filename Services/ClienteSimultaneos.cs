namespace AgendaApp.Services
{
    /// <summary>
    /// Servicio compartido: un cliente puede estar como máximo en 2 turnos a la vez (dos personas lo atienden al
    /// mismo tiempo). Lógica pura: recibe los turnos activos del cliente que se cruzan con el nuevo y dice si en
    /// algún momento del nuevo habría 3 a la vez (dos de ellos se cruzan entre sí dentro del rango del nuevo).
    /// Turnos seguidos (uno termina cuando empieza el otro) no se cruzan.
    /// </summary>
    public static class ClienteSimultaneos
    {
        public const int Maximo = 2;

        /// <summary>Los dos turnos existentes que, junto con el nuevo, serían 3 a la vez; null si no pasa.</summary>
        public static (int, int)? Tres(IReadOnlyList<(DateTime Ini, DateTime Fin)> existentes, DateTime start, DateTime end)
        {
            for (var i = 0; i < existentes.Count; i++)
                for (var j = i + 1; j < existentes.Count; j++)
                {
                    // Parte común de los tres rangos
                    var ini = Max(start, Max(existentes[i].Ini, existentes[j].Ini));
                    var fin = Min(end, Min(existentes[i].Fin, existentes[j].Fin));
                    if (ini < fin) return (i, j);
                }
            return null;
        }

        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    }
}
