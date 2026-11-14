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
        // Etapa (EtapaEmpresa): en Prueba el vencimiento es el fin de la prueba gratis
        public string Stage { get; set; } = null!;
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

namespace AgendaApp.Dtos
{
    // Aprobar una empresa: días de configuración (null = los de la plataforma) y prueba gratis al terminarla
    // (null = la del plan si la pidió al registrarse), o el plan desde hoy
    public class AprobarEmpresaDto
    {
        [System.ComponentModel.DataAnnotations.Range(0, 60, ErrorMessage = "La configuración debe ser de 0 a 60 días.")]
        public int? SetupDays { get; set; }
        [System.ComponentModel.DataAnnotations.Range(0, 90, ErrorMessage = "La prueba debe ser de 0 a 90 días.")]
        public int? TrialDays { get; set; }
        public bool StartNow { get; set; }
    }

    // Cambio de etapa por el operador
    public class EtapaAccionDto
    {
        public const string ExtenderConfiguracion = "extendSetup";   // Days = días desde hoy
        public const string TerminarConfiguracion = "endSetup";      // empieza la prueba o el plan
        public const string Prueba = "setTrial";                     // en configuración la planea; en prueba la mueve (0 = termina hoy)
        public const string EmpezarPlan = "startPlan";

        [System.ComponentModel.DataAnnotations.Required]
        public string Action { get; set; } = null!;
        public int Days { get; set; }
    }

    // Reglas de las cuentas nuevas
    public class AjustesCuentasDto
    {
        [System.ComponentModel.DataAnnotations.Range(0, 60, ErrorMessage = "Los días de configuración deben ser de 0 a 60.")]
        public int SetupDays { get; set; }
        [System.ComponentModel.DataAnnotations.Range(1, 30, ErrorMessage = "Los días para el primer pago deben ser de 1 a 30.")]
        public int FirstPaymentGraceDays { get; set; }
    }
}
