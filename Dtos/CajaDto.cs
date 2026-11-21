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
        // Caja fuerte T1: a quién se entrega (traslado a persona que sale). El motivo (Reason) explica por qué y quién autorizó.
        public DestinatarioDto? Recipient { get; set; }
    }

    // Caja fuerte T1: a quién se entrega efectivo. Una de tres: un usuario del equipo (dueño o encargado), una persona de
    // confianza guardada o una persona nueva con nombre, teléfono y cédula (con SaveAsTrusted queda en la lista).
    public class DestinatarioDto
    {
        public Guid? UserId { get; set; }
        public Guid? RecipientId { get; set; }
        [MaxLength(120)] public string? Name { get; set; }
        [MaxLength(20)] public string? Phone { get; set; }
        [MaxLength(20)] public string? Document { get; set; }
        [MaxLength(60)] public string? Relation { get; set; }
        public bool SaveAsTrusted { get; set; }
    }

    // Persona de confianza (Caja fuerte T1). La cédula sale enmascarada (••••1234)
    public class PersonaConfianzaDto
    {
        public Guid RecipientId { get; set; }
        public string Name { get; set; } = "";
        public string? Relation { get; set; }
        public string Phone { get; set; } = "";
        public string? Document { get; set; }
        public bool Active { get; set; }
    }

    public class PersonaConfianzaGuardarDto
    {
        [Required(ErrorMessage = "Escribe el nombre."), MaxLength(120)] public string Name { get; set; } = "";
        [MaxLength(60)] public string? Relation { get; set; }
        [Required(ErrorMessage = "Escribe el teléfono."), MaxLength(20)] public string Phone { get; set; } = "";
        // Enmascarada (••••1234) = no cambia
        [Required(ErrorMessage = "Escribe la cédula."), MaxLength(20)] public string Document { get; set; } = "";
        public bool Active { get; set; } = true;
    }

    // Lo que sale de la caja al cerrar: un traslado (caja fuerte, banco o persona) o un retiro del dueño
    public class TrasladoCierreDto
    {
        [MaxLength(25)] public string Nature { get; set; } = "CashTransfer";   // CashTransfer | OwnerWithdrawal
        [MaxLength(10)] public string? Place { get; set; }
        [MaxLength(120)] public string? ReceiverName { get; set; }
        [MaxLength(80)] public string? Reference { get; set; }
        // Caja fuerte T1: entrega a una persona: a quién y por qué (quién lo autorizó), obligatorio
        public DestinatarioDto? Recipient { get; set; }
        [MaxLength(200)] public string? Note { get; set; }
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
        // Caja fuerte T1: entrega a una persona: de dónde salió (Equipo | Confianza | Otra), teléfono y cédula enmascarada
        public string? RecipientKind { get; set; }
        public string? RecipientPhone { get; set; }
        public string? RecipientDocument { get; set; }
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
        // Caja fuerte T2: quién responde por la caja fuerte (lo que se traslada allí queda a su cargo)
        public string? SafeCustodianName { get; set; }
    }

    public class PersonaCajaDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
    }

    // Caja fuerte y "pendiente de consignar" (T5): lo que entró a la caja fuerte desde las cajas, menos lo que volvió
    // a una caja, menos lo consignado en el banco.
    // Salida de la caja fuerte (Caja fuerte T3). Kind: Bank (n.º de consignación), Person (a quién y por qué) u
    // OwnerWithdrawal (qué dueño). Sin Kind es una consignación, como antes.
    public class ConsignacionDto
    {
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")] public decimal Amount { get; set; }
        [MaxLength(80)] public string? Reference { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
        [MaxLength(16)] public string? Kind { get; set; }
        public DestinatarioDto? Recipient { get; set; }
    }

    public class MovimientoCajaFuerteDto
    {
        public Guid Id { get; set; }
        public string Kind { get; set; } = "";               // Entra (desde una caja) | Sale (a una caja) | Consignacion | Entrega | Retiro
        public DateTime At { get; set; }
        public DateTime Date { get; set; }
        public decimal Amount { get; set; }                  // con signo: + entra a la caja fuerte, − sale
        public string? SessionCode { get; set; }
        public Guid? CashSessionId { get; set; }
        public string? ReceiverName { get; set; }
        public string? RecipientDocument { get; set; }       // Caja fuerte T3: cédula enmascarada de quien recibió
        public string? Reference { get; set; }
        public string? Note { get; set; }
        public string? RecordedByName { get; set; }
        public bool Voided { get; set; }
        public string? VoidReason { get; set; }
        public bool CanVoid { get; set; }
    }

    public class CajaFuerteDto
    {
        public decimal Pending { get; set; }                 // lo que hay en la caja fuerte (al día de hoy, todo el historial)
        public decimal InRange { get; set; }                 // en el rango: entró a la caja fuerte
        public decimal OutRange { get; set; }                // en el rango: volvió a una caja
        public decimal DepositedRange { get; set; }          // en el rango: consignado
        public decimal ToBankDirect { get; set; }            // en el rango: consignado directo desde una caja
        public decimal DeliveredRange { get; set; }          // Caja fuerte T3, en el rango: entregado a personas
        public decimal WithdrawnRange { get; set; }          // Caja fuerte T3, en el rango: retiros del dueño
        public bool CanOperate { get; set; }
        // Caja fuerte T3: quien mira puede sacar dinero (es la responsable o el dueño; sin responsable, quien opera la caja)
        public bool CanTakeOut { get; set; }
        public List<MovimientoCajaFuerteDto> Items { get; set; } = new();
    }

    // Caja fuerte T2: responsable actual, entrega pendiente y traza de responsables
    public class CustodiaCajaFuerteDto
    {
        public decimal InSafe { get; set; }
        public ResponsableCajaFuerteDto? Current { get; set; }
        public EntregaCustodiaDto? Pending { get; set; }
        public List<EntregaCustodiaDto> History { get; set; } = new();
        public bool CanOffer { get; set; }      // quien mira puede pasarla (la tiene, es dueño o no la tiene nadie)
        public bool CanDecide { get; set; }     // la entrega pendiente es para quien mira
        public bool CanCancel { get; set; }     // quien mira la ofreció o es dueño
        public List<PersonaCajaDto> Candidates { get; set; } = new();
    }

    public class ResponsableCajaFuerteDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public DateTime Since { get; set; }
    }

    public class EntregaCustodiaDto
    {
        public Guid Id { get; set; }
        public Guid? FromUserId { get; set; }
        public string? FromName { get; set; }
        public Guid ToUserId { get; set; }
        public string ToName { get; set; } = "";
        public decimal Expected { get; set; }
        public decimal Counted { get; set; }
        public decimal Difference { get; set; }
        public string? Note { get; set; }
        public string Status { get; set; } = "";
        public DateTime RequestedAt { get; set; }
        public string? RequestedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecisionNote { get; set; }
        public DateTime? Until { get; set; }    // aceptadas: hasta cuándo la tuvo (la siguiente aceptada); null = la tiene hoy
    }

    public class OfrecerCustodiaDto
    {
        [Required(ErrorMessage = "Elige a quién le pasas la caja fuerte.")] public Guid ToUserId { get; set; }
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "Lo contado no es válido.")] public decimal Counted { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class DecidirCustodiaDto
    {
        [MaxLength(300)] public string? Note { get; set; }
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
