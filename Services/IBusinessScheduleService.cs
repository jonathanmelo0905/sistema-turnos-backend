using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    public interface IBusinessScheduleService
    {
        Task<ServiceResult<BusinessScheduleResponseDto>> GetScheduleAsync(Guid businessId);
        Task<ServiceResult<BusinessScheduleResponseDto>> UpdateScheduleAsync(Guid businessId, BusinessScheduleUpdateDto dto);
        Task<List<FechaEspecialDto>> FechasAsync(Guid businessId, DateTime desde, DateTime hasta);
        Task<ResultadoFecha> GuardarFechaAsync(Guid businessId, FechaEspecialDto dto, Guid porUsuario);
        Task<ResultadoFecha> QuitarFechaAsync(Guid businessId, DateTime fecha);
        Task<ServiceResult<AlmuerzoEquipoDto>> GuardarAlmuerzoAsync(Guid businessId, AlmuerzoEquipoDto dto);
    }
}
