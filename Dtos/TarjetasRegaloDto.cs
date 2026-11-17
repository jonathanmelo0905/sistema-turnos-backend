using System.ComponentModel.DataAnnotations;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Dtos
{
    // Tarjetas de regalo (P5, docs/PROMOCIONES.md §B)
    public class TarjetaRegaloDto
    {
        public Guid GiftCardId { get; set; }
        public string Code { get; set; } = "";
        public string Kind { get; set; } = "";
        public Guid? ServiceId { get; set; }
        public string? ServiceName { get; set; }
        public decimal FaceValue { get; set; }
        public decimal Balance { get; set; }
        public string Status { get; set; } = "";
        public string Origin { get; set; } = "";
        public Guid? BatchId { get; set; }
        public string? BatchName { get; set; }
        public Guid? BuyerClientId { get; set; }
        public string? BuyerName { get; set; }
        public string? BuyerContact { get; set; }
        public string? RecipientName { get; set; }
        public string? Message { get; set; }
        public Guid? HolderClientId { get; set; }
        public string? HolderName { get; set; }
        public DateTime? SoldOn { get; set; }
        public DateTime? ExpiresOn { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? CreatedByName { get; set; }
        public string? Design { get; set; }
        public string? AccentColor { get; set; }
        // Usable hoy (estado y fecha)
        public bool Usable { get; set; }
        public List<MovimientoRegaloDto>? Movements { get; set; }
    }

    public class MovimientoRegaloDto
    {
        public Guid MovementId { get; set; }
        public string Kind { get; set; } = "";
        public decimal Amount { get; set; }
        public decimal BalanceAfter { get; set; }
        public decimal Money { get; set; }
        public string? Method { get; set; }
        public string? Reference { get; set; }
        public string? Reason { get; set; }
        public string? Decision { get; set; }
        public Guid? AppointmentId { get; set; }
        public Guid? PaymentId { get; set; }
        public string? CashSession { get; set; }
        public DateTime OccurredOn { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? ByName { get; set; }
        // Uso ya anulado (tiene su RedeemReversal)
        public bool Reversed { get; set; }
    }

    public class IndicadoresRegaloDto
    {
        public int Available { get; set; }
        public int Active { get; set; }
        public int Used { get; set; }
        public int ExpiredPending { get; set; }
        // Saldo de clientes por redimir (solo vendidas: el pasivo)
        public decimal CustomerBalance { get; set; }
        // Saldo de tarjetas promocionales por usar (no es pasivo: al usarse es descuento)
        public decimal PromotionalBalance { get; set; }
        public int ValidityMonths { get; set; }
    }

    public class TarjetasPaginaDto
    {
        public List<TarjetaRegaloDto> Items { get; set; } = new();
        public int Total { get; set; }
        public int Page { get; set; }
        public int Size { get; set; }
        public IndicadoresRegaloDto Indicators { get; set; } = new();
    }

    public class LoteRegaloDto
    {
        public Guid BatchId { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public int Quantity { get; set; }
        public string Kind { get; set; } = "";
        public string? ServiceName { get; set; }
        public decimal FaceValue { get; set; }
        public string Origin { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public string? CreatedByName { get; set; }
        public int Available { get; set; }
        public int Sold { get; set; }
    }

    public class TarjetaCrearDto
    {
        [Range(1, 200, ErrorMessage = "Se crean de 1 a 200 tarjetas a la vez.")] public int Quantity { get; set; } = 1;
        [Required] public string Kind { get; set; } = "Value";
        public Guid? ServiceId { get; set; }
        [PesosEnteros, Range(0, 100_000_000, ErrorMessage = "El valor no es válido.")] public decimal? FaceValue { get; set; }
        public string Origin { get; set; } = "Sold";
        [MaxLength(80)] public string? BatchName { get; set; }
        [MaxLength(20)] public string? Design { get; set; }
        [MaxLength(9)] public string? AccentColor { get; set; }
    }

    public class TarjetaVenderDto
    {
        [Required(ErrorMessage = "Elige el medio de pago.")] public string Method { get; set; } = null!;
        [MaxLength(80)] public string? Reference { get; set; }
        public Guid? BuyerClientId { get; set; }
        [MaxLength(120)] public string? BuyerName { get; set; }
        [MaxLength(120)] public string? BuyerContact { get; set; }
        [MaxLength(120)] public string? RecipientName { get; set; }
        [MaxLength(300)] public string? Message { get; set; }
        // Nominativa: solo la usa este cliente (vacío = al portador)
        public Guid? HolderClientId { get; set; }
        // Vigencia en meses (si no viene, la del negocio; nunca menos)
        [Range(1, 120)] public int? Months { get; set; }
    }

    public class TarjetaEntregarDto
    {
        [MaxLength(120)] public string? RecipientName { get; set; }
        [MaxLength(300)] public string? Message { get; set; }
        public Guid? HolderClientId { get; set; }
        [Range(1, 120)] public int? Months { get; set; }
        [Required(ErrorMessage = "Escribe el motivo (sorteo, cortesía…)."), StringLength(300, MinimumLength = 5, ErrorMessage = "Explica el motivo (5 a 300 caracteres).")]
        public string Reason { get; set; } = null!;
    }

    public class TarjetaDevolverDto
    {
        [Required(ErrorMessage = "Elige el medio de pago.")] public string Method { get; set; } = null!;
        [MaxLength(80)] public string? Reference { get; set; }
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(300, MinimumLength = 5, ErrorMessage = "Explica el motivo (5 a 300 caracteres).")]
        public string Reason { get; set; } = null!;
        // Si en la caja no alcanza el efectivo, registrar antes el aporte del dueño por lo que falta (§6.2)
        public bool CoverShortage { get; set; }
    }

    public class TarjetaMotivoDto
    {
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(300, MinimumLength = 5, ErrorMessage = "Explica el motivo (5 a 300 caracteres).")]
        public string Reason { get; set; } = null!;
    }

    public class TarjetaDecidirDto
    {
        // Breakage (ingreso por saldo vencido) | Reactivate
        [Required] public string Decision { get; set; } = null!;
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(300, MinimumLength = 5, ErrorMessage = "Explica el motivo (5 a 300 caracteres).")]
        public string Reason { get; set; } = null!;
        // Reactivar: meses de vigencia nueva desde hoy (si no viene, los del negocio)
        [Range(1, 120)] public int? Months { get; set; }
    }

    // P6: plantilla del certificado (Moderna, Clasica, Minimal) y color de acento #RRGGBB (vacío = el de la marca)
    public class TarjetaDisenoDto
    {
        [MaxLength(20)] public string? Design { get; set; }
        [RegularExpression("^(|#[0-9A-Fa-f]{6})$", ErrorMessage = "El color debe ser #RRGGBB.")] public string? AccentColor { get; set; }
    }

    // P6: página pública del regalo ({slug}/regalo/{code}). Sin datos del comprador ni del titular (solo si es nominativa)
    public class RegaloPublicoDto
    {
        public string BusinessName { get; set; } = "";
        public string Slug { get; set; } = "";
        public string? LogoUrl { get; set; }
        // Colores de la página: principal, secundario (inicio del degradado), acento y el texto que se lee sobre el principal
        public string Accent { get; set; } = "";
        public string Secondary { get; set; } = "";
        public string Highlight { get; set; } = "";
        public string OnAccent { get; set; } = "#FFFFFF";
        public bool CanBook { get; set; }
        public string Code { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Origin { get; set; } = "";
        public string? ServiceName { get; set; }
        public Guid? ServiceId { get; set; }
        public decimal FaceValue { get; set; }
        public decimal Balance { get; set; }
        public string Status { get; set; } = "";
        public bool Usable { get; set; }
        public string StatusMessage { get; set; } = "";
        public DateTime? ExpiresOn { get; set; }
        public string? RecipientName { get; set; }
        public string? Message { get; set; }
        public bool Nominative { get; set; }
        public string Design { get; set; } = "Moderna";
        // El certificado en PDF se puede descargar (vendida o entregada, no anulada)
        public bool HasCertificate { get; set; }
    }

    public class TarjetaAjustesDto
    {
        [Range(12, 120, ErrorMessage = "La vigencia mínima es de 12 meses (SIC).")] public int ValidityMonths { get; set; } = 12;
    }

    public class TarjetaRevisarDto
    {
        [Required, MaxLength(20)] public string Code { get; set; } = null!;
        // Turno que se va a cobrar: revisa titular, servicio y propone el monto
        public Guid? AppointmentId { get; set; }
    }

    public class TarjetaRevisarResultDto
    {
        public bool Valid { get; set; }
        public string Message { get; set; } = "";
        public Guid? GiftCardId { get; set; }
        public string? Code { get; set; }
        public string? Kind { get; set; }
        public string? Origin { get; set; }
        public string? Status { get; set; }
        public string? ServiceName { get; set; }
        public decimal Balance { get; set; }
        public decimal FaceValue { get; set; }
        public DateTime? ExpiresOn { get; set; }
        public string? HolderName { get; set; }
        // El menor entre el saldo y lo que falta por cobrar del turno
        public decimal Suggested { get; set; }
        // Tarjeta de servicio cuyo valor congelado es menor que el precio actual del turno
        public decimal Difference { get; set; }
    }
}
