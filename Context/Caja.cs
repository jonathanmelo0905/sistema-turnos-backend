using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // ─────────────────────────────────────────────── Sesiones de caja (docs/FINANZAS.md, F3)
    // Una sola caja por empresa: se abre con una base (puede ser 0) y un responsable, se releva con un acta
    // (se cuenta y se entrega) y se cierra contando el efectivo. Solo una abierta a la vez (columna generada
    // OpenKey con índice único, creada en la migración). Una sesión cerrada no cambia: lo ligado a ella no se anula.
    // Los cobros (todos los medios), gastos y anticipos en efectivo del día se ligan a la sesión abierta (CashSessionId).
    // Reemplaza poco a poco al cuadre diario (CashDay), que queda de solo lectura desde la primera sesión.
    public class CashSession
    {
        [Key] public Guid CashSessionId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public int Number { get; set; }
        public DateTime BusinessDate { get; set; }                    // día (Colombia) en que se abrió
        [MaxLength(10)] public string Status { get; set; } = CashSessionStatus.Open;

        public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
        public Guid? OpenedByUserId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal OpeningBase { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal? OpeningSuggested { get; set; }
        [MaxLength(300)] public string? OpeningNote { get; set; }
        public Guid ResponsibleUserId { get; set; }

        public DateTime? ClosedAt { get; set; }
        public Guid? ClosedByUserId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal? Expected { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal? Counted { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal? Difference { get; set; }
        // Lo que queda en la caja para la próxima (la base). El resto de lo contado sale como traslado del cierre
        // (CashMovement con AtClose). Ni la base ni el traslado son ingresos o gastos: solo mueven efectivo.
        [Column(TypeName = "decimal(12,2)")] public decimal? RetainedForNext { get; set; }
        [MaxLength(300)] public string? CloseNote { get; set; }
        // Copia fija al cerrar: totales por medio, lo reportado por datáfono/banco y los movimientos
        [Column(TypeName = "longtext")] public string? SummaryJson { get; set; }

        [NotMapped] public string Code => $"CAJ-{Number:0000}";
    }

    public static class CashSessionStatus
    {
        public const string Open = "Open";
        public const string Closed = "Closed";
    }

    // Acta de relevo: quien entrega cuenta el efectivo y la caja pasa a otra persona sin cerrarse
    public class CashHandover
    {
        [Key] public Guid HandoverId { get; set; }
        [Required] public Guid CashSessionId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public Guid FromUserId { get; set; }
        public Guid ToUserId { get; set; }
        public DateTime At { get; set; } = DateTime.UtcNow;
        public Guid? RecordedByUserId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Expected { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Counted { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Difference { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    // Movimiento manual de efectivo. Cobros, gastos, anticipos y pagos al equipo no van aquí (tienen su tabla).
    // Cada uno lleva su naturaleza (REGLAS-CONTABLES §2.1): ninguno es ingreso ni gasto del negocio, solo mueve efectivo.
    // Un traslado dice a dónde va o de dónde viene (caja fuerte, banco o persona), quién recibe y la referencia
    // (n.º de consignación o del acta). Lo que sale al cerrar (AtClose) es el traslado del cierre: no cuenta en el
    // esperado, porque sale después de contar (contado = lo que queda + lo trasladado).
    public class CashMovement
    {
        [Key] public Guid MovementId { get; set; }
        [Required] public Guid CashSessionId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [MaxLength(5)] public string Type { get; set; } = CashMovementTypes.In;
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [Required, MaxLength(200)] public string Reason { get; set; } = null!;
        public DateTime At { get; set; } = DateTime.UtcNow;
        public Guid? RecordedByUserId { get; set; }
        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }

        [MaxLength(25)] public string Nature { get; set; } = CashNatures.Other;
        [MaxLength(10)] public string? Place { get; set; }              // CashPlaces: destino si sale, origen si entra
        [MaxLength(120)] public string? ReceiverName { get; set; }      // quién recibe (o el responsable de la caja fuerte)
        [MaxLength(80)] public string? Reference { get; set; }          // n.º de consignación, del acta o del soporte
        public bool AtClose { get; set; }
    }

    public static class CashMovementTypes
    {
        public const string In = "In";
        public const string Out = "Out";
    }

    // Naturaleza de un movimiento manual de caja (REGLAS-CONTABLES §2.1). Un pago a proveedor no va aquí: es un gasto.
    public static class CashNatures
    {
        public const string CashTransfer = "CashTransfer";            // traslado: entra de / sale a caja fuerte, banco o persona
        public const string OwnerContribution = "OwnerContribution";  // aporte del dueño (solo entra)
        public const string OwnerWithdrawal = "OwnerWithdrawal";      // retiro del dueño (solo sale; no es gasto)
        public const string Other = "Other";                          // otro, con motivo
        public static readonly string[] Todas = { CashTransfer, OwnerContribution, OwnerWithdrawal, Other };

        public static string Nombre(string n, string tipo) => n switch
        {
            CashTransfer => tipo == CashMovementTypes.In ? "Traslado a la caja" : "Traslado de efectivo",
            OwnerContribution => "Aporte del dueño",
            OwnerWithdrawal => "Retiro del dueño",
            _ => tipo == CashMovementTypes.In ? "Otro ingreso de efectivo" : "Otra salida de efectivo"
        };
    }

    public static class CashPlaces
    {
        public const string Safe = "Safe";      // caja fuerte
        public const string Bank = "Bank";      // banco (consignación)
        public const string Person = "Person";  // una persona
        public static readonly string[] Todos = { Safe, Bank, Person };

        public static string Nombre(string? p) => p switch { Safe => "Caja fuerte", Bank => "Banco", Person => "Persona", _ => "" };
    }

    // Consignación desde la caja fuerte al banco (fuera de una sesión de caja). Con los traslados a y desde la caja
    // fuerte da el "pendiente de consignar". No se borra: se anula con motivo.
    public class SafeDeposit
    {
        [Key] public Guid DepositId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public DateTime Date { get; set; }                                  // día (Colombia) de la consignación
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [Required, MaxLength(80)] public string Reference { get; set; } = null!;
        [MaxLength(300)] public string? Note { get; set; }
        public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
        public Guid? RecordedByUserId { get; set; }
        public DateTime? VoidedAt { get; set; }
        [MaxLength(300)] public string? VoidReason { get; set; }
        public Guid? VoidedByUserId { get; set; }
    }
}
