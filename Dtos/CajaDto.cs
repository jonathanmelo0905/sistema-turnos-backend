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
    }

    public class ReportadoMedioDto
    {
        public string Method { get; set; } = "";
        [PesosEnteros] [Range(0, 1_000_000_000)] public decimal Amount { get; set; }
    }

    public class CerrarCajaDto
    {
        [PesosEnteros] [Range(0, 1_000_000_000, ErrorMessage = "Lo contado no es válido.")] public decimal Counted { get; set; }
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

        public decimal CashIn { get; set; }                  // cobros en efectivo (con propina) + ingresos manuales
        public decimal CashOut { get; set; }                 // gastos, anticipos y pagos de nómina en efectivo + retiros
        public decimal Expected { get; set; }
        public decimal? Counted { get; set; }
        public decimal? Difference { get; set; }
        public decimal TotalCollected { get; set; }          // cobros de todos los medios, sin propinas
        public decimal TotalTips { get; set; }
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
        public List<SesionCajaResumenDto> Recent { get; set; } = new();
        // Equipo activo, para elegir responsable o a quién se entrega en un relevo
        public List<PersonaCajaDto> Team { get; set; } = new();
    }

    public class PersonaCajaDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
    }
}
