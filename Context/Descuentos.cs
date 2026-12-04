using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // REGLAS-CONTABLES §5.3: el precio de un turno se descompone en precio de lista, descuentos (una línea por
    // cada uno, con su origen) y precio neto (Appointment.Price). Las líneas no se borran: al recalcular el precio
    // (reprogramar, cambiar servicio) las anteriores se anulan y quedan como traza.
    // Los turnos anteriores a esta tabla (promociones P1, 2026-11-16) no tienen líneas: su descuento de Horas Valle
    // se sigue leyendo de ListPrice − Price y ValleyDiscountPct, sin reescribirlos.
    public class AppointmentDiscount
    {
        [Key] public Guid AppointmentDiscountId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid AppointmentId { get; set; }

        // Valley | Promotion | GiftPromo | Manual (DiscountOrigins)
        [Required, MaxLength(12)] public string Origin { get; set; } = DiscountOrigins.Valley;
        public Guid? PromotionId { get; set; }
        public Guid? GiftCardId { get; set; }

        // % aplicado (si el descuento es por porcentaje) y su valor en pesos enteros, siempre positivo
        public int? Pct { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal Amount { get; set; }

        // §8.2: el negocio asume el descuento (la comisión se calcula sobre el precio de lista)
        public bool BusinessAbsorbs { get; set; }

        public Guid? CreatedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? VoidedAt { get; set; }
        public Guid? VoidedByUserId { get; set; }
        [MaxLength(120)] public string? VoidReason { get; set; }

        // Descuento manual (REGLAS §5.5): por qué el servicio valió menos
        [MaxLength(300)] public string? Note { get; set; }

        [ForeignKey("AppointmentId")] public Appointment Appointment { get; set; } = null!;
    }

    public static class DiscountOrigins
    {
        public const string Valley = "Valley";         // Horas Valle
        public const string Promotion = "Promotion";   // promoción o código promocional
        public const string GiftPromo = "GiftPromo";   // regalo promocional (sin venta): es descuento, no saldo
        public const string Manual = "Manual";         // descuento manual con motivo
        public static readonly string[] Todos = { Valley, Promotion, GiftPromo, Manual };
    }
}
