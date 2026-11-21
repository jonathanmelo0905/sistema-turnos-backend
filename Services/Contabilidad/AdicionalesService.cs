using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Adicionales: catálogo de la empresa (services.manage) y lo que se suma a cada turno al atender o cobrar.
    // El total del turno = precio del servicio + adicionales vigentes. Appointment.Price no se toca.
    public interface IAdicionalesService
    {
        Task<List<ExtraDto>> ListarAsync(Guid businessId);
        Task<ServiceResult<ExtraDto>> GuardarAsync(Guid businessId, Guid? id, ExtraGuardarDto dto);
        Task<ServiceResult<bool>> DesactivarAsync(Guid businessId, Guid id);

        Task<ServiceResult<AdicionalesTurnoDto>> DelTurnoAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar);
        Task<ServiceResult<AdicionalesTurnoDto>> AgregarAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, AdicionalAgregarDto dto);
        Task<ServiceResult<AdicionalesTurnoDto>> AjustarAsync(Guid businessId, Guid appointmentId, Guid lineId, Guid callerId, bool puedeGestionar, AdicionalAjustarDto dto);
        Task<ServiceResult<AdicionalesTurnoDto>> QuitarAsync(Guid businessId, Guid appointmentId, Guid lineId, Guid callerId, bool puedeGestionar);
    }

    public class AdicionalesService : IAdicionalesService
    {
        private const int MaxCantidad = 20;
        private const int MaxVecesLista = 10;
        private readonly AgendaProDbContext _context;
        private readonly IPeriodosCerrados _periodos;
        private readonly AgendaApp.Services.Auditoria.IAuditoria _audit;
        private readonly IBloqueoContable _bloqueo;

        public AdicionalesService(AgendaProDbContext context, IPeriodosCerrados periodos, AgendaApp.Services.Auditoria.IAuditoria audit,
            IBloqueoContable bloqueo)
        {
            _bloqueo = bloqueo;
            _context = context;
            _periodos = periodos;
            _audit = audit;
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string Pesos(decimal v) => CalculoPago.Pesos(v);

        // ──────────────────────────────────────────── Catálogo

        public async Task<List<ExtraDto>> ListarAsync(Guid businessId) =>
            await _context.Extras.AsNoTracking()
                .Where(e => e.BusinessId == businessId)
                .OrderByDescending(e => e.Active).ThenBy(e => e.Name)
                .Select(e => new ExtraDto
                {
                    ExtraId = e.ExtraId, Name = e.Name, Description = e.Description, Price = e.Price, Active = e.Active,
                    AllCategories = e.AllCategories,
                    CategoryIds = e.Categories.Select(c => c.CategoryId).ToList(),
                    CategoryNames = e.Categories.Select(c => c.Category.Name).ToList(),
                    CommissionMode = e.CommissionMode, CommissionPct = e.CommissionPct,
                    TimesSold = _context.AppointmentExtras.Count(x => x.ExtraId == e.ExtraId && x.VoidedAt == null)
                })
                .ToListAsync();

        public async Task<ServiceResult<ExtraDto>> GuardarAsync(Guid businessId, Guid? id, ExtraGuardarDto dto)
        {
            var modo = ExtraCommission.Todos.FirstOrDefault(m => string.Equals(m, dto.CommissionMode?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (modo == null) return ServiceResult<ExtraDto>.BadRequest("Elige cómo se paga la comisión de quien lo vende.");
            if (modo == ExtraCommission.Own && (dto.CommissionPct is not decimal pct || pct < 1 || pct > 100))
                return ServiceResult<ExtraDto>.BadRequest("El porcentaje de comisión debe estar entre 1 y 100.");
            if (dto.Price <= 0) return ServiceResult<ExtraDto>.BadRequest("El precio debe ser mayor a cero.");

            var categorias = dto.AllCategories ? new List<Guid>() : dto.CategoryIds.Distinct().ToList();
            if (!dto.AllCategories)
            {
                if (categorias.Count == 0) return ServiceResult<ExtraDto>.BadRequest("Elige al menos una categoría o marca \"Todas las categorías\".");
                var validas = await _context.Categories.CountAsync(c => c.BusinessId == businessId && categorias.Contains(c.CategoryId));
                if (validas != categorias.Count) return ServiceResult<ExtraDto>.BadRequest("Alguna categoría no pertenece a tu empresa.");
            }

            var nombre = dto.Name.Trim();
            if (await _context.Extras.AnyAsync(e => e.BusinessId == businessId && e.ExtraId != id && e.Name == nombre))
                return ServiceResult<ExtraDto>.Conflict($"Ya existe un adicional llamado \"{nombre}\".");

            Extra extra;
            if (id == null)
            {
                extra = new Extra { ExtraId = Guid.NewGuid(), BusinessId = businessId, CreatedAt = DateTime.UtcNow };
                _context.Extras.Add(extra);
            }
            else
            {
                var guardado = await _context.Extras.Include(e => e.Categories).FirstOrDefaultAsync(e => e.ExtraId == id && e.BusinessId == businessId);
                if (guardado == null) return ServiceResult<ExtraDto>.NotFound("Adicional no encontrado.");
                extra = guardado;
                _context.ExtraCategories.RemoveRange(extra.Categories);
            }

            extra.Name = nombre;
            extra.Description = Limpio(dto.Description);
            extra.Price = Dinero.Redondear(dto.Price);
            extra.Active = dto.Active;
            extra.AllCategories = dto.AllCategories;
            extra.CommissionMode = modo;
            extra.CommissionPct = modo == ExtraCommission.Own ? Math.Round(dto.CommissionPct!.Value, 2) : null;
            foreach (var c in categorias)
                _context.ExtraCategories.Add(new ExtraCategory { ExtraId = extra.ExtraId, CategoryId = c });

            await _context.SaveChangesAsync();
            return ServiceResult<ExtraDto>.Ok((await ListarAsync(businessId)).First(e => e.ExtraId == extra.ExtraId));
        }

        public async Task<ServiceResult<bool>> DesactivarAsync(Guid businessId, Guid id)
        {
            var extra = await _context.Extras.FirstOrDefaultAsync(e => e.ExtraId == id && e.BusinessId == businessId);
            if (extra == null) return ServiceResult.NotFound("Adicional no encontrado.");
            extra.Active = false;
            await _context.SaveChangesAsync();
            return ServiceResult.Ok();
        }

        // ──────────────────────────────────────────── En el turno

        private async Task<bool> PuedeAgregarAsync(Appointment a, Guid callerId, bool puedeGestionar) =>
            puedeGestionar || a.UserId == callerId || await _context.Users.AnyAsync(u => u.UserId == callerId &&
                (u.Role == Roles.Owner || u.UserPermissions.Any(p => p.Permission.Code == PermissionCodes.CollaboratorsManage)));

        // null si se puede editar; si no, el motivo (y el tipo de error)
        private async Task<(string Mensaje, ServiceErrorType Tipo)?> NoEditableAsync(Guid businessId, Appointment a, Guid callerId, bool puedeGestionar)
        {
            if (!await PuedeAgregarAsync(a, callerId, puedeGestionar))
                return ("Solo quien atiende el turno o quien gestiona la contabilidad agrega adicionales.", ServiceErrorType.Unauthorized);
            if (a.Status is not (AppointmentStatus.Completed or AppointmentStatus.InProgress))
                return ("Los adicionales se agregan con el turno en atención o finalizado.", ServiceErrorType.BadRequest);
            if (a.Price == null) return (PrecioHistorico.NoDisponible, ServiceErrorType.Conflict);
            var bloqueo = await _periodos.BloqueoAsync(businessId, a.DateTimeStart)
                          ?? await _periodos.BloqueoAsync(businessId, FechaColombia.Hoy, "Hoy");
            if (bloqueo != null) return (bloqueo, ServiceErrorType.Conflict);
            // Turno pagado completo: los adicionales quedan fijos (con un pago parcial se siguen editando).
            // Para sumar algo más se anula el cobro y se vuelve a cobrar todo (REGLAS-CONTABLES §5, regla 4).
            var pagado = await PagadoAsync(a.AppointmentId);
            if (pagado > 0 && pagado >= (a.Price ?? 0) + await ExtrasVigentesAsync(a.AppointmentId))
                return ("El turno ya está pagado completo: los adicionales quedan fijos. Para sumar algo más, anula primero el cobro.", ServiceErrorType.Conflict);
            return null;
        }

        private static ServiceResult<AdicionalesTurnoDto> Error((string Mensaje, ServiceErrorType Tipo) e) =>
            new() { Error = e.Mensaje, ErrorType = e.Tipo };

        private Task<Appointment?> TurnoAsync(Guid businessId, Guid appointmentId) =>
            _context.Appointments.Include(x => x.Service)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);

        private async Task<decimal> PagadoAsync(Guid appointmentId) =>
            await _context.AppointmentPayments.Where(p => p.AppointmentId == appointmentId && p.VoidedAt == null)
                .SumAsync(p => (decimal?)p.Amount) ?? 0;

        private async Task<decimal> ExtrasVigentesAsync(Guid appointmentId, Guid? exceptoLinea = null) =>
            await _context.AppointmentExtras.Where(x => x.AppointmentId == appointmentId && x.VoidedAt == null && x.AppointmentExtraId != exceptoLinea)
                .SumAsync(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0;

        public async Task<ServiceResult<AdicionalesTurnoDto>> DelTurnoAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar)
        {
            var a = await _context.Appointments.AsNoTracking().Include(x => x.Service)
                .FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.BusinessId == businessId);
            if (a == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Turno no encontrado.");

            var lineas = await _context.AppointmentExtras.AsNoTracking()
                .Where(x => x.AppointmentId == appointmentId && x.VoidedAt == null)
                .OrderBy(x => x.CreatedAt)
                .Select(x => new LineaAdicionalDto
                {
                    AppointmentExtraId = x.AppointmentExtraId, ExtraId = x.ExtraId, Name = x.Name, ListPrice = x.ListPrice,
                    UnitPrice = x.UnitPrice, PriceNote = x.PriceNote, Quantity = x.Quantity, Total = x.UnitPrice * x.Quantity,
                    CreatedAt = x.CreatedAt,
                    AddedByName = _context.Users.Where(u => u.UserId == x.AddedByUserId).Select(u => u.Name).FirstOrDefault()
                })
                .ToListAsync();

            var categoria = a.Service.CategoryId;
            var opciones = await _context.Extras.AsNoTracking()
                .Where(e => e.BusinessId == businessId && e.Active
                            && (e.AllCategories || (categoria != null && e.Categories.Any(c => c.CategoryId == categoria))))
                .Select(e => new OpcionAdicionalDto
                {
                    ExtraId = e.ExtraId, Name = e.Name, Description = e.Description, Price = e.Price,
                    Suggested = !e.AllCategories
                })
                .ToListAsync();

            // Primero los de la categoría del servicio; luego los más vendidos y por nombre
            var vendidos = await _context.AppointmentExtras.AsNoTracking()
                .Where(x => x.BusinessId == businessId && x.VoidedAt == null && x.ExtraId != null)
                .GroupBy(x => x.ExtraId).Select(g => new { Id = g.Key!.Value, N = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.N);
            opciones = opciones
                .OrderByDescending(o => o.Suggested)
                .ThenByDescending(o => vendidos.GetValueOrDefault(o.ExtraId))
                .ThenBy(o => o.Name).ToList();

            var precio = a.Price ?? 0;
            var extras = lineas.Sum(l => l.Total);
            var bloqueo = await NoEditableAsync(businessId, a, callerId, puedeGestionar);
            return ServiceResult<AdicionalesTurnoDto>.Ok(new AdicionalesTurnoDto
            {
                ServicePrice = precio,
                PriceUnavailable = a.Price == null,
                ExtrasTotal = extras,
                Total = precio + extras,
                Paid = await PagadoAsync(appointmentId),
                CanEdit = bloqueo == null,
                Reason = bloqueo?.Mensaje,
                Lines = lineas,
                Options = opciones
            });
        }

        // null si el precio sirve; si no, el motivo
        private static string? ValidarPrecio(decimal lista, decimal precio, string? nota)
        {
            if (precio <= 0) return "El precio debe ser mayor a cero.";
            if (precio > lista * MaxVecesLista) return $"El precio no puede pasar de {MaxVecesLista} veces el de la lista ({Pesos(lista * MaxVecesLista)}).";
            if (precio != lista)
            {
                var n = nota?.Trim() ?? "";
                if (n.Length < 3) return "Cuéntale al negocio por qué cambió el precio (ej. \"Se usó más producto\").";
                if (n.Length > 120) return "El motivo admite hasta 120 caracteres.";
            }
            return null;
        }

        public async Task<ServiceResult<AdicionalesTurnoDto>> AgregarAsync(Guid businessId, Guid appointmentId, Guid callerId, bool puedeGestionar, AdicionalAgregarDto dto)
        {
            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → turno → periodo (NoEditableAsync). Un cierre no toma
            // el turno a medias, y un cobro y un adicional del mismo turno no se cruzan.
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await TurnoAsync(businessId, appointmentId);
            if (a == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Turno no encontrado.");
            if (await NoEditableAsync(businessId, a, callerId, puedeGestionar) is { } e) return Error(e);

            var extra = await _context.Extras.Include(x => x.Categories)
                .FirstOrDefaultAsync(x => x.ExtraId == dto.ExtraId && x.BusinessId == businessId);
            if (extra == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Adicional no encontrado.");
            if (!extra.Active) return ServiceResult<AdicionalesTurnoDto>.BadRequest($"\"{extra.Name}\" está desactivado.");
            if (!extra.AllCategories && !extra.Categories.Any(c => c.CategoryId == a.Service.CategoryId))
                return ServiceResult<AdicionalesTurnoDto>.BadRequest($"\"{extra.Name}\" no se ofrece para {a.Service.Name}.");
            if (dto.Quantity < 1 || dto.Quantity > MaxCantidad)
                return ServiceResult<AdicionalesTurnoDto>.BadRequest($"La cantidad debe estar entre 1 y {MaxCantidad}.");

            var precio = Dinero.Redondear(dto.UnitPrice ?? extra.Price);
            if (ValidarPrecio(extra.Price, precio, dto.PriceNote) is { } m) return ServiceResult<AdicionalesTurnoDto>.BadRequest(m);

            // Si ya está en el turno con el mismo precio, se suma la cantidad (un toque = uno más)
            var existente = await _context.AppointmentExtras.FirstOrDefaultAsync(x => x.AppointmentId == appointmentId && x.VoidedAt == null
                && x.ExtraId == extra.ExtraId && x.UnitPrice == precio);
            var lineaId = existente?.AppointmentExtraId ?? Guid.NewGuid();
            if (existente != null)
            {
                if (existente.Quantity + dto.Quantity > MaxCantidad)
                    return ServiceResult<AdicionalesTurnoDto>.BadRequest($"Máximo {MaxCantidad} de \"{extra.Name}\" en un turno.");
                existente.Quantity += dto.Quantity;
            }
            else
            {
                _context.AppointmentExtras.Add(new AppointmentExtra
                {
                    AppointmentExtraId = lineaId, BusinessId = businessId, AppointmentId = appointmentId, ExtraId = extra.ExtraId,
                    Name = extra.Name, ListPrice = extra.Price, UnitPrice = precio,
                    PriceNote = precio != extra.Price ? dto.PriceNote!.Trim() : null,
                    Quantity = dto.Quantity, CommissionMode = extra.CommissionMode, CommissionPct = extra.CommissionPct,
                    AddedByUserId = callerId, CreatedAt = DateTime.UtcNow
                });
            }
            var texto = (dto.Quantity > 1 ? $"{dto.Quantity} × " : "") + $"{extra.Name} · {Pesos(precio * dto.Quantity)}"
                        + (precio != extra.Price ? $" (lista {Pesos(extra.Price)}: {dto.PriceNote!.Trim()})" : "");
            Historial(appointmentId, "ExtraAdded", callerId, texto);
            _audit.Registrar(businessId, callerId, AuditEntities.Extra, lineaId, AuditActions.Create, precio * dto.Quantity, null,
                new { appointmentId, extra.Name, dto.Quantity, UnitPrice = precio, ListPrice = extra.Price, PriceNote = Limpio(dto.PriceNote) });
            a.UpdatedAt = DateTime.UtcNow;
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await DelTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        public async Task<ServiceResult<AdicionalesTurnoDto>> AjustarAsync(Guid businessId, Guid appointmentId, Guid lineId, Guid callerId, bool puedeGestionar, AdicionalAjustarDto dto)
        {
            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → turno → periodo (NoEditableAsync). Un cierre no toma
            // el turno a medias, y un cobro y un adicional del mismo turno no se cruzan.
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await TurnoAsync(businessId, appointmentId);
            if (a == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Turno no encontrado.");
            if (await NoEditableAsync(businessId, a, callerId, puedeGestionar) is { } e) return Error(e);

            var linea = await _context.AppointmentExtras.FirstOrDefaultAsync(x => x.AppointmentExtraId == lineId && x.AppointmentId == appointmentId && x.VoidedAt == null);
            if (linea == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Ese adicional ya no está en el turno.");
            if (dto.Quantity < 1 || dto.Quantity > MaxCantidad)
                return ServiceResult<AdicionalesTurnoDto>.BadRequest($"La cantidad debe estar entre 1 y {MaxCantidad}.");
            var precio = Dinero.Redondear(dto.UnitPrice);
            if (ValidarPrecio(linea.ListPrice, precio, dto.PriceNote) is { } m) return ServiceResult<AdicionalesTurnoDto>.BadRequest(m);

            var nuevoTotal = (a.Price ?? 0) + await ExtrasVigentesAsync(appointmentId, lineId) + precio * dto.Quantity;
            var pagado = await PagadoAsync(appointmentId);
            if (pagado > nuevoTotal)
                return ServiceResult<AdicionalesTurnoDto>.Conflict($"Ya se cobraron {Pesos(pagado)} y el turno quedaría en {Pesos(nuevoTotal)}. Anula primero el cobro.");

            var antes = $"{linea.Quantity} × {Pesos(linea.UnitPrice)}";
            var fotoAntes = new { appointmentId, linea.Name, linea.Quantity, linea.UnitPrice, linea.PriceNote };
            linea.Quantity = dto.Quantity;
            linea.UnitPrice = precio;
            linea.PriceNote = precio != linea.ListPrice ? dto.PriceNote!.Trim() : null;
            var nota = $"{linea.Name}: {antes} → {linea.Quantity} × {Pesos(precio)}" + (linea.PriceNote != null ? $" · {linea.PriceNote}" : "");
            Historial(appointmentId, "ExtraChanged", callerId, nota);
            _audit.Registrar(businessId, callerId, AuditEntities.Extra, linea.AppointmentExtraId, AuditActions.Update, linea.UnitPrice * linea.Quantity,
                fotoAntes, new { appointmentId, linea.Name, linea.Quantity, linea.UnitPrice, linea.PriceNote });
            a.UpdatedAt = DateTime.UtcNow;
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await DelTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        public async Task<ServiceResult<AdicionalesTurnoDto>> QuitarAsync(Guid businessId, Guid appointmentId, Guid lineId, Guid callerId, bool puedeGestionar)
        {
            // 🔒 Protocolo de bloqueo (REGLAS-CONTABLES §10.1): empresa → turno → periodo (NoEditableAsync). Un cierre no toma
            // el turno a medias, y un cobro y un adicional del mismo turno no se cruzan.
            await using var b = await _bloqueo.EntrarAsync(businessId);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {appointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var a = await TurnoAsync(businessId, appointmentId);
            if (a == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Turno no encontrado.");
            if (await NoEditableAsync(businessId, a, callerId, puedeGestionar) is { } e) return Error(e);

            var linea = await _context.AppointmentExtras.FirstOrDefaultAsync(x => x.AppointmentExtraId == lineId && x.AppointmentId == appointmentId && x.VoidedAt == null);
            if (linea == null) return ServiceResult<AdicionalesTurnoDto>.NotFound("Ese adicional ya no está en el turno.");

            var nuevoTotal = (a.Price ?? 0) + await ExtrasVigentesAsync(appointmentId, lineId);
            var pagado = await PagadoAsync(appointmentId);
            if (pagado > nuevoTotal)
                return ServiceResult<AdicionalesTurnoDto>.Conflict($"Ya se cobraron {Pesos(pagado)} y sin este adicional el turno queda en {Pesos(nuevoTotal)}. Anula primero el cobro.");

            linea.VoidedAt = DateTime.UtcNow;
            linea.VoidedByUserId = callerId;
            _audit.Registrar(businessId, callerId, AuditEntities.Extra, linea.AppointmentExtraId, AuditActions.Void, linea.UnitPrice * linea.Quantity,
                new { appointmentId, linea.Name, linea.Quantity, linea.UnitPrice, linea.PriceNote }, null);
            Historial(appointmentId, "ExtraRemoved", callerId, $"{(linea.Quantity > 1 ? $"{linea.Quantity} × " : "")}{linea.Name} · {Pesos(linea.UnitPrice * linea.Quantity)}");
            a.UpdatedAt = DateTime.UtcNow;
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return await DelTurnoAsync(businessId, appointmentId, callerId, puedeGestionar);
        }

        private void Historial(Guid appointmentId, string accion, Guid by, string nota) =>
            _context.AppointmentHistory.Add(new AppointmentHistory
            {
                HistoryId = Guid.NewGuid(), AppointmentId = appointmentId, Action = accion, ByUserId = by, At = DateTime.UtcNow,
                Note = nota.Length > 300 ? nota[..300] : nota
            });
    }
}
