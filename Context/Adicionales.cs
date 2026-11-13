using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Adicionales: productos o comodidades que el cliente pide durante el servicio (ej. esmalte premium +$5.000).
    // Se crean en la empresa como los servicios y se suman al turno al atender o al cobrar.
    public class Extra
    {
        [Key] public Guid ExtraId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required, MaxLength(80)] public string Name { get; set; } = null!;
        [MaxLength(200)] public string? Description { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal Price { get; set; }
        public bool Active { get; set; } = true;
        // true: se ofrece en todos los servicios; false: solo en los de ExtraCategories
        public bool AllCategories { get; set; } = true;
        // Comisión de quien lo vende: Service (igual que el servicio del turno) | Own (CommissionPct) | None (todo para la empresa)
        [Required, MaxLength(20)] public string CommissionMode { get; set; } = ExtraCommission.Service;
        [Column(TypeName = "decimal(5,2)")] public decimal? CommissionPct { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public Business Business { get; set; } = null!;
        public ICollection<ExtraCategory> Categories { get; set; } = new List<ExtraCategory>();
    }

    public class ExtraCategory
    {
        public Guid ExtraId { get; set; }
        public Guid CategoryId { get; set; }

        public Extra Extra { get; set; } = null!;
        public Category Category { get; set; } = null!;
    }

    // Lo que se le sumó a un turno (copia fija del nombre, precio y comisión; se anula, no se borra)
    public class AppointmentExtra
    {
        [Key] public Guid AppointmentExtraId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required] public Guid AppointmentId { get; set; }
        public Guid? ExtraId { get; set; }
        [Required, MaxLength(80)] public string Name { get; set; } = null!;
        // Precio de lista al agregarlo y el que se cobra (si difiere, PriceNote explica por qué)
        [Column(TypeName = "decimal(10,2)")] public decimal ListPrice { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal UnitPrice { get; set; }
        [MaxLength(120)] public string? PriceNote { get; set; }
        public int Quantity { get; set; } = 1;
        [Required, MaxLength(20)] public string CommissionMode { get; set; } = ExtraCommission.Service;
        [Column(TypeName = "decimal(5,2)")] public decimal? CommissionPct { get; set; }
        public Guid? AddedByUserId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? VoidedAt { get; set; }
        public Guid? VoidedByUserId { get; set; }

        [ForeignKey("AppointmentId")] public Appointment Appointment { get; set; } = null!;
    }

    public static class ExtraCommission
    {
        public const string Service = "Service";
        public const string Own = "Own";
        public const string None = "None";
        public static readonly string[] Todos = { Service, Own, None };
    }
}
