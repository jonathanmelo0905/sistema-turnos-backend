using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace AgendaApp.Dtos
{
    // Inicio › «Turnos sin cerrar» (CierreTardio): el turno, qué le falta y si está en un periodo cerrado
    public class UnclosedAppointmentDto : AppointmentDto
    {
        public string Kind { get; set; } = "";
        public string? Locked { get; set; }
        public string? ChargeNote { get; set; }
        public decimal Balance { get; set; }

        public static UnclosedAppointmentDto De(AppointmentDto a, string kind, string? locked, string? chargeNote, decimal balance)
        {
            var r = new UnclosedAppointmentDto();
            foreach (var p in typeof(AppointmentDto).GetProperties().Where(p => p.CanRead && p.CanWrite))
                p.SetValue(r, p.GetValue(a));
            r.Kind = kind; r.Locked = locked; r.ChargeNote = chargeNote; r.Balance = balance;
            return r;
        }
    }

    public class AppointmentDto
    {
        public Guid AppointmentId { get; set; }
        public Guid BusinessId { get; set; }
        public string? BusinessName { get; set; }
        public Guid ClientId { get; set; }
        public string? ClientName { get; set; }
        public string? ClientPhone { get; set; }
        public string? ClientEmail { get; set; }
        public Guid UserId { get; set; }
        public string? UserName { get; set; }
        public Guid ServiceId { get; set; }
        public string? ServiceName { get; set; }
        public int DurationMin { get; set; }
        public decimal? Price { get; set; }
        public decimal? ListPrice { get; set; }
        public int? ValleyDiscountPct { get; set; }
        // §5.4: servicio a cotizar (precio base en QuoteBasePrice; QuotedAt = ya se fijó el valor)
        public bool IsQuoted { get; set; }
        public decimal? QuoteBasePrice { get; set; }
        public DateTime? QuotedAt { get; set; }
        public DateTime DateTimeStart { get; set; }
        public DateTime DateTimeEnd { get; set; }
        public string Status { get; set; } = "Pending";
        public string? Notes { get; set; }
        public string? CancelReason { get; set; }
        public string Source { get; set; } = "Mostrador";
        // Paquete reservado junto (Experiencia completa o servicios seguidos): tipo, posición y total de turnos
        public Guid? BundleId { get; set; }
        public string? BundleKind { get; set; }
        public int? BundleIndex { get; set; }
        public int? BundleCount { get; set; }
        // Para otra persona (null = la titular, el cliente). GuestPhone pasa por ContactoClienteFilter.
        public string? GuestName { get; set; }
        public string? GuestRelation { get; set; }
        public string? GuestPhone { get; set; }
        public int? GuestSlot { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        // Fin agendado si terminó antes y se liberó el resto (DateTimeEnd es el fin real)
        public DateTime? ScheduledEnd { get; set; }
        public bool NeedsContact { get; set; }
        public string? ContactReason { get; set; }
        public DateTime? ContactedAt { get; set; }
        public DateTime? ReminderSentAt { get; set; }
        public string? ReminderChannel { get; set; }
        public DateTime? Reminder2hSentAt { get; set; }
        // El cliente confirmó su asistencia desde el recordatorio (insignia "Confirmó")
        public DateTime? ClientConfirmedAt { get; set; }
        // Contabilidad: lo cobrado (sin propinas ni cobros anulados)
        public decimal PaidAmount { get; set; }
        // Adicionales vigentes (el total del turno es Price + ExtrasTotal)
        public decimal ExtrasTotal { get; set; }
        public int ExtrasCount { get; set; }

        // true: quien consulta no puede ver el contacto (ClientPhone/ClientEmail vienen enmascarados).
        // Lo decide ContactoClienteFilter con los dos campos internos de abajo.
        public bool ClientContactHidden { get; set; }
        [JsonIgnore] public Guid? CreatedByUserId { get; set; }
        [JsonIgnore] public bool ClientIsNewFromBooking { get; set; }
    }

    public class AppointmentReminderDto
    {
        // "WhatsApp" | "Email"
        public string Channel { get; set; } = null!;
    }

    // GET appointments/days: cuántos turnos activos hay cada día (para marcar el calendario)
    public class AppointmentDayCountDto
    {
        public DateTime Date { get; set; }
        public int Count { get; set; }
    }

    public class AppointmentDetailDto : AppointmentDto
    {
        public List<AppointmentHistoryDto> History { get; set; } = new();
        public int ClientVisits { get; set; }
        // Líneas de descuento vigentes (REGLAS §5.3). Vacía en turnos anteriores a la tabla: ahí el descuento
        // de Horas Valle sale de ListPrice − Price.
        public List<AppointmentDiscountDto> Discounts { get; set; } = new();
        // Todos los turnos del paquete en orden (incluido este); vacía si es un turno suelto
        public List<AppointmentBundleItemDto> BundleItems { get; set; } = new();
    }

    public class AppointmentBundleItemDto
    {
        public Guid AppointmentId { get; set; }
        public int? Index { get; set; }
        public string? ServiceName { get; set; }
        public string? UserName { get; set; }
        public DateTime DateTimeStart { get; set; }
        public DateTime DateTimeEnd { get; set; }
        public string Status { get; set; } = null!;
        public string? GuestName { get; set; }
        public int? GuestSlot { get; set; }
    }

    // Persona que vendrá en lugar del cliente (o con él): nombre obligatorio, parentesco y celular opcionales
    public class GuestDto
    {
        [MaxLength(100)] public string Name { get; set; } = "";
        [MaxLength(30)] public string? Relation { get; set; }
        [MaxLength(30)] public string? Phone { get; set; }
    }

    public class AppointmentDiscountDto
    {
        public string Origin { get; set; } = null!;
        public Guid? PromotionId { get; set; }
        public int? Pct { get; set; }
        public decimal Amount { get; set; }
        public bool BusinessAbsorbs { get; set; }
        public string? PromotionName { get; set; }
        public string? PromotionCode { get; set; }
    }

    public class AppointmentHistoryDto
    {
        public string Action { get; set; } = null!;
        public string? FromStatus { get; set; }
        public string? ToStatus { get; set; }
        public string? ByName { get; set; }
        public DateTime At { get; set; }
        public string? Note { get; set; }
    }

    public class NewClientDto
    {
        [Required, MinLength(2), MaxLength(150)]
        public string Name { get; set; } = null!;

        [MaxLength(30)]
        public string? Phone { get; set; }

        [EmailAddress, MaxLength(150)]
        public string? Email { get; set; }

        // Cumpleaños opcional (día y mes); solo se guarda al crear el cliente
        public byte? BirthDay { get; set; }
        public byte? BirthMonth { get; set; }
    }

    // Reserva desde el panel (mostrador). El fin se calcula con la duración del servicio.
    public class AppointmentBookDto
    {
        public Guid? ClientId { get; set; }
        public NewClientDto? NewClient { get; set; }

        [Required]
        public Guid UserId { get; set; }

        [Required]
        public Guid ServiceId { get; set; }

        [Required]
        public DateTime Start { get; set; }

        [MaxLength(300)]
        public string? Notes { get; set; }

        // Código promocional (P2); las promociones automáticas del panel se aplican solas
        [MaxLength(30)]
        public string? PromoCode { get; set; }

        // Ajustar el tiempo al agendar (2026-11-28, solo panel y un servicio): minutos de 5 en 5, hasta el doble del
        // servicio. Distinto de la duración del servicio exige appointments.adjustduration. El precio no cambia.
        [Range(5, 1440)]
        public int? DurationMin { get; set; }

        // Para otra persona (acompañante del cliente). Desde el panel no marca experiencia.
        public GuestDto? Guest { get; set; }

        // Panel (2026-12-07): agendar aunque caiga en el almuerzo de la persona (ya se advirtió). Sin esto y en su
        // almuerzo, 409 { code: "Almuerzo" } con AlmuerzoCruzado.
        public bool OverBreak { get; set; }
    }

    // Turno exprés desde el panel: cliente que llega sin reserva, solo hoy, con el nombre y el teléfono opcional
    public class AppointmentExpressDto
    {
        // Cliente existente (buscado por nombre, teléfono o correo) o uno nuevo con el nombre
        public Guid? ClientId { get; set; }

        [MaxLength(150)]
        public string? ClientName { get; set; }

        [MaxLength(30)]
        public string? Phone { get; set; }

        [EmailAddress, MaxLength(150)]
        public string? Email { get; set; }

        // Ya se prestó (pasó al menos el 80 % del servicio): queda Finalizado de una vez
        public bool Finished { get; set; }

        [Required]
        public Guid UserId { get; set; }

        [Required]
        public Guid ServiceId { get; set; }

        [Required]
        public DateTime Start { get; set; }

        [MaxLength(300)]
        public string? Notes { get; set; }

        // Panel (2026-12-07): agendar aunque caiga en el almuerzo de la persona (ya se advirtió). Sin esto y en su
        // almuerzo, 409 { code: "Almuerzo" } con AlmuerzoCruzado.
        public bool OverBreak { get; set; }
    }

    public class ExpressSlotDto
    {
        public DateTime Start { get; set; }
        public bool InSchedule { get; set; }   // dentro de la jornada de la persona
        public bool InBreak { get; set; }      // cae en su almuerzo (se agenda con confirmación, OverBreak)
        public bool Now { get; set; }          // es "ahora" (redondeado a 5 min)
    }

    public class AppointmentRescheduleDto
    {
        [Required]
        public DateTime Start { get; set; }

        // Otro colaborador (ceder el turno). Vacío = el mismo.
        public Guid? UserId { get; set; }

        [MaxLength(250)]
        public string? Note { get; set; }

        // Panel (2026-11-28): correr en cadena los turnos siguientes del mismo cliente con esa persona que quedarían pisados.
        // Sin esto y con turnos por correr, 409 { code: "CorrerTurnos" }.
        public bool ShiftSameClient { get; set; }

        // Panel (2026-12-07): agendar aunque caiga en el almuerzo de la persona (ya se advirtió). Sin esto y en su
        // almuerzo, 409 { code: "Almuerzo" } con AlmuerzoCruzado.
        public bool OverBreak { get; set; }
    }

    // Vista previa de reprogramar (2026-11-28): qué turnos del mismo cliente se corren o qué lo impide
    public class ReschedulePreviewRequestDto
    {
        [Required]
        public DateTime Start { get; set; }
        public Guid? UserId { get; set; }
    }

    public class ReschedulePreviewDto
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        // Turnos del mismo cliente que se corren (hora vieja → nueva)
        public List<ChangeServiceTurnoDto> Shift { get; set; } = new();
        // Lo impide: OtherClient (un turno de otro cliente o que ya empezó) o AfterClose (la cadena se sale de la jornada)
        public HoraBloqueadaDto? Blocked { get; set; }
    }

    // Hora en que no se puede reprogramar y por qué (2026-11-28): para que el panel lo explique y ofrezca la salida
    public class HoraBloqueadaDto
    {
        public DateTime Start { get; set; }
        public string Kind { get; set; } = "";          // OtherClient | AfterClose
        public string Reason { get; set; } = "";
        public Guid? AppointmentId { get; set; }        // el turno que estorba (OtherClient) o el que se sale (AfterClose)
        public string? ClientName { get; set; }
        public string? ServiceName { get; set; }
        public DateTime? From { get; set; }
        public DateTime? To { get; set; }
        public DateTime? CloseAt { get; set; }          // AfterClose: hasta qué hora atiende la persona
    }

    // Hora que sirve corriendo N turnos del mismo cliente
    public class HoraConCorrimientoDto
    {
        public DateTime Start { get; set; }
        public int Moves { get; set; }
    }

    // Cambiar solo quién atiende, con la misma hora (el profesional no llegó y lo atiende otro)
    public class ChangeProfessionalDto
    {
        [Required]
        public Guid UserId { get; set; }

        [MaxLength(250)]
        public string? Note { get; set; }
    }

    // Intercambiar este turno con otro que se cruza (2026-11-28): cada uno conserva su hora y pasa a la otra persona
    public class SwapAppointmentsDto
    {
        [Required]
        public Guid OtherAppointmentId { get; set; }

        [MaxLength(250)]
        public string? Note { get; set; }
    }

    // Un turno de otra persona que se cruza con este y si se pueden intercambiar (Reason dice por qué no)
    public class SwapOptionDto
    {
        public Guid AppointmentId { get; set; }
        public Guid UserId { get; set; }
        public string UserName { get; set; } = "";
        public string? PhotoUrl { get; set; }
        public string ClientName { get; set; } = "";
        public string ServiceName { get; set; } = "";
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Status { get; set; } = "";
        public bool Available { get; set; }
        public string? Reason { get; set; }
    }

    // Ajustar la duración de un turno abierto (la profesional valoró y sabe cuánto tarda): el resto queda libre
    public class AppointmentDurationDto
    {
        [Range(5, 1440)]
        public int Minutes { get; set; }

        [MaxLength(250)]
        public string? Note { get; set; }
    }

    // Quién puede tomar el turno a esa hora (Reason dice por qué no, si no puede)
    public class ProfessionalOptionDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? PhotoUrl { get; set; }
        public bool Available { get; set; }
        public string? Reason { get; set; }
    }

    // Cambiar el servicio de un turno (el cliente llegó y pidió otro)
    public class ChangeServicePreviewRequestDto
    {
        [Required]
        public Guid ServiceId { get; set; }
    }

    public class AppointmentChangeServiceDto
    {
        [Required]
        public Guid ServiceId { get; set; }

        // Con Horas Valle en esa hora: true cobra con descuento, false el precio completo
        public bool ApplyValley { get; set; }

        // Si se pisa con los siguientes: "Overlap" (quedan solapados) o "Shift" (se corren)
        [MaxLength(10)]
        public string? Overlap { get; set; }

        // Aviso a los clientes de los turnos corridos: "Email" o "WhatsApp"
        [MaxLength(10)]
        public string? Notify { get; set; }

        [MaxLength(200)]
        public string? Note { get; set; }

        // Corrección de un turno finalizado: segunda confirmación explícita (la nota es obligatoria, 15+ caracteres)
        public bool ConfirmCorrection { get; set; }
    }

    // Cobro vigente de un turno, para guiar la corrección de un finalizado cuando sobra lo cobrado
    public class ChangeServicePaymentDto
    {
        public Guid PaymentId { get; set; }
        public decimal Amount { get; set; }
        // Ajustes de ingreso vigentes de ese cobro (suman o restan)
        public decimal Adjustments { get; set; }
        public string Method { get; set; } = "";
        public DateTime PaidOn { get; set; }
        // Su caja (o su cuadre) ya cerró o su periodo está cerrado: no se anula, se corrige con un ajuste de ingreso
        public bool Locked { get; set; }
        public string? SessionCode { get; set; }
    }

    public class ChangeServiceTurnoDto
    {
        public Guid AppointmentId { get; set; }
        public string ClientName { get; set; } = "";
        public string ServiceName { get; set; } = "";
        public DateTime OldStart { get; set; }
        public DateTime OldEnd { get; set; }
        public DateTime NewStart { get; set; }
        public DateTime NewEnd { get; set; }
        public bool OutOfSchedule { get; set; }
        public bool HasEmail { get; set; }
    }

    public class ChangeServicePreviewDto
    {
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = "";
        public DateTime Start { get; set; }
        public DateTime NewEnd { get; set; }
        public int DurationMin { get; set; }
        public int OldDurationMin { get; set; }
        public decimal ListPrice { get; set; }
        public decimal? OldPrice { get; set; }
        public int? ValleyPct { get; set; }
        public decimal? ValleyPrice { get; set; }
        // Promoción del turno (P2): nombre, si sigue con el nuevo servicio y el precio con ella (sin y con Horas Valle)
        public string? PromotionName { get; set; }
        public bool PromotionKept { get; set; }
        public decimal? PromotionPrice { get; set; }
        public decimal? PromotionValleyPrice { get; set; }
        public bool PromotionLosesToValley { get; set; }
        public bool EndsOutOfSchedule { get; set; }
        // Turnos con los que se pisa el nuevo horario
        public List<ChangeServiceTurnoDto> Conflicts { get; set; } = new();
        // Plan para correr los siguientes (en cascada)
        public List<ChangeServiceTurnoDto> Shift { get; set; } = new();
        public int ShiftMinutes { get; set; }

        // Corrección de un turno finalizado: no mueve la hora; se compara el total nuevo con lo cobrado
        public bool IsCorrection { get; set; }
        public decimal ExtrasTotal { get; set; }
        public decimal? OldTotal { get; set; }
        public decimal Paid { get; set; }
        public List<ChangeServicePaymentDto> Payments { get; set; } = new();
        public string? ChargeStatus { get; set; }
    }

    // Pedir a quien puede contactar al cliente que le avise (contacto protegido)
    public class AppointmentRequestContactDto
    {
        // Recordar | Reprogramado | Otro
        [Required, MaxLength(20)]
        public string Reason { get; set; } = "Otro";

        [MaxLength(200)]
        public string? Note { get; set; }
    }

    // Personas del equipo que pueden ver el contacto de los clientes y avisarles
    public class ContactHandlerDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = "";
        public string? PhotoUrl { get; set; }
        public string Role { get; set; } = "";
    }

    // REGLAS §5.6: corregir un turno ya atendido (Finalizado o No asistió). Lo que viene en null no cambia.
    public class CorreccionTurnoDto
    {
        // Quién lo atendió de verdad
        public Guid? UserId { get; set; }
        // Día y hora en que se atendió (la duración se conserva); nunca en el futuro
        public DateTime? Start { get; set; }
        // Si se atendió: Completed | NoShow | Cancelled
        [MaxLength(30)] public string? Status { get; set; }
        [MaxLength(300)] public string? Note { get; set; }
        public bool ConfirmCorrection { get; set; }
    }

    public class AppointmentStatusDto
    {
        [Required, MaxLength(30)]
        public string Status { get; set; } = null!;

        [MaxLength(250)]
        public string? Note { get; set; }

        // Al finalizar o marcar "No asistió" antes de la hora de fin: liberar el resto del horario en la agenda
        public bool? FreeRest { get; set; }
    }
}
