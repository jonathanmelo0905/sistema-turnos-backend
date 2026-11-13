using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class BusinessScheduleService : IBusinessScheduleService
    {
        private readonly AgendaProDbContext _context;
        private readonly ILogger<BusinessScheduleService> _logger;

        public BusinessScheduleService(AgendaProDbContext context, ILogger<BusinessScheduleService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<ServiceResult<BusinessScheduleResponseDto>> GetScheduleAsync(Guid businessId)
        {
            var businessExists = await _context.Businesses.AnyAsync(b => b.BusinessId == businessId);
            if (!businessExists)
                return ServiceResult<BusinessScheduleResponseDto>.NotFound("El negocio especificado no existe.");

            var days = await _context.BusinessSchedules
                .Where(bs => bs.BusinessId == businessId)
                .OrderBy(bs => bs.DayOfWeek)
                .Select(bs => new BusinessScheduleDayDto
                {
                    DayOfWeek = bs.DayOfWeek,
                    IsOpen = bs.IsOpen,
                    OpenTime = bs.OpenTime,
                    CloseTime = bs.CloseTime
                })
                .ToListAsync();

            return ServiceResult<BusinessScheduleResponseDto>.Ok(new BusinessScheduleResponseDto
            {
                BusinessId = businessId,
                Days = days,
                ClosedOnHolidays = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstAsync()
            });
        }

        public async Task<ServiceResult<BusinessScheduleResponseDto>> UpdateScheduleAsync(Guid businessId, BusinessScheduleUpdateDto dto)
        {
            var businessExists = await _context.Businesses.AnyAsync(b => b.BusinessId == businessId);
            if (!businessExists)
                return ServiceResult<BusinessScheduleResponseDto>.NotFound("El negocio especificado no existe.");

            var daysOfWeek = dto.Days.Select(d => d.DayOfWeek).ToList();
            if (daysOfWeek.Distinct().Count() != 7 || !Enumerable.Range(1, 7).All(d => daysOfWeek.Contains((byte)d)))
                return ServiceResult<BusinessScheduleResponseDto>.BadRequest("El horario debe incluir exactamente los 7 días de la semana (1 a 7), sin duplicados.");

            foreach (var day in dto.Days)
            {
                if (day.IsOpen && (string.IsNullOrWhiteSpace(day.OpenTime) || string.IsNullOrWhiteSpace(day.CloseTime)))
                    return ServiceResult<BusinessScheduleResponseDto>.BadRequest($"El día {day.DayOfWeek} está marcado como abierto pero falta OpenTime o CloseTime.");
            }

            var existing = await _context.BusinessSchedules
                .Where(bs => bs.BusinessId == businessId)
                .ToListAsync();

            _context.BusinessSchedules.RemoveRange(existing);

            var newSchedule = dto.Days.Select(d => new BusinessSchedule
            {
                ScheduleId = Guid.NewGuid(),
                BusinessId = businessId,
                DayOfWeek = d.DayOfWeek,
                IsOpen = d.IsOpen,
                OpenTime = d.IsOpen ? d.OpenTime : null,
                CloseTime = d.IsOpen ? d.CloseTime : null
            }).ToList();

            _context.BusinessSchedules.AddRange(newSchedule);

            var business = await _context.Businesses.FirstAsync(b => b.BusinessId == businessId);
            var reglaCambio = dto.ClosedOnHolidays.HasValue && dto.ClosedOnHolidays.Value != business.ClosedOnHolidays;
            if (dto.ClosedOnHolidays.HasValue) business.ClosedOnHolidays = dto.ClosedOnHolidays.Value;

            // Festivos puntuales (solo desde hoy: los pasados quedan como estaban)
            if (dto.Holidays != null || reglaCambio)
            {
                var hoy = DateTime.Today;
                foreach (var h in dto.Holidays ?? new())
                    if (FestivosColombia.De(h.Date) == null)
                        return ServiceResult<BusinessScheduleResponseDto>.BadRequest($"El {h.Date:dd/MM/yyyy} no es festivo en Colombia.");

                var futuras = await _context.BusinessHolidayOverrides
                    .Where(o => o.BusinessId == businessId && o.Date >= hoy).ToListAsync();
                _context.BusinessHolidayOverrides.RemoveRange(futuras);
                // Solo se guardan las diferencias con la regla general
                foreach (var h in (dto.Holidays ?? new()).Where(h => h.Date.Date >= hoy && h.Open == business.ClosedOnHolidays)
                             .GroupBy(h => h.Date.Date).Select(g => g.Last()))
                    _context.BusinessHolidayOverrides.Add(new BusinessHolidayOverride
                    {
                        OverrideId = Guid.NewGuid(),
                        BusinessId = businessId,
                        Date = h.Date.Date,
                        Open = h.Open
                    });
            }

            await _context.SaveChangesAsync();

            _logger.LogInformation("Horario semanal del negocio {BusinessId} actualizado.", businessId);

            return ServiceResult<BusinessScheduleResponseDto>.Ok(new BusinessScheduleResponseDto
            {
                BusinessId = businessId,
                Days = newSchedule
                    .OrderBy(d => d.DayOfWeek)
                    .Select(d => new BusinessScheduleDayDto
                    {
                        DayOfWeek = d.DayOfWeek,
                        IsOpen = d.IsOpen,
                        OpenTime = d.OpenTime,
                        CloseTime = d.CloseTime
                    }).ToList(),
                ClosedOnHolidays = business.ClosedOnHolidays
            });
        }
    }
}
