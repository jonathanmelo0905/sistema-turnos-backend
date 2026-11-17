using System.ComponentModel.DataAnnotations;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Dtos
{
    // Crear o editar una promoción (P2). Con usos, solo cambian nombre, descripción, condiciones, fecha de fin
    // (hacia adelante), cupo (hacia arriba) y activa (decisión 4); el resto debe venir igual.
    public class PromotionSaveDto
    {
        [Required, MinLength(2), MaxLength(80)] public string Name { get; set; } = null!;
        [MaxLength(300)] public string? Description { get; set; }
        [MaxLength(500)] public string? Terms { get; set; }
        [Required] public string Kind { get; set; } = "Code";
        [MaxLength(30)] public string? Code { get; set; }
        [Required] public string DiscountType { get; set; } = "Percent";
        [PesosEnteros] public decimal Value { get; set; }
        [PesosEnteros] public decimal? MaxDiscount { get; set; }
        public DateTime StartsOn { get; set; }
        public DateTime? EndsOn { get; set; }
        public int? MaxUses { get; set; }
        public int? MaxUsesPerClient { get; set; }
        public bool NewClientsOnly { get; set; }
        [PesosEnteros] public decimal? MinPrice { get; set; }
        public bool ChannelWeb { get; set; } = true;
        public bool ChannelPanel { get; set; } = true;
        public bool AllServices { get; set; } = true;
        public List<Guid> ServiceIds { get; set; } = new();
        public List<Guid> CategoryIds { get; set; } = new();
        public List<Guid> ClientIds { get; set; } = new();
        public bool CombinesWithValley { get; set; }
        public bool BusinessAbsorbs { get; set; }
        public bool Active { get; set; } = true;
    }

    public class PromotionDto
    {
        public Guid PromotionId { get; set; }
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string? Terms { get; set; }
        public string Kind { get; set; } = null!;
        public string? Code { get; set; }
        public string DiscountType { get; set; } = null!;
        public decimal Value { get; set; }
        public decimal? MaxDiscount { get; set; }
        public DateTime StartsOn { get; set; }
        public DateTime? EndsOn { get; set; }
        public int? MaxUses { get; set; }
        public int UsesCount { get; set; }
        public int? MaxUsesPerClient { get; set; }
        public bool NewClientsOnly { get; set; }
        public decimal? MinPrice { get; set; }
        public bool ChannelWeb { get; set; }
        public bool ChannelPanel { get; set; }
        public bool AllServices { get; set; }
        public List<Guid> ServiceIds { get; set; } = new();
        public List<Guid> CategoryIds { get; set; } = new();
        public List<Guid> ClientIds { get; set; } = new();
        // Nombres de los clientes de la lista (para mostrarlos al editar)
        public Dictionary<Guid, string?> ClientNames { get; set; } = new();
        public bool CombinesWithValley { get; set; }
        public bool BusinessAbsorbs { get; set; }
        public bool Active { get; set; }
        // Scheduled | Active | Exhausted | Expired | Inactive (calculado con la fecha de hoy)
        public string State { get; set; } = null!;
        // Descuento total de los usos vigentes (pesos)
        public decimal DiscountTotal { get; set; }
        // Con algún uso (aunque se haya liberado): ya no cambia valor ni tipo y no se borra
        public bool HasRedemptions { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class PromotionRedemptionDto
    {
        public Guid RedemptionId { get; set; }
        public Guid AppointmentId { get; set; }
        public DateTime AppointmentStart { get; set; }
        public string? ServiceName { get; set; }
        public Guid ClientId { get; set; }
        public string? ClientName { get; set; }
        public decimal Amount { get; set; }
        public string Channel { get; set; } = null!;
        public string Status { get; set; } = null!;
        public string? ReleasedReason { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? ByName { get; set; }
    }

    public class PromotionRedemptionsPageDto
    {
        public int Total { get; set; }
        public List<PromotionRedemptionDto> Items { get; set; } = new();
    }

    // Revisar un código antes de reservar (web y panel). Valid = el código existe y aplica a ese servicio y
    // fecha; el límite por cliente y "solo clientes nuevos" se revisan con el cliente, si se conoce.
    public class PromotionCheckDto
    {
        [MaxLength(30)] public string? Code { get; set; }
        [Required] public Guid ServiceId { get; set; }
        public DateTime? Start { get; set; }
        public Guid? ClientId { get; set; }       // panel
        [MaxLength(150)] public string? Email { get; set; }   // web
    }

    public class PromotionCheckResultDto
    {
        public bool Valid { get; set; }
        public string? Message { get; set; }
        public Guid? PromotionId { get; set; }
        public string? Name { get; set; }
        public string? Terms { get; set; }
        public decimal ListPrice { get; set; }
        public decimal Discount { get; set; }
        public decimal FinalPrice { get; set; }
        // No combinable y Horas Valle da más: la promoción no se aplicaría a esa hora
        public bool ValleyWins { get; set; }
        // % de Horas Valle que se aplica a esa hora (null = ninguno)
        public int? ValleyPct { get; set; }
    }

    // Promoción automática visible en la página pública
    public class PublicPromotionDto
    {
        public Guid PromotionId { get; set; }
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string? Terms { get; set; }
        public string DiscountType { get; set; } = null!;
        public decimal Value { get; set; }
        public decimal? MaxDiscount { get; set; }
        public DateTime StartsOn { get; set; }
        public DateTime? EndsOn { get; set; }
        public decimal? MinPrice { get; set; }
        public bool NewClientsOnly { get; set; }
        public bool AllServices { get; set; }
        public List<Guid> ServiceIds { get; set; } = new();
    }

    public class AppointmentPromotionDto
    {
        [Required, MaxLength(30)] public string Code { get; set; } = null!;
    }
}
