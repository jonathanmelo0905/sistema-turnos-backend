using System.ComponentModel.DataAnnotations;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Dtos
{
    // Pagos de nómina y estado de cuenta por persona (docs/FINANZAS.md, F4)
    public class PagoNominaCrearDto
    {
        public bool CoverShortfall { get; set; }
        // De dónde salió la plata: Owner (la dueña; por defecto), Cash (la caja de hoy) o Accounts (las cuentas de la empresa)
        [MaxLength(10)] public string? Source { get; set; }
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Elige el medio de pago.")] public string Method { get; set; } = null!;
        // En efectivo siempre es hoy (sale de la caja abierta); con otro medio puede ser un día anterior
        public DateTime? Date { get; set; }
        [MaxLength(80)] public string? Reference { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class MarcarPagadasDto
    {
        [Required(ErrorMessage = "Elige el medio con el que se pagó.")] public string Method { get; set; } = null!;
        // Owner (la dueña; por defecto) o Accounts (las cuentas de la empresa): marcar pagadas nunca pasa por la caja
        [MaxLength(10)] public string? Source { get; set; }
        [Required(ErrorMessage = "Elige la fecha en que se pagó.")] public DateTime Date { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class PagoNominaDto
    {
        public Guid PayoutId { get; set; }
        public Guid ClosureWorkerId { get; set; }
        public string? PayslipCode { get; set; }
        public decimal Amount { get; set; }
        public string Method { get; set; } = "";
        public string? Reference { get; set; }
        public DateTime PaidOn { get; set; }
        public string? Note { get; set; }
        public bool IsRetroactive { get; set; }
        public string? CashSession { get; set; }
        public string Source { get; set; } = "";
        public string? RecordedByName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
    }

    // Cómo va el pago de una liquidación
    public class EstadoPagoDto
    {
        public Guid ClosureWorkerId { get; set; }
        public string Code { get; set; } = "";
        public decimal Total { get; set; }
        public decimal Paid { get; set; }
        public decimal Pending { get; set; }
        public string PayStatus { get; set; } = "";
        public List<PagoNominaDto> Payouts { get; set; } = new();
    }

    public class DiaCuentaDto
    {
        public DateTime Date { get; set; }
        public int Services { get; set; }
        public decimal Amount { get; set; }        // servicios + adicionales atendidos ese día
        public decimal Tips { get; set; }
        public decimal Commission { get; set; }    // solo esquemas por línea (comisión o valor por servicio)
        // Detalle del día (solo para mostrar): un renglón por turno (y sus adicionales debajo), ordenados por hora
        public List<LineaDiaCuentaDto> Lines { get; set; } = new();
    }

    public class LineaDiaCuentaDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime Time { get; set; }          // inicio del servicio
        public string ClientName { get; set; } = "";
        public string ServiceName { get; set; } = "";
        public bool IsExtra { get; set; }           // adicional vendido en el servicio
        public decimal Price { get; set; }
        public decimal Tip { get; set; }
        public decimal Commission { get; set; }
        public string RateText { get; set; } = "";
        public string Base { get; set; } = "Attended";   // Attended | Collected
        // Cómo se pagó el turno (cobros vigentes, de cualquier día); vacío en los adicionales
        public List<CobroDiaCuentaDto> Payments { get; set; } = new();
    }

    public class CobroDiaCuentaDto
    {
        public string Method { get; set; } = "";
        public decimal Amount { get; set; }
        public DateTime PaidOn { get; set; }
    }

    public class TramoCuentaDto
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public int Services { get; set; }
        public decimal Production { get; set; }
        public decimal Tips { get; set; }
        public decimal Base { get; set; }
        public decimal Variable { get; set; }
        public decimal Advances { get; set; }
        public decimal Total { get; set; }
        public string BaseText { get; set; } = "";
        public string VariableText { get; set; } = "";
    }

    public class LiquidacionCuentaDto
    {
        public Guid ClosureWorkerId { get; set; }
        public Guid ClosureId { get; set; }
        public string Code { get; set; } = "";
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public decimal Total { get; set; }
        public decimal Paid { get; set; }
        public decimal Pending { get; set; }
        public string PayStatus { get; set; } = "";
        public bool Voided { get; set; }
        public string? ReplacedBy { get; set; }
    }

    public class EstadoCuentaDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? PhotoUrl { get; set; }
        // Quién es: rol, usuario, si sigue activa, ingreso y retiro, y documento y cuenta enmascarados (T14)
        public string Role { get; set; } = "";
        public string? Username { get; set; }
        public bool Active { get; set; } = true;
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string? DocumentNumber { get; set; }
        public string? PaymentAccount { get; set; }
        public string SchemeText { get; set; } = "";
        // En "sobre tope" y "escalonado" la comisión no es por línea: el día a día muestra lo producido y el total sale del periodo
        public bool PerLine { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public TramoCuentaDto Range { get; set; } = new();
        public List<DiaCuentaDto> Days { get; set; } = new();
        // Desde el día después del último cierre hasta hoy (estimado: puede cambiar hasta que se cierre)
        public TramoCuentaDto OpenPeriod { get; set; } = new();
        public List<LiquidacionCuentaDto> Liquidations { get; set; } = new();
        public List<PagoNominaDto> Payouts { get; set; } = new();
        public List<AnticipoDto> Advances { get; set; } = new();
        public decimal PendingTotal { get; set; }
        public decimal PendingAdvances { get; set; }
    }
}
