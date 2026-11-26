using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Jornada del equipo: horario de la empresa o propio, propuestas con aprobación, almuerzo y "Finalizar mi día"
    public partial class SchedulesService
    {
        // Guarda la semana completa validando cada día contra el horario de la empresa y el almuerzo del equipo.
        // - Sigue el horario de la empresa: la jornada es la de la empresa; de lo enviado solo cuenta el almuerzo.
        // - Horario propio: quien gestiona el equipo (o lo cambia para otra persona) lo aplica de una vez; la propia
        //   persona sin ese permiso lo propone y rige el anterior hasta que la empresa lo apruebe.
        public async Task<ServiceResult<GuardarSemanaResultDto>> SaveWeekAsync(Guid userId, Guid businessId, WeeklyScheduleDto dto, bool gestiona, Guid porUsuario)
        {
            if (dto.Days.Select(d => d.DayOfWeek).Distinct().Count() != 7 || dto.Days.Any(d => d.DayOfWeek is < 1 or > 7))
                return ServiceResult<GuardarSemanaResultDto>.BadRequest("Se deben enviar los 7 días de la semana (1 a 7).");

            var persona = await _context.Users.AsNoTracking().Where(u => u.UserId == userId && u.BusinessId == businessId)
                .Select(u => new { u.Name, u.FollowsBusinessSchedule, u.FlexibleLunch }).FirstOrDefaultAsync();
            if (persona == null) return ServiceResult<GuardarSemanaResultDto>.BadRequest("La persona no es de tu empresa.");
            var empresa = await _context.BusinessSchedules.AsNoTracking()
                .Where(b => b.BusinessId == businessId)
                .ToDictionaryAsync(b => b.DayOfWeek);
            var almuerzo = await AlmuerzoAsync(businessId);

            var dias = persona.FollowsBusinessSchedule
                ? dto.Days.Select(d => DiaDeEmpresa(d, empresa.GetValueOrDefault(d.DayOfWeek))).ToList()
                : dto.Days;
            // Almuerzo variable: la semana no lleva pausa (cada día la marca en Inicio)
            if (persona.FlexibleLunch && await _context.Businesses.AnyAsync(b => b.BusinessId == businessId && b.FlexibleLunch))
                foreach (var d in dias) { d.BreakStart = null; d.BreakEnd = null; }
            foreach (var d in dias.Where(d => d.IsAvailable))
            {
                var error = ValidarDia(d, empresa, almuerzo.Min, almuerzo.Max);
                if (error != null) return ServiceResult<GuardarSemanaResultDto>.BadRequest(error);
            }

            var propia = userId == porUsuario;
            if (!persona.FollowsBusinessSchedule && propia && !gestiona)
            {
                // Propuesta: reemplaza la pendiente anterior y avisa a quien gestiona el equipo
                var pendientes = await _context.UserScheduleProposals
                    .Where(p => p.UserId == userId && p.Status == TimeOffStatus.Pending).ToListAsync();
                foreach (var p in pendientes)
                {
                    p.Status = TimeOffStatus.Cancelled; p.ReviewNote = "Reemplazada por una propuesta nueva"; p.ReviewedAt = DateTime.UtcNow;
                }
                var propuesta = new UserScheduleProposal
                {
                    ProposalId = Guid.NewGuid(),
                    BusinessId = businessId,
                    UserId = userId,
                    DaysJson = System.Text.Json.JsonSerializer.Serialize(dias.OrderBy(d => d.DayOfWeek).Select(Normalizado).ToList())
                };
                _context.UserScheduleProposals.Add(propuesta);
                await _notify.NotifyAsync(businessId, await _notify.WithPermissionAsync(businessId, PermissionCodes.CollaboratorsManage),
                    NotificationTypes.ScheduleProposed, $"{persona.Name} propone una nueva jornada",
                    "Revísala en Horario de la empresa › Jornadas por aprobar.", "horario-empresa?tab=aprobar", null, userId);
                await _context.SaveChangesAsync();
                _logger.LogInformation("Jornada propuesta {ProposalId} por {UserId}.", propuesta.ProposalId, userId);
                return ServiceResult<GuardarSemanaResultDto>.Ok(new GuardarSemanaResultDto
                {
                    Days = await GetWeeklyScheduleAsync(userId),
                    PendingApproval = true,
                    Proposal = (await PropuestasAsync(businessId, userId, soloPendientes: true)).FirstOrDefault()
                });
            }

            await AplicarSemanaAsync(userId, dias);
            // Lo aplicó la empresa: una propuesta pendiente de la persona queda sin efecto
            foreach (var p in await _context.UserScheduleProposals.Where(p => p.UserId == userId && p.Status == TimeOffStatus.Pending).ToListAsync())
            {
                p.Status = TimeOffStatus.Cancelled; p.ReviewNote = "La empresa cambió la jornada directamente"; p.ReviewedAt = DateTime.UtcNow; p.ReviewedByUserId = porUsuario;
            }
            await _context.SaveChangesAsync();
            _logger.LogInformation("Horario semanal guardado para usuario {UserId}.", userId);
            return ServiceResult<GuardarSemanaResultDto>.Ok(new GuardarSemanaResultDto { Days = await GetWeeklyScheduleAsync(userId) });
        }

        // Guardado de un solo día: arma la semana con lo vigente y pasa por las mismas reglas
        public async Task<ServiceResult<GuardarSemanaResultDto>> UpsertScheduleAsync(Guid userId, Guid businessId, UserScheduleDto dto, bool gestiona, Guid porUsuario)
        {
            if (dto.DayOfWeek is < 1 or > 7)
                return ServiceResult<GuardarSemanaResultDto>.BadRequest("El día debe ir de 1 (lunes) a 7 (domingo).");
            var vigente = await GetWeeklyScheduleAsync(userId);
            var semana = Enumerable.Range(1, 7).Select(i =>
            {
                if (i == dto.DayOfWeek)
                    return new ScheduleDayDto { DayOfWeek = dto.DayOfWeek, IsAvailable = dto.IsAvailable, StartTime = dto.StartTime, EndTime = dto.EndTime, BreakStart = dto.BreakStart, BreakEnd = dto.BreakEnd };
                var v = vigente.FirstOrDefault(x => x.DayOfWeek == i);
                return new ScheduleDayDto { DayOfWeek = (byte)i, IsAvailable = v?.IsAvailable ?? false, StartTime = v?.StartTime, EndTime = v?.EndTime, BreakStart = v?.BreakStart, BreakEnd = v?.BreakEnd };
            }).ToList();
            return await SaveWeekAsync(userId, businessId, new WeeklyScheduleDto { Days = semana }, gestiona, porUsuario);
        }

        private async Task AplicarSemanaAsync(Guid userId, IEnumerable<ScheduleDayDto> dias)
        {
            var existentes = await _context.UserSchedules.Where(s => s.UserId == userId).ToListAsync();
            foreach (var d in dias)
            {
                var fila = existentes.FirstOrDefault(s => s.DayOfWeek == d.DayOfWeek);
                if (fila == null)
                {
                    fila = new UserSchedule { ScheduleId = Guid.NewGuid(), UserId = userId, DayOfWeek = d.DayOfWeek };
                    _context.UserSchedules.Add(fila);
                    existentes.Add(fila);
                }
                fila.IsAvailable = d.IsAvailable;
                fila.StartTime = d.IsAvailable ? Norm(d.StartTime) : null;
                fila.EndTime = d.IsAvailable ? Norm(d.EndTime) : null;
                fila.BreakStart = d.IsAvailable ? Norm(d.BreakStart) : null;
                fila.BreakEnd = d.IsAvailable ? Norm(d.BreakEnd) : null;
            }
        }

        // Día de quien sigue el horario de la empresa: jornada = empresa; de lo enviado solo el almuerzo
        private static ScheduleDayDto DiaDeEmpresa(ScheduleDayDto d, BusinessSchedule? b)
        {
            var abre = b != null && b.IsOpen && TryTime(b.OpenTime, out var a) && TryTime(b.CloseTime, out var c) && a < c;
            return new ScheduleDayDto
            {
                DayOfWeek = d.DayOfWeek,
                IsAvailable = abre,
                StartTime = abre ? b!.OpenTime : null,
                EndTime = abre ? b!.CloseTime : null,
                BreakStart = abre ? d.BreakStart : null,
                BreakEnd = abre ? d.BreakEnd : null
            };
        }

        private static ScheduleDayDto Normalizado(ScheduleDayDto d) => new()
        {
            DayOfWeek = d.DayOfWeek,
            IsAvailable = d.IsAvailable,
            StartTime = d.IsAvailable ? Norm(d.StartTime) : null,
            EndTime = d.IsAvailable ? Norm(d.EndTime) : null,
            BreakStart = d.IsAvailable ? Norm(d.BreakStart) : null,
            BreakEnd = d.IsAvailable ? Norm(d.BreakEnd) : null
        };

        private async Task<(int? Min, int? Max)> AlmuerzoAsync(Guid businessId)
        {
            var a = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)
                .Select(b => new { b.LunchMinMin, b.LunchMaxMin }).FirstAsync();
            return (a.LunchMinMin, a.LunchMaxMin);
        }

        // ---- Horario de la empresa o propio, propuestas y aprobación ----

        public async Task<HorarioPersonaInfoDto> InfoAsync(Guid userId, Guid businessId, bool gestiona, Guid porUsuario)
        {
            var sigue = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.FollowsBusinessSchedule).FirstOrDefaultAsync();
            var almuerzo = await AlmuerzoAsync(businessId);
            var ultima = (await PropuestasAsync(businessId, userId, soloPendientes: false, limite: 1)).FirstOrDefault();
            var empresa = await _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId)
                .Select(b => new { b.FlexibleLunch, b.LunchWindowStart, b.LunchWindowEnd }).FirstAsync();
            var flexible = await _context.Users.AsNoTracking().Where(u => u.UserId == userId).Select(u => u.FlexibleLunch).FirstOrDefaultAsync();
            return new HorarioPersonaInfoDto
            {
                FollowsBusinessSchedule = sigue,
                LunchMinMin = almuerzo.Min,
                LunchMaxMin = almuerzo.Max,
                BusinessFlexibleLunch = empresa.FlexibleLunch,
                FlexibleLunch = flexible,
                LunchWindowStart = empresa.LunchWindowStart,
                LunchWindowEnd = empresa.LunchWindowEnd,
                RequiresApproval = !sigue && userId == porUsuario && !gestiona,
                LastProposal = ultima is { Status: TimeOffStatus.Pending or TimeOffStatus.Rejected } ? ultima : null
            };
        }

        // Cambia entre "sigue el horario de la empresa" y "horario propio". Al pasar a seguirlo, la jornada se
        // iguala a la de la empresa (conserva el almuerzo si cabe); al pasar a propio, se queda la misma como aprobada.
        public async Task<ServiceResult<HorarioPersonaInfoDto>> SetModeAsync(Guid userId, Guid businessId, bool sigue, Guid porUsuario)
        {
            var user = await _context.Users.FirstOrDefaultAsync(u => u.UserId == userId && u.BusinessId == businessId);
            if (user == null) return ServiceResult<HorarioPersonaInfoDto>.NotFound("No se encontró la persona.");
            user.FollowsBusinessSchedule = sigue;
            if (sigue)
            {
                await SincronizarConEmpresaAsync(new[] { userId }, businessId);
                foreach (var p in await _context.UserScheduleProposals.Where(p => p.UserId == userId && p.Status == TimeOffStatus.Pending).ToListAsync())
                {
                    p.Status = TimeOffStatus.Cancelled; p.ReviewNote = "Ahora sigue el horario de la empresa"; p.ReviewedAt = DateTime.UtcNow; p.ReviewedByUserId = porUsuario;
                }
            }
            await _context.SaveChangesAsync();
            return ServiceResult<HorarioPersonaInfoDto>.Ok(await InfoAsync(userId, businessId, true, porUsuario));
        }

        /// <summary>
        /// Iguala la jornada de quienes siguen el horario de la empresa (o de userIds): cada día que abre, entrada y
        /// salida de la empresa; el almuerzo se conserva si cabe dentro (si no, se quita). No guarda: lo hace quien llama.
        /// </summary>
        public async Task<int> SincronizarConEmpresaAsync(IEnumerable<Guid>? userIds, Guid businessId)
        {
            var ids = userIds?.ToList();
            var personas = ids ?? await _context.Users
                .Where(u => u.BusinessId == businessId && u.FollowsBusinessSchedule).Select(u => u.UserId).ToListAsync();
            if (personas.Count == 0) return 0;
            var empresa = await _context.BusinessSchedules.AsNoTracking().Where(b => b.BusinessId == businessId).ToDictionaryAsync(b => b.DayOfWeek);
            // Lo agregado en esta misma operación (el horario de la empresa recién reemplazado) manda
            foreach (var e in _context.ChangeTracker.Entries<BusinessSchedule>().Where(e => e.State == EntityState.Added && e.Entity.BusinessId == businessId))
                empresa[e.Entity.DayOfWeek] = e.Entity;
            var filas = await _context.UserSchedules.Where(s => personas.Contains(s.UserId)).ToListAsync();
            var cambios = 0;
            foreach (var u in personas)
                for (byte dow = 1; dow <= 7; dow++)
                {
                    var f = filas.FirstOrDefault(x => x.UserId == u && x.DayOfWeek == dow);
                    if (f == null)
                    {
                        f = new UserSchedule { ScheduleId = Guid.NewGuid(), UserId = u, DayOfWeek = dow };
                        _context.UserSchedules.Add(f);
                    }
                    var d = DiaDeEmpresa(new ScheduleDayDto { DayOfWeek = dow, BreakStart = f.BreakStart, BreakEnd = f.BreakEnd }, empresa.GetValueOrDefault(dow));
                    if (d.IsAvailable && TryTime(d.StartTime, out var ini) && TryTime(d.EndTime, out var fin)
                        && (!TryTime(d.BreakStart, out var p1) || !TryTime(d.BreakEnd, out var p2) || p1 <= ini || p2 >= fin || p1 >= p2))
                        d.BreakStart = d.BreakEnd = null;
                    var antes = (f.IsAvailable, f.StartTime, f.EndTime, f.BreakStart, f.BreakEnd);
                    f.IsAvailable = d.IsAvailable;
                    f.StartTime = Norm(d.StartTime);
                    f.EndTime = Norm(d.EndTime);
                    f.BreakStart = Norm(d.BreakStart);
                    f.BreakEnd = Norm(d.BreakEnd);
                    if (antes != (f.IsAvailable, f.StartTime, f.EndTime, f.BreakStart, f.BreakEnd)) cambios++;
                }
            return cambios;
        }

        public async Task<List<ScheduleProposalDto>> PropuestasAsync(Guid businessId, Guid? userId, bool soloPendientes, int limite = 100)
        {
            var q = _context.UserScheduleProposals.AsNoTracking().Where(p => p.BusinessId == businessId);
            if (userId.HasValue) q = q.Where(p => p.UserId == userId.Value);
            if (soloPendientes) q = q.Where(p => p.Status == TimeOffStatus.Pending);
            var filas = await q.OrderByDescending(p => p.CreatedAt).Take(limite)
                .Select(p => new { p, p.User.Name, p.User.PhotoUrl }).ToListAsync();
            var revisores = filas.Where(f => f.p.ReviewedByUserId.HasValue).Select(f => f.p.ReviewedByUserId!.Value).Distinct().ToList();
            var nombres = await _context.Users.AsNoTracking().Where(u => revisores.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.Name);
            var r = new List<ScheduleProposalDto>();
            foreach (var f in filas)
                r.Add(new ScheduleProposalDto
                {
                    ProposalId = f.p.ProposalId,
                    UserId = f.p.UserId,
                    UserName = f.Name,
                    UserPhotoUrl = f.PhotoUrl,
                    Status = f.p.Status,
                    CreatedAt = f.p.CreatedAt,
                    ReviewedAt = f.p.ReviewedAt,
                    ReviewedByName = f.p.ReviewedByUserId.HasValue ? nombres.GetValueOrDefault(f.p.ReviewedByUserId.Value) : null,
                    ReviewNote = f.p.ReviewNote,
                    Days = System.Text.Json.JsonSerializer.Deserialize<List<ScheduleDayDto>>(f.p.DaysJson) ?? new(),
                    Current = await GetWeeklyScheduleAsync(f.p.UserId)
                });
            return r;
        }

        public async Task<ServiceResult<ScheduleProposalDto>> RevisarPropuestaAsync(Guid businessId, Guid proposalId, Guid revisor, ReviewProposalDto dto)
        {
            var p = await _context.UserScheduleProposals.FirstOrDefaultAsync(x => x.ProposalId == proposalId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<ScheduleProposalDto>.NotFound("No se encontró la propuesta.");
            if (p.Status != TimeOffStatus.Pending) return ServiceResult<ScheduleProposalDto>.Conflict("Esa propuesta ya fue revisada.");
            if (p.UserId == revisor) return ServiceResult<ScheduleProposalDto>.BadRequest("No puedes aprobar tu propia jornada.");

            if (dto.Approve)
            {
                // Se revalida contra el horario actual de la empresa (pudo cambiar después de proponerla)
                var dias = System.Text.Json.JsonSerializer.Deserialize<List<ScheduleDayDto>>(p.DaysJson) ?? new();
                var empresa = await _context.BusinessSchedules.AsNoTracking().Where(b => b.BusinessId == businessId).ToDictionaryAsync(b => b.DayOfWeek);
                var almuerzo = await AlmuerzoAsync(businessId);
                foreach (var d in dias.Where(d => d.IsAvailable))
                    if (ValidarDia(d, empresa, almuerzo.Min, almuerzo.Max) is { } error)
                        return ServiceResult<ScheduleProposalDto>.BadRequest($"Ya no se puede aprobar: {error} Pide a la persona que la ajuste.");
                await AplicarSemanaAsync(p.UserId, dias);
            }
            p.Status = dto.Approve ? TimeOffStatus.Approved : TimeOffStatus.Rejected;
            p.ReviewedAt = DateTime.UtcNow;
            p.ReviewedByUserId = revisor;
            p.ReviewNote = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim();
            await _notify.NotifyAsync(businessId, new[] { p.UserId }, NotificationTypes.ScheduleReviewed,
                dto.Approve ? "Aprobaron tu nueva jornada" : "No aprobaron tu nueva jornada",
                dto.Approve ? "Ya rige desde hoy." : (p.ReviewNote is { } n ? $"«{n}»" : "Sigue la jornada anterior."), "agenda-laboral", null, revisor);
            await _context.SaveChangesAsync();
            return ServiceResult<ScheduleProposalDto>.Ok((await PropuestasAsync(businessId, p.UserId, false, 1)).First());
        }

        // La persona retira su propuesta pendiente
        public async Task<ServiceResult<bool>> RetirarPropuestaAsync(Guid userId, Guid proposalId)
        {
            var p = await _context.UserScheduleProposals.FirstOrDefaultAsync(x => x.ProposalId == proposalId && x.UserId == userId);
            if (p == null) return ServiceResult.NotFound("No se encontró la propuesta.");
            if (p.Status != TimeOffStatus.Pending) return ServiceResult.Conflict("Esa propuesta ya fue revisada.");
            p.Status = TimeOffStatus.Cancelled; p.ReviewedAt = DateTime.UtcNow; p.ReviewNote = "La retiró la persona";
            await _context.SaveChangesAsync();
            return ServiceResult.Ok();
        }

        // ---- Finalizar mi día ----

        public async Task<FinDelDiaDto> FinDelDiaAsync(Guid userId, Guid businessId, DateTime ahora)
        {
            var hoy = ahora.Date;
            var fin = await _context.UserDayEnds.AsNoTracking()
                .Where(d => d.UserId == userId && d.Date == hoy && d.UndoneAt == null)
                .OrderByDescending(d => d.CreatedAt).FirstOrDefaultAsync();
            var dia = await DiaEmpresa.DeAsync(_context, businessId, hoy);
            var sigue = await _context.Users.AsNoTracking().Where(x => x.UserId == userId).Select(x => x.FollowsBusinessSchedule).FirstAsync();
            var dow = DiaEmpresa.DiaSemana(hoy);
            var h = await _context.UserSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.DayOfWeek == dow);
            var trabaja = dia.Jornada(userId, sigue, h) != null
                || await _context.UserScheduleExceptions.AnyAsync(e => e.UserId == userId && e.Date == hoy && e.IsAvailable);
            return new FinDelDiaDto { Date = hoy, Ended = fin != null, EndedAt = fin?.EndedAt, WorksToday = trabaja };
        }

        // Turnos que le quedan hoy desde "ahora" (sin empezar y sin cerrar): impiden finalizar el día
        public async Task<List<TurnoAfectadoDto>> TurnosRestantesAsync(Guid userId, DateTime ahora)
        {
            var manana = ahora.Date.AddDays(1);
            return await _context.Appointments.AsNoTracking()
                .Where(a => a.UserId == userId && a.DateTimeEnd > ahora && a.DateTimeStart < manana
                    && (a.Status == AppointmentStatus.Pending || a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.PendingOutOfHours))
                .OrderBy(a => a.DateTimeStart)
                .Select(a => new TurnoAfectadoDto
                {
                    AppointmentId = a.AppointmentId, Start = a.DateTimeStart, End = a.DateTimeEnd, Status = a.Status,
                    ClientName = a.Client.Name, ServiceName = a.Service.Name, UserId = a.UserId, UserName = a.User.Name
                }).ToListAsync();
        }

        public async Task<ServiceResult<FinDelDiaDto>> FinalizarDiaAsync(Guid userId, Guid businessId, DateTime ahora)
        {
            ahora = DateTime.SpecifyKind(ahora, DateTimeKind.Unspecified);
            var estado = await FinDelDiaAsync(userId, businessId, ahora);
            if (estado.Ended) return ServiceResult<FinDelDiaDto>.Ok(estado);
            _context.UserDayEnds.Add(new UserDayEnd
            {
                DayEndId = Guid.NewGuid(), BusinessId = businessId, UserId = userId, Date = ahora.Date,
                EndedAt = new DateTime(ahora.Year, ahora.Month, ahora.Day, ahora.Hour, ahora.Minute, 0)
            });
            await _context.SaveChangesAsync();
            _logger.LogInformation("{UserId} finalizó su día a las {Hora}.", userId, ahora);
            return ServiceResult<FinDelDiaDto>.Ok(await FinDelDiaAsync(userId, businessId, ahora));
        }

        public async Task<ServiceResult<FinDelDiaDto>> ReabrirDiaAsync(Guid userId, Guid businessId, DateTime ahora)
        {
            var hoy = ahora.Date;
            foreach (var d in await _context.UserDayEnds.Where(d => d.UserId == userId && d.Date == hoy && d.UndoneAt == null).ToListAsync())
                d.UndoneAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return ServiceResult<FinDelDiaDto>.Ok(await FinDelDiaAsync(userId, businessId, ahora));
        }

        public static string Duracion(int min) =>
            min % 60 == 0 ? (min == 60 ? "1 hora" : $"{min / 60} horas") : min < 60 ? $"{min} min" : $"{min / 60} h {min % 60} min";
    }
}
