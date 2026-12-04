using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    public interface IAppointmentService
    {
        Task<List<AppointmentDto>> ListAsync(Guid businessId, DateTime from, DateTime to, Guid? userId, string? status);
        Task<List<AppointmentDayCountDto>> CountByDayAsync(Guid businessId, DateTime from, DateTime to, Guid? userId);
        Task<AppointmentDetailDto?> GetDetailAsync(Guid businessId, Guid id);

        // Reserva: el fin se calcula con la duración del servicio; el precio queda congelado
        Task<ServiceResult<AppointmentDto>> BookAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, bool actualizarContacto = true, bool expres = false, bool yaFinalizo = false);
        Task<ServiceResult<List<AppointmentDto>>> BookItineraryAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<AppointmentService.PasoReserva> pasos, bool actualizarContacto = true);
        Task<ServiceResult<List<AppointmentDto>>> BookSharedAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<AppointmentService.PasoReserva> pasos, List<GuestDto> acompanantes, bool actualizarContacto = true);
        Task<ServiceResult<List<AppointmentDto>>> BookSequenceAsync(Guid businessId, Guid? byUserId, string source, AppointmentBookDto dto, List<Guid> serviceIds, bool actualizarContacto = true);

        // Reprogramar (otra hora) o ceder (otro colaborador), revalidando disponibilidad
        Task<ServiceResult<AppointmentDto>> RescheduleAsync(Guid businessId, Guid id, Guid byUserId, AppointmentRescheduleDto dto);

        // Cambiar solo el profesional con la misma hora (aunque ya haya pasado, si es de hoy)
        Task<ServiceResult<List<ProfessionalOptionDto>>> ProfessionalOptionsAsync(Guid businessId, Guid id);
        Task<ServiceResult<AppointmentDto>> ChangeProfessionalAsync(Guid businessId, Guid id, Guid byUserId, ChangeProfessionalDto dto);
        Task<ServiceResult<List<SwapOptionDto>>> SwapOptionsAsync(Guid businessId, Guid id);
        Task<ServiceResult<ReschedulePreviewDto>> PreviewRescheduleAsync(Guid businessId, Guid id, ReschedulePreviewRequestDto dto);
        Task<ServiceResult<AppointmentDto>> SwapAsync(Guid businessId, Guid id, Guid byUserId, SwapAppointmentsDto dto);

        // Ajustar la duración de un turno abierto (hasta la agendada): el resto queda libre en la agenda y en la web
        Task<ServiceResult<AppointmentDto>> AdjustDurationAsync(Guid businessId, Guid id, Guid byUserId, AppointmentDurationDto dto);

        // Cambiar el servicio (el cliente pidió otro): vista previa con choques y el plan para correr
        // los siguientes; al aplicar, si se pisa, Overlap = "Overlap" (solapar) o "Shift" (correr)
        Task<ServiceResult<ChangeServicePreviewDto>> PreviewChangeServiceAsync(Guid businessId, Guid id, Guid serviceId);
        Task<ServiceResult<AppointmentDto>> ChangeServiceAsync(Guid businessId, Guid id, Guid byUserId, AppointmentChangeServiceDto dto);
        // REGLAS §5.6: corregir un turno atendido (quién, cuándo o si se atendió)
        Task<ServiceResult<AppointmentDto>> CorregirAtendidoAsync(Guid businessId, Guid id, Guid byUserId, CorreccionTurnoDto dto);
        Task<ServiceResult<AppointmentDto>> ApplyPromotionAsync(Guid businessId, Guid id, Guid byUserId, string code);
        Task<ServiceResult<AppointmentDto>> RemovePromotionAsync(Guid businessId, Guid id, Guid byUserId);

        Task<ServiceResult<AppointmentDto>> ChangeStatusAsync(Guid businessId, Guid id, Guid byUserId, AppointmentStatusDto dto);

        // Compatibilidad con el contrato anterior (POST /api/appointments con fin explícito)
        Task<ServiceResult<AppointmentDto>> CreateAppointmentAsync(AppointmentCreateDto dto, Guid byUserId);

        // callerCanActOnBehalf: true si el caller es Owner o tiene el permiso flexibility.approve
        Task<ServiceResult<AppointmentDto>> ApproveOutOfHoursAsync(Guid id, Guid callerId, bool callerCanActOnBehalf);
        Task<ServiceResult<AppointmentDto>> RejectOutOfHoursAsync(Guid id, Guid callerId, bool callerCanActOnBehalf);

        // Turnos que hay que avisarle al cliente (cambios del personal, ausencias)
        Task<List<AppointmentDto>> ToContactAsync(Guid businessId, Guid? userId);
        Task<List<AppointmentDto>> ToRecoverAsync(Guid businessId, Guid? userId, int days);
        Task<List<UnclosedAppointmentDto>> UnclosedAsync(Guid businessId, Guid? userId, int days, bool conPorRegistrar);
        Task<ServiceResult<AppointmentDto>> MarkContactedAsync(Guid businessId, Guid id, Guid byUserId, string? note);
        Task FlagForTimeOffAsync(IEnumerable<Guid> appointmentIds, string reason);
    }
}
