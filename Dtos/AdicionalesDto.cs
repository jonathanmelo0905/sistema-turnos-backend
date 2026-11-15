using System.ComponentModel.DataAnnotations;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Dtos
{
    // ── Catálogo de adicionales

    public class ExtraDto
    {
        public Guid ExtraId { get; set; }
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public decimal Price { get; set; }
        public bool Active { get; set; }
        public bool AllCategories { get; set; }
        public List<Guid> CategoryIds { get; set; } = new();
        public List<string> CategoryNames { get; set; } = new();
        public string CommissionMode { get; set; } = "";
        public decimal? CommissionPct { get; set; }
        // Veces que se ha vendido (líneas vigentes): ayuda a ordenar y a decidir si vale la pena
        public int TimesSold { get; set; }
    }

    public class ExtraGuardarDto
    {
        [Required(ErrorMessage = "Escribe el nombre del adicional."), StringLength(80, MinimumLength = 2, ErrorMessage = "El nombre debe tener entre 2 y 80 caracteres.")]
        public string Name { get; set; } = "";

        [StringLength(200, ErrorMessage = "La descripción admite hasta 200 caracteres.")]
        public string? Description { get; set; }

        [Range(1, 100_000_000, ErrorMessage = "El precio debe ser mayor a cero.")]
        [PesosEnteros] public decimal Price { get; set; }

        public bool Active { get; set; } = true;
        public bool AllCategories { get; set; } = true;
        public List<Guid> CategoryIds { get; set; } = new();
        public string CommissionMode { get; set; } = "Service";
        public decimal? CommissionPct { get; set; }
    }

    // ── Adicionales de un turno

    public class LineaAdicionalDto
    {
        public Guid AppointmentExtraId { get; set; }
        public Guid? ExtraId { get; set; }
        public string Name { get; set; } = "";
        public decimal ListPrice { get; set; }
        public decimal UnitPrice { get; set; }
        public string? PriceNote { get; set; }
        public int Quantity { get; set; }
        public decimal Total { get; set; }
        public string? AddedByName { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class OpcionAdicionalDto
    {
        public Guid ExtraId { get; set; }
        public string Name { get; set; } = "";
        public string? Description { get; set; }
        public decimal Price { get; set; }
        // true si se ofrece justo en la categoría del servicio del turno (sale primero)
        public bool Suggested { get; set; }
    }

    public class AdicionalesTurnoDto
    {
        public decimal ServicePrice { get; set; }
        // T13: el turno no tiene precio congelado (cuenta como 0; no se cobra ni se agregan adicionales)
        public bool PriceUnavailable { get; set; }
        public decimal ExtrasTotal { get; set; }
        public decimal Total { get; set; }
        public decimal Paid { get; set; }
        // Se pueden agregar, quitar o ajustar (turno en atención o finalizado, permiso y periodo abierto)
        public bool CanEdit { get; set; }
        public string? Reason { get; set; }
        public List<LineaAdicionalDto> Lines { get; set; } = new();
        public List<OpcionAdicionalDto> Options { get; set; } = new();
    }

    public class AdicionalAgregarDto
    {
        public Guid ExtraId { get; set; }
        public int Quantity { get; set; } = 1;
        [PesosEnteros] public decimal? UnitPrice { get; set; }
        public string? PriceNote { get; set; }
    }

    public class AdicionalAjustarDto
    {
        public int Quantity { get; set; } = 1;
        [PesosEnteros] public decimal UnitPrice { get; set; }
        public string? PriceNote { get; set; }
    }
}
