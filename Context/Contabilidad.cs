using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // ─────────────────────────────────────────────────────────── Contabilidad (docs/CONTABILIDAD.md)
    // Nada de esto se borra: los registros se anulan con motivo (VoidedAt/VoidReason). Un cierre vigente
    // (PayClosure sin anular) congela todo lo que tenga fecha dentro de su rango (IPeriodosCerrados).

    // Cobro de un turno (caja). Un turno puede tener varios (pago mixto). Amount no incluye la propina.
    public class AppointmentPayment
    {
        [Key] public Guid PaymentId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid AppointmentId { get; set; }

        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Tip { get; set; }

        [MaxLength(20)] public string Method { get; set; } = "Efectivo";
        [MaxLength(80)] public string? Reference { get; set; }

        // Día de caja en que entró el dinero (hora local de la empresa)
        public DateTime PaidOn { get; set; }

        public Guid? RecordedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }

        [ForeignKey("AppointmentId")] public Appointment Appointment { get; set; } = null!;
    }

    public class ExpenseCategory
    {
        [Key] public Guid CategoryId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required, MaxLength(60)] public string Name { get; set; } = null!;
        [MaxLength(40)] public string Icon { get; set; } = "receipt_long";
        public int Order { get; set; }
        public bool Active { get; set; } = true;
    }

    public class Expense
    {
        [Key] public Guid ExpenseId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public DateTime Date { get; set; }
        [Required] public Guid CategoryId { get; set; }
        [Required, MaxLength(150)] public string Concept { get; set; } = null!;
        [MaxLength(120)] public string? Supplier { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [MaxLength(20)] public string Method { get; set; } = "Efectivo";
        [MaxLength(80)] public string? Reference { get; set; }
        [MaxLength(300)] public string? Note { get; set; }

        public Guid? RecordedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }

        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }

        [ForeignKey("CategoryId")] public ExpenseCategory Category { get; set; } = null!;
    }

    // Cuadre de caja de un día (solo efectivo). Una vez guardado no cambia.
    public class CashDay
    {
        [Key] public Guid CashDayId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public DateTime Date { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal OpeningBase { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal CashIn { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal CashOut { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Expected { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Counted { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Difference { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
        public Guid? ClosedByUserId { get; set; }
        public DateTime ClosedAt { get; set; } = DateTime.UtcNow;
    }

    // Cómo se le paga a una persona del equipo. Pago = base (mensual, prorrateada) + variable según el esquema.
    public class WorkerPayProfile
    {
        [Key] public Guid UserId { get; set; }
        [Required] public Guid BusinessId { get; set; }

        [Column(TypeName = "decimal(12,2)")] public decimal BaseMonthly { get; set; }
        [MaxLength(20)] public string Scheme { get; set; } = PaySchemes.None;

        [Column(TypeName = "decimal(5,2)")] public decimal CommissionPct { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal FixedPerService { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Threshold { get; set; }
        [Column(TypeName = "decimal(5,2)")] public decimal OverThresholdPct { get; set; }
        // [{ "upTo": 2000000, "pct": 30 }, { "upTo": null, "pct": 40 }] (montos mensuales)
        [MaxLength(1000)] public string? TiersJson { get; set; }

        [MaxLength(30)] public string? DocumentNumber { get; set; }
        [MaxLength(120)] public string? PaymentAccount { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public Guid? UpdatedByUserId { get; set; }

        [ForeignKey("UserId")] public User User { get; set; } = null!;
        public ICollection<WorkerServiceRate> ServiceRates { get; set; } = new List<WorkerServiceRate>();
    }

    // Excepción por servicio: un % o un valor fijo distinto al general (esquemas Commission y FixedPerService)
    public class WorkerServiceRate
    {
        public Guid UserId { get; set; }
        public Guid ServiceId { get; set; }
        [Column(TypeName = "decimal(5,2)")] public decimal? Pct { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal? Fixed { get; set; }

        [ForeignKey("UserId")] public WorkerPayProfile Profile { get; set; } = null!;
    }

    // Anticipo o préstamo entregado a una persona; se descuenta en el cierre que cubre su fecha
    public class WorkerAdvance
    {
        [Key] public Guid AdvanceId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid UserId { get; set; }
        public DateTime Date { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [MaxLength(20)] public string Method { get; set; } = "Efectivo";
        [MaxLength(300)] public string? Note { get; set; }
        public Guid? RecordedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        // Cierre en el que se descontó (se limpia si ese cierre se anula)
        public Guid? ClosureId { get; set; }
    }

    // Cierre de un periodo (copia fija). Número consecutivo por empresa: CIE-0001.
    public class PayClosure
    {
        [Key] public Guid ClosureId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public int Number { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }              // incluido
        [MaxLength(80)] public string? Name { get; set; }
        [MaxLength(500)] public string? Note { get; set; }

        [Column(TypeName = "decimal(14,2)")] public decimal Collected { get; set; }   // recaudo sin propinas
        [Column(TypeName = "decimal(14,2)")] public decimal Production { get; set; }  // turnos finalizados
        [Column(TypeName = "decimal(14,2)")] public decimal Tips { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Expenses { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Payroll { get; set; }     // total a pagar al equipo
        [Column(TypeName = "decimal(14,2)")] public decimal Profit { get; set; }
        public int Appointments { get; set; }
        public int UnpaidAppointments { get; set; }
        // Desgloses fijos (por servicio, por categoría de gasto, por medio de pago) en JSON
        [Column(TypeName = "longtext")] public string SummaryJson { get; set; } = "{}";

        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime? VoidedAt { get; set; }
        [MaxLength(500)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }

        public ICollection<PayClosureWorker> Workers { get; set; } = new List<PayClosureWorker>();

        [NotMapped] public string Code => $"CIE-{Number:0000}";
    }

    // Liquidación de una persona dentro de un cierre (comprobante CIE-0001-01)
    public class PayClosureWorker
    {
        [Key] public Guid ClosureWorkerId { get; set; }
        [Required] public Guid ClosureId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid UserId { get; set; }
        public int Seq { get; set; }
        [MaxLength(150)] public string WorkerName { get; set; } = null!;
        [MaxLength(30)] public string? DocumentNumber { get; set; }
        [MaxLength(120)] public string? PaymentAccount { get; set; }
        [MaxLength(20)] public string Scheme { get; set; } = PaySchemes.None;

        public int Services { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Production { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Base { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Variable { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Tips { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Bonuses { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Deductions { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Advances { get; set; }
        [Column(TypeName = "decimal(14,2)")] public decimal Total { get; set; }
        // Esquema usado, explicación de cada cálculo, ajustes y anticipos (copia fija)
        [Column(TypeName = "longtext")] public string DetailJson { get; set; } = "{}";

        [ForeignKey("ClosureId")] public PayClosure Closure { get; set; } = null!;
        public ICollection<PayClosureLine> Lines { get; set; } = new List<PayClosureLine>();
    }

    // Cada turno liquidado (copia fija)
    public class PayClosureLine
    {
        [Key] public Guid LineId { get; set; }
        [Required] public Guid ClosureWorkerId { get; set; }
        public Guid AppointmentId { get; set; }
        public DateTime Date { get; set; }
        [MaxLength(150)] public string ClientName { get; set; } = "";
        [MaxLength(150)] public string ServiceName { get; set; } = "";
        [Column(TypeName = "decimal(12,2)")] public decimal Price { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Commission { get; set; }
        [MaxLength(40)] public string RateText { get; set; } = "";
        [Column(TypeName = "decimal(12,2)")] public decimal Tip { get; set; }

        [ForeignKey("ClosureWorkerId")] public PayClosureWorker Worker { get; set; } = null!;
    }

    public static class PaySchemes
    {
        public const string None = "None";                       // solo base
        public const string Commission = "Commission";           // % de lo que produce (general o por servicio)
        public const string FixedPerService = "FixedPerService"; // monto por servicio atendido
        public const string OverThreshold = "OverThreshold";     // % sobre lo que pase del tope
        public const string Tiered = "Tiered";                   // tramos marginales
        public static readonly string[] Todos = { None, Commission, FixedPerService, OverThreshold, Tiered };
    }

    public static class ExpenseCategoriesSeed
    {
        public static readonly (string Name, string Icon)[] Iniciales =
        {
            ("Arriendo", "home_work"), ("Servicios públicos", "bolt"), ("Insumos", "inventory_2"),
            ("Productos para la venta", "shopping_bag"), ("Publicidad", "campaign"),
            ("Mantenimiento", "build"), ("Impuestos y trámites", "account_balance"), ("Otros", "receipt_long")
        };
    }
}
