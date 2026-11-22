using AgendaApp.Context;
using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    // Detalle de cada profesional en Estadísticas (puro, sin base: lo prueba EstadisticasEquipoTests).
    // StatsService carga los turnos y la historia; aquí solo se agrega.
    public static class EstadisticasEquipo
    {
        public record Turno(Guid UserId, Guid ClientId, Guid ServiceId, string ServiceName, DateTime Start, DateTime End,
            string Status, decimal Price, string Source, DateTime? StartedAt, DateTime? CompletedAt);

        // Un tiempo real marcado fuera de esto (se olvidó finalizar, se finalizó al instante) no es una medida útil
        private const double MinRealMin = 1;
        private const double MaxVecesAgendado = 3;

        // turnos: todos los de la persona en el rango (también cancelados). conHistoria: clientes que ya la
        // habían visitado antes del rango. La calificación y la identidad las pone quien llama.
        public static void Completar(StatsStaffDto dto, IReadOnlyCollection<Turno> turnos, ISet<Guid> conHistoria, double minutosDisponibles)
        {
            var todos = turnos.Where(t => t.Status != AppointmentStatus.RejectedOutOfHours).ToList();
            var activos = todos.Where(t => t.Status != AppointmentStatus.Cancelled).ToList();
            var atendidos = activos.Where(t => t.Status == AppointmentStatus.Completed).ToList();
            var cancelados = todos.Count - activos.Count;
            var debian = atendidos.Count + dto.NoShow;

            dto.Cancelled = cancelados;
            dto.CancelRate = todos.Count > 0 ? Math.Round(cancelados * 100.0 / todos.Count, 1) : 0;
            dto.NoShowRate = debian > 0 ? Math.Round(dto.NoShow * 100.0 / debian, 1) : 0;
            dto.AvgTicket = atendidos.Count > 0 ? Math.Round(atendidos.Average(t => t.Price), 0) : 0;
            dto.BookedMinutes = activos.Sum(Agendado);
            dto.AvailableMinutes = minutosDisponibles;
            var horasAtendidas = atendidos.Sum(Agendado) / 60;
            dto.RevenuePerHour = horasAtendidas > 0 ? Math.Round(atendidos.Sum(t => t.Price) / (decimal)horasAtendidas, 0) : 0;
            dto.WebShare = activos.Count > 0 ? Math.Round(activos.Count(t => t.Source == "Web") * 100.0 / activos.Count, 1) : 0;

            // Clientes que repiten con esta persona: ya venían antes del rango o vinieron más de una vez en él
            var porCliente = activos.GroupBy(t => t.ClientId).ToList();
            dto.Clients = porCliente.Count;
            var repiten = porCliente.Count(g => g.Count() > 1 || conHistoria.Contains(g.Key));
            dto.ReturningPct = porCliente.Count > 0 ? Math.Round(repiten * 100.0 / porCliente.Count, 1) : 0;

            dto.Services = Servicios(activos);
        }

        public static List<StatsStaffServiceDto> Servicios(IEnumerable<Turno> activos) =>
            activos.GroupBy(t => new { t.ServiceId, t.ServiceName })
                .Select(g =>
                {
                    var reales = g.Where(t => t.Status == AppointmentStatus.Completed)
                        .Select(t => (Agendado: Agendado(t), Real: Real(t)))
                        .Where(x => x.Real is double r && r >= MinRealMin && r <= x.Agendado * MaxVecesAgendado)
                        .Select(x => x.Real!.Value).ToList();
                    return new StatsStaffServiceDto
                    {
                        ServiceId = g.Key.ServiceId,
                        Name = g.Key.ServiceName,
                        Count = g.Count(),
                        Completed = g.Count(t => t.Status == AppointmentStatus.Completed),
                        Revenue = g.Where(t => t.Status == AppointmentStatus.Completed).Sum(t => t.Price),
                        ScheduledMin = Math.Round(g.Average(Agendado), 0),
                        ActualMin = reales.Count > 0 ? Math.Round(reales.Average(), 0) : null,
                        ActualSamples = reales.Count
                    };
                })
                .OrderByDescending(s => s.Count).ThenByDescending(s => s.Revenue).ThenBy(s => s.Name).ToList();

        private static double Agendado(Turno t) => (t.End - t.Start).TotalMinutes;

        private static double? Real(Turno t) =>
            t.StartedAt is DateTime i && t.CompletedAt is DateTime f && f > i ? (f - i).TotalMinutes : null;
    }
}
