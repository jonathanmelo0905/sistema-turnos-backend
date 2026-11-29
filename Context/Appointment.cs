using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    public class Appointment
    {
        [Key]
        public Guid AppointmentId { get; set; }

        [Required]
        public Guid BusinessId { get; set; }

        [Required]
        public Guid ClientId { get; set; }

        [Required]
        public Guid UserId { get; set; }

        [Required]
        public DateTime DateTimeStart { get; set; }

        [Required]
        public DateTime DateTimeEnd { get; set; }

        [Required, MaxLength(50)]
        public string Status { get; set; } = "Pending";

        [Required]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public Guid serviceId {  get; set; }

        // Precio del servicio al momento de reservar (las estadísticas no cambian si luego cambia el catálogo)
        [Column(TypeName = "decimal(10,2)")]
        public decimal? Price { get; set; }

        // Horas Valle: precio de lista sin descuento y % aplicado (Price ya trae el descuento)
        [Column(TypeName = "decimal(10,2)")]
        public decimal? ListPrice { get; set; }

        public int? ValleyDiscountPct { get; set; }

        // §5.4: el servicio era «a cotizar» al reservar (copia fija). QuoteBasePrice = precio base (mínimo a cobrar).
        public bool IsQuoted { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal? QuoteBasePrice { get; set; }
        // Cuándo se fijó el valor cotizado por última vez (null = aún va al precio base, sin fijar)
        public DateTime? QuotedAt { get; set; }

        // T7 (REGLAS-CONTABLES §5.1): decisión sobre un servicio finalizado sin cobro completo. Null = cobrado o sin decidir.
        // Pending = el cliente debe (con motivo); Courtesy = descuento del 100 % (Price pasa a 0; el anterior queda en
        // PriceBeforeCourtesy), con autorización; Unpaid = no pagó (pérdida, con motivo). Al pagarse completo vuelve a null.
        [MaxLength(12)] public string? ChargeStatus { get; set; }
        [MaxLength(300)] public string? ChargeNote { get; set; }
        public Guid? ChargeDecidedByUserId { get; set; }
        public DateTime? ChargeDecidedAt { get; set; }
        [Column(TypeName = "decimal(10,2)")] public decimal? PriceBeforeCourtesy { get; set; }

        [MaxLength(300)]
        public string? Notes { get; set; }

        [MaxLength(250)]
        public string? CancelReason { get; set; }

        // Mostrador (lo crea el personal) o Web (lo reserva el cliente)
        [MaxLength(20)]
        public string Source { get; set; } = "Mostrador";

        public Guid? CreatedByUserId { get; set; }

        // Paquete: turnos que se reservaron juntos (varios servicios seguidos). Mismo BundleId en todos,
        // BundleKind = BundleKinds.* y BundleIndex = posición 1..N. null = turno suelto.
        public Guid? BundleId { get; set; }
        [MaxLength(20)] public string? BundleKind { get; set; }
        public int? BundleIndex { get; set; }

        // Para otra persona: el turno es de un acompañante del cliente (Acompanantes). null = la titular.
        // GuestSlot agrupa a cada persona dentro de una experiencia compartida (0 = titular, 1..n acompañantes).
        [MaxLength(100)] public string? GuestName { get; set; }
        [MaxLength(30)] public string? GuestRelation { get; set; }
        [MaxLength(30)] public string? GuestPhone { get; set; }
        public int? GuestSlot { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        // Fin agendado cuando el turno terminó antes y se liberó el resto de la agenda (DateTimeEnd quedó en el fin real).
        // null = no se acortó
        public DateTime? ScheduledEnd { get; set; }
        public DateTime? UpdatedAt { get; set; }

        // Hay que avisarle al cliente (cambio, cesión, cancelación o ausencia del colaborador)
        public bool NeedsContact { get; set; }

        [MaxLength(200)]
        public string? ContactReason { get; set; }

        public DateTime? ContactedAt { get; set; }

        // Recordatorio del día anterior: cuándo y por dónde se avisó ("WhatsApp" | "Email" | "Auto")
        public DateTime? ReminderSentAt { get; set; }

        [MaxLength(20)]
        public string? ReminderChannel { get; set; }

        // Recordatorio automático de 2 h antes (Fase 10 T2; el de 24 h usa ReminderSentAt con canal "Auto")
        public DateTime? Reminder2hSentAt { get; set; }

        // El cliente confirmó su asistencia desde el enlace del recordatorio
        public DateTime? ClientConfirmedAt { get; set; }

        public ICollection<AppointmentHistory> History { get; set; } = new List<AppointmentHistory>();

        // Cobros del turno (Contabilidad; se anulan, no se borran)
        public ICollection<AppointmentPayment> Payments { get; set; } = new List<AppointmentPayment>();

        // Adicionales vendidos en el turno (se anulan, no se borran)
        public ICollection<AppointmentExtra> Extras { get; set; } = new List<AppointmentExtra>();

        // Líneas de descuento (Horas Valle, promociones...); se anulan, no se borran (REGLAS §5.3)
        public ICollection<AppointmentDiscount> Discounts { get; set; } = new List<AppointmentDiscount>();

        // 🔗 Relaciones
        [ForeignKey("BusinessId")]
        public Business Business { get; set; } = null!;

        [ForeignKey("ClientId")]
        public Client Client { get; set; } = null!;

        [ForeignKey("UserId")]
        public User User { get; set; } = null!;

        [ForeignKey("serviceId")]
        public Service Service { get; set; } = null!;
    }

    public static class BundleKinds
    {
        public const string Experiencia = "Experiencia"; // Experiencia completa de la web (cada servicio con su hora y su persona)
        public const string Seguidos = "Seguidos";       // servicios seguidos con la misma persona (panel o web)
        public const string Compartida = "Compartida";   // Experiencia compartida de la web: varias personas a la vez
    }

    public static class ChargeStatuses
    {
        public const string Pending = "Pending";      // queda pendiente: el cliente debe
        public const string Courtesy = "Courtesy";    // cortesía: descuento del 100 %
        public const string Unpaid = "Unpaid";        // no pagó: pérdida
        public static readonly string[] Todos = { Pending, Courtesy, Unpaid };
    }
}
