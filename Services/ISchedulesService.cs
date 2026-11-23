using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    public interface ISchedulesService
    {
        Task<List<UserScheduleResponseDto>> GetWeeklyScheduleAsync(Guid userId);
        Task<ServiceResult<GuardarSemanaResultDto>> SaveWeekAsync(Guid userId, Guid businessId, WeeklyScheduleDto dto, bool gestiona, Guid porUsuario);
        Task<ServiceResult<GuardarSemanaResultDto>> UpsertScheduleAsync(Guid userId, Guid businessId, UserScheduleDto dto, bool gestiona, Guid porUsuario);
        Task<HorarioPersonaInfoDto> InfoAsync(Guid userId, Guid businessId, bool gestiona, Guid porUsuario);
        Task<ServiceResult<HorarioPersonaInfoDto>> SetModeAsync(Guid userId, Guid businessId, bool sigue, Guid porUsuario);
        Task<int> SincronizarConEmpresaAsync(IEnumerable<Guid>? userIds, Guid businessId);
        Task<List<ScheduleProposalDto>> PropuestasAsync(Guid businessId, Guid? userId, bool soloPendientes, int limite = 100);
        Task<ServiceResult<ScheduleProposalDto>> RevisarPropuestaAsync(Guid businessId, Guid proposalId, Guid revisor, ReviewProposalDto dto);
        Task<ServiceResult<bool>> RetirarPropuestaAsync(Guid userId, Guid proposalId);
        Task<FinDelDiaDto> FinDelDiaAsync(Guid userId, Guid businessId, DateTime ahora);
        Task<List<TurnoAfectadoDto>> TurnosRestantesAsync(Guid userId, DateTime ahora);
        Task<ServiceResult<FinDelDiaDto>> FinalizarDiaAsync(Guid userId, Guid businessId, DateTime ahora);
        Task<ServiceResult<FinDelDiaDto>> ReabrirDiaAsync(Guid userId, Guid businessId, DateTime ahora);
        Task<List<UserScheduleExceptionResponseDto>> GetExceptionsAsync(Guid userId, DateTime from);
        Task<ServiceResult<UserScheduleExceptionResponseDto>> AddExceptionAsync(Guid userId, Guid businessId, UserScheduleExceptionCreateDto dto);
        Task<ServiceResult<bool>> DeleteExceptionAsync(Guid userId, Guid exceptionId);
    }
}
