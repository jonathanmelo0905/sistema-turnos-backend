using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    public interface IClientService
    {
        Task<List<ClientsDto>> GetClientsAsync(Guid businessId);
        Task<ClientsDto?> GetClientAsync(Guid clientId);
        Task<ServiceResult<ClientsDto>> CreateClientAsync(CreateClientDto dto);
        Task<ServiceResult<bool>> UpdateClientAsync(Guid clientId, UpdateClientDto dto);
        Task<ServiceResult<bool>> DeleteClientAsync(Guid clientId, Guid businessId);
        // soloStaff: un colaborador sin collaborators.manage ve solo los clientes que atendió (y su historial con él)
        Task<ClientesListaDto> ListarAsync(Guid businessId, ClientesFiltroDto filtro, Guid? soloStaff = null);
        Task<List<ClienteCumpleDto>> CumpleanosAsync(Guid businessId, int dias, Guid? soloStaff = null);
        Task<ClienteDetalleDto?> DetalleAsync(Guid businessId, Guid clientId, Guid? soloStaff = null);
        Task<ServiceResult<bool>> BloquearAsync(Guid businessId, Guid clientId, bool bloquear, string? motivo);
        // Consentimiento para avisos por WhatsApp: marcarlo guarda la fecha; quitarlo deja la baja con su fecha
        Task<ServiceResult<bool>> ConsentimientoWhatsAppAsync(Guid businessId, Guid clientId, bool autoriza);
    }
}
