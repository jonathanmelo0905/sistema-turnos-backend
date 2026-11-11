using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // Pago de suscripción (operador)
    public class PagoDto
    {
        public Guid PaymentId { get; set; }
        public Guid BusinessId { get; set; }
        public string BusinessName { get; set; } = null!;
        public decimal Amount { get; set; }
        public DateTime PaidAt { get; set; }
        public DateTime PeriodFrom { get; set; }
        public DateTime PeriodTo { get; set; }
        public string PlanName { get; set; } = null!;
        public string Cycle { get; set; } = null!;
        public string Method { get; set; } = null!;
        public string? Reference { get; set; }
        public string? Note { get; set; }
        public string? RecordedByName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
    }

    public class PagoCrearDto
    {
        // Periodos (meses o años según el ciclo) que cubre el pago
        [Range(1, 24, ErrorMessage = "Los periodos deben ser de 1 a 24.")]
        public int Periods { get; set; } = 1;

        [Range(typeof(decimal), "0", "1000000000", ErrorMessage = "El monto no es válido.")]
        public decimal Amount { get; set; }

        // Día en que se recibió (null = hoy)
        public DateTime? PaidAt { get; set; }

        [Required(ErrorMessage = "Elige el medio de pago.")]
        public string Method { get; set; } = null!;

        [MaxLength(80)]
        public string? Reference { get; set; }

        [MaxLength(300)]
        public string? Note { get; set; }
    }

    public class PagoAnularDto
    {
        [Required(ErrorMessage = "Escribe el motivo.")]
        [StringLength(300, MinimumLength = 5, ErrorMessage = "El motivo debe tener entre 5 y 300 caracteres.")]
        public string Reason { get; set; } = null!;
    }

    // Corrección de la suscripción por el operador
    public class SuscripcionAjusteDto
    {
        [Required]
        public string BillingCycle { get; set; } = null!;
        public DateTime PlanStartedAt { get; set; }
        // null = no ha pagado nunca (el próximo pago es el inicio del plan)
        public DateTime? PaidUntil { get; set; }
        [Range(typeof(decimal), "0", "1000000000", ErrorMessage = "El precio no es válido.")]
        public decimal ContractPrice { get; set; }
        public DateTime PriceLockedUntil { get; set; }
    }

    // Empresa con cobro pendiente (vencida o con pago en los próximos días)
    public class CobroPendienteDto
    {
        public Guid BusinessId { get; set; }
        public string Name { get; set; } = null!;
        public string PlanName { get; set; } = null!;
        public string BillingCycle { get; set; } = null!;
        public decimal Amount { get; set; }
        public DateTime Due { get; set; }
        public string Status { get; set; } = null!;
        public int Days { get; set; }          // días hasta el vencimiento (negativo = vencida hace N días)
        public bool Paused { get; set; }
        public string? OwnerName { get; set; }
        public string? OwnerPhone { get; set; }
    }

    // Tablero de cobros del operador
    public class ResumenCobrosDto
    {
        public int Year { get; set; }
        public decimal CobradoMes { get; set; }
        public decimal CobradoMesAnterior { get; set; }
        public decimal CobradoAnio { get; set; }
        public List<decimal> PorMes { get; set; } = new();   // 12 valores del año pedido
        public decimal IngresoMensual { get; set; }          // recurrente: anuales / 12; aprobadas y sin pausa
        public decimal PorCobrar30 { get; set; }             // vencidas + las que vencen en 30 días
        public int AlDia { get; set; }
        public int PorVencer { get; set; }
        public int Vencidas { get; set; }
        public List<CobroPendienteDto> Pendientes { get; set; } = new();
    }
}
