using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    public interface IServiceService
    {
        Task<List<ServiceResponseDto>> GetServicesAsync(Guid businessId);
        // byUserId: quién hizo el cambio (queda en la bitácora)
        Task<ServiceResult<ServiceResponseDto>> CreateServiceAsync(ServiceCreateDto dto, Guid? byUserId = null);
        Task<ServiceResult<ServiceResponseDto>> UpdateServiceAsync(Guid id, ServiceUpdateDto dto, Guid? byUserId = null);
        Task<ServiceResult<bool>> DeactivateServiceAsync(Guid id, Guid? byUserId = null);
    }
}
