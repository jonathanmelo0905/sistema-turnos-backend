using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Promociones P2 (docs/PROMOCIONES.md, REGLAS-CONTABLES §12.1): descuento sobre el precio de lista, con código
    // o de aplicación directa. No mueve dinero: baja el precio neto del turno (una línea "Promotion" en
    // AppointmentDiscounts). El cupo (UsesCount) se toma con un UPDATE condicional dentro de la reserva y cada uso
    // queda en PromotionRedemptions. Una promoción usada no cambia su valor ni su tipo (decisión 4).
    public class Promotion
    {
        [Key] public Guid PromotionId { get; set; }
        [Required] public Guid BusinessId { get; set; }

        [Required, MaxLength(80)] public string Name { get; set; } = null!;
        [MaxLength(300)] public string? Description { get; set; }   // texto público
        [MaxLength(500)] public string? Terms { get; set; }         // condiciones de uso

        // Code (con código) | Automatic (aplicación directa)
        [Required, MaxLength(10)] public string Kind { get; set; } = PromotionKinds.Code;
        // En mayúsculas, único por empresa; null en las automáticas
        [MaxLength(30)] public string? Code { get; set; }

        // Percent | Amount (MotorDescuentos)
        [Required, MaxLength(10)] public string DiscountType { get; set; } = "Percent";
        [Column(TypeName = "decimal(10,2)")] public decimal Value { get; set; }
        // Tope en pesos de un porcentaje
        [Column(TypeName = "decimal(10,2)")] public decimal? MaxDiscount { get; set; }

        // Vigencia en fechas locales (Bogotá): aplica a turnos cuya fecha esté dentro
        [Column(TypeName = "date")] public DateTime StartsOn { get; set; }
        [Column(TypeName = "date")] public DateTime? EndsOn { get; set; }

        public int? MaxUses { get; set; }
        public int UsesCount { get; set; }
        public int? MaxUsesPerClient { get; set; }
        public bool NewClientsOnly { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal? MinPrice { get; set; }

        public bool ChannelWeb { get; set; } = true;
        public bool ChannelPanel { get; set; } = true;
        public bool AllServices { get; set; } = true;

        // Con Horas Valle: false = se aplica el mayor de los dos; true = se suman (decisión 1)
        public bool CombinesWithValley { get; set; }
        // §8.2: el negocio asume el descuento (comisión sobre el precio de lista, P4)
        public bool BusinessAbsorbs { get; set; }

        public bool Active { get; set; } = true;
        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }

        public ICollection<PromotionService> Services { get; set; } = new List<PromotionService>();
        public ICollection<PromotionCategory> Categories { get; set; } = new List<PromotionCategory>();
        public ICollection<PromotionClient> Clients { get; set; } = new List<PromotionClient>();
    }

    // Alcance: servicios o categorías (solo si AllServices es false). Si tiene clientes, solo para ellos.
    public class PromotionService
    {
        public Guid PromotionId { get; set; }
        public Guid ServiceId { get; set; }
        [ForeignKey("PromotionId")] public Promotion Promotion { get; set; } = null!;
    }

    public class PromotionCategory
    {
        public Guid PromotionId { get; set; }
        public Guid CategoryId { get; set; }
        [ForeignKey("PromotionId")] public Promotion Promotion { get; set; } = null!;
    }

    public class PromotionClient
    {
        public Guid PromotionId { get; set; }
        public Guid ClientId { get; set; }
        [ForeignKey("PromotionId")] public Promotion Promotion { get; set; } = null!;
    }

    // Cada uso de una promoción (traza: quién, cuándo, turno y monto). Al cancelar el turno queda Released y el
    // cupo vuelve; el no-show no lo libera (decisión 2).
    public class PromotionRedemption
    {
        [Key] public Guid RedemptionId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid PromotionId { get; set; }
        [Required] public Guid AppointmentId { get; set; }
        [Required] public Guid ClientId { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal Amount { get; set; }
        [Required, MaxLength(10)] public string Channel { get; set; } = PromotionChannels.Panel;
        [Required, MaxLength(10)] public string Status { get; set; } = RedemptionStatuses.Active;
        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ReleasedAt { get; set; }
        public Guid? ReleasedByUserId { get; set; }
        [MaxLength(120)] public string? ReleasedReason { get; set; }

        [ForeignKey("PromotionId")] public Promotion Promotion { get; set; } = null!;
    }

    public static class PromotionKinds
    {
        public const string Code = "Code";
        public const string Automatic = "Automatic";
    }

    public static class PromotionChannels
    {
        public const string Web = "Web";
        public const string Panel = "Panel";
    }

    public static class RedemptionStatuses
    {
        public const string Active = "Active";
        public const string Released = "Released";
    }
}
