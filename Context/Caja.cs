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

    // Movimiento manual de efectivo (sencillo que entra, consignación o retiro). Cobros y gastos no van aquí.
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
    }

    public static class CashMovementTypes
    {
        public const string In = "In";
        public const string Out = "Out";
    }
}
