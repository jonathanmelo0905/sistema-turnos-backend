using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Almacen;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Publicaciones del negocio: tarjetas temporales de la sección "Novedades" de su página pública.
    // Reglas (todas validadas aquí, no solo en el panel):
    //  - Máximo MaxActivas publicaciones que ocupan espacio (Activa con fin futuro = programadas + publicadas).
    //    El conteo y el guardado van bajo el bloqueo de la fila de la empresa (FOR UPDATE), así dos pedidos
    //    simultáneos no pasan del límite.
    //  - Vigencia de 1 a 30 días; el estado visible (Programada/Publicada/Vencida) sale de las fechas,
    //    así una vencida deja de mostrarse sola, sin procesos.
    //  - La acción: los servicios usan un ServiceId validado; WhatsApp y Llamar, el número del negocio u otro número
    //    normalizado; Cómo llegar, la dirección del negocio u otra; Enlace, solo una URL https validada (nunca otro esquema).
    //  - Destacada: solo una por empresa (al marcar una se desmarcan las demás bajo el mismo bloqueo).
    //  - Código de promoción: solo uno con código, activo, para la web y no vencido; al público solo sale si sigue así.
    //  - La imagen se comparte entre copias (duplicar): solo se borra el archivo cuando ninguna otra publicación lo usa.
    public interface IPublicacionesService
    {
        Task<PublicacionesListaDto?> ListarAsync(Guid businessId);
        Task<PublicacionDto?> ObtenerAsync(Guid businessId, Guid postId);
        Task<ServiceResult<PublicacionDto>> CrearAsync(Guid businessId, PublicacionGuardarDto dto);
        Task<ServiceResult<PublicacionDto>> EditarAsync(Guid businessId, Guid postId, PublicacionGuardarDto dto);
        Task<ServiceResult<PublicacionDto>> CambiarEstadoAsync(Guid businessId, Guid postId, string accion);
        Task<ServiceResult<PublicacionDto>> DuplicarAsync(Guid businessId, Guid postId);
        Task<bool> EliminarAsync(Guid businessId, Guid postId);
        Task<ServiceResult<PublicacionDto>> SubirImagenAsync(Guid businessId, Guid postId, IFormFile archivo);
        Task<ServiceResult<PublicacionDto>> QuitarImagenAsync(Guid businessId, Guid postId);
        Task<List<PublicPostDto>> VigentesAsync(Guid businessId);
        Task<int> LimpiarAsync(CancellationToken ct = default);
    }

    public class PublicacionesService : IPublicacionesService
    {
        public const int MaxActivas = 5;
        public const int DuracionPorDefecto = 7;
        public const int DuracionMinima = 1;
        public const int DuracionMaxima = 30;
        public const int ProgramarHastaDias = 90;
        public const long ImagenMaxima = 1024 * 1024;
        // Las vencidas o retiradas se conservan este tiempo (para verlas o duplicarlas) y luego se borran
        public const int DiasConservar = 30;

        public const string SeccionClave = "publicaciones";
        public const int TextoBotonMaximo = 25;
        public const int DireccionMaxima = 200;
        public const int EnlaceMaximo = 500;

        private readonly AgendaProDbContext _context;
        private readonly IAlmacenArchivos _almacen;
        private readonly ILogger<PublicacionesService> _log;

        public PublicacionesService(AgendaProDbContext context, IAlmacenArchivos almacen, ILogger<PublicacionesService> log)
        {
            _context = context;
            _almacen = almacen;
            _log = log;
        }

        // Hora de Colombia al minuto (igual que los turnos, que guardan la hora local)
        private static DateTime Ahora()
        {
            var a = FechaColombia.Ahora;
            return new DateTime(a.Year, a.Month, a.Day, a.Hour, a.Minute, 0);
        }

        public static string Estado(BusinessPost p, DateTime ahora) => p.Status switch
        {
            PostStatuses.Activa when p.EndsAt <= ahora => "Vencida",
            PostStatuses.Activa when p.StartsAt > ahora => "Programada",
            PostStatuses.Activa => "Publicada",
            PostStatuses.Retirada => "Retirada",
            _ => "Borrador"
        };

        private static bool OcupaEspacio(BusinessPost p, DateTime ahora) => p.Status == PostStatuses.Activa && p.EndsAt > ahora;

        private static PublicacionDto Dto(BusinessPost p, DateTime ahora) => new()
        {
            PostId = p.PostId,
            Title = p.Title,
            Description = p.Description,
            Type = p.Type,
            ImageUrl = p.ImageUrl,
            ActionType = p.ActionType,
            ServiceId = p.ServiceId,
            ActionText = p.ActionText,
            ActionValue = p.ActionValue,
            ButtonText = p.ButtonText,
            Pinned = p.Pinned,
            PromotionId = p.PromotionId,
            StartsAt = p.StartsAt,
            DurationDays = p.DurationDays,
            EndsAt = p.EndsAt,
            State = Estado(p, ahora),
            CreatedAt = p.CreatedAt,
            UpdatedAt = p.UpdatedAt
        };

        public async Task<PublicacionesListaDto?> ListarAsync(Guid businessId)
        {
            var b = await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                .Select(x => new { x.PageJson, x.WhatsApp, x.Phone, x.Address }).FirstOrDefaultAsync();
            if (b == null) return null;
            var ahora = Ahora();
            var posts = await _context.BusinessPosts.AsNoTracking().Where(p => p.BusinessId == businessId).ToListAsync();

            // Primero lo que está en la página, luego lo que viene, borradores y al final lo terminado
            int Orden(string estado) => estado switch { "Publicada" => 0, "Programada" => 1, "Borrador" => 2, _ => 3 };
            var items = posts.Select(p => Dto(p, ahora))
                .OrderBy(p => Orden(p.State)).ThenByDescending(p => p.State == "Programada" ? DateTime.MinValue : p.StartsAt)
                .ThenBy(p => p.StartsAt).ThenByDescending(p => p.UpdatedAt).ToList();

            var activas = posts.Count(p => OcupaEspacio(p, ahora));
            var secciones = PaginaService.Leer(b.PageJson).Sections;
            var promos = await PromosElegibles(businessId, ahora.Date)
                .OrderBy(x => x.Name).Select(x => new PublicacionPromoDto { PromotionId = x.PromotionId, Name = x.Name, Code = x.Code! })
                .ToListAsync();
            return new PublicacionesListaDto
            {
                Items = items,
                Summary = new PublicacionesResumenDto
                {
                    Max = MaxActivas,
                    Active = activas,
                    Scheduled = posts.Count(p => p.Status == PostStatuses.Activa && p.StartsAt > ahora),
                    Available = Math.Max(0, MaxActivas - activas),
                    Now = ahora,
                    SectionVisible = secciones == null || secciones.Contains(SeccionClave),
                    HasWhatsApp = !string.IsNullOrWhiteSpace(b.WhatsApp),
                    HasPhone = !string.IsNullOrWhiteSpace(b.Phone) || !string.IsNullOrWhiteSpace(b.WhatsApp),
                    HasAddress = !string.IsNullOrWhiteSpace(b.Address),
                    Promotions = promos
                }
            };
        }

        public async Task<PublicacionDto?> ObtenerAsync(Guid businessId, Guid postId)
        {
            var p = await _context.BusinessPosts.AsNoTracking().FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            return p == null ? null : Dto(p, Ahora());
        }

        // Valida y copia el contenido y la acción (no las fechas ni el estado)
        private async Task<string?> AplicarContenidoAsync(Guid businessId, BusinessPost p, PublicacionGuardarDto dto)
        {
            var titulo = dto.Title?.Trim() ?? "";
            var descripcion = dto.Description?.Trim() ?? "";
            if (titulo.Length == 0) return "Escribe el título.";
            if (titulo.Length > 70) return "El título admite hasta 70 caracteres.";
            if (descripcion.Length == 0) return "Escribe la descripción.";
            if (descripcion.Length > 500) return "La descripción admite hasta 500 caracteres.";
            if (!PostTypes.Todos.Contains(dto.Type)) return "Elige un tipo de publicación válido.";
            var accion = string.IsNullOrWhiteSpace(dto.ActionType) ? PostActions.Ninguna : dto.ActionType;
            if (!PostActions.Todas.Contains(accion)) return "Elige una acción válida.";
            if (dto.DurationDays < DuracionMinima || dto.DurationDays > DuracionMaxima)
                return $"La duración debe ser de {DuracionMinima} a {DuracionMaxima} días.";

            Guid? servicio = null;
            string? texto = null;
            string? valor = null;
            var propio = string.IsNullOrWhiteSpace(dto.ActionValue) ? null : dto.ActionValue.Trim();
            var negocio = accion is PostActions.WhatsApp or PostActions.Llamar or PostActions.ComoLlegar
                ? await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                    .Select(x => new { x.WhatsApp, x.Phone, x.Address }).FirstOrDefaultAsync()
                : null;
            switch (accion)
            {
                case PostActions.Reservar:
                case PostActions.VerServicio:
                    if (dto.ServiceId is { } sid)
                    {
                        var existe = await _context.Services.AnyAsync(s => s.ServiceId == sid && s.BusinessId == businessId && s.Active);
                        if (!existe) return "Ese servicio no existe o está inactivo.";
                        servicio = sid;
                    }
                    else if (accion == PostActions.VerServicio) return "Elige el servicio que quieres mostrar.";
                    break;
                case PostActions.WhatsApp:
                    if (propio != null)
                    {
                        valor = Telefonos.Normalizar(propio);
                        if (!Telefonos.Valido(valor)) return "Escribe un número de WhatsApp válido (celular de 10 dígitos o con indicativo).";
                    }
                    else if (string.IsNullOrWhiteSpace(negocio?.WhatsApp))
                        return "Tu negocio no tiene WhatsApp configurado (Empresa › Contacto). Escribe otro número.";
                    texto = string.IsNullOrWhiteSpace(dto.ActionText) ? null : dto.ActionText.Trim();
                    if (texto?.Length > 200) return "El mensaje de WhatsApp admite hasta 200 caracteres.";
                    break;
                case PostActions.Llamar:
                    if (propio != null)
                    {
                        valor = Telefonos.Normalizar(propio);
                        if (!Telefonos.Valido(valor)) return "Escribe un número de teléfono válido.";
                    }
                    else if (string.IsNullOrWhiteSpace(negocio?.Phone) && string.IsNullOrWhiteSpace(negocio?.WhatsApp))
                        return "Tu negocio no tiene teléfono configurado (Empresa › Contacto). Escribe otro número.";
                    break;
                case PostActions.ComoLlegar:
                    if (propio != null)
                    {
                        if (propio.Length > DireccionMaxima) return $"La dirección admite hasta {DireccionMaxima} caracteres.";
                        valor = propio;
                    }
                    else if (string.IsNullOrWhiteSpace(negocio?.Address))
                        return "Tu negocio no tiene dirección configurada (Empresa › Contacto). Escribe otra dirección.";
                    break;
                case PostActions.Enlace:
                    if (propio == null) return "Escribe el enlace (por ejemplo, el de tu video de Instagram).";
                    if (EnlaceValido(propio) is { } errEnlace) return errEnlace;
                    valor = propio;
                    break;
            }

            string? boton = null;
            if (accion != PostActions.Ninguna && !string.IsNullOrWhiteSpace(dto.ButtonText))
            {
                boton = dto.ButtonText.Trim();
                if (boton.Length > TextoBotonMaximo) return $"El texto del botón admite hasta {TextoBotonMaximo} caracteres.";
            }

            // Solo se valida al elegirla o cambiarla: si la ya guardada venció, se conserva y la web deja de mostrarla
            if (dto.PromotionId is { } pid && pid != p.PromotionId
                && !await PromosElegibles(businessId, Ahora().Date).AnyAsync(x => x.PromotionId == pid))
                return "Esa promoción no se puede mostrar: debe tener código, estar activa, ser para la web, tener cupo y no haber vencido.";

            p.Title = titulo;
            p.Description = descripcion;
            p.Type = dto.Type;
            p.ActionType = accion;
            p.ServiceId = servicio;
            p.ActionText = texto;
            p.ActionValue = valor;
            p.ButtonText = boton;
            p.Pinned = dto.Pinned;
            p.PromotionId = dto.PromotionId;
            p.DurationDays = dto.DurationDays;
            return null;
        }

        // Enlace del botón: solo https absoluto, con dominio y sin usuario/contraseña (evita javascript:, data:, http:)
        public static string? EnlaceValido(string url)
        {
            if (url.Length > EnlaceMaximo) return $"El enlace admite hasta {EnlaceMaximo} caracteres.";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
                return "El enlace debe empezar por https:// (cópialo completo desde la app o el navegador).";
            if (!string.IsNullOrEmpty(u.UserInfo) || u.HostNameType != UriHostNameType.Dns || !u.Host.Contains('.'))
                return "Ese enlace no es válido.";
            return null;
        }

        // Promociones con código que se pueden mostrar: activas, para la web, no vencidas y con cupo
        private IQueryable<Promotion> PromosElegibles(Guid businessId, DateTime hoy) =>
            _context.Promotions.AsNoTracking().Where(x => x.BusinessId == businessId && x.Kind == PromotionKinds.Code
                && x.Code != null && x.Active && x.ChannelWeb && (x.EndsOn == null || x.EndsOn >= hoy)
                && (x.MaxUses == null || x.UsesCount < x.MaxUses));

        // Inicio pedido: null o ya pasado = ahora; futuro hasta ProgramarHastaDias
        private static (DateTime? Inicio, string? Error) InicioPedido(DateTime? pedido, DateTime ahora)
        {
            if (pedido == null) return (ahora, null);
            var s = pedido.Value;
            s = new DateTime(s.Year, s.Month, s.Day, s.Hour, s.Minute, 0);
            if (s <= ahora) return (ahora, null);
            if (s > ahora.AddDays(ProgramarHastaDias)) return (null, $"Solo puedes programar hasta {ProgramarHastaDias} días adelante.");
            return (s, null);
        }

        // Bloquea la fila de la empresa: serializa el conteo del límite entre pedidos simultáneos
        private async Task BloquearEmpresaAsync(Guid businessId) =>
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT BusinessId FROM Businesses WHERE BusinessId = {businessId} FOR UPDATE");

        private async Task<string?> RevisarLimiteAsync(Guid businessId, Guid postId, DateTime ahora)
        {
            var ocupadas = await _context.BusinessPosts.CountAsync(p => p.BusinessId == businessId && p.PostId != postId
                && p.Status == PostStatuses.Activa && p.EndsAt > ahora);
            return ocupadas >= MaxActivas
                ? $"Ya tienes {MaxActivas} publicaciones activas o programadas, que es el máximo. Retira o elimina una para liberar un espacio (también se libera cuando una vence)."
                : null;
        }

        // Guarda dentro de la transacción con el bloqueo; si la publicación queda ocupando espacio, revisa el límite
        private async Task<ServiceResult<PublicacionDto>> GuardarConLimiteAsync(Guid businessId, BusinessPost p, DateTime ahora)
        {
            await using var tx = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            await BloquearEmpresaAsync(businessId);
            if (OcupaEspacio(p, ahora) && await RevisarLimiteAsync(businessId, p.PostId, ahora) is { } limite)
                return ServiceResult<PublicacionDto>.Conflict(limite);
            // Solo una destacada por empresa
            if (p.Pinned)
                await _context.BusinessPosts.Where(x => x.BusinessId == businessId && x.PostId != p.PostId && x.Pinned)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.Pinned, false));
            p.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            await tx.CommitAsync();
            return ServiceResult<PublicacionDto>.Ok(Dto(p, ahora));
        }

        public async Task<ServiceResult<PublicacionDto>> CrearAsync(Guid businessId, PublicacionGuardarDto dto)
        {
            if (!await _context.Businesses.AnyAsync(x => x.BusinessId == businessId))
                return ServiceResult<PublicacionDto>.NotFound("Empresa no encontrada.");
            var ahora = Ahora();
            var p = new BusinessPost { PostId = Guid.NewGuid(), BusinessId = businessId };
            if (await AplicarContenidoAsync(businessId, p, dto) is { } error) return ServiceResult<PublicacionDto>.BadRequest(error);
            var (inicio, errInicio) = InicioPedido(dto.StartsAt, ahora);
            if (errInicio != null) return ServiceResult<PublicacionDto>.BadRequest(errInicio);
            p.StartsAt = inicio!.Value;
            p.EndsAt = p.StartsAt.AddDays(p.DurationDays);
            p.Status = dto.Publish ? PostStatuses.Activa : PostStatuses.Borrador;
            _context.BusinessPosts.Add(p);
            var r = await GuardarConLimiteAsync(businessId, p, ahora);
            if (!r.Success) _context.Entry(p).State = EntityState.Detached;
            return r;
        }

        public async Task<ServiceResult<PublicacionDto>> EditarAsync(Guid businessId, Guid postId, PublicacionGuardarDto dto)
        {
            var p = await _context.BusinessPosts.FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<PublicacionDto>.NotFound("Publicación no encontrada.");
            var ahora = Ahora();
            var estabaVigente = OcupaEspacio(p, ahora);
            var vencida = p.Status == PostStatuses.Activa && !estabaVigente;
            if (await AplicarContenidoAsync(businessId, p, dto) is { } error) return ServiceResult<PublicacionDto>.BadRequest(error);

            if (vencida && !dto.Publish)
            {
                // Vencida que solo se corrige: sigue vencida (la nueva duración se usa al volver a publicarla).
                // No ocupa espacio (no revisa el límite); pasa por el bloqueo por si se marca destacada.
                return await GuardarConLimiteAsync(businessId, p, ahora);
            }

            // Una publicación en curso conserva su inicio (no se mueve hacia atrás); el resto (borrador, programada,
            // retirada o vencida que se vuelve a publicar) toma el pedido. El estado solo cambia aquí para la vencida
            // con Publish (sigue Activa con fechas nuevas); borrador y retirada se publican con CambiarEstado.
            if (!(estabaVigente && p.StartsAt <= ahora))
            {
                var (inicio, errInicio) = InicioPedido(dto.StartsAt, ahora);
                if (errInicio != null) return ServiceResult<PublicacionDto>.BadRequest(errInicio);
                p.StartsAt = inicio!.Value;
            }
            p.EndsAt = p.StartsAt.AddDays(p.DurationDays);
            if (estabaVigente && p.EndsAt <= ahora)
                return ServiceResult<PublicacionDto>.BadRequest("Con esa duración la publicación ya habría vencido. Elige más días o retírala.");
            return await GuardarConLimiteAsync(businessId, p, ahora);
        }

        public async Task<ServiceResult<PublicacionDto>> CambiarEstadoAsync(Guid businessId, Guid postId, string accion)
        {
            var p = await _context.BusinessPosts.FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<PublicacionDto>.NotFound("Publicación no encontrada.");
            var ahora = Ahora();
            switch (accion?.ToLowerInvariant())
            {
                case "retirar":
                    if (!OcupaEspacio(p, ahora)) return ServiceResult<PublicacionDto>.BadRequest("Solo se retira una publicación publicada o programada.");
                    p.Status = PostStatuses.Retirada;
                    p.UpdatedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync();
                    return ServiceResult<PublicacionDto>.Ok(Dto(p, ahora));
                case "publicar":
                    if (OcupaEspacio(p, ahora)) return ServiceResult<PublicacionDto>.Ok(Dto(p, ahora));
                    // Un inicio futuro se respeta (queda programada); si ya pasó (borrador viejo, retirada o vencida), empieza ahora
                    if (p.StartsAt <= ahora) p.StartsAt = ahora;
                    p.EndsAt = p.StartsAt.AddDays(p.DurationDays);
                    p.Status = PostStatuses.Activa;
                    return await GuardarConLimiteAsync(businessId, p, ahora);
                default:
                    return ServiceResult<PublicacionDto>.BadRequest("Acción no válida.");
            }
        }

        public async Task<ServiceResult<PublicacionDto>> DuplicarAsync(Guid businessId, Guid postId)
        {
            var o = await _context.BusinessPosts.AsNoTracking().FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            if (o == null) return ServiceResult<PublicacionDto>.NotFound("Publicación no encontrada.");
            var ahora = Ahora();
            // La copia queda en borrador (no ocupa espacio) y comparte la imagen
            var titulo = o.Title.Length <= 62 ? $"{o.Title} (copia)" : o.Title;
            var p = new BusinessPost
            {
                PostId = Guid.NewGuid(), BusinessId = businessId, Title = titulo, Description = o.Description, Type = o.Type,
                ImageUrl = o.ImageUrl, ActionType = o.ActionType, ServiceId = o.ServiceId, ActionText = o.ActionText,
                ActionValue = o.ActionValue, ButtonText = o.ButtonText, PromotionId = o.PromotionId,
                StartsAt = ahora, DurationDays = o.DurationDays, EndsAt = ahora.AddDays(o.DurationDays), Status = PostStatuses.Borrador
            };
            _context.BusinessPosts.Add(p);
            await _context.SaveChangesAsync();
            return ServiceResult<PublicacionDto>.Ok(Dto(p, ahora));
        }

        public async Task<bool> EliminarAsync(Guid businessId, Guid postId)
        {
            var p = await _context.BusinessPosts.FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            if (p == null) return false;
            _context.BusinessPosts.Remove(p);
            await _context.SaveChangesAsync();
            await BorrarImagenSiHuerfanaAsync(p.ImageUrl);
            return true;
        }

        public async Task<ServiceResult<PublicacionDto>> SubirImagenAsync(Guid businessId, Guid postId, IFormFile archivo)
        {
            var p = await _context.BusinessPosts.FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<PublicacionDto>.NotFound("Publicación no encontrada.");
            await using var stream = archivo.OpenReadStream();
            var (error, extension) = await Imagenes.ValidarAsync(archivo, stream, ImagenMaxima);
            if (error != null) return ServiceResult<PublicacionDto>.BadRequest(error);

            // Nombre con marca de tiempo: nunca se sobrescribe un archivo (caché inmutable de /archivos)
            var url = await _almacen.GuardarAsync($"publicaciones/{businessId}/{DateTime.UtcNow.Ticks}{extension}", stream, archivo.ContentType);
            var anterior = p.ImageUrl;
            p.ImageUrl = url;
            p.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            await BorrarImagenSiHuerfanaAsync(anterior);
            return ServiceResult<PublicacionDto>.Ok(Dto(p, Ahora()));
        }

        public async Task<ServiceResult<PublicacionDto>> QuitarImagenAsync(Guid businessId, Guid postId)
        {
            var p = await _context.BusinessPosts.FirstOrDefaultAsync(x => x.PostId == postId && x.BusinessId == businessId);
            if (p == null) return ServiceResult<PublicacionDto>.NotFound("Publicación no encontrada.");
            var anterior = p.ImageUrl;
            p.ImageUrl = null;
            p.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            await BorrarImagenSiHuerfanaAsync(anterior);
            return ServiceResult<PublicacionDto>.Ok(Dto(p, Ahora()));
        }

        // Borra el archivo solo si ninguna publicación lo usa (las copias comparten imagen)
        private async Task BorrarImagenSiHuerfanaAsync(string? url)
        {
            if (string.IsNullOrEmpty(url)) return;
            // Sin filtro de empresa: la URL es única en todo el sistema y aquí solo importa si alguien la usa
            if (await _context.BusinessPosts.IgnoreQueryFilters().AnyAsync(p => p.ImageUrl == url)) return;
            try { await _almacen.BorrarAsync(url); }
            catch (Exception ex) { _log.LogWarning(ex, "No se pudo borrar la imagen de publicación {Url}.", url); }
        }

        public async Task<List<PublicPostDto>> VigentesAsync(Guid businessId)
        {
            var ahora = Ahora();
            var posts = await _context.BusinessPosts.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.Status == PostStatuses.Activa && p.StartsAt <= ahora && p.EndsAt > ahora)
                .OrderByDescending(p => p.Pinned).ThenByDescending(p => p.StartsAt).Take(MaxActivas)
                .Select(p => new { Dto = new PublicPostDto
                {
                    PostId = p.PostId, Title = p.Title, Description = p.Description, Type = p.Type, ImageUrl = p.ImageUrl,
                    ActionType = p.ActionType, ServiceId = p.ServiceId, ActionText = p.ActionText,
                    ActionValue = p.ActionValue, ButtonText = p.ButtonText, Pinned = p.Pinned
                }, p.PromotionId }).ToListAsync();

            // El código solo sale si la promoción sigue siendo mostrable hoy (activa, web, vigente y con cupo)
            var ids = posts.Where(x => x.PromotionId != null).Select(x => x.PromotionId!.Value).Distinct().ToList();
            var promos = ids.Count == 0 ? new()
                : await PromosElegibles(businessId, ahora.Date).Where(x => ids.Contains(x.PromotionId))
                    .ToDictionaryAsync(x => x.PromotionId, x => new { x.Name, Code = x.Code! });
            foreach (var x in posts)
                if (x.PromotionId is { } id && promos.TryGetValue(id, out var promo))
                { x.Dto.PromoName = promo.Name; x.Dto.PromoCode = promo.Code; }
            return posts.Select(x => x.Dto).ToList();
        }

        // Limpieza central (un solo proceso para todas las empresas): borra las vencidas o retiradas hace más de
        // DiasConservar días y sus imágenes huérfanas. Los borradores no se tocan.
        public async Task<int> LimpiarAsync(CancellationToken ct = default)
        {
            var limite = Ahora().AddDays(-DiasConservar);
            var viejas = await _context.BusinessPosts.IgnoreQueryFilters()
                .Where(p => p.Status != PostStatuses.Borrador && p.EndsAt < limite)
                .Take(500).ToListAsync(ct);
            if (viejas.Count == 0) return 0;
            _context.BusinessPosts.RemoveRange(viejas);
            await _context.SaveChangesAsync(ct);
            foreach (var url in viejas.Select(p => p.ImageUrl).Where(u => u != null).Distinct())
                await BorrarImagenSiHuerfanaAsync(url);
            return viejas.Count;
        }
    }

    // Revisa cada 6 horas; la visibilidad no depende de esto (la consulta pública ya filtra por fechas)
    public class PublicacionesJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<PublicacionesJob> _log;

        public PublicacionesJob(IServiceScopeFactory scopes, ILogger<PublicacionesJob> log)
        {
            _scopes = scopes;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var n = await scope.ServiceProvider.GetRequiredService<IPublicacionesService>().LimpiarAsync(stoppingToken);
                    if (n > 0) _log.LogInformation("Publicaciones: se borraron {N} vencidas o retiradas hace más de {D} días.", n, PublicacionesService.DiasConservar);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _log.LogError(ex, "Falló la limpieza de publicaciones."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
