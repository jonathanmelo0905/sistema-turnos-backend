using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using AgendaApp.Services.Contabilidad;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Regalos
{
    // Tarjetas de regalo (P5, docs/PROMOCIONES.md §B, REGLAS-CONTABLES §12.2). Respuestas a las 7 preguntas de §12:
    //  1. Naturaleza: venta = StoredValueIssued (pasivo); uso = StoredValueRedeemed (servicio cobrado); vencida y decidida =
    //     StoredValueBreakage (ingreso, solo por decisión). Crear o entregar una promocional no tiene naturaleza (no hay dinero).
    //  2. Medio: la venta y la devolución con cualquier medio de PaymentMethods; quedan en la caja abierta (cuadre por medio)
    //     y solo el efectivo entra o sale del esperado;
    //     el uso con el medio "Saldo", que no mueve la caja.
    //  3. Cifras: venta → Dinero recibido + y Saldo por redimir + (fecha de la venta); uso → Servicios cobrados + y Saldo −;
    //     devolución → Dinero recibido − y Saldo −; decisión de vencimiento → Saldo − e ingreso por saldo vencido +.
    //  4. Anular: la venta solo el mismo día, sin usos y con su caja abierta (si no, devolución o ajuste); el uso se anula al
    //     anular su cobro (devuelve el saldo). Con el periodo cerrado, 409 como cualquier cobro.
    //  5. Comisión: solo el uso (como cualquier cobro, base §8.2); la venta, la devolución y el vencimiento no comisionan.
    //  6. Bloqueo (empresa → periodo → caja → tarjeta FOR UPDATE), [Idempotente] en vender y devolver, bitácora en cada hecho.
    //  7. Exportación: tarjetas_regalo.csv, movimientos_saldo.csv y la columna tarjeta_regalo en cobros.csv (esquema 1.4).
    public interface ITarjetasRegaloService
    {
        Task<TarjetasPaginaDto> ListarAsync(Guid businessId, string? status, string? origin, Guid? batchId, string? q, int page, int size);
        Task<TarjetaRegaloDto?> DetalleAsync(Guid businessId, Guid id);
        Task<List<LoteRegaloDto>> LotesAsync(Guid businessId);
        Task<ServiceResult<List<TarjetaRegaloDto>>> CrearAsync(Guid businessId, Guid byUserId, TarjetaCrearDto dto);
        Task<ServiceResult<TarjetaRegaloDto>> VenderAsync(Guid businessId, Guid id, Guid byUserId, TarjetaVenderDto dto);
        Task<ServiceResult<TarjetaRegaloDto>> EntregarAsync(Guid businessId, Guid id, Guid byUserId, TarjetaEntregarDto dto);
        Task<ServiceResult<TarjetaRegaloDto>> AnularInventarioAsync(Guid businessId, Guid id, Guid byUserId, string motivo);
        Task<ServiceResult<TarjetaRegaloDto>> AnularVentaAsync(Guid businessId, Guid id, Guid byUserId, string motivo);
        Task<ServiceResult<TarjetaRegaloDto>> DevolverAsync(Guid businessId, Guid id, Guid byUserId, TarjetaDevolverDto dto);
        Task<ServiceResult<TarjetaRegaloDto>> DecidirAsync(Guid businessId, Guid id, Guid byUserId, TarjetaDecidirDto dto);
        Task<ServiceResult<TarjetaRegaloDto>> AnularUsoPromocionalAsync(Guid businessId, Guid id, Guid movementId, Guid byUserId, string motivo);
        Task<TarjetaRevisarResultDto> RevisarAsync(Guid businessId, TarjetaRevisarDto dto);
        Task<ServiceResult<TarjetaRegaloDto>> DisenoAsync(Guid businessId, Guid id, TarjetaDisenoDto dto);
        // P6: página pública del regalo (empresa aprobada; null si no existe). Ids para el PDF público (solo con certificado)
        Task<RegaloPublicoDto?> PublicoAsync(string slug, string code);
        Task<(Guid BusinessId, Guid GiftCardId)?> PublicoPdfAsync(string slug, string code);
        Task<int> AjustesAsync(Guid businessId);
        Task<ServiceResult<int>> GuardarAjustesAsync(Guid businessId, Guid byUserId, int meses);
        // Job diario: las tarjetas con saldo que pasaron su fecha quedan vencidas (cola de decisión). Devuelve cuántas.
        Task<int> VencerAsync(DateTime hoy, CancellationToken ct = default);
    }

    public class TarjetasRegaloService : ITarjetasRegaloService
    {
        private const string Efectivo = "Efectivo";
        private const string SinCaja = "No hay caja abierta. Pídele a quien opera la caja que la abra para registrar este movimiento.";
        private readonly AgendaProDbContext _context;
        private readonly IBloqueoContable _bloqueo;
        private readonly ICajaService _caja;
        private readonly IAuditoria _audit;
        private readonly ISaldosRegalo _saldos;

        public TarjetasRegaloService(AgendaProDbContext context, IBloqueoContable bloqueo, ICajaService caja, IAuditoria audit, ISaldosRegalo saldos)
        {
            _context = context;
            _bloqueo = bloqueo;
            _caja = caja;
            _audit = audit;
            _saldos = saldos;
        }

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string? Metodo(string? m) =>
            PaymentMethods.Todos.FirstOrDefault(x => string.Equals(x, m?.Trim(), StringComparison.OrdinalIgnoreCase));
        private static string Pesos(decimal v) => CalculoPago.Pesos(v);
        private static object Foto(GiftCard c) => SaldosRegalo.Foto(c);
        private static string Cortar(string s, int n) => s.Length <= n ? s : s[..n];

        // ──────────────────────────────────────────── Consultas

        private IQueryable<TarjetaRegaloDto> Proyectar(IQueryable<GiftCard> q, DateTime hoy) => q.Select(c => new TarjetaRegaloDto
        {
            GiftCardId = c.GiftCardId, Code = c.Code, Kind = c.Kind, ServiceId = c.ServiceId, ServiceName = c.ServiceName,
            FaceValue = c.FaceValue, Balance = c.Balance, Status = c.Status, Origin = c.Origin, BatchId = c.BatchId,
            BatchName = _context.GiftCardBatches.Where(b => b.BatchId == c.BatchId).Select(b => b.Name).FirstOrDefault(),
            BuyerClientId = c.BuyerClientId, BuyerName = c.BuyerName, BuyerContact = c.BuyerContact,
            RecipientName = c.RecipientName, Message = c.Message, HolderClientId = c.HolderClientId,
            HolderName = _context.Clients.Where(x => x.ClientId == c.HolderClientId).Select(x => x.Name).FirstOrDefault(),
            SoldOn = c.SoldOn, ExpiresOn = c.ExpiresOn, CreatedAt = c.CreatedAt,
            CreatedByName = _context.Users.Where(u => u.UserId == c.CreatedByUserId).Select(u => u.Name).FirstOrDefault(),
            Design = c.Design, AccentColor = c.AccentColor,
            Usable = (c.Status == GiftCardStatuses.Active || c.Status == GiftCardStatuses.PartiallyUsed) && c.Balance > 0
                     && (c.ExpiresOn == null || c.ExpiresOn >= hoy)
        });

        public async Task<TarjetasPaginaDto> ListarAsync(Guid businessId, string? status, string? origin, Guid? batchId, string? q, int page, int size)
        {
            page = Math.Max(1, page);
            size = Math.Clamp(size, 1, 100);
            var hoy = FechaColombia.Hoy;
            var consulta = _context.GiftCards.AsNoTracking().Where(c => c.BusinessId == businessId);
            if (status == "ExpiredPending")
                consulta = consulta.Where(c => c.Status == GiftCardStatuses.Expired);
            else if (status == "InUse")
                consulta = consulta.Where(c => c.Status == GiftCardStatuses.Active || c.Status == GiftCardStatuses.PartiallyUsed);
            else if (!string.IsNullOrWhiteSpace(status))
                consulta = consulta.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(origin)) consulta = consulta.Where(c => c.Origin == origin);
            if (batchId != null) consulta = consulta.Where(c => c.BatchId == batchId);
            if (Limpio(q) is { } texto)
            {
                var codigo = SaldosRegalo.Normalizar(texto);
                consulta = consulta.Where(c => c.Code.Contains(codigo) || (c.RecipientName != null && c.RecipientName.Contains(texto))
                                               || (c.BuyerName != null && c.BuyerName.Contains(texto)));
            }
            var total = await consulta.CountAsync();
            var items = await Proyectar(consulta.OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Code).Skip((page - 1) * size).Take(size), hoy).ToListAsync();

            var estados = await _context.GiftCards.AsNoTracking().Where(c => c.BusinessId == businessId)
                .GroupBy(c => new { c.Status, c.Origin })
                .Select(g => new { g.Key.Status, g.Key.Origin, N = g.Count(), Saldo = g.Sum(x => x.Balance) }).ToListAsync();
            bool Vivo(string s) => s is GiftCardStatuses.Active or GiftCardStatuses.PartiallyUsed or GiftCardStatuses.Expired;
            return new TarjetasPaginaDto
            {
                Items = items, Total = total, Page = page, Size = size,
                Indicators = new IndicadoresRegaloDto
                {
                    Available = estados.Where(e => e.Status == GiftCardStatuses.Available).Sum(e => e.N),
                    Active = estados.Where(e => GiftCardStatuses.Usable(e.Status)).Sum(e => e.N),
                    Used = estados.Where(e => e.Status == GiftCardStatuses.Used).Sum(e => e.N),
                    ExpiredPending = estados.Where(e => e.Status == GiftCardStatuses.Expired).Sum(e => e.N),
                    CustomerBalance = estados.Where(e => e.Origin == GiftCardOrigins.Sold && Vivo(e.Status)).Sum(e => e.Saldo),
                    PromotionalBalance = estados.Where(e => e.Origin == GiftCardOrigins.Promotional && Vivo(e.Status)).Sum(e => e.Saldo),
                    ValidityMonths = await AjustesAsync(businessId)
                }
            };
        }

        public async Task<TarjetaRegaloDto?> DetalleAsync(Guid businessId, Guid id)
        {
            var t = await Proyectar(_context.GiftCards.AsNoTracking().Where(c => c.GiftCardId == id && c.BusinessId == businessId), FechaColombia.Hoy)
                .FirstOrDefaultAsync();
            if (t == null) return null;
            var movs = await _context.GiftCardMovements.AsNoTracking().Where(m => m.GiftCardId == id && m.BusinessId == businessId)
                .OrderBy(m => m.CreatedAt)
                .Select(m => new
                {
                    m.MovementId, m.Kind, m.Amount, m.BalanceAfter, m.Money, m.Method, m.Reference, m.Reason, m.Decision, m.AppointmentId,
                    m.PaymentId, m.OccurredOn, m.CreatedAt, m.ReversesMovementId,
                    Caja = _context.CashSessions.Where(s => s.CashSessionId == m.CashSessionId).Select(s => (int?)s.Number).FirstOrDefault(),
                    Por = _context.Users.Where(u => u.UserId == m.ByUserId).Select(u => u.Name).FirstOrDefault()
                }).ToListAsync();
            var revertidos = movs.Where(m => m.ReversesMovementId != null).Select(m => m.ReversesMovementId!.Value).ToHashSet();
            t.Movements = movs.Select(m => new MovimientoRegaloDto
            {
                MovementId = m.MovementId, Kind = m.Kind, Amount = m.Amount, BalanceAfter = m.BalanceAfter, Money = m.Money, Method = m.Method,
                Reference = m.Reference, Reason = m.Reason, Decision = m.Decision, AppointmentId = m.AppointmentId, PaymentId = m.PaymentId,
                CashSession = m.Caja is int n ? $"CAJ-{n:0000}" : null, OccurredOn = m.OccurredOn, CreatedAt = m.CreatedAt, ByName = m.Por,
                Reversed = revertidos.Contains(m.MovementId)
            }).ToList();
            return t;
        }

        public async Task<List<LoteRegaloDto>> LotesAsync(Guid businessId)
        {
            var lotes = await _context.GiftCardBatches.AsNoTracking().Where(b => b.BusinessId == businessId).OrderByDescending(b => b.Number)
                .Select(b => new LoteRegaloDto
                {
                    BatchId = b.BatchId, Code = "LOT-" + b.Number.ToString().PadLeft(4, '0'), Name = b.Name, Quantity = b.Quantity, Kind = b.Kind,
                    ServiceName = _context.Services.Where(s => s.ServiceId == b.ServiceId).Select(s => s.Name).FirstOrDefault(),
                    FaceValue = b.FaceValue, Origin = b.Origin, CreatedAt = b.CreatedAt,
                    CreatedByName = _context.Users.Where(u => u.UserId == b.CreatedByUserId).Select(u => u.Name).FirstOrDefault(),
                    Available = _context.GiftCards.Count(c => c.BatchId == b.BatchId && c.Status == GiftCardStatuses.Available),
                    Sold = _context.GiftCards.Count(c => c.BatchId == b.BatchId && c.Status != GiftCardStatuses.Available && c.Status != GiftCardStatuses.Cancelled)
                }).ToListAsync();
            return lotes;
        }

        private async Task<TarjetaRegaloDto> DtoAsync(Guid businessId, Guid id) => (await DetalleAsync(businessId, id))!;

        // ──────────────────────────────────────────── Crear (inventario: sin dinero ni pasivo)

        public async Task<ServiceResult<List<TarjetaRegaloDto>>> CrearAsync(Guid businessId, Guid byUserId, TarjetaCrearDto dto)
        {
            if (dto.Kind is not (GiftCardKinds.Value or GiftCardKinds.Service)) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("Tipo de tarjeta no válido.");
            if (dto.Origin is not (GiftCardOrigins.Sold or GiftCardOrigins.Promotional)) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("Origen no válido.");
            if (Limpio(dto.Design) is { } pl && !CertificadoRegalo.Plantillas.Contains(pl)) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("Plantilla no válida.");
            if (Limpio(dto.AccentColor) is { } ac && !System.Text.RegularExpressions.Regex.IsMatch(ac, "^#[0-9A-Fa-f]{6}$")) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("El color debe ser #RRGGBB.");
            Service? servicio = null;
            decimal valor;
            if (dto.Kind == GiftCardKinds.Service)
            {
                servicio = await _context.Services.AsNoTracking().FirstOrDefaultAsync(s => s.ServiceId == dto.ServiceId && s.BusinessId == businessId);
                if (servicio == null) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("Elige el servicio de la tarjeta.");
                if (servicio.Price <= 0) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("Ese servicio no tiene precio.");
                // Valor de referencia; se congela con el precio del día al vender o entregar
                valor = Dinero.Redondear(servicio.Price);
            }
            else
            {
                if (dto.FaceValue is not decimal v || v <= 0) return ServiceResult<List<TarjetaRegaloDto>>.BadRequest("Escribe el valor de la tarjeta.");
                valor = v;
            }

            // 🔒 Bloqueo de la empresa: el número de lote y los códigos salen sin choques
            await using var b = await _bloqueo.EntrarAsync(businessId);
            GiftCardBatch? lote = null;
            if (dto.Quantity > 1 || Limpio(dto.BatchName) != null)
            {
                var numero = (await _context.GiftCardBatches.Where(x => x.BusinessId == businessId).MaxAsync(x => (int?)x.Number) ?? 0) + 1;
                lote = new GiftCardBatch
                {
                    BatchId = Guid.NewGuid(), BusinessId = businessId, Number = numero, Name = Limpio(dto.BatchName) ?? $"Lote {numero}",
                    Quantity = dto.Quantity, Kind = dto.Kind, ServiceId = servicio?.ServiceId, FaceValue = valor, Origin = dto.Origin,
                    Design = Limpio(dto.Design), CreatedByUserId = byUserId
                };
                _context.GiftCardBatches.Add(lote);
            }
            var codigos = new HashSet<string>();
            while (codigos.Count < dto.Quantity)
            {
                var nuevos = Enumerable.Range(0, dto.Quantity - codigos.Count).Select(_ => SaldosRegalo.NuevoCodigo()).Where(c => !codigos.Contains(c)).Distinct().ToList();
                // Únicos en todo el sistema (van en la URL del QR)
                var usados = await _context.GiftCards.IgnoreQueryFilters().Where(c => nuevos.Contains(c.Code)).Select(c => c.Code).ToListAsync();
                foreach (var c in nuevos.Except(usados)) codigos.Add(c);
            }
            var hoy = FechaColombia.Hoy;
            var ids = new List<Guid>();
            foreach (var codigo in codigos)
            {
                var c = new GiftCard
                {
                    GiftCardId = Guid.NewGuid(), BusinessId = businessId, Code = codigo, BatchId = lote?.BatchId, Kind = dto.Kind,
                    ServiceId = servicio?.ServiceId, ServiceName = servicio?.Name, FaceValue = valor, Balance = 0,
                    Status = GiftCardStatuses.Available, Origin = dto.Origin, CreatedByUserId = byUserId, CreatedAt = DateTime.UtcNow,
                    Design = Limpio(dto.Design), AccentColor = Limpio(dto.AccentColor)
                };
                _context.GiftCards.Add(c);
                _saldos.Mover(c, GiftMovementKinds.Issue, 0, byUserId, hoy, m => m.Reason = lote != null ? $"Lote {lote.Number}: {lote.Name}" : null);
                _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Create, null, null, Foto(c));
                ids.Add(c.GiftCardId);
            }
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            var lista = new List<TarjetaRegaloDto>();
            foreach (var id in ids.Take(200)) lista.Add(await DtoAsync(businessId, id));
            return ServiceResult<List<TarjetaRegaloDto>>.Ok(lista.OrderBy(x => x.Code).ToList());
        }

        private async Task<string?> ClienteAsync(Guid businessId, Guid? clientId) =>
            clientId is Guid id && !await _context.Clients.AnyAsync(c => c.ClientId == id && c.BusinessId == businessId) ? "Cliente no encontrado." : null;

        private async Task<int> MesesAsync(Guid businessId, int? pedidos)
        {
            var minimo = await AjustesAsync(businessId);
            return Math.Max(pedidos ?? minimo, minimo);
        }

        // ──────────────────────────────────────────── Vender (StoredValueIssued)

        public async Task<ServiceResult<TarjetaRegaloDto>> VenderAsync(Guid businessId, Guid id, Guid byUserId, TarjetaVenderDto dto)
        {
            var metodo = Metodo(dto.Method);
            if (metodo == null) return ServiceResult<TarjetaRegaloDto>.BadRequest("Medio de pago no válido.");
            if (dto.Months is int pm && pm < GiftCardTerms.MesesMinimos)
                return ServiceResult<TarjetaRegaloDto>.BadRequest($"La vigencia mínima es de {GiftCardTerms.MesesMinimos} meses desde la venta.");
            if (await ClienteAsync(businessId, dto.HolderClientId) is { } e1) return ServiceResult<TarjetaRegaloDto>.BadRequest(e1);
            if (await ClienteAsync(businessId, dto.BuyerClientId) is { } e2) return ServiceResult<TarjetaRegaloDto>.BadRequest(e2);
            var hoy = FechaColombia.Hoy;

            // 🔒 Protocolo: empresa → periodo (hoy) → caja abierta → tarjeta
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<TarjetaRegaloDto>.Conflict(b.Error!);
            var caja = await _bloqueo.CajaAbiertaAsync(businessId);
            if (caja == null && (metodo == Efectivo || await _caja.RequiereCajaAsync(businessId)))
                return ServiceResult<TarjetaRegaloDto>.Conflict(SinCaja);
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (c.Origin != GiftCardOrigins.Sold) return ServiceResult<TarjetaRegaloDto>.BadRequest("Una tarjeta promocional no se vende: se entrega.");
            if (c.Status != GiftCardStatuses.Available) return ServiceResult<TarjetaRegaloDto>.Conflict("Esa tarjeta ya no está disponible para vender.");

            var antes = Foto(c);
            if (c.Kind == GiftCardKinds.Service)
            {
                // El valor de una tarjeta de servicio se congela con el precio del día de la venta
                var s = await _context.Services.AsNoTracking().FirstOrDefaultAsync(x => x.ServiceId == c.ServiceId && x.BusinessId == businessId);
                if (s == null || s.Price <= 0) return ServiceResult<TarjetaRegaloDto>.Conflict("El servicio de esa tarjeta ya no existe o no tiene precio.");
                c.FaceValue = Dinero.Redondear(s.Price);
                c.ServiceName = s.Name;
            }
            var meses = await MesesAsync(businessId, dto.Months);
            c.SoldOn = hoy;
            c.ExpiresOn = hoy.AddMonths(meses);
            c.BuyerClientId = dto.BuyerClientId;
            c.BuyerName = Limpio(dto.BuyerName);
            c.BuyerContact = Limpio(dto.BuyerContact);
            c.RecipientName = Limpio(dto.RecipientName);
            c.Message = Limpio(dto.Message);
            c.HolderClientId = dto.HolderClientId;
            c.TermsVersion = GiftCardTerms.Version;
            _saldos.Mover(c, GiftMovementKinds.Sale, c.FaceValue, byUserId, hoy, m =>
            {
                m.Money = c.FaceValue; m.Method = metodo; m.Reference = Limpio(dto.Reference);
                // Con cualquier medio queda en la caja abierta (cuadre por medio, como un cobro); solo el efectivo suma al esperado
                m.CashSessionId = caja?.CashSessionId;
            });
            c.Status = GiftCardStatuses.Active;
            _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Sell, c.FaceValue, antes,
                new { Card = Foto(c), Method = metodo, Reference = Limpio(dto.Reference), Session = caja?.Code, Months = meses });
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Entregar una promocional (sin dinero ni pasivo)

        public async Task<ServiceResult<TarjetaRegaloDto>> EntregarAsync(Guid businessId, Guid id, Guid byUserId, TarjetaEntregarDto dto)
        {
            if (await ClienteAsync(businessId, dto.HolderClientId) is { } e1) return ServiceResult<TarjetaRegaloDto>.BadRequest(e1);
            var hoy = FechaColombia.Hoy;
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (c.Origin != GiftCardOrigins.Promotional) return ServiceResult<TarjetaRegaloDto>.BadRequest("Una tarjeta para vender no se entrega gratis: véndela.");
            if (c.Status != GiftCardStatuses.Available) return ServiceResult<TarjetaRegaloDto>.Conflict("Esa tarjeta ya se entregó o se anuló.");
            var antes = Foto(c);
            if (c.Kind == GiftCardKinds.Service)
            {
                var s = await _context.Services.AsNoTracking().FirstOrDefaultAsync(x => x.ServiceId == c.ServiceId && x.BusinessId == businessId);
                if (s == null || s.Price <= 0) return ServiceResult<TarjetaRegaloDto>.Conflict("El servicio de esa tarjeta ya no existe o no tiene precio.");
                c.FaceValue = Dinero.Redondear(s.Price);
                c.ServiceName = s.Name;
            }
            var meses = Math.Max(1, dto.Months ?? await AjustesAsync(businessId));
            c.SoldOn = hoy;
            c.ExpiresOn = hoy.AddMonths(meses);
            c.RecipientName = Limpio(dto.RecipientName);
            c.Message = Limpio(dto.Message);
            c.HolderClientId = dto.HolderClientId;
            _saldos.Mover(c, GiftMovementKinds.Deliver, c.FaceValue, byUserId, hoy, m => m.Reason = dto.Reason.Trim());
            c.Status = GiftCardStatuses.Active;
            _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Deliver, c.FaceValue, antes, Foto(c), dto.Reason.Trim());
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Anular del inventario (nunca se vendió)

        public async Task<ServiceResult<TarjetaRegaloDto>> AnularInventarioAsync(Guid businessId, Guid id, Guid byUserId, string motivo)
        {
            await using var b = await _bloqueo.EntrarAsync(businessId);
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (c.Status != GiftCardStatuses.Available)
                return ServiceResult<TarjetaRegaloDto>.Conflict("Solo se anula del inventario una tarjeta sin vender ni entregar. Una vendida se devuelve o se anula su venta.");
            var antes = Foto(c);
            _saldos.Mover(c, GiftMovementKinds.Cancel, 0, byUserId, FechaColombia.Hoy, m => m.Reason = motivo.Trim());
            c.Status = GiftCardStatuses.Cancelled;
            _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Void, null, antes, Foto(c), motivo.Trim());
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Anular la venta (el mismo día, sin usos, con su caja abierta)

        public async Task<ServiceResult<TarjetaRegaloDto>> AnularVentaAsync(Guid businessId, Guid id, Guid byUserId, string motivo)
        {
            var hoy = FechaColombia.Hoy;
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<TarjetaRegaloDto>.Conflict(b.Error!);
            var venta = await _context.GiftCardMovements.AsNoTracking()
                .Where(m => m.GiftCardId == id && m.BusinessId == businessId && m.Kind == GiftMovementKinds.Sale)
                .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync();
            if (venta?.CashSessionId is Guid sesion)
            {
                var s = await _bloqueo.SesionAsync(businessId, sesion);
                if (s != null && s.Status == CashSessionStatus.Closed)
                    return ServiceResult<TarjetaRegaloDto>.Conflict($"La venta quedó en la caja {s.Code}, que ya se cerró: ya no se anula. Registra una devolución.");
            }
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null || venta == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta vendida no encontrada.");
            if (c.Status != GiftCardStatuses.Active || c.Balance != c.FaceValue)
                return ServiceResult<TarjetaRegaloDto>.Conflict("La tarjeta ya se usó: su venta no se anula. Registra una devolución del saldo que queda.");
            if (venta.OccurredOn.Date != hoy)
                return ServiceResult<TarjetaRegaloDto>.Conflict("Una venta solo se anula el mismo día. Registra una devolución.");
            var antes = Foto(c);
            _saldos.Mover(c, GiftMovementKinds.SaleVoid, -c.Balance, byUserId, hoy, m =>
            {
                m.Money = venta.Money; m.Method = venta.Method; m.CashSessionId = venta.CashSessionId; m.ReversesMovementId = venta.MovementId;
                m.Reason = motivo.Trim();
            });
            c.Status = GiftCardStatuses.Voided;
            _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Void, venta.Money, antes, Foto(c), motivo.Trim());
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Devolver el saldo no usado (sale dinero)

        public async Task<ServiceResult<TarjetaRegaloDto>> DevolverAsync(Guid businessId, Guid id, Guid byUserId, TarjetaDevolverDto dto)
        {
            var metodo = Metodo(dto.Method);
            if (metodo == null) return ServiceResult<TarjetaRegaloDto>.BadRequest("Medio de pago no válido.");
            var hoy = FechaColombia.Hoy;
            // 🔒 Protocolo: empresa → periodo (hoy) → caja abierta → tarjeta
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<TarjetaRegaloDto>.Conflict(b.Error!);
            var caja = await _bloqueo.CajaAbiertaAsync(businessId);
            if (metodo == Efectivo && caja == null) return ServiceResult<TarjetaRegaloDto>.Conflict(SinCaja);
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (c.Origin != GiftCardOrigins.Sold) return ServiceResult<TarjetaRegaloDto>.BadRequest("Una tarjeta promocional no tiene dinero que devolver.");
            if (c.Status is not (GiftCardStatuses.Active or GiftCardStatuses.PartiallyUsed or GiftCardStatuses.Expired) || c.Balance <= 0)
                return ServiceResult<TarjetaRegaloDto>.Conflict("Esa tarjeta no tiene saldo por devolver.");
            var monto = c.Balance;
            var antes = Foto(c);
            var movId = Guid.NewGuid();
            if (metodo == Efectivo)
            {
                // §6.2: si en la caja no alcanza, lo que falta lo pone el dueño (aporte) o no se registra
                var (falta, faltante) = await _caja.FaltanteAsync(businessId, caja!.CashSessionId, movId, monto, 0, dto.CoverShortage, byUserId, $"la devolución de la tarjeta {c.Code}");
                if (falta != null) return ServiceResult<TarjetaRegaloDto>.Conflict(falta, CajaService.FaltaEfectivo, faltante);
            }
            _saldos.Mover(c, GiftMovementKinds.Refund, -monto, byUserId, hoy, m =>
            {
                m.MovementId = movId; m.Money = monto; m.Method = metodo; m.Reference = Limpio(dto.Reference); m.Reason = dto.Reason.Trim();
                m.CashSessionId = caja?.CashSessionId;   // como la venta: cualquier medio queda en la caja; solo el efectivo sale del esperado
            });
            c.Status = GiftCardStatuses.Refunded;
            _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Refund, monto, antes,
                new { Card = Foto(c), Method = metodo, Session = caja?.Code }, dto.Reason.Trim());
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Decidir un vencimiento (nunca automático)

        public async Task<ServiceResult<TarjetaRegaloDto>> DecidirAsync(Guid businessId, Guid id, Guid byUserId, TarjetaDecidirDto dto)
        {
            if (dto.Decision is not (GiftDecisions.Breakage or GiftDecisions.Reactivate)) return ServiceResult<TarjetaRegaloDto>.BadRequest("Decisión no válida.");
            var hoy = FechaColombia.Hoy;
            await using var b = await _bloqueo.EntrarAsync(businessId, (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<TarjetaRegaloDto>.Conflict(b.Error!);
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (c.Status != GiftCardStatuses.Expired) return ServiceResult<TarjetaRegaloDto>.Conflict("Esa tarjeta no está vencida pendiente de decisión.");
            var antes = Foto(c);
            var motivo = dto.Reason.Trim();
            if (dto.Decision == GiftDecisions.Breakage)
            {
                // StoredValueBreakage: el saldo vencido deja de ser pasivo y se reconoce como ingreso (en las promocionales solo se cierra)
                var monto = c.Balance;
                _saldos.Mover(c, GiftMovementKinds.ExpireDecision, -monto, byUserId, hoy, m => { m.Decision = GiftDecisions.Breakage; m.Reason = motivo; });
                c.Status = GiftCardStatuses.Breakage;
                _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Decide, monto, antes,
                    new { Card = Foto(c), Decision = GiftDecisions.Breakage }, motivo);
            }
            else
            {
                var meses = Math.Max(1, dto.Months ?? await AjustesAsync(businessId));
                c.ExpiresOn = hoy.AddMonths(meses);
                _saldos.Mover(c, GiftMovementKinds.ExpireDecision, 0, byUserId, hoy, m => { m.Decision = GiftDecisions.Reactivate; m.Reason = motivo; });
                c.Status = SaldosRegalo.EstadoPorSaldo(c);
                _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Decide, null, antes,
                    new { Card = Foto(c), Decision = GiftDecisions.Reactivate, Months = meses }, motivo);
            }
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Anular el uso de una promocional (devuelve el descuento del turno)

        public async Task<ServiceResult<TarjetaRegaloDto>> AnularUsoPromocionalAsync(Guid businessId, Guid id, Guid movementId, Guid byUserId, string motivo)
        {
            var hoy = FechaColombia.Hoy;
            var uso = await _context.GiftCardMovements.AsNoTracking()
                .FirstOrDefaultAsync(m => m.MovementId == movementId && m.GiftCardId == id && m.BusinessId == businessId && m.Kind == GiftMovementKinds.Redeem && m.DiscountId != null);
            if (uso == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Uso no encontrado.");
            var fecha = await _context.Appointments.Where(a => a.AppointmentId == uso.AppointmentId).Select(a => a.DateTimeStart).FirstAsync();
            // 🔒 Protocolo: empresa → periodo (el del servicio y hoy) → turno → tarjeta
            await using var b = await _bloqueo.EntrarAsync(businessId, (fecha, "Ese turno"), (hoy, "Hoy"));
            if (b.Bloqueado) return ServiceResult<TarjetaRegaloDto>.Conflict(b.Error!);
            await _bloqueo.FilaAsync($"SELECT AppointmentId FROM Appointments WHERE AppointmentId = {uso.AppointmentId} AND BusinessId = {businessId} FOR UPDATE");
            var c = await _saldos.BloquearAsync(businessId, id);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (await _context.GiftCardMovements.AnyAsync(m => m.ReversesMovementId == movementId))
                return ServiceResult<TarjetaRegaloDto>.Conflict("Ese uso ya estaba anulado.");
            var linea = await _context.AppointmentDiscounts.FirstAsync(d => d.AppointmentDiscountId == uso.DiscountId);
            var a = await _context.Appointments.FirstAsync(x => x.AppointmentId == uso.AppointmentId);
            if (linea.VoidedAt != null) return ServiceResult<TarjetaRegaloDto>.Conflict("Ese descuento ya estaba anulado.");
            if (c.Status is GiftCardStatuses.Breakage or GiftCardStatuses.Cancelled)
                return ServiceResult<TarjetaRegaloDto>.Conflict("La tarjeta ya se cerró: ese uso ya no se anula.");
            var antes = Foto(c);
            var precioAntes = a.Price ?? 0;
            linea.VoidedAt = DateTime.UtcNow;
            linea.VoidedByUserId = byUserId;
            linea.VoidReason = motivo.Trim().Length <= 120 ? motivo.Trim() : motivo.Trim()[..120];
            a.Price = precioAntes + linea.Amount;
            _saldos.Mover(c, GiftMovementKinds.RedeemReversal, linea.Amount, byUserId, hoy, m =>
            {
                m.DiscountId = linea.AppointmentDiscountId; m.AppointmentId = a.AppointmentId; m.ReversesMovementId = movementId; m.Reason = motivo.Trim();
            });
            c.Status = SaldosRegalo.EstadoPorSaldo(c);
            if (SaldosRegalo.VencidaPorFecha(c, hoy) && c.Balance > 0)
            {
                c.Status = GiftCardStatuses.Expired;
                _saldos.Mover(c, GiftMovementKinds.Expire, 0, byUserId, hoy, m => m.Reason = "Venció antes de anular el uso");
            }
            _context.AppointmentHistory.Add(new AppointmentHistory
            {
                HistoryId = Guid.NewGuid(), AppointmentId = a.AppointmentId, Action = "GiftPromoVoided", ByUserId = byUserId, At = DateTime.UtcNow,
                Note = Cortar($"Se anuló el regalo promocional {c.Code} ({Pesos(linea.Amount)}): {motivo.Trim()}", 300)
            });
            _audit.Registrar(businessId, byUserId, AuditEntities.GiftCard, c.GiftCardId, AuditActions.RedeemReversal, linea.Amount, antes,
                new { Card = Foto(c), AppointmentId = a.AppointmentId, PriceBefore = precioAntes, PriceAfter = a.Price }, motivo.Trim());
            await AgendaApp.Middleware.PuntoDePrueba.EsperarAsync();
            await _context.SaveChangesAsync();
            await b.ConfirmarAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Revisar un código (al cobrar)

        public async Task<TarjetaRevisarResultDto> RevisarAsync(Guid businessId, TarjetaRevisarDto dto)
        {
            var codigo = SaldosRegalo.Normalizar(dto.Code);
            var c = await _context.GiftCards.AsNoTracking().FirstOrDefaultAsync(x => x.Code == codigo && x.BusinessId == businessId);
            if (c == null) return new TarjetaRevisarResultDto { Valid = false, Message = "Código de tarjeta de regalo no válido." };
            Appointment? a = null;
            if (dto.AppointmentId is Guid aid)
                a = await _context.Appointments.AsNoTracking().FirstOrDefaultAsync(x => x.AppointmentId == aid && x.BusinessId == businessId);
            var r = new TarjetaRevisarResultDto
            {
                GiftCardId = c.GiftCardId, Code = c.Code, Kind = c.Kind, Origin = c.Origin, Status = c.Status, ServiceName = c.ServiceName,
                Balance = c.Balance, FaceValue = c.FaceValue, ExpiresOn = c.ExpiresOn,
                HolderName = c.HolderClientId == null ? null : await _context.Clients.Where(x => x.ClientId == c.HolderClientId).Select(x => x.Name).FirstOrDefaultAsync()
            };
            var noUsable = await _saldos.NoUsableAsync(c, a, FechaColombia.Hoy);
            r.Valid = noUsable == null;
            if (a != null && r.Valid)
            {
                var extras = await _context.AppointmentExtras.Where(x => x.AppointmentId == a.AppointmentId && x.VoidedAt == null)
                    .SumAsync(x => (decimal?)(x.UnitPrice * x.Quantity)) ?? 0;
                var pagado = await _context.AppointmentPayments.Where(p => p.AppointmentId == a.AppointmentId && p.VoidedAt == null)
                    .SumAsync(p => (decimal?)p.Amount) ?? 0;
                var falta = Math.Max(0, (a.Price ?? 0) + extras - pagado);
                // La promocional es un descuento del servicio: no cubre adicionales
                if (c.Origin == GiftCardOrigins.Promotional) falta = Math.Min(falta, a.Price ?? 0);
                r.Suggested = Math.Min(c.Balance, falta);
                if (c.Kind == GiftCardKinds.Service && falta > c.Balance) r.Difference = falta - c.Balance;
            }
            r.Message = noUsable ?? (c.Origin == GiftCardOrigins.Promotional
                ? $"Regalo promocional con {Pesos(c.Balance)} disponible: se aplica como descuento."
                : $"Tarjeta con {Pesos(c.Balance)} de saldo" + (c.ExpiresOn is DateTime v ? $", vence el {v:dd/MM/yyyy}." : "."))
                + (r.Difference > 0 ? $" El servicio cuesta {Pesos(r.Difference)} más que el valor congelado de la tarjeta: la diferencia la paga el cliente." : "");
            return r;
        }

        // ──────────────────────────────────────────── Diseño del certificado (no toca dinero)

        public async Task<ServiceResult<TarjetaRegaloDto>> DisenoAsync(Guid businessId, Guid id, TarjetaDisenoDto dto)
        {
            var c = await _context.GiftCards.FirstOrDefaultAsync(x => x.GiftCardId == id && x.BusinessId == businessId);
            if (c == null) return ServiceResult<TarjetaRegaloDto>.NotFound("Tarjeta no encontrada.");
            if (Limpio(dto.Design) is { } pl && !CertificadoRegalo.Plantillas.Contains(pl)) return ServiceResult<TarjetaRegaloDto>.BadRequest("Plantilla no válida.");
            if (dto.Design != null) c.Design = Limpio(dto.Design);
            if (dto.AccentColor != null) c.AccentColor = Limpio(dto.AccentColor)?.ToUpperInvariant();
            await _context.SaveChangesAsync();
            return ServiceResult<TarjetaRegaloDto>.Ok(await DtoAsync(businessId, id));
        }

        // ──────────────────────────────────────────── Página pública del regalo (P6)

        private static bool ConCertificado(string status) => status is not (GiftCardStatuses.Available or GiftCardStatuses.Cancelled or GiftCardStatuses.Voided);

        private async Task<(Business B, GiftCard C)?> BuscarPublicoAsync(string slug, string code)
        {
            var s = (slug ?? "").Trim().ToLowerInvariant();
            // Aunque la página de la empresa esté oculta, el regalo impreso se puede consultar
            var b = await _context.Businesses.AsNoTracking().FirstOrDefaultAsync(x => x.Slug == s && x.Status == BusinessStatus.Approved);
            if (b == null) return null;
            var codigo = SaldosRegalo.Normalizar(code);
            var c = await _context.GiftCards.AsNoTracking().FirstOrDefaultAsync(x => x.Code == codigo && x.BusinessId == b.BusinessId);
            return c == null ? null : (b, c);
        }

        public async Task<RegaloPublicoDto?> PublicoAsync(string slug, string code)
        {
            if (await BuscarPublicoAsync(slug, code) is not var (b, c)) return null;
            var hoy = FechaColombia.Hoy;
            var vencida = SaldosRegalo.VencidaPorFecha(c, hoy);
            var usable = GiftCardStatuses.Usable(c.Status) && c.Balance > 0 && !vencida;
            var mensaje = usable
                ? (c.Kind == GiftCardKinds.Service ? $"Lista para usar en «{c.ServiceName}»." : $"Tiene {Pesos(c.Balance)} disponibles.")
                : c.Status switch
                {
                    GiftCardStatuses.Available => "Esta tarjeta aún no se ha activado. Pide en el negocio que la activen.",
                    GiftCardStatuses.Used => "Esta tarjeta ya se usó por completo.",
                    GiftCardStatuses.Refunded => "El saldo de esta tarjeta ya se devolvió.",
                    GiftCardStatuses.Cancelled or GiftCardStatuses.Voided => "Esta tarjeta está anulada.",
                    _ => vencida || c.Status is GiftCardStatuses.Expired or GiftCardStatuses.Breakage
                        ? $"Esta tarjeta venció el {c.ExpiresOn:dd/MM/yyyy}. Comunícate con el negocio." : "Esta tarjeta no tiene saldo."
                };
            return new RegaloPublicoDto
            {
                BusinessName = b.Name, Slug = b.Slug ?? "", LogoUrl = b.LogoUrl, CanBook = b.IsPublished && !b.PruebaVencida(hoy),
                Accent = Tema(c, b).Principal, Secondary = Tema(c, b).Secundario, Highlight = Tema(c, b).Acento, OnAccent = Tema(c, b).TextoSobrePrincipal,
                Code = c.Code, Kind = c.Kind, Origin = c.Origin, ServiceName = c.ServiceName, ServiceId = c.ServiceId,
                FaceValue = c.FaceValue, Balance = c.Balance, Status = vencida && GiftCardStatuses.Usable(c.Status) ? GiftCardStatuses.Expired : c.Status,
                Usable = usable, StatusMessage = mensaje, ExpiresOn = c.ExpiresOn,
                RecipientName = ConCertificado(c.Status) ? c.RecipientName : null, Message = ConCertificado(c.Status) ? c.Message : null,
                Nominative = c.HolderClientId != null, Design = CertificadoRegalo.Plantillas.Contains(c.Design) ? c.Design! : "Moderna",
                HasCertificate = ConCertificado(c.Status)
            };
        }

        // Colores de la página del regalo: el propio de la tarjeta (con los otros dos calculados) o los tres de la marca
        private static ColoresMarca.Tema Tema(GiftCard c, Business b) => ColoresMarca.EsValido(c.AccentColor)
            ? ColoresMarca.Resolver(c.AccentColor, null, null) : ColoresMarca.Resolver(b.BrandPrimary, b.BrandSecondary, b.BrandAccent);

        public async Task<(Guid BusinessId, Guid GiftCardId)?> PublicoPdfAsync(string slug, string code) =>
            await BuscarPublicoAsync(slug, code) is var (b, c) && ConCertificado(c.Status) ? (b.BusinessId, c.GiftCardId) : null;

        // ──────────────────────────────────────────── Vigencia (solo hacia arriba de 12 meses)

        public async Task<int> AjustesAsync(Guid businessId) =>
            Math.Max(GiftCardTerms.MesesMinimos, await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.GiftCardValidityMonths).FirstAsync());

        public async Task<ServiceResult<int>> GuardarAjustesAsync(Guid businessId, Guid byUserId, int meses)
        {
            if (meses < GiftCardTerms.MesesMinimos) return ServiceResult<int>.BadRequest($"La vigencia mínima es de {GiftCardTerms.MesesMinimos} meses (SIC).");
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            if (b.GiftCardValidityMonths == meses) return ServiceResult<int>.Ok(meses);
            _audit.Registrar(businessId, byUserId, AuditEntities.Settings, businessId, AuditActions.Config, null,
                new { b.GiftCardValidityMonths }, new { GiftCardValidityMonths = meses });
            b.GiftCardValidityMonths = meses;
            await _context.SaveChangesAsync();
            return ServiceResult<int>.Ok(meses);
        }

        // ──────────────────────────────────────────── Vencimiento (job)

        public async Task<int> VencerAsync(DateTime hoy, CancellationToken ct = default)
        {
            hoy = hoy.Date;
            // El job corre sin sesión (sin filtro de empresa): revisa todas las empresas
            var porEmpresa = await _context.GiftCards.IgnoreQueryFilters().AsNoTracking()
                .Where(c => (c.Status == GiftCardStatuses.Active || c.Status == GiftCardStatuses.PartiallyUsed) && c.Balance > 0 && c.ExpiresOn < hoy)
                .Select(c => new { c.BusinessId, c.GiftCardId }).ToListAsync(ct);
            var total = 0;
            foreach (var g in porEmpresa.GroupBy(x => x.BusinessId))
            {
                await using var b = await _bloqueo.EntrarAsync(g.Key);
                foreach (var x in g)
                {
                    var c = await _saldos.BloquearAsync(g.Key, x.GiftCardId);
                    if (c == null || !GiftCardStatuses.Usable(c.Status) || c.Balance <= 0 || !SaldosRegalo.VencidaPorFecha(c, hoy)) continue;
                    var antes = Foto(c);
                    _saldos.Mover(c, GiftMovementKinds.Expire, 0, null, hoy, m => m.Reason = $"Venció el {c.ExpiresOn:dd/MM/yyyy}: pendiente de decisión");
                    c.Status = GiftCardStatuses.Expired;
                    _audit.Registrar(g.Key, null, AuditEntities.GiftCard, c.GiftCardId, AuditActions.Expire, c.Balance, antes, Foto(c), "Vencimiento");
                    total++;
                }
                await _context.SaveChangesAsync(ct);
                await b.ConfirmarAsync();
                _context.ChangeTracker.Clear();
            }
            return total;
        }
    }

    // Revisa los vencimientos cada hora (la fecha de Colombia cambia a medianoche)
    public class TarjetasRegaloJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<TarjetasRegaloJob> _log;

        public TarjetasRegaloJob(IServiceScopeFactory scopes, ILogger<TarjetasRegaloJob> log)
        {
            _scopes = scopes;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var n = await scope.ServiceProvider.GetRequiredService<ITarjetasRegaloService>().VencerAsync(FechaColombia.Hoy, stoppingToken);
                    if (n > 0) _log.LogInformation("Tarjetas de regalo: {N} vencieron y quedan pendientes de decisión.", n);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló la revisión de vencimientos de tarjetas de regalo."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
