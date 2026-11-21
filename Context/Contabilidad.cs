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
        // Sesión de caja en la que entró (F3); null = antes de las sesiones o sin caja abierta
        public Guid? CashSessionId { get; set; }

        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }

        // T6 (REGLAS-CONTABLES §9): la propina queda en custodia del negocio (Held: se paga en la liquidación) o se
        // entregó en el momento (Delivered: solo en efectivo; no queda en la caja ni entra a la liquidación). Null = sin propina.
        [MaxLength(10)] public string? TipStatus { get; set; }
        // Alerta: pago parcial con propina entregada en el mismo cobro
        public bool TipAlert { get; set; }
        // Aprobación de una propina entregada en un pago parcial por encima del tope (quien gestiona la contabilidad, con motivo)
        public Guid? TipApprovedByUserId { get; set; }
        [MaxLength(300)] public string? TipApprovalNote { get; set; }

        // T7 (REGLAS-CONTABLES §4 y §6.6): PaidOn es la fecha real del pago (OccurredOn) y CreatedAt cuándo se registró
        // (RecordedAt, hora del servidor). Un pago que ocurrió antes y se registra hoy es una regularización: lleva motivo
        // y autorización. Si su efectivo ya se contó en una caja cerrada (quedó como sobrante), no entra en la caja de hoy
        // (CashSessionId null) y queda enlazado a esa caja (CountedInSessionId).
        [MaxLength(300)] public string? RegularizationNote { get; set; }
        public Guid? RegularizationApprovedByUserId { get; set; }
        public Guid? CountedInSessionId { get; set; }

        // T8: cobrado sin caja abierta (modo contingencia). Se regulariza pasándolo a una caja abierta, con motivo: su
        // efectivo entra a ese arqueo. Mientras CashSessionId siga vacío, cuenta como "sin caja por regularizar".
        public bool WithoutCash { get; set; }
        public DateTime? AssignedToSessionAt { get; set; }
        public Guid? AssignedByUserId { get; set; }
        [MaxLength(300)] public string? AssignNote { get; set; }

        // P5: cobro con medio "Saldo" = uso de esta tarjeta de regalo (no mueve la caja; su Redeem está en GiftCardMovements)
        public Guid? GiftCardId { get; set; }

        [ForeignKey("AppointmentId")] public Appointment Appointment { get; set; } = null!;
    }

    public static class TipStatuses
    {
        public const string Held = "Held";            // en custodia
        public const string Delivered = "Delivered";  // entregada en el momento (solo efectivo)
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
        public Guid? UpdatedByUserId { get; set; }
        // Sesión de caja de la que salió (solo efectivo del día, F3)
        public Guid? CashSessionId { get; set; }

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

        // T11: base de la comisión propia de la persona (Attended | Collected); null = la del negocio
        [MaxLength(12)] public string? CommissionBase { get; set; }

        // Fecha de ingreso y de retiro (opcionales): la base y los topes se prorratean solo por los días trabajados
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public Guid? UpdatedByUserId { get; set; }

        [ForeignKey("UserId")] public User User { get; set; } = null!;
        public ICollection<WorkerServiceRate> ServiceRates { get; set; } = new List<WorkerServiceRate>();
    }

    // Versión del esquema de pago (docs/FINANZAS.md, F2): cada cambio guarda una copia con la fecha desde la que aplica.
    // Un periodo se liquida partido por fecha: lo atendido antes se paga con la versión anterior. Nunca se edita ni se
    // borra. Un perfil sin versiones (anterior a la F2) vale "desde siempre" con sus valores actuales (versión implícita);
    // al guardar el primer cambio esa versión inicial queda escrita (IsInitial).
    public class WorkerPayProfileVersion
    {
        [Key] public Guid VersionId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid UserId { get; set; }
        public DateTime ValidFrom { get; set; }
        [Column(TypeName = "longtext")] public string SnapshotJson { get; set; } = "{}";
        public bool IsInitial { get; set; }
        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // Lo que se guarda en cada versión (solo lo que define cuánto se paga)
    public class EsquemaVersionado
    {
        public decimal BaseMonthly { get; set; }
        public string Scheme { get; set; } = PaySchemes.None;
        public decimal CommissionPct { get; set; }
        public decimal FixedPerService { get; set; }
        public decimal Threshold { get; set; }
        public decimal OverThresholdPct { get; set; }
        public string? TiersJson { get; set; }
        public List<TarifaVersionada> ServiceRates { get; set; } = new();
        // T11: base de la comisión de esta versión (null = la del negocio). Sin valor no se escribe: las versiones viejas no cambian.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? CommissionBase { get; set; }

        public static EsquemaVersionado De(WorkerPayProfile p) => new()
        {
            BaseMonthly = p.BaseMonthly, Scheme = p.Scheme, CommissionPct = p.CommissionPct, FixedPerService = p.FixedPerService,
            Threshold = p.Threshold, OverThresholdPct = p.OverThresholdPct, TiersJson = p.TiersJson,
            ServiceRates = p.ServiceRates.OrderBy(r => r.ServiceId).Select(r => new TarifaVersionada { ServiceId = r.ServiceId, Pct = r.Pct, Fixed = r.Fixed }).ToList(),
            CommissionBase = p.CommissionBase
        };
    }

    public class TarifaVersionada
    {
        public Guid ServiceId { get; set; }
        public decimal? Pct { get; set; }
        public decimal? Fixed { get; set; }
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
        public Guid? VoidedByUserId { get; set; }
        // Sesión de caja de la que salió (solo efectivo del día, F3)
        public Guid? CashSessionId { get; set; }
        // Cierre en el que terminó de descontarse (se limpia si ese cierre se anula). T12: lo descontado en cada cierre está en
        // WorkerAdvanceApplications (puede descontarse en varias liquidaciones)
        public Guid? ClosureId { get; set; }
        // T12: autorización del trabajador para descontarlo del pago (los anteriores a T12 se toman como autorizados)
        public bool WorkerConsent { get; set; } = true;
        [MaxLength(300)] public string? ConsentNote { get; set; }
    }

    // T12 (REGLAS-CONTABLES §8.3, decisión 12): cuánto de cada anticipo se descontó en cada cierre. Pendiente = monto − lo
    // aplicado en cierres vigentes. Si un cierre se anula o se reemplaza, sus aplicaciones dejan de contar (no se borran).
    public class WorkerAdvanceApplication
    {
        [Key] public Guid ApplicationId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid AdvanceId { get; set; }
        [Required] public Guid ClosureId { get; set; }
        [Required] public Guid UserId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // T12 (decisión 11): tipos de descuento al trabajador. Multa y corrección de comisión reducen la remuneración (el costo);
    // compra de producto y daño son cobros al trabajador (recuperaciones, línea aparte). "Otro": el usuario elige el grupo.
    public static class DeductionKinds
    {
        public const string Fine = "Fine";                                   // multa o sanción
        public const string Purchase = "Purchase";                           // compra de producto
        public const string Damage = "Damage";                               // daño
        public const string Other = "Other";
        public const string CommissionCorrection = "CommissionCorrection";   // corrección de comisión (T11, la crea el sistema)
        public static readonly string[] DelUsuario = { Fine, Purchase, Damage, Other };
        public const string Remuneration = "Remuneration";
        public const string Recovery = "Recovery";

        public static string GrupoDe(string? kind, string? group) => kind switch
        {
            Purchase or Damage => Recovery,
            Other => group == Recovery ? Recovery : Remuneration,
            _ => Remuneration
        };

        public static string Nombre(string? kind) => kind switch
        {
            Fine => "Multa", Purchase => "Compra de producto", Damage => "Daño", CommissionCorrection => "Corrección de comisión", _ => "Descuento"
        };

        // Lo que falta para registrar un descuento: tipo válido, grupo (si es "otro"), autorización del trabajador (P-49) y,
        // para una multa, que la ponga el dueño. Null = válido. Los bonos no se validan aquí.
        public static string? Validar(string tipo, string? kind, string? group, bool consentimiento, string? nota, bool esDueno)
        {
            if (tipo != "Descuento") return null;
            if (kind == null || !DelUsuario.Contains(kind)) return "Elige el tipo de descuento: multa, compra de producto, daño u otro.";
            if (kind == Other && group is not (Remuneration or Recovery)) return "Para \"otro\", elige si reduce la remuneración o es un cobro al trabajador.";
            if (kind == Fine && !esDueno) return "Una multa la pone el dueño (consulte a su asesor laboral).";
            if (!consentimiento || string.IsNullOrWhiteSpace(nota) || nota.Trim().Length < 3)
                return "Falta la autorización del trabajador para descontarlo de su pago (cómo y cuándo la dio).";
            return null;
        }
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

        // F5: cierre reconstruido (periodo anterior a que la empresa registrara cobros o gastos)
        public bool IsHistorical { get; set; }
        // F5: cierre rectificativo. El original no se anula ni cambia sus cifras: queda "Reemplazado por" el nuevo,
        // que toma su periodo (CierreEnAsync ignora los reemplazados)
        public Guid? ReplacesClosureId { get; set; }
        public Guid? ReplacedByClosureId { get; set; }
        public DateTime? ReplacedAt { get; set; }
        [MaxLength(500)] public string? ReplaceReason { get; set; }
        public Guid? ReplacedByUserId { get; set; }

        public ICollection<PayClosureWorker> Workers { get; set; } = new List<PayClosureWorker>();

        [NotMapped] public string Code => $"CIE-{Number:0000}";
    }

    // Ajuste posterior (F5): corrección pequeña de un cierre ya hecho (bono o descuento con motivo). El cierre de origen
    // no cambia: el ajuste se liquida en el siguiente cierre de esa persona (AppliedInClosureId), como los anticipos.
    public class PayClosureAdjustment
    {
        [Key] public Guid AdjustmentId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid OriginClosureId { get; set; }
        [Required] public Guid UserId { get; set; }
        [MaxLength(10)] public string Type { get; set; } = "Bono";       // Bono | Descuento
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [Required, MaxLength(300)] public string Reason { get; set; } = null!;
        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public Guid? AppliedInClosureId { get; set; }
        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }
        // T12: tipo del descuento (DeductionKinds), su grupo y la autorización del trabajador
        [MaxLength(25)] public string? Kind { get; set; }
        [MaxLength(15)] public string? Group { get; set; }
        public bool WorkerConsent { get; set; }
        [MaxLength(300)] public string? ConsentNote { get; set; }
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
        // T11: base con la que se liquidó (Attended | Collected), el pago que la originó (base cobrado) y el precio de lista
        [MaxLength(12)] public string Base { get; set; } = CommissionBases.Attended;
        public Guid? PaymentId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal? ListPrice { get; set; }

        [ForeignKey("ClosureWorkerId")] public PayClosureWorker Worker { get; set; } = null!;
    }

    // Pago real de una liquidación (docs/FINANZAS.md, F4): una liquidación puede pagarse en partes.
    // Pendiente = total − pagos vigentes. El efectivo de hoy sale de la caja abierta. Se anula con motivo, no se borra.
    public class WorkerPayout
    {
        [Key] public Guid PayoutId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid UserId { get; set; }
        [Required] public Guid ClosureWorkerId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [MaxLength(20)] public string Method { get; set; } = "Transferencia";
        [MaxLength(80)] public string? Reference { get; set; }
        public DateTime PaidOn { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
        // "Marcar pagadas": liquidaciones que se pagaron por fuera antes de registrar pagos
        public bool IsRetroactive { get; set; }
        public Guid? CashSessionId { get; set; }
        // De dónde salió la plata (2026-11-21, REGLAS §8.3): Owner (la dueña, de lo que recibió en el cuadre; por defecto),
        // Cash (la caja de hoy) o Accounts (las cuentas de la empresa)
        [MaxLength(10)] public string Source { get; set; } = PayoutSources.Owner;
        public Guid? RecordedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }
    }

    public static class PayoutSources
    {
        public const string Owner = "Owner";
        public const string Cash = "Cash";
        public const string Accounts = "Accounts";
        public static readonly string[] Todos = { Owner, Cash, Accounts };
        public static string Nombre(string s) => s switch { Cash => "La caja", Accounts => "Las cuentas de la empresa", _ => "La dueña" };
    }

    public static class PayStatuses
    {
        public const string Pending = "Pending";   // nada pagado
        public const string Partial = "Partial";
        public const string Paid = "Paid";
        public const string None = "None";         // total 0 o negativo (anticipos mayores): nada por pagar

        public static string De(decimal total, decimal pagado) =>
            total <= 0 ? None : pagado >= total ? Paid : pagado > 0 ? Partial : Pending;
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

    // Documento de ajuste de ingreso o gasto (Finanzas 2 T10; REGLAS-CONTABLES §7). Corrige un cobro o un gasto que ya no se
    // toca (caja o periodo cerrado) sin cambiar el original: va en el periodo de hoy, con motivo, autorización y, si hoy se
    // movió efectivo, ligado a la caja abierta. Amount con signo: + suma (más ingreso o más gasto), − resta.
    public class FinancialAdjustment
    {
        [Key] public Guid AdjustmentId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public int Number { get; set; }
        [MaxLength(10)] public string Kind { get; set; } = AdjustmentKinds.Income;
        [MaxLength(10)] public string SourceType { get; set; } = AdjustmentSources.Payment;
        public Guid SourceId { get; set; }
        public DateTime SourceDate { get; set; }                       // fecha del original (su periodo de origen)
        [MaxLength(200)] public string SourceText { get; set; } = "";
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        public DateTime Date { get; set; }                             // día del ajuste (periodo actual)
        [Required, MaxLength(300)] public string Reason { get; set; } = null!;
        public bool CashEffect { get; set; }
        [MaxLength(20)] public string? Method { get; set; }
        public Guid? CashSessionId { get; set; }
        public Guid RecordedByUserId { get; set; }
        public Guid AuthorizedByUserId { get; set; }
        public bool SelfAuthorized { get; set; }                        // el dueño se autorizó a sí mismo (decisión 17)
        [MaxLength(300)] public string? AuthorizationNote { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }

        [NotMapped] public string Code => $"AJU-{Number:0000}";
    }

    public static class AdjustmentKinds
    {
        public const string Income = "Income";     // ajuste de ingreso (corrige un cobro)
        public const string Expense = "Expense";   // ajuste de gasto (corrige un gasto)
    }

    public static class AdjustmentSources
    {
        public const string Payment = "Payment";
        public const string Expense = "Expense";
    }

    // T11 (REGLAS-CONTABLES §8.2): base de la comisión del negocio, con vigencia. La que rige un servicio es la de su fecha
    // (la de la persona, si tiene una propia en su versión del esquema). Un cambio aplica desde el inicio del periodo sin cerrar.
    public class BusinessCommissionBase
    {
        [Key] public Guid Id { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public DateTime ValidFrom { get; set; }
        [MaxLength(12)] public string Base { get; set; } = CommissionBases.Collected;
        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public static class CommissionBases
    {
        public const string Attended = "Attended";     // sobre lo atendido: en el periodo de la fecha del servicio
        public const string Collected = "Collected";   // sobre lo cobrado: en el periodo de cada pago, en proporción
        public static readonly string[] Todas = { Attended, Collected };
        public static string Texto(string b) => b == Attended ? "sobre lo atendido" : "sobre lo cobrado";
    }
}
