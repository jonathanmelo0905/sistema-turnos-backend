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
        // Suscripción (tarjeta "Tu plan" de Mi empresa)
        public string BillingCycle { get; set; } = null!;
        public decimal? ContractPrice { get; set; }
        public DateTime? PriceLockedUntil { get; set; }
        public DateTime? PlanStartedAt { get; set; }
        public DateTime? NextPaymentDue { get; set; }
        public string? PaymentStatus { get; set; }
        // Etapa: configuración (sin cobro), prueba gratis o plan en curso
        public string Stage { get; set; } = null!;
        public DateTime? SetupEndsAt { get; set; }
        public int TrialDays { get; set; }
        public DateTime? TrialEndsAt { get; set; }
        public bool TrialExpired { get; set; }
        public bool IsPublished { get; set; }
    }

    public class PlatformPlanDto
    {
        public int PlanId { get; set; }
    }
}
