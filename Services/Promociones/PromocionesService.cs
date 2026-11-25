using System.Globalization;
using System.Text.RegularExpressions;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using AgendaApp.Services.Contabilidad;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Promociones
{
    // Promociones P2 (docs/PROMOCIONES.md, REGLAS-CONTABLES §12.1). Administra las promociones, decide cuáles aplican
    // a un turno (ResolverAsync), toma el cupo con un UPDATE condicional y registra o libera los usos.
    // Lo que corre dentro de una reserva (Resolver, TomarCupo, RegistrarUso, Liberar) usa la transacción y el
    // bloqueo de empresa de quien llama: aquí no se abre ninguna.
    public interface IPromocionesService
    {
        Task<List<PromotionDto>> ListAsync(Guid businessId);
        Task<PromotionDto?> GetAsync(Guid businessId, Guid id);
        Task<PromotionRedemptionsPageDto> RedemptionsAsync(Guid businessId, Guid id, int page, int size);
        Task<ServiceResult<PromotionDto>> CreateAsync(Guid businessId, Guid userId, PromotionSaveDto dto);
        Task<ServiceResult<PromotionDto>> UpdateAsync(Guid businessId, Guid id, Guid userId, PromotionSaveDto dto);
        Task<ServiceResult<bool>> DeleteAsync(Guid businessId, Guid id, Guid userId);
        Task<PromotionCheckResultDto> CheckAsync(Guid businessId, string channel, PromotionCheckDto dto, Guid? clientId);
        Task<List<PublicPromotionDto>> PublicAsync(Guid businessId);

        Task<PromocionesService.Resolucion> ResolverAsync(PromocionesService.Contexto c);
        Task<bool> TomarCupoAsync(Guid promotionId);
        void RegistrarUso(Guid businessId, Guid promotionId, Guid appointmentId, Guid clientId, decimal amount, string channel, Guid? byUserId);
        Task<List<string>> LiberarAsync(Guid appointmentId, Guid? byUserId, string motivo);
        Task ActualizarMontoAsync(Guid appointmentId, decimal amount);
        Task<Promotion?> DelTurnoAsync(Guid appointmentId);
        MotorDescuentos.Promocion AlMotor(Promotion p, bool conPrecioMinimo = true);
    }

    public class PromocionesService : IPromocionesService
    {
        private static readonly CultureInfo EsCo = new("es-CO");
        private static readonly Regex FormatoCodigo = new("^[A-Z0-9-]{3,30}$", RegexOptions.Compiled);
        private readonly AgendaProDbContext _context;
        private readonly IAuditoria _audit;
        private readonly IValleyService _valley;

        public PromocionesService(AgendaProDbContext context, IAuditoria audit, IValleyService valley)
        {
            _context = context;
            _audit = audit;
            _valley = valley;
        }

        public static string? Normalizar(string? code) =>
            string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();

        // ------------------------------------------------------------------ Administración

        public async Task<List<PromotionDto>> ListAsync(Guid businessId)
        {
            var promos = await Consulta(businessId).OrderByDescending(p => p.CreatedAt).ToListAsync();
            var totales = await TotalesAsync(businessId, null);
            var nombres = await NombresClientesAsync(promos);
            return promos.Select(p => ADto(p, totales, nombres)).ToList();
        }

        public async Task<PromotionDto?> GetAsync(Guid businessId, Guid id)
        {
            var p = await Consulta(businessId).FirstOrDefaultAsync(x => x.PromotionId == id);
            return p == null ? null : ADto(p, await TotalesAsync(businessId, id), await NombresClientesAsync(new[] { p }));
        }

        public async Task<PromotionRedemptionsPageDto> RedemptionsAsync(Guid businessId, Guid id, int page, int size)
        {
            size = Math.Clamp(size, 1, 100);
            page = Math.Max(page, 1);
            var q = _context.PromotionRedemptions.AsNoTracking().Where(r => r.BusinessId == businessId && r.PromotionId == id);
            var total = await q.CountAsync();
            var items = await q.OrderByDescending(r => r.CreatedAt).Skip((page - 1) * size).Take(size)
                .Select(r => new PromotionRedemptionDto
                {
                    RedemptionId = r.RedemptionId,
                    AppointmentId = r.AppointmentId,
                    AppointmentStart = _context.Appointments.Where(a => a.AppointmentId == r.AppointmentId).Select(a => a.DateTimeStart).FirstOrDefault(),
                    ServiceName = _context.Appointments.Where(a => a.AppointmentId == r.AppointmentId).Select(a => a.Service.Name).FirstOrDefault(),
                    ClientId = r.ClientId,
                    ClientName = _context.Clients.Where(c => c.ClientId == r.ClientId).Select(c => c.Name).FirstOrDefault(),
                    Amount = r.Amount,
                    Channel = r.Channel,
                    Status = r.Status,
                    ReleasedReason = r.ReleasedReason,
                    CreatedAt = r.CreatedAt,
                    ByName = _context.Users.Where(u => u.UserId == r.CreatedByUserId).Select(u => u.Name).FirstOrDefault()
                }).ToListAsync();
            return new PromotionRedemptionsPageDto { Total = total, Items = items };
        }

        public async Task<ServiceResult<PromotionDto>> CreateAsync(Guid businessId, Guid userId, PromotionSaveDto dto)
        {
            var error = await ValidarAsync(businessId, null, dto);
            if (error != null) return ServiceResult<PromotionDto>.BadRequest(error);

            var p = new Promotion { PromotionId = Guid.NewGuid(), BusinessId = businessId, CreatedByUserId = userId, CreatedAt = DateTime.UtcNow };
            Copiar(p, dto);
            _context.Promotions.Add(p);
            Alcance(p, dto);
            _audit.Registrar(businessId, userId, AuditEntities.Promotion, p.PromotionId, AuditActions.Create, null, null, Foto(p, dto));
            await _context.SaveChangesAsync();
            return ServiceResult<PromotionDto>.Ok((await GetAsync(businessId, p.PromotionId))!);
        }

        public async Task<ServiceResult<PromotionDto>> UpdateAsync(Guid businessId, Guid id, Guid userId, PromotionSaveDto dto)
        {
            var p = await _context.Promotions.Include(x => x.Services).Include(x => x.Categories).Include(x => x.Clients)
                .FirstOrDefaultAsync(x => x.PromotionId == id && x.BusinessId == businessId);
            if (p == null) return ServiceResult<PromotionDto>.NotFound("Promoción no encontrada.");

            var error = await ValidarAsync(businessId, p, dto);
            if (error != null) return ServiceResult<PromotionDto>.BadRequest(error);

            var antes = Foto(p, null);
            var usada = await _context.PromotionRedemptions.AnyAsync(r => r.PromotionId == id);
            if (usada)
            {
                // Decisión 4: con usos solo cambian nombre, descripción, condiciones, fin (hacia adelante), cupo (hacia arriba) y activa
                var cambio = CambioNoPermitido(p, dto);
                if (cambio != null)
                    return ServiceResult<PromotionDto>.BadRequest($"Esta promoción ya se usó: no se puede cambiar {cambio}. Crea una promoción nueva.");
                if (p.EndsOn.HasValue && (dto.EndsOn == null ? false : dto.EndsOn.Value.Date < p.EndsOn.Value))
                    return ServiceResult<PromotionDto>.BadRequest("Esta promoción ya se usó: la fecha de fin solo puede moverse hacia adelante.");
                if (p.EndsOn == null && dto.EndsOn != null)
                    return ServiceResult<PromotionDto>.BadRequest("Esta promoción ya se usó y no tenía fecha de fin: no se le puede poner una.");
                if (p.MaxUses.HasValue && dto.MaxUses.HasValue && dto.MaxUses < p.MaxUses)
                    return ServiceResult<PromotionDto>.BadRequest("Esta promoción ya se usó: el cupo solo puede subir.");
                if (p.MaxUses == null && dto.MaxUses != null)
                    return ServiceResult<PromotionDto>.BadRequest("Esta promoción ya se usó y no tenía cupo: no se le puede poner uno.");
                p.Name = dto.Name.Trim();
                p.Description = Limpio(dto.Description);
                p.Terms = Limpio(dto.Terms);
                p.EndsOn = dto.EndsOn?.Date;
                p.MaxUses = dto.MaxUses;
                p.Active = dto.Active;
            }
            else
            {
                Copiar(p, dto);
                SincronizarAlcance(p, dto);
            }
            p.UpdatedAt = DateTime.UtcNow;
            _audit.Registrar(businessId, userId, AuditEntities.Promotion, p.PromotionId, AuditActions.Update, null, antes, Foto(p, usada ? null : dto));
            await _context.SaveChangesAsync();
            return ServiceResult<PromotionDto>.Ok((await GetAsync(businessId, p.PromotionId))!);
        }

        public async Task<ServiceResult<bool>> DeleteAsync(Guid businessId, Guid id, Guid userId)
        {
            var p = await _context.Promotions.FirstOrDefaultAsync(x => x.PromotionId == id && x.BusinessId == businessId);
            if (p == null) return ServiceResult.NotFound("Promoción no encontrada.");
            if (await _context.PromotionRedemptions.AnyAsync(r => r.PromotionId == id)
                || await _context.AppointmentDiscounts.AnyAsync(d => d.PromotionId == id))
                return ServiceResult.Conflict("Esta promoción ya se usó: no se borra, se desactiva.");
            _audit.Registrar(businessId, userId, AuditEntities.Promotion, p.PromotionId, AuditActions.Void, null, Foto(p, null), null, "Borrada sin usos");
            _context.Promotions.Remove(p);
            await _context.SaveChangesAsync();
            return ServiceResult.Ok();
        }

        // ------------------------------------------------------------------ Aplicación

        public sealed record Contexto(Guid BusinessId, Guid? ClientId, Guid ServiceId, Guid? CategoryId, decimal ListPrice,
            string Channel, DateTime Start, string? Code, Guid? ExcluirTurno = null);

        // Candidatas para el motor. Error solo cuando se escribió un código que no aplica (las automáticas que no
        // aplican se omiten en silencio). PorCodigo: la promoción del código, si es válida.
        public sealed record Resolucion(List<MotorDescuentos.Promocion> Candidatas, string? Error, Promotion? PorCodigo);

        public async Task<Resolucion> ResolverAsync(Contexto c)
        {
            var code = Normalizar(c.Code);
            var promos = await _context.Promotions.AsNoTracking()
                .Include(p => p.Services).Include(p => p.Categories).Include(p => p.Clients)
                .Where(p => p.BusinessId == c.BusinessId && p.Active
                            && (p.Kind == PromotionKinds.Automatic || (code != null && p.Code == code)))
                .ToListAsync();

            var candidatas = new List<MotorDescuentos.Promocion>();
            Promotion? porCodigo = null;
            string? error = null;

            if (code != null)
            {
                porCodigo = promos.FirstOrDefault(p => p.Kind == PromotionKinds.Code && p.Code == code);
                error = porCodigo == null ? "Código no válido." : await MotivoAsync(porCodigo, c);
                if (error != null) porCodigo = null;
                else candidatas.Add(AlMotor(porCodigo));
            }
            foreach (var p in promos.Where(p => p.Kind == PromotionKinds.Automatic))
                if (await MotivoAsync(p, c) == null) candidatas.Add(AlMotor(p));

            return new Resolucion(candidatas, error, porCodigo);
        }

        // Por qué una promoción no aplica a este turno (null = aplica)
        private async Task<string?> MotivoAsync(Promotion p, Contexto c)
        {
            var dia = c.Start.Date;
            var canalOk = c.Channel == PromotionChannels.Web ? p.ChannelWeb : p.ChannelPanel;
            if (!canalOk)
                return c.Channel == PromotionChannels.Web ? "Este código no se puede usar en las reservas en línea." : "Este código solo se puede usar en las reservas en línea.";
            if (dia < p.StartsOn)
                return $"Este código aplica para turnos desde el {p.StartsOn:d 'de' MMMM}.";
            if (p.EndsOn.HasValue && dia > p.EndsOn.Value)
                return "Este código ya no está vigente para esa fecha.";
            if (p.MaxUses.HasValue && p.UsesCount >= p.MaxUses.Value)
                return "Este código ya se agotó.";
            if (!p.AllServices && !p.Services.Any(s => s.ServiceId == c.ServiceId)
                && !(c.CategoryId.HasValue && p.Categories.Any(x => x.CategoryId == c.CategoryId.Value)))
                return "Este código no aplica para este servicio.";
            if (p.MinPrice.HasValue && c.ListPrice < p.MinPrice.Value)
                return $"Este código aplica para servicios desde {p.MinPrice.Value.ToString("C0", EsCo)}.";

            if (p.Clients.Count > 0 && (c.ClientId == null || !p.Clients.Any(x => x.ClientId == c.ClientId.Value)))
                return c.ClientId == null ? "Código no válido." : "Este código no está disponible para este cliente.";
            if (c.ClientId is { } cliente)
            {
                if (p.MaxUsesPerClient.HasValue)
                {
                    var usos = await _context.PromotionRedemptions.CountAsync(r => r.PromotionId == p.PromotionId && r.ClientId == cliente
                        && r.Status == RedemptionStatuses.Active && (c.ExcluirTurno == null || r.AppointmentId != c.ExcluirTurno));
                    if (usos >= p.MaxUsesPerClient.Value)
                        return p.MaxUsesPerClient == 1 ? "Este cliente ya usó este código." : $"Este cliente ya usó este código {usos} veces (el máximo).";
                }
                if (p.NewClientsOnly)
                {
                    var tiene = await _context.Appointments.AnyAsync(a => a.ClientId == cliente
                        && a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.RejectedOutOfHours
                        && (c.ExcluirTurno == null || a.AppointmentId != c.ExcluirTurno));
                    if (tiene) return "Este código es solo para clientes nuevos.";
                }
            }
            return null;
        }

        // Cupo atómico (idea de San Isidro, corregida): solo suma si sigue activa y con cupo. Dentro de la reserva.
        public async Task<bool> TomarCupoAsync(Guid promotionId) =>
            await _context.Database.ExecuteSqlInterpolatedAsync($@"
                UPDATE Promotions SET UsesCount = UsesCount + 1
                WHERE PromotionId = {promotionId} AND Active = 1 AND (MaxUses IS NULL OR UsesCount < MaxUses)") == 1;

        public void RegistrarUso(Guid businessId, Guid promotionId, Guid appointmentId, Guid clientId, decimal amount, string channel, Guid? byUserId) =>
            _context.PromotionRedemptions.Add(new PromotionRedemption
            {
                RedemptionId = Guid.NewGuid(),
                BusinessId = businessId,
                PromotionId = promotionId,
                AppointmentId = appointmentId,
                ClientId = clientId,
                Amount = amount,
                Channel = channel,
                CreatedByUserId = byUserId is { } u && u != Guid.Empty ? u : null,
                CreatedAt = DateTime.UtcNow
            });

        // Libera los usos vigentes del turno (cancelar, rechazar, cambio a un servicio fuera del alcance...).
        // Devuelve los nombres de las promociones liberadas (para el historial del turno).
        public async Task<List<string>> LiberarAsync(Guid appointmentId, Guid? byUserId, string motivo)
        {
            var usos = await _context.PromotionRedemptions.Include(r => r.Promotion)
                .Where(r => r.AppointmentId == appointmentId && r.Status == RedemptionStatuses.Active).ToListAsync();
            foreach (var r in usos)
            {
                r.Status = RedemptionStatuses.Released;
                r.ReleasedAt = DateTime.UtcNow;
                r.ReleasedByUserId = byUserId is { } u && u != Guid.Empty ? u : null;
                r.ReleasedReason = motivo.Length > 120 ? motivo[..120] : motivo;
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE Promotions SET UsesCount = GREATEST(UsesCount - 1, 0) WHERE PromotionId = {r.PromotionId}");
            }
            return usos.Select(r => r.Promotion.Name).ToList();
        }

        public async Task ActualizarMontoAsync(Guid appointmentId, decimal amount)
        {
            var r = await _context.PromotionRedemptions
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.Status == RedemptionStatuses.Active);
            if (r != null) r.Amount = amount;
        }

        // Promoción con uso vigente en el turno (la que se conserva al reprogramar, decisión 3)
        public async Task<Promotion?> DelTurnoAsync(Guid appointmentId) =>
            await _context.Promotions.AsNoTracking().Include(p => p.Services).Include(p => p.Categories)
                .Where(p => _context.PromotionRedemptions.Any(r => r.PromotionId == p.PromotionId
                    && r.AppointmentId == appointmentId && r.Status == RedemptionStatuses.Active))
                .FirstOrDefaultAsync();

        public MotorDescuentos.Promocion AlMotor(Promotion p, bool conPrecioMinimo = true) =>
            new(p.PromotionId, p.DiscountType, p.Value, p.MaxDiscount, p.CombinesWithValley, p.BusinessAbsorbs,
                conPrecioMinimo ? p.MinPrice : null);

        public static bool EnAlcance(Promotion p, Guid serviceId, Guid? categoryId) =>
            p.AllServices || p.Services.Any(s => s.ServiceId == serviceId)
            || (categoryId.HasValue && p.Categories.Any(c => c.CategoryId == categoryId.Value));

        // ------------------------------------------------------------------ Revisar un código

        public async Task<PromotionCheckResultDto> CheckAsync(Guid businessId, string channel, PromotionCheckDto dto, Guid? clientId)
        {
            var service = await _context.Services.AsNoTracking()
                .FirstOrDefaultAsync(s => s.ServiceId == dto.ServiceId && s.BusinessId == businessId && s.Active);
            if (service == null) return new PromotionCheckResultDto { Valid = false, Message = "El servicio no existe." };
            var start = dto.Start ?? FechaColombia.Ahora;
            // A cotizar (REGLAS §5.4): sin promociones ni Horas Valle; en la web no se revela el precio base
            if (service.QuoteOnly)
            {
                var oculto = channel == PromotionChannels.Web ? 0 : service.Price;
                return new PromotionCheckResultDto { Valid = false, ListPrice = oculto, FinalPrice = oculto,
                    Message = "Este servicio es a cotizar: no aplican promociones. El valor se confirma con el negocio." };
            }
            var lista = service.Price;

            var res = await ResolverAsync(new Contexto(businessId, clientId, service.ServiceId, service.CategoryId, lista,
                channel, start, dto.Code));
            var resultado = new PromotionCheckResultDto { ListPrice = lista, FinalPrice = lista };
            if (Normalizar(dto.Code) != null && res.Error != null)
            {
                resultado.Message = res.Error;
                return resultado;
            }

            int? pctValle = dto.Start.HasValue ? (await _valley.QuoteAsync(businessId, dto.Start.Value, service.DurationMin))?.Pct : null;
            var calculo = MotorDescuentos.Calcular(lista, pctValle, res.Candidatas);
            resultado.FinalPrice = calculo.Neto;
            resultado.Discount = calculo.TotalDescuentos;
            resultado.ValleyPct = calculo.PctValle;
            var aplicada = calculo.PromocionAplicada;
            if (res.PorCodigo != null)
            {
                resultado.Valid = true;
                resultado.PromotionId = res.PorCodigo.PromotionId;
                resultado.Name = res.PorCodigo.Name;
                resultado.Terms = res.PorCodigo.Terms;
                if (aplicada == null) resultado.ValleyWins = true;
                else if (aplicada != res.PorCodigo.PromotionId)
                    resultado.Message = "Hay otra promoción que te da un descuento mayor: se aplica esa.";
                if (resultado.ValleyWins) resultado.Message = "A esa hora el descuento de Horas Valle es mayor: se aplica ese.";
            }
            else if (aplicada != null)
            {
                var p = await _context.Promotions.AsNoTracking().FirstAsync(x => x.PromotionId == aplicada);
                resultado.Valid = true;
                resultado.PromotionId = p.PromotionId;
                resultado.Name = p.Name;
                resultado.Terms = p.Terms;
            }
            return resultado;
        }

        public async Task<List<PublicPromotionDto>> PublicAsync(Guid businessId)
        {
            var hoy = FechaColombia.Hoy;
            var promos = await _context.Promotions.AsNoTracking()
                .Include(p => p.Services).Include(p => p.Categories).Include(p => p.Clients)
                .Where(p => p.BusinessId == businessId && p.Active && p.Kind == PromotionKinds.Automatic && p.ChannelWeb
                            && (p.EndsOn == null || p.EndsOn >= hoy) && (p.MaxUses == null || p.UsesCount < p.MaxUses))
                .OrderBy(p => p.StartsOn).ToListAsync();
            var servicios = await _context.Services.AsNoTracking().Where(s => s.BusinessId == businessId && s.Active)
                .Select(s => new { s.ServiceId, s.CategoryId }).ToListAsync();
            return promos.Where(p => p.Clients.Count == 0).Select(p => new PublicPromotionDto
            {
                PromotionId = p.PromotionId,
                Name = p.Name,
                Description = p.Description,
                Terms = p.Terms,
                DiscountType = p.DiscountType,
                Value = p.Value,
                MaxDiscount = p.MaxDiscount,
                StartsOn = p.StartsOn,
                EndsOn = p.EndsOn,
                MinPrice = p.MinPrice,
                NewClientsOnly = p.NewClientsOnly,
                AllServices = p.AllServices,
                ServiceIds = p.AllServices ? new() : servicios.Where(s => EnAlcance(p, s.ServiceId, s.CategoryId)).Select(s => s.ServiceId).ToList()
            }).ToList();
        }

        // ------------------------------------------------------------------ Auxiliares

        private IQueryable<Promotion> Consulta(Guid businessId) =>
            _context.Promotions.AsNoTracking().Include(p => p.Services).Include(p => p.Categories).Include(p => p.Clients)
                .Where(p => p.BusinessId == businessId);

        private async Task<Dictionary<Guid, (decimal Total, bool Usada)>> TotalesAsync(Guid businessId, Guid? id)
        {
            var filas = await _context.PromotionRedemptions.AsNoTracking()
                .Where(r => r.BusinessId == businessId && (id == null || r.PromotionId == id))
                .GroupBy(r => r.PromotionId)
                .Select(g => new { g.Key, Total = g.Where(r => r.Status == RedemptionStatuses.Active).Sum(r => (decimal?)r.Amount) ?? 0 })
                .ToListAsync();
            return filas.ToDictionary(f => f.Key, f => (f.Total, true));
        }

        public static string Estado(Promotion p, DateTime hoy) =>
            !p.Active ? "Inactive"
            : p.EndsOn.HasValue && p.EndsOn.Value < hoy ? "Expired"
            : p.MaxUses.HasValue && p.UsesCount >= p.MaxUses.Value ? "Exhausted"
            : p.StartsOn > hoy ? "Scheduled"
            : "Active";

        private async Task<Dictionary<Guid, string?>> NombresClientesAsync(IEnumerable<Promotion> promos)
        {
            var ids = promos.SelectMany(p => p.Clients.Select(c => c.ClientId)).Distinct().ToList();
            if (ids.Count == 0) return new();
            return await _context.Clients.AsNoTracking().Where(c => ids.Contains(c.ClientId))
                .ToDictionaryAsync(c => c.ClientId, c => c.Name);
        }

        private static PromotionDto ADto(Promotion p, Dictionary<Guid, (decimal Total, bool Usada)> totales, Dictionary<Guid, string?> nombres)
        {
            totales.TryGetValue(p.PromotionId, out var t);
            return new PromotionDto
            {
                PromotionId = p.PromotionId, Name = p.Name, Description = p.Description, Terms = p.Terms, Kind = p.Kind, Code = p.Code,
                DiscountType = p.DiscountType, Value = p.Value, MaxDiscount = p.MaxDiscount, StartsOn = p.StartsOn, EndsOn = p.EndsOn,
                MaxUses = p.MaxUses, UsesCount = p.UsesCount, MaxUsesPerClient = p.MaxUsesPerClient, NewClientsOnly = p.NewClientsOnly,
                MinPrice = p.MinPrice, ChannelWeb = p.ChannelWeb, ChannelPanel = p.ChannelPanel, AllServices = p.AllServices,
                ServiceIds = p.Services.Select(s => s.ServiceId).ToList(), CategoryIds = p.Categories.Select(c => c.CategoryId).ToList(),
                ClientIds = p.Clients.Select(c => c.ClientId).ToList(),
                ClientNames = p.Clients.ToDictionary(c => c.ClientId, c => nombres.GetValueOrDefault(c.ClientId)),
                CombinesWithValley = p.CombinesWithValley,
                BusinessAbsorbs = p.BusinessAbsorbs, Active = p.Active, State = Estado(p, FechaColombia.Hoy),
                DiscountTotal = t.Total, HasRedemptions = t.Usada, CreatedAt = p.CreatedAt
            };
        }

        private async Task<string?> ValidarAsync(Guid businessId, Promotion? actual, PromotionSaveDto dto)
        {
            if (dto.Kind is not (PromotionKinds.Code or PromotionKinds.Automatic)) return "Tipo de promoción no válido.";
            var code = Normalizar(dto.Code);
            if (dto.Kind == PromotionKinds.Code)
            {
                if (code == null) return "Escribe el código promocional.";
                if (!FormatoCodigo.IsMatch(code)) return "El código debe tener de 3 a 30 letras, números o guiones, sin espacios.";
                if (await _context.Promotions.AnyAsync(p => p.BusinessId == businessId && p.Code == code && (actual == null || p.PromotionId != actual.PromotionId)))
                    return "Ya existe una promoción con ese código.";
            }
            if (dto.DiscountType == MotorDescuentos.Porcentaje)
            {
                if (dto.Value < 1 || dto.Value > 100) return "El porcentaje debe estar entre 1 y 100.";
            }
            else if (dto.DiscountType == MotorDescuentos.Monto)
            {
                if (dto.Value <= 0) return "El valor del descuento debe ser mayor que cero.";
                if (dto.MaxDiscount != null) return "El tope solo aplica a los descuentos por porcentaje.";
            }
            else return "Tipo de descuento no válido.";
            if (dto.MaxDiscount is <= 0) return "El tope debe ser mayor que cero.";
            if (dto.MinPrice is < 0) return "El precio mínimo no puede ser negativo.";
            if (dto.StartsOn == default) return "Indica desde qué fecha aplica.";
            if (dto.EndsOn.HasValue && dto.EndsOn.Value.Date < dto.StartsOn.Date) return "La fecha de fin no puede ser anterior a la de inicio.";
            if (dto.MaxUses is < 1) return "El cupo debe ser de al menos 1 uso (vacío = sin límite).";
            if (actual != null && dto.MaxUses.HasValue && dto.MaxUses < actual.UsesCount)
                return $"Ya hay {actual.UsesCount} usos: el cupo no puede ser menor.";
            if (dto.MaxUsesPerClient is < 1) return "El límite por cliente debe ser de al menos 1 (vacío = sin límite).";
            if (!dto.ChannelWeb && !dto.ChannelPanel) return "Elige al menos un canal: web o panel.";
            if (!dto.AllServices)
            {
                if (dto.ServiceIds.Count == 0 && dto.CategoryIds.Count == 0) return "Elige los servicios o categorías a los que aplica.";
                var ids = dto.ServiceIds.Distinct().ToList();
                if (await _context.Services.CountAsync(s => s.BusinessId == businessId && ids.Contains(s.ServiceId)) != ids.Count)
                    return "Hay servicios que no son de esta empresa.";
                var cats = dto.CategoryIds.Distinct().ToList();
                if (await _context.Categories.CountAsync(c => c.BusinessId == businessId && cats.Contains(c.CategoryId)) != cats.Count)
                    return "Hay categorías que no son de esta empresa.";
            }
            var clientes = dto.ClientIds.Distinct().ToList();
            if (clientes.Count > 0 && await _context.Clients.CountAsync(c => c.BusinessId == businessId && clientes.Contains(c.ClientId)) != clientes.Count)
                return "Hay clientes que no son de esta empresa.";
            return null;
        }

        private static string? CambioNoPermitido(Promotion p, PromotionSaveDto d)
        {
            if (p.Kind != d.Kind) return "el tipo de promoción";
            if (p.Code != Normalizar(d.Code)) return "el código";
            if (p.DiscountType != d.DiscountType || p.Value != d.Value || p.MaxDiscount != d.MaxDiscount) return "el descuento";
            if (p.StartsOn != d.StartsOn.Date) return "la fecha de inicio";
            if (p.MaxUsesPerClient != d.MaxUsesPerClient || p.NewClientsOnly != d.NewClientsOnly || p.MinPrice != d.MinPrice) return "las restricciones";
            if (p.ChannelWeb != d.ChannelWeb || p.ChannelPanel != d.ChannelPanel) return "los canales";
            if (p.CombinesWithValley != d.CombinesWithValley || p.BusinessAbsorbs != d.BusinessAbsorbs) return "cómo se combina o quién asume el descuento";
            if (p.AllServices != d.AllServices
                || !p.Services.Select(s => s.ServiceId).ToHashSet().SetEquals(d.AllServices ? Enumerable.Empty<Guid>() : d.ServiceIds)
                || !p.Categories.Select(c => c.CategoryId).ToHashSet().SetEquals(d.AllServices ? Enumerable.Empty<Guid>() : d.CategoryIds))
                return "los servicios a los que aplica";
            if (!p.Clients.Select(c => c.ClientId).ToHashSet().SetEquals(d.ClientIds)) return "los clientes";
            return null;
        }

        private static void Copiar(Promotion p, PromotionSaveDto d)
        {
            p.Name = d.Name.Trim();
            p.Description = Limpio(d.Description);
            p.Terms = Limpio(d.Terms);
            p.Kind = d.Kind;
            p.Code = d.Kind == PromotionKinds.Code ? Normalizar(d.Code) : null;
            p.DiscountType = d.DiscountType;
            p.Value = Dinero.Redondear(d.Value);
            p.MaxDiscount = d.DiscountType == MotorDescuentos.Porcentaje ? Dinero.Redondear(d.MaxDiscount) : null;
            p.StartsOn = d.StartsOn.Date;
            p.EndsOn = d.EndsOn?.Date;
            p.MaxUses = d.MaxUses;
            p.MaxUsesPerClient = d.MaxUsesPerClient;
            p.NewClientsOnly = d.NewClientsOnly;
            p.MinPrice = d.MinPrice is > 0 ? Dinero.Redondear(d.MinPrice) : null;
            p.ChannelWeb = d.ChannelWeb;
            p.ChannelPanel = d.ChannelPanel;
            p.AllServices = d.AllServices;
            p.CombinesWithValley = d.CombinesWithValley;
            p.BusinessAbsorbs = d.BusinessAbsorbs;
            p.Active = d.Active;
        }

        private void Alcance(Promotion p, PromotionSaveDto d)
        {
            if (!d.AllServices)
            {
                foreach (var s in d.ServiceIds.Distinct()) _context.PromotionServices.Add(new PromotionService { PromotionId = p.PromotionId, ServiceId = s });
                foreach (var c in d.CategoryIds.Distinct()) _context.PromotionCategories.Add(new PromotionCategory { PromotionId = p.PromotionId, CategoryId = c });
            }
            foreach (var c in d.ClientIds.Distinct()) _context.PromotionClients.Add(new PromotionClient { PromotionId = p.PromotionId, ClientId = c });
        }

        // Edición sin usos: quita lo que ya no está y agrega lo nuevo (sin borrar y volver a crear la misma clave)
        private void SincronizarAlcance(Promotion p, PromotionSaveDto d)
        {
            var servicios = d.AllServices ? new HashSet<Guid>() : d.ServiceIds.ToHashSet();
            var categorias = d.AllServices ? new HashSet<Guid>() : d.CategoryIds.ToHashSet();
            var clientes = d.ClientIds.ToHashSet();
            _context.PromotionServices.RemoveRange(p.Services.Where(x => !servicios.Contains(x.ServiceId)));
            _context.PromotionCategories.RemoveRange(p.Categories.Where(x => !categorias.Contains(x.CategoryId)));
            _context.PromotionClients.RemoveRange(p.Clients.Where(x => !clientes.Contains(x.ClientId)));
            foreach (var s in servicios.Where(s => !p.Services.Any(x => x.ServiceId == s)))
                _context.PromotionServices.Add(new PromotionService { PromotionId = p.PromotionId, ServiceId = s });
            foreach (var c in categorias.Where(c => !p.Categories.Any(x => x.CategoryId == c)))
                _context.PromotionCategories.Add(new PromotionCategory { PromotionId = p.PromotionId, CategoryId = c });
            foreach (var c in clientes.Where(c => !p.Clients.Any(x => x.ClientId == c)))
                _context.PromotionClients.Add(new PromotionClient { PromotionId = p.PromotionId, ClientId = c });
        }

        private static object Foto(Promotion p, PromotionSaveDto? d) => new
        {
            p.Name, p.Kind, p.Code, p.DiscountType, p.Value, p.MaxDiscount, p.StartsOn, p.EndsOn, p.MaxUses, p.MaxUsesPerClient,
            p.NewClientsOnly, p.MinPrice, p.ChannelWeb, p.ChannelPanel, p.AllServices, p.CombinesWithValley, p.BusinessAbsorbs, p.Active,
            Services = d?.ServiceIds ?? p.Services.Select(s => s.ServiceId).ToList(),
            Categories = d?.CategoryIds ?? p.Categories.Select(c => c.CategoryId).ToList(),
            Clients = (d?.ClientIds ?? p.Clients.Select(c => c.ClientId).ToList()).Count
        };

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
