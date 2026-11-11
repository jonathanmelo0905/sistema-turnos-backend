namespace AgendaApp.Dtos
{
    // Uso del plan de la empresa: personas activas por tipo y su máximo
    public class CuposDto
    {
        public int PlanId { get; set; }
        public string PlanName { get; set; } = null!;
        public int Workers { get; set; }
        public int MaxWorkers { get; set; }
        public int Staff { get; set; }
        public int MaxStaff { get; set; }
    }

    public class PlatformPlanDto
    {
        public int PlanId { get; set; }
    }
}
