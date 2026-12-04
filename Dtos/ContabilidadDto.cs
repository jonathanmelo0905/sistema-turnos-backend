using System.ComponentModel.DataAnnotations;
using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Dtos
{
    // ─────────────────────────────────────────────── Contabilidad (docs/CONTABILIDAD.md)

    public class AnularDto
    {
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(300, MinimumLength = 5, ErrorMessage = "El motivo debe tener entre 5 y 300 caracteres.")]
        public string Reason { get; set; } = null!;
    }

    public class AjustesContablesDto
    {
        [MaxLength(40, ErrorMessage = "El NIT admite hasta 40 caracteres.")]
        public string? TaxId { get; set; }
        public bool TipsPaidInClosure { get; set; } = true;
        public bool RequireOpenCash { get; set; }
        // Base objetivo de la caja (T5): lo que se deja para la próxima. Null = lo que quedó.
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "La base objetivo no es válida.")] public decimal? CashTargetBase { get; set; }
        // T12: tope de descuentos por liquidación (null = sin tope)
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "El tope de descuentos no es válido.")] public decimal? DeductionCap { get; set; }
        // T11: base de la comisión del negocio (Attended | Collected) y desde cuándo rige (solo lectura; el cambio aplica desde
        // el inicio del periodo sin cerrar)
        [MaxLength(12)] public string? CommissionBase { get; set; }
        public DateTime? CommissionBaseFrom { get; set; }
        // Tope de propina entregada en un pago parcial (T6). Null = toda propina entregada en un pago parcial pide aprobación.
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "El tope de propina no es válido.")] public decimal? TipDeliveredCap { get; set; }
    }

    public class EmpresaDocDto
    {
        public string Name { get; set; } = "";
        public string? LogoUrl { get; set; }
        public string? TaxId { get; set; }
        public string? Address { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
    }

    // ── Cobros del turno

    public class CobroItemDto
    {
        [Range(0, 100_000_000, ErrorMessage = "El monto no es válido.")]
        [PesosEnteros] public decimal Amount { get; set; }
        [Range(0, 100_000_000, ErrorMessage = "La propina no es válida.")]
        [PesosEnteros] public decimal Tip { get; set; }
        [Required(ErrorMessage = "Elige el medio de pago.")]
        public string Method { get; set; } = null!;
        [MaxLength(80)] public string? Reference { get; set; }
        // T6: la propina se entregó a la persona en el momento (solo efectivo). Sin dato: lo que diga el negocio (TipsPaidInClosure).
        public bool? TipDelivered { get; set; }
        // P5: con Method = "Saldo", el código de la tarjeta de regalo que se usa
        [MaxLength(20)] public string? GiftCode { get; set; }
    }

    public class CobroCrearDto
    {
        [Required, MinLength(1, ErrorMessage = "Agrega al menos un medio de pago."), MaxLength(4, ErrorMessage = "Máximo 4 medios de pago por cobro.")]
        public List<CobroItemDto> Items { get; set; } = new();
        // T6: aprobación (con motivo) de una propina entregada en un pago parcial por encima del tope
        [MaxLength(300)] public string? TipApprovalNote { get; set; }
        // T7: regularización: el pago ocurrió otro día (fecha real), con motivo; si su efectivo ya se contó en una caja
        // cerrada, esa caja (no suma a la de hoy). Solo quien gestiona la contabilidad.
        public DateTime? OccurredOn { get; set; }
        [MaxLength(300)] public string? RegularizationNote { get; set; }
        public Guid? CountedInSessionId { get; set; }
    }

    // T7: decisión sobre un servicio finalizado sin cobro (al cerrar la caja o cuando sea)
    // §5.4: valor final de un servicio a cotizar (nunca menor al precio base ni a lo ya cobrado)
    public class CotizacionDto
    {
        [PesosEnteros] [Range(1, 100_000_000, ErrorMessage = "Escribe un valor válido.")] public decimal Amount { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    // REGLAS §5.5: cobro menor al valor del servicio (descuento manual con motivo)
    public class DescuentoManualDto
    {
        [PesosEnteros] [Range(1, 100_000_000, ErrorMessage = "Escribe un valor válido.")] public decimal Amount { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class DescuentoManualVistaDto
    {
        public decimal Amount { get; set; }
        public string? Note { get; set; }
        public string? ByName { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public class QuitarDescuentoDto
    {
        [MaxLength(120)] public string? Note { get; set; }
    }

    public class EstadoCobroDto
    {
        [MaxLength(12)] public string? Status { get; set; }                  // Pending | Courtesy | Unpaid | null (quitar)
        [MaxLength(300)] public string? Note { get; set; }
    }

    // Servicio finalizado con saldo (para el cierre de la caja, el resumen y la ficha del cliente)
    public class ServicioSinCobroDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime Start { get; set; }
        public string? ClientName { get; set; }
        public Guid? ClientId { get; set; }
        public string? ServiceName { get; set; }
        public string? WorkerName { get; set; }
        public decimal Total { get; set; }
        public decimal Paid { get; set; }
        public decimal Pending { get; set; }
        public string? ChargeStatus { get; set; }
        public string? ChargeNote { get; set; }
        public string? ChargeDecidedByName { get; set; }
    }

    public class CobroDto
    {
        public Guid PaymentId { get; set; }
        public Guid AppointmentId { get; set; }
        public decimal Amount { get; set; }
        public decimal Tip { get; set; }
        public string Method { get; set; } = "";
        public string? Reference { get; set; }
        public DateTime PaidOn { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? RecordedByName { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
        // T6: Held (en custodia) | Delivered (entregada en el momento) | null; alerta de pago parcial con propina entregada
        public string? TipStatus { get; set; }
        public bool TipAlert { get; set; }
        public string? TipApprovedByName { get; set; }
        public string? TipApprovalNote { get; set; }
        // T7: regularización (pago de otro día registrado hoy) y caja cerrada donde ya se contó su efectivo
        public bool IsRegularization { get; set; }
        public string? RegularizationNote { get; set; }
        public string? RegularizationApprovedByName { get; set; }
        public string? CountedInSession { get; set; }
        // T8: cobrado sin caja (contingencia) y si ya pasó a una caja
        public bool WithoutCash { get; set; }
        public string? AssignedSession { get; set; }
        public string? AssignNote { get; set; }
        // T10: ya no se anula (caja o periodo cerrado): se corrige con un ajuste; suma de los ajustes vigentes
        public bool Locked { get; set; }
        public decimal Adjusted { get; set; }
        // Datos del turno (para la caja)
        public string? ClientName { get; set; }
        public string? ServiceName { get; set; }
        public string? WorkerName { get; set; }
    }

    public class CobrosTurnoDto
    {
        // T7: decisión sobre el saldo (Pending | Courtesy | Unpaid) y si quien mira puede decidirla o regularizar
        public string? ChargeStatus { get; set; }
        public string? ChargeNote { get; set; }
        public bool CanDecide { get; set; }
        public bool CanRegularize { get; set; }
        // El servicio está en un periodo cerrado: se cobra hoy (cobro de periodos anteriores) sin propina en custodia
        public bool FromClosedPeriod { get; set; }
        // T6: valores del negocio para la propina (por defecto en custodia, tope en pago parcial) y si quien cobra puede aprobar
        public bool TipsHeldByDefault { get; set; }
        public decimal? TipDeliveredCap { get; set; }
        public bool CanApproveTips { get; set; }
        // Total a cobrar: precio del servicio + adicionales
        public decimal Price { get; set; }
        public decimal ServicePrice { get; set; }
        // §5.4: servicio a cotizar: precio base (mínimo), si ya se fijó el valor y si quien mira puede fijarlo
        public bool IsQuoted { get; set; }
        public decimal? QuoteBasePrice { get; set; }
        public DateTime? QuotedAt { get; set; }
        public bool CanQuote { get; set; }
        // §5.5: descuento manual vigente (cobro menor al valor) y si quien mira puede aplicarlo o quitarlo
        public DescuentoManualVistaDto? ManualDiscount { get; set; }
        public bool CanDiscount { get; set; }
        // T13: el turno no tiene precio congelado (cuenta como 0; no se cobra)
        public bool PriceUnavailable { get; set; }
        public decimal ExtrasTotal { get; set; }
        public decimal Paid { get; set; }
        public decimal Tips { get; set; }
        public decimal Pending { get; set; }
        public string? ClosedIn { get; set; }
        public bool CanCharge { get; set; }
        public bool CanVoid { get; set; }
        // F3: la empresa exige caja abierta para cobrar y si hay una abierta ahora (código y responsable)
        public bool RequireOpenCash { get; set; }
        public string? CashSession { get; set; }
        public string? CashResponsible { get; set; }
        public List<CobroDto> Payments { get; set; } = new();
    }

    // ── Gastos

    public class CategoriaGastoDto
    {
        public Guid CategoryId { get; set; }
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "";
        public bool Active { get; set; }
    }

    public class CategoriaGastoGuardarDto
    {
        [Required(ErrorMessage = "Escribe el nombre."), StringLength(60, MinimumLength = 2, ErrorMessage = "El nombre debe tener entre 2 y 60 caracteres.")]
        public string Name { get; set; } = null!;
        [MaxLength(40)] public string? Icon { get; set; }
        public bool Active { get; set; } = true;
    }

    public class GastoGuardarDto
    {
        // Si el efectivo deja la caja en negativo: registrar antes un aporte del dueño por lo que falta
        public bool CoverShortfall { get; set; }
        [Required(ErrorMessage = "Elige la fecha.")] public DateTime Date { get; set; }
        [Required(ErrorMessage = "Elige la categoría.")] public Guid CategoryId { get; set; }
        [Required(ErrorMessage = "Escribe el concepto."), StringLength(150, MinimumLength = 2, ErrorMessage = "El concepto debe tener entre 2 y 150 caracteres.")]
        public string Concept { get; set; } = null!;
        [MaxLength(120)] public string? Supplier { get; set; }
        [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")]
        [PesosEnteros] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Elige el medio de pago.")] public string Method { get; set; } = null!;
        [MaxLength(80)] public string? Reference { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class GastoDto
    {
        public Guid ExpenseId { get; set; }
        public DateTime Date { get; set; }
        public Guid CategoryId { get; set; }
        public string CategoryName { get; set; } = "";
        public string CategoryIcon { get; set; } = "";
        public string Concept { get; set; } = "";
        public string? Supplier { get; set; }
        public decimal Amount { get; set; }
        public string Method { get; set; } = "";
        public string? Reference { get; set; }
        public string? Note { get; set; }
        public string? RecordedByName { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public Guid? RecordedByUserId { get; set; }
        // Lo registró quien pregunta (quien solo registra gastos edita o anula solo los suyos de hoy)
        public bool Mine { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
        public string? ClosedIn { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public int? ClosedNumber { get; set; }
        // T10: su caja está cerrada (o su periodo): ya no se edita ni se anula, se corrige con un ajuste
        public bool Locked { get; set; }
        public decimal Adjusted { get; set; }
    }

    // ── Caja

    public class CajaMetodoDto
    {
        public string Method { get; set; } = "";
        public int Count { get; set; }
        public decimal Amount { get; set; }
        public decimal Tips { get; set; }
    }

    public class CajaDiaDto
    {
        public DateTime Date { get; set; }
        public bool Closed { get; set; }
        public string? ClosedIn { get; set; }
        public decimal OpeningBase { get; set; }
        public bool OpeningSuggested { get; set; }
        public decimal CashIn { get; set; }
        public decimal CashOut { get; set; }
        public decimal Expected { get; set; }
        public decimal? Counted { get; set; }
        public decimal? Difference { get; set; }
        public string? Note { get; set; }
        public string? ClosedByName { get; set; }
        public DateTime? ClosedAt { get; set; }
        public decimal TotalCollected { get; set; }
        public decimal TotalTips { get; set; }
        public int UnpaidCompleted { get; set; }
        public List<CajaMetodoDto> ByMethod { get; set; } = new();
        public List<CobroDto> Payments { get; set; } = new();
        public List<GastoDto> CashExpenses { get; set; } = new();
        public List<AnticipoDto> CashAdvances { get; set; } = new();
        // Reporte del día (la caja se abre y se cierra por sesiones): las cajas de ese día y lo cobrado fuera de caja
        public List<SesionCajaResumenDto> Sessions { get; set; } = new();
        public int OutsideCount { get; set; }
        public decimal OutsideAmount { get; set; }
    }

    public class CajaCerrarDto
    {
        [PesosEnteros] [Range(0, 1_000_000_000)] public decimal OpeningBase { get; set; }
        [PesosEnteros] [Range(0, 1_000_000_000)] public decimal Counted { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class CajaResumenDto
    {
        public DateTime Date { get; set; }
        public decimal Expected { get; set; }
        public decimal Counted { get; set; }
        public decimal Difference { get; set; }
        public string? ClosedByName { get; set; }
    }

    // ── Pago al equipo

    public class TramoDto
    {
        [PesosEnteros] public decimal? UpTo { get; set; }
        public decimal Pct { get; set; }
    }

    public class TarifaServicioDto
    {
        public Guid ServiceId { get; set; }
        public string? ServiceName { get; set; }
        public decimal? Pct { get; set; }
        [PesosEnteros] public decimal? Fixed { get; set; }
    }

    public class EsquemaPagoDto
    {
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "La base no es válida.")] public decimal BaseMonthly { get; set; }
        public string Scheme { get; set; } = "None";
        [Range(0, 100, ErrorMessage = "La comisión va de 0 a 100 %.")] public decimal CommissionPct { get; set; }
        [PesosEnteros] [Range(0, 100_000_000)] public decimal FixedPerService { get; set; }
        [PesosEnteros] [Range(0, 10_000_000_000)] public decimal Threshold { get; set; }
        [Range(0, 100, ErrorMessage = "El porcentaje va de 0 a 100 %.")] public decimal OverThresholdPct { get; set; }
        public List<TramoDto> Tiers { get; set; } = new();
        public List<TarifaServicioDto> ServiceRates { get; set; } = new();
        [MaxLength(30)] public string? DocumentNumber { get; set; }
        [MaxLength(120)] public string? PaymentAccount { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public string? Summary { get; set; }
        // Desde cuándo aplica este esquema (al guardar; null = desde el inicio del periodo sin cerrar)
        public DateTime? ValidFrom { get; set; }
        // T11: base de la comisión propia (Attended | Collected); null = la del negocio
        [MaxLength(12)] public string? CommissionBase { get; set; }
        // Ingreso y retiro (opcionales): la base se paga solo por esos días
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
    }

    // Historial de versiones del esquema de una persona (docs/FINANZAS.md, F2)
    public class VersionEsquemaDto
    {
        public DateTime ValidFrom { get; set; }
        public string Summary { get; set; } = "";
        public bool IsInitial { get; set; }
        public bool Implicit { get; set; }
        public bool Current { get; set; }
        public DateTime? CreatedAt { get; set; }
        public string? CreatedByName { get; set; }
    }

    public class ServicioTarifaOpcionDto
    {
        public Guid ServiceId { get; set; }
        public string Name { get; set; } = "";
        public decimal Price { get; set; }
        public string? CategoryName { get; set; }
    }

    public class PerfilPagoDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public bool Configured { get; set; }
        public EsquemaPagoDto Profile { get; set; } = new();
        public List<ServicioTarifaOpcionDto> Services { get; set; } = new();
        public List<VersionEsquemaDto> Versions { get; set; } = new();
        // Primer día sin cerrar: un cambio de esquema aplica desde aquí o después (lo anterior ya está en un cierre)
        public DateTime OpenFrom { get; set; }
        public string? LastClosure { get; set; }
    }

    public class TrabajadorPagoDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? Username { get; set; }
        public string? PhotoUrl { get; set; }
        public string Role { get; set; } = "";
        public bool IsWorker { get; set; }
        public bool Active { get; set; }
        public bool Configured { get; set; }
        public string Scheme { get; set; } = "None";
        public string Summary { get; set; } = "";
        public int ServicesMonth { get; set; }
        public decimal ProductionMonth { get; set; }
        public decimal EstimatedMonth { get; set; }
        public decimal PendingAdvances { get; set; }
    }

    public class SimularDto
    {
        public EsquemaPagoDto? Profile { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
    }

    public class AnticipoCrearDto
    {
        public bool CoverShortfall { get; set; }
        // T12: autorización del trabajador para descontarlo de su pago
        public bool WorkerConsent { get; set; }
        [MaxLength(300)] public string? ConsentNote { get; set; }
        [Required(ErrorMessage = "Elige la fecha.")] public DateTime Date { get; set; }
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Elige el medio de pago.")] public string Method { get; set; } = null!;
        [MaxLength(300)] public string? Note { get; set; }
    }

    public class AnticipoDto
    {
        public Guid AdvanceId { get; set; }
        public Guid UserId { get; set; }
        public string? WorkerName { get; set; }
        public DateTime Date { get; set; }
        public decimal Amount { get; set; }
        public string Method { get; set; } = "";
        public string? Note { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
        public string? DeductedIn { get; set; }
        // T12: lo descontado en cierres vigentes, lo que falta y, en una liquidación, lo que se descuenta en ella
        public decimal Applied { get; set; }
        public decimal Pending { get; set; }
        public decimal AppliedHere { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public int? DeductedNumber { get; set; }
    }

    // ── Liquidación (vista previa, cierre y comprobante)

    public class AjusteDto
    {
        public Guid UserId { get; set; }
        // Bono | Descuento
        [Required] public string Type { get; set; } = "Bono";
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El ajuste debe ser mayor a cero.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Escribe el motivo del ajuste."), StringLength(300, MinimumLength = 3, ErrorMessage = "El motivo del ajuste debe tener entre 3 y 300 caracteres.")]
        public string Reason { get; set; } = null!;
        // T12: tipo del descuento (Fine | Purchase | Damage | Other; CommissionCorrection lo pone el sistema), grupo para "otro"
        // (Remuneration | Recovery) y la autorización del trabajador
        [MaxLength(25)] public string? Kind { get; set; }
        [MaxLength(15)] public string? Group { get; set; }
        public bool WorkerConsent { get; set; }
        [MaxLength(300)] public string? ConsentNote { get; set; }
    }

    public class LineaLiquidacionDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime Date { get; set; }
        public string ClientName { get; set; } = "";
        public string ServiceName { get; set; } = "";
        public decimal Price { get; set; }
        public decimal Commission { get; set; }
        public string RateText { get; set; } = "";
        public decimal Tip { get; set; }
        // T11: base de la línea (Attended | Collected), el pago que la originó y el precio de lista del servicio
        public string Base { get; set; } = "Attended";
        public Guid? PaymentId { get; set; }
        public decimal? ListPrice { get; set; }
        // P4: descuento que asume el negocio en esta línea (la comisión va sobre Price + este valor). Solo en vivo:
        // en un cierre ya guardado la línea no lo trae, pero la liquidación sí (AbsorbedDiscounts y AbsorbedCommission).
        public decimal? AbsorbedDiscount { get; set; }
    }

    public class TramoLiquidacionDto
    {
        public decimal From { get; set; }
        public decimal? To { get; set; }
        public decimal Pct { get; set; }
        public decimal Base { get; set; }
        public decimal Value { get; set; }
    }

    public class LiquidacionDto
    {
        public Guid? ClosureWorkerId { get; set; }
        public string? Code { get; set; }
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? PhotoUrl { get; set; }
        // false = desactivado en el equipo (lo que trabajó sigue contando)
        public bool Active { get; set; } = true;
        public string? DocumentNumber { get; set; }
        public string? PaymentAccount { get; set; }
        public string Scheme { get; set; } = "None";
        public string SchemeText { get; set; } = "";
        // T11: base de la comisión de esta liquidación: Attended, Collected o Mixed (servicios con las dos bases)
        public string CommissionBase { get; set; } = "Collected";
        // T12: cobros al trabajador (recuperaciones) y anticipos que no alcanzaron y pasan a la siguiente liquidación
        public decimal Recoveries { get; set; }
        // P4: descuentos que asumió el negocio (suman a la producción) y la parte de la comisión que sale de ellos
        public decimal AbsorbedDiscounts { get; set; }
        public decimal AbsorbedCommission { get; set; }
        public decimal AdvancesCarried { get; set; }
        public bool Configured { get; set; }
        public decimal Factor { get; set; }
        public int Services { get; set; }
        public decimal Production { get; set; }
        public decimal Base { get; set; }
        public string BaseText { get; set; } = "";
        public decimal Variable { get; set; }
        public string VariableText { get; set; } = "";
        public List<TramoLiquidacionDto> Tiers { get; set; } = new();
        public decimal Tips { get; set; }                  // recibidas
        public decimal TipsDelivered { get; set; }         // entregadas en el momento (T6); el resto va en el total
        public bool TipsIncluded { get; set; }
        public decimal Bonuses { get; set; }
        public decimal Deductions { get; set; }
        public decimal Advances { get; set; }
        public decimal Cost { get; set; }
        public decimal Total { get; set; }
        public List<AjusteDto> Adjustments { get; set; } = new();
        public List<AnticipoDto> AdvancesList { get; set; } = new();
        public List<LineaLiquidacionDto> Lines { get; set; } = new();
        // Pagos de la liquidación (F4; solo en un cierre ya generado)
        public decimal Paid { get; set; }
        public decimal Pending { get; set; }
        public string? PayStatus { get; set; }
        public List<PagoNominaDto> Payouts { get; set; } = new();
    }

    public class CierrePedidoDto
    {
        [Required(ErrorMessage = "Elige desde cuándo.")] public DateTime From { get; set; }
        [Required(ErrorMessage = "Elige hasta cuándo.")] public DateTime To { get; set; }
        [MaxLength(80)] public string? Name { get; set; }
        [MaxLength(500)] public string? Note { get; set; }
        public List<AjusteDto> Adjustments { get; set; } = new();
        // T8: confirmar el cierre aunque haya cobros sin caja por regularizar en el rango (el cierre lo advierte)
        public bool ConfirmWithoutCash { get; set; }
        // Confirmar un cierre que incluye hoy (congela el resto del día: sin reservas, cambios ni cobros)
        public bool ConfirmIncludesToday { get; set; }
    }

    public class ConceptoMontoDto
    {
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Icon { get; set; }
        public int Count { get; set; }
        public decimal Amount { get; set; }
        public decimal Share { get; set; }
    }

    public class TotalesCierreDto
    {
        public decimal Collected { get; set; }
        public decimal Production { get; set; }
        public decimal Tips { get; set; }
        public decimal Expenses { get; set; }
        public decimal Payroll { get; set; }
        public decimal NetPay { get; set; }
        public decimal Profit { get; set; }
        public decimal Margin { get; set; }
        public int Appointments { get; set; }
        public int UnpaidAppointments { get; set; }
        public decimal UnpaidAmount { get; set; }
        // T7: "no pagó" (pérdida), cortesías, cobros de servicios de periodos anteriores y regularizaciones
        public decimal WrittenOff { get; set; }
        public int Courtesies { get; set; }
        public decimal CollectedPriorPeriods { get; set; }
        public decimal Regularized { get; set; }
        // T8: cobros sin caja (contingencia) que siguen sin pasar a una caja
        public int WithoutCashCount { get; set; }
        public decimal WithoutCashAmount { get; set; }
        // T10: ajustes de periodos anteriores hechos en el rango (entran al resultado de este periodo; el original no cambia)
        public decimal AdjustmentsIncome { get; set; }
        public decimal AdjustmentsExpense { get; set; }
        public int Adjustments { get; set; }
        // T12: cobros al trabajador (compras, daños): entran al resultado como recuperación
        public decimal Recoveries { get; set; }
        // P4: descuentos de promociones que asumió el negocio y la comisión que generaron (ya están en Payroll)
        public decimal AbsorbedDiscounts { get; set; }
        public decimal AbsorbedCommission { get; set; }
        // P5 (REGLAS §12.2): tarjetas de regalo vendidas. Venta neta (ventas − ventas anuladas, por fecha de la venta),
        // usos con medio "Saldo" (ya están dentro de los servicios cobrados), devoluciones del saldo, ingreso por saldo
        // vencido (decisión del dueño) y el saldo de clientes por redimir al final del rango
        public decimal StoredValueSold { get; set; }
        public decimal StoredValueRedeemed { get; set; }
        public decimal StoredValueRefunded { get; set; }
        public decimal StoredValueBreakage { get; set; }
        public decimal CustomerBalanceAtEnd { get; set; }

        // T15 (REGLAS-CONTABLES §3, decisión 2): las cifras con un solo nombre cada una. Los campos viejos se mantienen
        // (Collected, Profit, Margin) para no romper a quien los lea; estos son los nombres que usan la pantalla y los reportes.
        // Servicios cobrados: lo pagado de los servicios en el periodo (por fecha del pago), sin propinas
        public decimal ServicesCollected => Collected;
        // Dinero recibido: lo que entró a caja o banco. Hoy no hay venta de saldos (tarjetas de regalo, paquetes):
        // son los servicios cobrados más las propinas
        // P5: menos lo cobrado con saldo (no es dinero nuevo), más la venta neta de saldos, menos sus devoluciones
        public decimal MoneyReceived => Collected - StoredValueRedeemed + StoredValueSold - StoredValueRefunded + Tips;
        // Saldo de clientes por redimir: 0 mientras no exista el submódulo de saldos (decisión 14)
        public decimal CustomerBalance => CustomerBalanceAtEnd;
        // Resultado operativo (base caja): servicios cobrados + ajustes de ingreso − gastos − ajustes de gasto − costo del
        // equipo + recuperaciones. Antes de impuestos, seguridad social, depreciación y costo de ventas
        public decimal OperatingResult => Profit;
        // Margen operativo: resultado operativo ÷ servicios cobrados
        public decimal OperatingMargin => Margin;
        // Total de cartera pendiente: por cobrar + marcados como no pagó (los dos siguen siendo cartera del negocio)
        public decimal ReceivablesTotal => UnpaidAmount + WrittenOff;
    }

    public class DesgloseCierreDto
    {
        public List<ConceptoMontoDto> ByService { get; set; } = new();
        public List<ConceptoMontoDto> ByCategory { get; set; } = new();
        public List<ConceptoMontoDto> ByMethod { get; set; } = new();
    }

    public class CierreVistaDto
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public decimal Factor { get; set; }
        public string? Overlap { get; set; }
        public int OpenAppointments { get; set; }
        public List<string> Warnings { get; set; } = new();
        public TotalesCierreDto Totals { get; set; } = new();
        public DesgloseCierreDto Breakdown { get; set; } = new();
        public List<LiquidacionDto> Workers { get; set; } = new();
        public string NextCode { get; set; } = "";
        // F5: periodo anterior a que la empresa registrara cobros o gastos (queda "Reconstruido")
        public bool Historical { get; set; }
        // Primer día que se puede cerrar (el primer turno de la empresa)
        public DateTime? MinDate { get; set; }
        // Ajustes posteriores de cierres anteriores que entran en este
        public int LaterAdjustments { get; set; }
        // Cierre como cuadre (2026-11-21): la caja abierta, lo que queda en la caja fuerte al final del periodo (debe ser 0
        // para cerrar) y la base que quedó en la última caja cerrada
        public CuadreEfectivoDto Cash { get; set; } = new();
    }

    public class CuadreEfectivoDto
    {
        public Guid? OpenSessionId { get; set; }
        public string? OpenSessionCode { get; set; }
        public decimal SafeBalance { get; set; }
        public string? SafeCustodian { get; set; }
        public decimal CashRetained { get; set; }
    }

    public class AjustePosteriorCrearDto
    {
        [Required] public Guid UserId { get; set; }
        [Required] public string Type { get; set; } = "Bono";
        [PesosEnteros] [Range(1, 1_000_000_000, ErrorMessage = "El monto debe ser mayor a cero.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(300, MinimumLength = 5, ErrorMessage = "Explica el motivo (5 a 300 caracteres).")]
        public string Reason { get; set; } = null!;
        // T12: igual que en AjusteDto
        [MaxLength(25)] public string? Kind { get; set; }
        [MaxLength(15)] public string? Group { get; set; }
        public bool WorkerConsent { get; set; }
        [MaxLength(300)] public string? ConsentNote { get; set; }
    }

    public class AjustePosteriorDto
    {
        public Guid AdjustmentId { get; set; }
        public Guid UserId { get; set; }
        public string? WorkerName { get; set; }
        public string Type { get; set; } = "";
        public decimal Amount { get; set; }
        public string Reason { get; set; } = "";
        public string? CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? AppliedIn { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
    }

    public class ReemplazarCierreDto
    {
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(500, MinimumLength = 10, ErrorMessage = "Explica el motivo (entre 10 y 500 caracteres).")]
        public string Reason { get; set; } = null!;
        [Required(ErrorMessage = "Escribe el número del cierre para confirmar.")] public string Confirm { get; set; } = null!;
        [MaxLength(500)] public string? Note { get; set; }
        public List<AjusteDto> Adjustments { get; set; } = new();
    }

    public class CierreResumenDto
    {
        public Guid ClosureId { get; set; }
        public string Code { get; set; } = "";
        public string? Name { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public decimal Collected { get; set; }
        public decimal Expenses { get; set; }
        public decimal Payroll { get; set; }
        public decimal Profit { get; set; }
        // T15: nombres únicos (los viejos se mantienen)
        public decimal ServicesCollected => Collected;
        public decimal OperatingResult => Profit;
        public int Workers { get; set; }
        public string? CreatedByName { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
        public string? VoidedByName { get; set; }
        // F4: lo pagado y lo pendiente de las liquidaciones del cierre
        public decimal PayrollPaid { get; set; }
        public decimal PayrollPending { get; set; }
        // F5
        public bool IsHistorical { get; set; }
        public string? ReplacesCode { get; set; }
        public Guid? ReplacesClosureId { get; set; }
        public string? ReplacedByCode { get; set; }
        public Guid? ReplacedByClosureId { get; set; }
        public DateTime? ReplacedAt { get; set; }
        public string? ReplaceReason { get; set; }
    }

    public class CierreDetalleDto : CierreResumenDto
    {
        public string? Note { get; set; }
        public EmpresaDocDto Business { get; set; } = new();
        public TotalesCierreDto Totals { get; set; } = new();
        public DesgloseCierreDto Breakdown { get; set; } = new();
        public List<LiquidacionDto> WorkerList { get; set; } = new();
        // F5: ajustes posteriores hechos sobre este cierre (se liquidan en el siguiente)
        public List<AjustePosteriorDto> LaterAdjustments { get; set; } = new();
        // T15: cierres anulados antes que cubrían parte de este periodo (estuvo cerrado y se reabrió)
        public List<CierreReabiertoDto> Reopened { get; set; } = new();
        // Caja fuerte T4: "¿Dónde está el dinero?" del periodo, tal como estaba al cerrar (null en cierres anteriores)
        public FlujoDineroDto? MoneyFlow { get; set; }
    }

    public class AnularCierreDto
    {
        [Required(ErrorMessage = "Escribe el motivo."), StringLength(500, MinimumLength = 10, ErrorMessage = "Explica el motivo (entre 10 y 500 caracteres).")]
        public string Reason { get; set; } = null!;
        // Debe coincidir con el número del cierre (CIE-0003)
        [Required(ErrorMessage = "Escribe el número del cierre para confirmar.")] public string Confirm { get; set; } = null!;
    }

    public class ComprobanteResumenDto
    {
        public Guid ClosureWorkerId { get; set; }
        public Guid ClosureId { get; set; }
        public string Code { get; set; } = "";
        public string ClosureCode { get; set; } = "";
        public string? ClosureName { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public int Services { get; set; }
        public decimal Production { get; set; }
        public decimal Total { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? VoidedAt { get; set; }
        public decimal Paid { get; set; }
        public decimal Pending { get; set; }
        public string? PayStatus { get; set; }
        public string? ReplacedBy { get; set; }
    }

    public class ComprobanteDto
    {
        public EmpresaDocDto Business { get; set; } = new();
        public CierreResumenDto Closure { get; set; } = new();
        public LiquidacionDto Payslip { get; set; } = new();
    }

    // ── Resumen contable

    public class MesContableDto
    {
        public string Month { get; set; } = "";   // yyyy-MM
        public decimal Collected { get; set; }
        public decimal ServicesCollected => Collected;   // T15
        public decimal Expenses { get; set; }
        public decimal Production { get; set; }
    }

    public class PersonaContableDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? PhotoUrl { get; set; }
        public bool Active { get; set; } = true;
        public int Services { get; set; }
        public decimal Production { get; set; }
        public decimal Cost { get; set; }
        public decimal Share { get; set; }
    }

    public class ResumenContableDto
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public TotalesCierreDto Totals { get; set; } = new();
        public TotalesCierreDto Previous { get; set; } = new();
        public bool PayrollFromClosures { get; set; }
        public DesgloseCierreDto Breakdown { get; set; } = new();
        public List<PersonaContableDto> ByWorker { get; set; } = new();
        public List<MesContableDto> ByMonth { get; set; } = new();
        public int OpenAppointments { get; set; }
        public List<string> ClosuresInRange { get; set; } = new();
        // T15 (REGLAS §3): base de la comisión del costo del equipo (Collected | Attended | Mixed), que el reporte declara
        public string CommissionBasis { get; set; } = AgendaApp.Context.CommissionBases.Collected;
        // T15 (REGLAS §7): cierres anulados que cubrían parte del rango (el periodo estuvo cerrado y se reabrió)
        public List<CierreReabiertoDto> Reopened { get; set; } = new();
    }

    // T15: un cierre anulado que cubría parte de un rango (el periodo se reabrió)
    public class CierreReabiertoDto
    {
        public string Code { get; set; } = "";
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public DateTime VoidedAt { get; set; }
        public string? VoidReason { get; set; }
    }

    // Libro de propinas (T6): por persona, recibidas, entregadas en el momento, en custodia y cuánto de la custodia falta
    // por liquidar (sus turnos no están en un cierre vigente). Frente al promedio del negocio por servicio.
    public class LibroPropinasDto
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public decimal Received { get; set; }
        public decimal Delivered { get; set; }
        public decimal Held { get; set; }
        public decimal HeldUnsettled { get; set; }
        public decimal AveragePerService { get; set; }
        public int Alerts { get; set; }
        public List<PropinasPersonaDto> People { get; set; } = new();
        public List<CobroDto> AlertPayments { get; set; } = new();
    }

    public class PropinasPersonaDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public int Services { get; set; }
        public int WithTip { get; set; }
        public decimal Received { get; set; }
        public decimal Delivered { get; set; }
        public decimal Held { get; set; }
        public decimal HeldUnsettled { get; set; }
        public decimal PerService { get; set; }
        public decimal? VsAveragePct { get; set; }      // % sobre o bajo el promedio del negocio por servicio
        public int Alerts { get; set; }
    }

    // Documento de ajuste de ingreso o gasto (T10)
    public class AjusteCrearDto
    {
        public bool CoverShortfall { get; set; }
        [Required] public string SourceType { get; set; } = "";       // Payment | Expense
        public Guid SourceId { get; set; }
        // Con signo: + suma al original (más ingreso o más gasto), − resta (devolución, cobro de más, gasto menor)
        [PesosEnteros] [Range(-100_000_000, 100_000_000, ErrorMessage = "El monto no es válido.")] public decimal Amount { get; set; }
        [Required(ErrorMessage = "Escribe el motivo del ajuste."), MaxLength(300)] public string Reason { get; set; } = "";
        // Solo si hoy se movió efectivo real: entra a la caja abierta
        public bool CashEffect { get; set; }
        // Si quien ajusta registró el original (solo el dueño puede autorizarse a sí mismo)
        [MaxLength(300)] public string? AuthorizationNote { get; set; }
    }

    public class AjusteFinancieroDto
    {
        public Guid AdjustmentId { get; set; }
        public string Code { get; set; } = "";
        public string Kind { get; set; } = "";
        public string SourceType { get; set; } = "";
        public Guid SourceId { get; set; }
        public string SourceText { get; set; } = "";
        public DateTime SourceDate { get; set; }
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public string Reason { get; set; } = "";
        public bool CashEffect { get; set; }
        public string? Method { get; set; }
        public string? CashSession { get; set; }
        public string? RecordedByName { get; set; }
        public string? AuthorizedByName { get; set; }
        public bool SelfAuthorized { get; set; }
        public string? AuthorizationNote { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? VoidedAt { get; set; }
        public string? VoidReason { get; set; }
        public bool CanVoid { get; set; }
    }

    // ── Caja fuerte T4: "¿Dónde está el dinero?" de un periodo (FlujoDineroService)
    public class FlujoDineroDto
    {
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public ResultadoFlujoDto Result { get; set; } = new();
        // Efectivo: lo que entró, lo que salió para operar y a dónde fue el resto
        public List<LineaFlujoDto> CashIn { get; set; } = new();
        public List<LineaFlujoDto> CashOperating { get; set; } = new();
        public decimal Deposited { get; set; }
        public List<EntregaPersonaDto> Delivered { get; set; } = new();
        public List<EntregaPersonaDto> OwnerWithdrawals { get; set; } = new();
        public decimal OtherOut { get; set; }
        public decimal CountDifferences { get; set; }      // sobrantes (+) y faltantes (−) de los arqueos
        public decimal OpeningDifferences { get; set; }    // bases distintas de lo que quedó (incluye la primera base)
        public decimal AfterCloseChanges { get; set; }     // cambios en cajas cerradas después de su acta (debería ser 0)
        public decimal CashStart { get; set; }
        public decimal CashEnd { get; set; }
        public decimal SafeStart { get; set; }
        public decimal SafeEnd { get; set; }
        public string? SafeCustodian { get; set; }
        public bool HasOpenCash { get; set; }
        public int Sessions { get; set; }
        // Lo que el cuadre no explica (debería ser 0; si no, se muestra)
        public decimal Gap { get; set; }
        // Medios digitales (por fecha real)
        public List<LineaFlujoDto> DigitalIn { get; set; } = new();
        public decimal DigitalExpenses { get; set; }
        public decimal DigitalTeam { get; set; }
        public List<string> Notes { get; set; } = new();
    }

    public class ResultadoFlujoDto
    {
        public decimal ServicesCollected { get; set; }
        public decimal Expenses { get; set; }
        public decimal TeamCost { get; set; }
        public decimal OperatingResult { get; set; }
        public decimal Receivables { get; set; }
        public decimal WithoutCash { get; set; }
    }

    public class LineaFlujoDto
    {
        public string Concept { get; set; } = "";
        public decimal Amount { get; set; }
    }

    public class EntregaPersonaDto
    {
        public string Name { get; set; } = "";
        public string? Kind { get; set; }        // Equipo | Confianza | Otra (null: registros anteriores con solo el nombre)
        public string? Document { get; set; }    // enmascarada
        public decimal Amount { get; set; }
        public int Count { get; set; }
    }
}
