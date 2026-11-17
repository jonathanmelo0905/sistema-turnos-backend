using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Tarjetas de regalo (P5, docs/PROMOCIONES.md §B, REGLAS-CONTABLES §12.2). Una tarjeta vendida es un SALDO DEL CLIENTE
    // (pasivo): venderla es dinero recibido y saldo por redimir; usarla es un medio de pago "Saldo" que no mueve la caja,
    // convierte saldo en servicios cobrados y comisiona. Crearla (inventario) no registra dinero.
    // Una tarjeta promocional (sorteo, cortesía) no es saldo: al usarse es una línea de descuento GiftPromo.
    // El saldo vive en GiftCardMovements (solo inserción); Balance y Status son la foto que revisar-contabilidad verifica.
    public class GiftCard
    {
        [Key] public Guid GiftCardId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        // XXXX-XXXX-XXXX, alfabeto sin caracteres ambiguos, único en todo el sistema (va en la URL del QR)
        [Required, MaxLength(14)] public string Code { get; set; } = null!;
        public Guid? BatchId { get; set; }

        // Value (monto) | Service (cubre un servicio por el valor congelado al venderla)
        [Required, MaxLength(10)] public string Kind { get; set; } = GiftCardKinds.Value;
        public Guid? ServiceId { get; set; }
        [MaxLength(120)] public string? ServiceName { get; set; }      // copia fija del nombre
        [Column(TypeName = "decimal(12,2)")] public decimal FaceValue { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal Balance { get; set; }

        [Required, MaxLength(16)] public string Status { get; set; } = GiftCardStatuses.Available;
        // Sold (se vende: saldo del cliente) | Promotional (regalo sin venta: descuento al usarse)
        [Required, MaxLength(12)] public string Origin { get; set; } = GiftCardOrigins.Sold;

        // Comprador (para el registro; nunca se muestra en la página pública) y destinatario (va en el certificado)
        public Guid? BuyerClientId { get; set; }
        [MaxLength(120)] public string? BuyerName { get; set; }
        [MaxLength(120)] public string? BuyerContact { get; set; }
        [MaxLength(120)] public string? RecipientName { get; set; }
        [MaxLength(300)] public string? Message { get; set; }
        // Nominativa: solo la usa este cliente. Null = al portador (decisión 7)
        public Guid? HolderClientId { get; set; }

        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        // Día (Colombia) en que se vendió o se entregó la promocional; la vigencia corre desde ahí
        [Column(TypeName = "date")] public DateTime? SoldOn { get; set; }
        // Último día en que se puede usar (Colombia). Vendidas: al menos 12 meses desde la venta (SIC)
        [Column(TypeName = "date")] public DateTime? ExpiresOn { get; set; }

        // Plantilla del certificado (P6) y color de acento opcional
        [MaxLength(20)] public string? Design { get; set; }
        [MaxLength(9)] public string? AccentColor { get; set; }
        [MaxLength(10)] public string TermsVersion { get; set; } = GiftCardTerms.Version;

        public ICollection<GiftCardMovement> Movements { get; set; } = new List<GiftCardMovement>();
    }

    // Lote de tarjetas creadas juntas (para imprimir o repartir)
    public class GiftCardBatch
    {
        [Key] public Guid BatchId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public int Number { get; set; }
        [Required, MaxLength(80)] public string Name { get; set; } = null!;
        public int Quantity { get; set; }
        [Required, MaxLength(10)] public string Kind { get; set; } = GiftCardKinds.Value;
        public Guid? ServiceId { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal FaceValue { get; set; }
        [Required, MaxLength(12)] public string Origin { get; set; } = GiftCardOrigins.Sold;
        [MaxLength(20)] public string? Design { get; set; }
        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // Libro del saldo: solo se insertan filas. Amount con signo (+ suma saldo, − resta); BalanceAfter es el saldo que quedó.
    public class GiftCardMovement
    {
        [Key] public Guid MovementId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid GiftCardId { get; set; }
        [Required, MaxLength(16)] public string Kind { get; set; } = GiftMovementKinds.Issue;
        [Column(TypeName = "decimal(12,2)")] public decimal Amount { get; set; }
        [Column(TypeName = "decimal(12,2)")] public decimal BalanceAfter { get; set; }
        // Dinero que entra (venta) o sale (devolución). 0 en los demás
        [Column(TypeName = "decimal(12,2)")] public decimal Money { get; set; }
        [MaxLength(20)] public string? Method { get; set; }
        [MaxLength(80)] public string? Reference { get; set; }
        [MaxLength(300)] public string? Reason { get; set; }
        // Uso: el cobro "Saldo" (vendidas) o la línea de descuento (promocionales) y su turno
        public Guid? PaymentId { get; set; }
        public Guid? DiscountId { get; set; }
        public Guid? AppointmentId { get; set; }
        // El movimiento que este revierte (anular un uso, anular la venta)
        public Guid? ReversesMovementId { get; set; }
        // Decisión de un vencimiento: Breakage (ingreso por saldo vencido) | Reactivate
        [MaxLength(12)] public string? Decision { get; set; }
        public Guid? CashSessionId { get; set; }
        // Día real del hecho (Colombia) y cuándo se registró (UTC)
        [Column(TypeName = "date")] public DateTime OccurredOn { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public Guid? ByUserId { get; set; }

        [ForeignKey("GiftCardId")] public GiftCard GiftCard { get; set; } = null!;
    }

    public static class GiftCardKinds
    {
        public const string Value = "Value";
        public const string Service = "Service";
    }

    public static class GiftCardOrigins
    {
        public const string Sold = "Sold";
        public const string Promotional = "Promotional";
    }

    public static class GiftCardStatuses
    {
        public const string Available = "Available";          // en inventario, sin ingreso ni pasivo
        public const string Active = "Active";                // vendida o entregada, sin usar
        public const string PartiallyUsed = "PartiallyUsed";
        public const string Used = "Used";                    // saldo 0
        public const string Expired = "Expired";              // vencida: pendiente de decisión
        public const string Cancelled = "Cancelled";          // anulada del inventario (nunca se vendió)
        public const string Refunded = "Refunded";            // se devolvió el saldo no usado
        public const string Voided = "Voided";                // venta anulada (el mismo día, sin usos)
        public const string Breakage = "Breakage";            // vencida y reconocida como ingreso por decisión del dueño
        public static readonly string[] Todos = { Available, Active, PartiallyUsed, Used, Expired, Cancelled, Refunded, Voided, Breakage };
        // Se puede usar (si no venció por fecha)
        public static bool Usable(string s) => s is Active or PartiallyUsed;
    }

    public static class GiftMovementKinds
    {
        public const string Issue = "Issue";                  // crear (monto 0, sin dinero)
        public const string Sale = "Sale";                    // vender: + saldo, entra dinero
        public const string Deliver = "Deliver";              // entregar una promocional: + saldo, sin dinero ni pasivo
        public const string Redeem = "Redeem";                // usar: − saldo
        public const string RedeemReversal = "RedeemReversal";// anular un uso: + saldo
        public const string Refund = "Refund";                // devolver el saldo no usado: − saldo, sale dinero
        public const string SaleVoid = "SaleVoid";            // anular la venta: − saldo, sale el dinero de la venta
        public const string Expire = "Expire";                // vence: pasa a la cola de decisión (monto 0)
        public const string ExpireDecision = "ExpireDecision";// decisión: Breakage (− saldo, ingreso) o Reactivate (monto 0)
        public const string Cancel = "Cancel";                // anular del inventario (monto 0)
    }

    public static class GiftDecisions
    {
        public const string Breakage = "Breakage";
        public const string Reactivate = "Reactivate";
    }

    public static class GiftCardTerms
    {
        public const string Version = "1";
        // Medio de pago al usar una tarjeta vendida (no está en PaymentMethods.Todos: no se elige a mano)
        public const string MetodoSaldo = "Saldo";
        public const int MesesMinimos = 12;
    }
}
