using System.ComponentModel.DataAnnotations;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Dtos
{
    // Sesiones de caja (docs/FINANZAS.md, F3)
    public class AbrirCajaDto
    {
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "La base no es válida.")] public decimal OpeningBase { get; set; }
        public Guid? ResponsibleUserId { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class RelevoCajaDto
    {
        [Required(ErrorMessage = "Elige quién recibe la caja.")] public Guid ToUserId { get; set; }
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "Lo contado no es válido.")] public decimal Counted { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class MovimientoCajaDto
    {
        [Required] public string Type { get; set; } = "In";                 // In | Out
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Escribe el motivo."), MinLength(3, ErrorMessage = "Escribe el motivo."), MaxLength(200)] public string Reason { get; set; } = "";
        // Naturaleza (CashNatures; sin ella, "Other") y, en un traslado, el lugar (CashPlaces), quién recibe y la referencia
        [MaxLength(25)] public string? Nature { get; set; }
        [MaxLength(10)] public string? Place { get; set; }
        [MaxLength(120)] public string? ReceiverName { get; set; }
        [MaxLength(80)] public string? Reference { get; set; }
    }

    // Lo que sale de la caja al cerrar: un traslado (caja fuerte, banco o persona) o un retiro del dueño
    public class TrasladoCierreDto
    {
        [MaxLength(25)] public string Nature { get; set; } = "CashTransfer";   // CashTransfer | OwnerWithdrawal
        [MaxLength(10)] public string? Place { get; set; }
        [MaxLength(120)] public string? ReceiverName { get; set; }
        [MaxLength(80)] public string? Reference { get; set; }
    }

    public class ReportadoMedioDto
    {
        public string Method { get; set; } = "";
        [PesosEnteros] [Range(0, 1_000_000_000)] public decimal Amount { get; set; }
    }

    public class CerrarCajaDto
    {
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "Lo contado no es válido.")] public decimal Counted { get; set; }
        // Lo que queda en la caja para la próxima (la base). Sin dato, queda todo lo contado. El resto sale con Transfer.
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "Lo que queda no es válido.")] public decimal? RetainedForNext { get; set; }
        public TrasladoCierreDto? Transfer { get; set; }
        // Lo que reporta el datáfono o el banco por cada medio (opcional)
        public List<ReportadoMedioDto> Reported { get; set; } = new();
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class MedioCajaDto
    {
        public string Method { get; set; } = "";
        public int Count { get; set; }
        public decimal Amount { get; set; }
        public decimal Tips { get; set; }
        // Tarjetas de regalo vendidas con este medio, menos sus devoluciones y ventas anuladas (no son cobros de servicios)
        public int GiftCount { get; set; }
        public decimal GiftCards { get; set; }
        public decimal? Reported { get; set; }
        public decimal? Difference { get; set; }
    }

    public class MovimientoSesionDto
    {
        public Guid Id { get; set; }
        public string Kind { get; set; } = "";              // Cobro | Gasto | Anticipo | Pago | Ingreso | Retiro
        public DateTime At { get; set; }
        public string Title { get; set; } = "";
        public string? Detail { get; set; }
        public string Method { get; set; } = "";
        public decimal Amount { get; set; }                  // con signo: + entra, − sale (en efectivo); otros medios, positivo
        public decimal Tip { get; set; }
        public bool Voided { get; set; }
        public string? VoidReason { get; set; }
        public string? RecordedByName { get; set; }
        public bool CanVoid { get; set; }                    // solo movimientos manuales con la caja abierta
        // Movimientos manuales: naturaleza, lugar (destino u origen), quién recibe, referencia y si es el traslado del cierre
        public string? Nature { get; set; }
        public string? Place { get; set; }
        public string? ReceiverName { get; set; }
        public string? Reference { get; set; }
        public bool AtClose { get; set; }
        // Cobros (T6): la propina se entregó en el momento (no está en la caja) y alerta de pago parcial con propina entregada
        public bool TipDelivered { get; set; }
        public bool TipAlert { get; set; }
    }

    public class RelevoDto
    {
        public Guid HandoverId { get; set; }
        public DateTime At { get; set; }
        public string? FromName { get; set; }
        public string? ToName { get; set; }
        public decimal Expected { get; set; }
        public decimal Counted { get; set; }
        public decimal Difference { get; set; }
        public string? Note { get; set; }
    }

    public class SesionCajaDto
    {
        public Guid CashSessionId { get; set; }
        public string Code { get; set; } = "";
        public DateTime BusinessDate { get; set; }
        public string Status { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public string? OpenedByName { get; set; }
        public decimal OpeningBase { get; set; }
        public decimal? OpeningSuggested { get; set; }
        public string? OpeningNote { get; set; }
        public Guid ResponsibleUserId { get; set; }
        public string? ResponsibleName { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string? ClosedByName { get; set; }
        public string? CloseNote { get; set; }

        public decimal CashIn { get; set; }                  // cobros en efectivo (con la propina que queda en custodia) + ingresos manuales
        public decimal CashOut { get; set; }                 // gastos, anticipos y pagos de nómina en efectivo + retiros
        public decimal Expected { get; set; }
        public decimal? Counted { get; set; }
        public decimal? Difference { get; set; }
        // Apertura: base − lo que quedó en la caja anterior (con nota si no es 0). Cierre: lo que quedó y lo trasladado.
        public decimal? OpeningDifference { get; set; }
        public decimal? RetainedForNext { get; set; }
        public decimal? TransferredAtClose { get; set; }
        public MovimientoSesionDto? CloseTransfer { get; set; }
        // T9 (AZ-024): una caja cerrada se muestra desde la foto de su cierre (FromSnapshot). Lo que se enlazó después
        // (regularizaciones contadas en este arqueo, o un movimiento que cambió después del cierre) se ve aparte en Later.
        public bool FromSnapshot { get; set; }
        public List<MovimientoSesionDto> Later { get; set; } = new();
        public decimal TotalCollected { get; set; }          // cobros de todos los medios, sin propinas
        public decimal TotalTips { get; set; }
        public decimal TotalGiftCards { get; set; }          // tarjetas de regalo vendidas (todos los medios) − devoluciones y ventas anuladas
        public List<MedioCajaDto> ByMethod { get; set; } = new();
        public List<MovimientoSesionDto> Movements { get; set; } = new();
        public List<RelevoDto> Handovers { get; set; } = new();
    }

    public class SesionCajaResumenDto
    {
        public Guid CashSessionId { get; set; }
        public string Code { get; set; } = "";
        public DateTime BusinessDate { get; set; }
        public string Status { get; set; } = "";
        public DateTime OpenedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public string? ResponsibleName { get; set; }
        public decimal OpeningBase { get; set; }
        public decimal? Expected { get; set; }
        public decimal? Counted { get; set; }
        public decimal? Difference { get; set; }
        public decimal? OpeningDifference { get; set; }
        public decimal? RetainedForNext { get; set; }
        public decimal? TransferredAtClose { get; set; }
        public string? CloseDestination { get; set; }          // "Caja fuerte", "Banco", "Persona" o "Retiro del dueño"
        public int Handovers { get; set; }
    }

    public class EstadoCajaDto
    {
        public SesionCajaDto? Current { get; set; }
        public bool CanOperate { get; set; }
        public bool RequireOpenCash { get; set; }
        // Desde la primera sesión, el cuadre diario anterior queda de solo lectura
        public bool UsesSessions { get; set; }
        public decimal SuggestedBase { get; set; }
        public bool HasSuggestion { get; set; }
        // Base objetivo del negocio (null = lo que quedó)
        public decimal? TargetBase { get; set; }
        // T8: modo contingencia (vigente o el último), si quien mira puede encenderlo (solo el dueño) y los cobros sin caja por regularizar
        public ContingenciaDto? Contingency { get; set; }
        public bool CanManageContingency { get; set; }
        public int WithoutCashCount { get; set; }
        public decimal WithoutCashAmount { get; set; }
        public List<SesionCajaResumenDto> Recent { get; set; } = new();
        // Equipo activo, para elegir responsable o a quién se entrega en un relevo
        public List<PersonaCajaDto> Team { get; set; } = new();
    }

    public class PersonaCajaDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
    }

    // Caja fuerte y "pendiente de consignar" (T5): lo que entró a la caja fuerte desde las cajas, menos lo que volvió
    // a una caja, menos lo consignado en el banco.
    public class ConsignacionDto
    {
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Escribe el número de la consignación."), MinLength(3, ErrorMessage = "Escribe el número de la consignación."), MaxLength(80)]
        public string Reference { get; set; } = "";
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class MovimientoCajaFuerteDto
    {
        public Guid Id { get; set; }
        public string Kind { get; set; } = "";               // Entra (desde una caja) | Sale (a una caja) | Consignacion
        public DateTime At { get; set; }
        public DateTime Date { get; set; }
        public decimal Amount { get; set; }                  // con signo: + entra a la caja fuerte, − sale
        public string? SessionCode { get; set; }
        public Guid? CashSessionId { get; set; }
        public string? ReceiverName { get; set; }
        public string? Reference { get; set; }
        public string? Note { get; set; }
        public string? RecordedByName { get; set; }
        public bool Voided { get; set; }
        public string? VoidReason { get; set; }
        public bool CanVoid { get; set; }
    }

    public class CajaFuerteDto
    {
        public decimal Pending { get; set; }                 // pendiente de consignar (al día de hoy, todo el historial)
        public decimal InRange { get; set; }                 // en el rango: entró a la caja fuerte
        public decimal OutRange { get; set; }                // en el rango: volvió a una caja
        public decimal DepositedRange { get; set; }          // en el rango: consignado
        public decimal ToBankDirect { get; set; }            // en el rango: consignado directo desde una caja
        public bool CanOperate { get; set; }
        public List<MovimientoCajaFuerteDto> Items { get; set; } = new();
    }

    // T8: modo contingencia de caja
    public class ContingenciaDto
    {
        public bool Active { get; set; }
        public DateTime From { get; set; }
        public DateTime Until { get; set; }
        public DateTime? EndedAt { get; set; }
        public string? ByName { get; set; }
        public string? Reason { get; set; }
        public int Payments { get; set; }          // cobros sin caja hechos mientras estuvo encendido
        public decimal Amount { get; set; }
    }

    public class EncenderContingenciaDto
    {
        [Required(ErrorMessage = "Escribe el motivo."), MinLength(5, ErrorMessage = "Escribe el motivo."), MaxLength(300)] public string Reason { get; set; } = "";
    }
}
