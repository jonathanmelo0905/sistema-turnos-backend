using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Pago de la suscripción de una empresa, confirmado por el operador. No se borra: se anula con motivo.
    // Cubre de PeriodFrom (incluido) a PeriodTo (excluido); al registrarlo se corre Businesses.PaidUntil.
    public class SubscriptionPayment
    {
        [Key]
        public Guid PaymentId { get; set; }

        [Required]
        public Guid BusinessId { get; set; }

        [Column(TypeName = "decimal(12,2)")]
        public decimal Amount { get; set; }

        // Fecha en que se recibió el pago (día de Colombia)
        public DateTime PaidAt { get; set; }

        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }

        // Copias al momento del pago (el plan o el ciclo de la empresa pueden cambiar después)
        [MaxLength(50)]
        public string PlanName { get; set; } = null!;

        [MaxLength(10)]
        public string Cycle { get; set; } = BillingCycles.Monthly;

        [MaxLength(20)]
        public string Method { get; set; } = PaymentMethods.Transferencia;

        [MaxLength(80)]
        public string? Reference { get; set; }

        [MaxLength(300)]
        public string? Note { get; set; }

        public Guid? RecordedByUserId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? VoidedAt { get; set; }

        [MaxLength(300)]
        public string? VoidReason { get; set; }

        [ForeignKey("BusinessId")]
        public Business Business { get; set; } = null!;
    }

    public static class BillingCycles
    {
        public const string Monthly = "Monthly";
        public const string Yearly = "Yearly";
        public static bool EsValido(string? c) => c is Monthly or Yearly;
        public static DateTime Sumar(DateTime fecha, string ciclo, int periodos) =>
            ciclo == Yearly ? fecha.AddYears(periodos) : fecha.AddMonths(periodos);
    }

    public static class PaymentMethods
    {
        public const string Transferencia = "Transferencia";
        public static readonly string[] Todos = { Transferencia, "Nequi", "Daviplata", "Efectivo", "Tarjeta", "Otro" };
    }

    // Estado del cobro de una empresa aprobada según su próximo pago
    public static class PaymentStatus
    {
        public const string AlDia = "AlDia";
        public const string PorVencer = "PorVencer";   // vence hoy o en los próximos 7 días
        public const string Vencido = "Vencido";
        public const int DiasAviso = 7;

        public static string? De(DateTime? proximo, DateTime hoy) =>
            proximo == null ? null
            : proximo.Value.Date < hoy ? Vencido
            : proximo.Value.Date <= hoy.AddDays(DiasAviso) ? PorVencer
            : AlDia;
    }

    // Día de Colombia (las fechas de cobro son días locales, aunque el servidor esté en UTC)
    public static class FechaColombia
    {
        public static readonly TimeZoneInfo Zona =
            TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "SA Pacific Standard Time" : "America/Bogota");
        public static DateTime Ahora => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zona);
        public static DateTime Hoy => Ahora.Date;
    }
}
