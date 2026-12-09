using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Almacen;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Quién hace el cambio. Gestiona = dueño o workphotos.manage sobre esa persona (o business.edit en la galería de la
    // empresa); EsPropia = la galería es la suya. Lo calcula el controlador con ITenantGuard.
    public sealed record ActorFotos(Guid UserId, bool Gestiona, bool EsPropia, bool EsDueno);

    // Fotos de trabajo (docs/GALERIAS.md): «Su trabajo» de cada persona (UserId) y la Galería de la empresa (UserId null).
    // Las reglas viven aquí: límites (LimitesContenido) con la fila de la empresa bloqueada, quién puede cambiar qué
    // según Businesses.TeamWorkPhotos, aprobación y avisos. Las imágenes pasan siempre por ProcesadorImagenes.
    public interface IFotosTrabajoService
    {
        Task<ServiceResult<GaleriaTrabajoDto>> GaleriaAsync(Guid businessId, Guid? userId, ActorFotos actor);
        Task<ServiceResult<FotoTrabajoDto>> SubirAsync(Guid businessId, Guid? userId, IFormFile archivo, FotoTrabajoSubirDto dto, ActorFotos actor);
        Task<ServiceResult<FotoTrabajoDto>> EditarAsync(Guid businessId, Guid? userId, Guid photoId, FotoTrabajoEditarDto dto, ActorFotos actor);
        Task<ServiceResult<bool>> OrdenarAsync(Guid businessId, Guid? userId, List<Guid> photoIds, ActorFotos actor);
        Task<ServiceResult<bool>> BorrarAsync(Guid businessId, Guid? userId, Guid photoId, ActorFotos actor);
        Task<List<FotoTrabajoPendienteDto>> PendientesAsync(Guid businessId);
        Task<ServiceResult<bool>> RevisarAsync(Guid businessId, Guid photoId, FotoTrabajoRevisarDto dto, ActorFotos actor);
        Task<FotosTrabajoResumenDto> ResumenAsync(Guid businessId);
        Task<List<GaleriaEquipoPersonaDto>> GaleriaEquipoAsync(Guid businessId);
    }

    public class FotosTrabajoService : IFotosTrabajoService
    {
        // Lo que llega ya achicado por el panel (~0,4–0,7 MB); el tope deja margen a una foto sin achicar
        public const long ArchivoMaximo = 6 * 1024 * 1024;

        public const string SeccionGaleria = "galeria";
        public const string EnlaceRevision = "equipo?revisar=fotos";

        private readonly AgendaProDbContext _context;
        private readonly IAlmacenArchivos _almacen;
        private readonly INotificationService _avisos;
        private readonly ILogger<FotosTrabajoService> _log;

        public FotosTrabajoService(AgendaProDbContext context, IAlmacenArchivos almacen, INotificationService avisos, ILogger<FotosTrabajoService> log)
        {
            _context = context;
            _almacen = almacen;
            _avisos = avisos;
            _log = log;
        }

        private static int Maximo(Guid? userId) => userId == null ? LimitesContenido.FotosGaleria : LimitesContenido.FotosTrabajoPorPersona;

        // Puede subir, ordenar, editar y borrar: quien gestiona siempre; la persona en su galería salvo con «solo gestión»
        private static bool PuedeEditar(ActorFotos a, int modo) => a.Gestiona || (a.EsPropia && modo != TeamWorkPhotosModes.SoloGestion);
        private static bool VaARevision(ActorFotos a, int modo) => !a.Gestiona && modo == TeamWorkPhotosModes.ConAprobacion;

        private Task<int> ModoAsync(Guid businessId) =>
            _context.Businesses.AsNoTracking().Where(b => b.BusinessId == businessId).Select(b => b.TeamWorkPhotos).FirstOrDefaultAsync();

        // La persona existe en la empresa y atiende (solo quien atiende sale en la web)
        private async Task<(User? Persona, string? Error)> PersonaAsync(Guid businessId, Guid userId)
        {
            var u = await _context.Users.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId && x.BusinessId == businessId);
            if (u == null) return (null, "Persona no encontrada.");
            if (!u.IsWorker) return (null, "Las fotos de trabajo son para quien atiende.");
            return (u, null);
        }

        private IQueryable<WorkPhoto> DeGaleria(Guid businessId, Guid? userId) =>
            _context.WorkPhotos.Where(p => p.BusinessId == businessId && p.UserId == userId);

        // ------------------------------------------------------------------ Listar
        public async Task<ServiceResult<GaleriaTrabajoDto>> GaleriaAsync(Guid businessId, Guid? userId, ActorFotos actor)
        {
            if (userId is Guid uid)
            {
                var (_, error) = await PersonaAsync(businessId, uid);
                if (error != null) return ServiceResult<GaleriaTrabajoDto>.NotFound(error);
            }
            var modo = await ModoAsync(businessId);
            var fotos = await DeGaleria(businessId, userId).AsNoTracking()
                .OrderBy(p => p.SortOrder).ThenBy(p => p.CreatedAt)
                .Select(Proyeccion(userId)).ToListAsync();
            return ServiceResult<GaleriaTrabajoDto>.Ok(new GaleriaTrabajoDto
            {
                Photos = fotos,
                Max = Maximo(userId),
                Mode = modo,
                CanEdit = userId == null ? actor.Gestiona : PuedeEditar(actor, modo),
                RequiresReview = userId != null && VaARevision(actor, modo)
            });
        }

        private static System.Linq.Expressions.Expression<Func<WorkPhoto, FotoTrabajoDto>> Proyeccion(Guid? userId) => p => new FotoTrabajoDto
        {
            PhotoId = p.PhotoId,
            UserId = p.UserId,
            ServiceId = p.ServiceId,
            ServiceName = p.Service != null ? p.Service.Name : null,
            ServiceUnavailable = p.ServiceId != null && (!p.Service!.Active
                || (userId != null && !p.Service.UserServices.Any(us => us.UserId == userId))),
            Tag = p.Tag,
            Caption = p.Caption,
            SortOrder = p.SortOrder,
            IsCover = p.IsCover,
            IsHidden = p.IsHidden,
            Status = p.Status,
            UrlSmall = p.UrlSmall,
            UrlMedium = p.UrlMedium,
            UrlLarge = p.UrlLarge,
            Width = p.Width,
            Height = p.Height,
            CreatedAt = p.CreatedAt
        };

        private async Task<FotoTrabajoDto> DtoAsync(Guid photoId, Guid? userId) =>
            await _context.WorkPhotos.AsNoTracking().Where(p => p.PhotoId == photoId).Select(Proyeccion(userId)).FirstAsync();

        // ------------------------------------------------------------------ Clasificación
        private sealed record Clasificacion(Guid? ServiceId, string? Tag, string? Caption);

        private async Task<(Clasificacion? Valor, string? Error)> ClasificarAsync(Guid businessId, Guid? userId, Guid? serviceId, string? tag, string? caption, Guid? servicioActual)
        {
            tag = Limpio(tag);
            caption = Limpio(caption);
            if (tag?.Length > 24) return (null, "La etiqueta puede tener hasta 24 caracteres.");
            if (caption?.Length > 120) return (null, "La descripción puede tener hasta 120 caracteres.");
            // Un servicio que ya estaba ligado se conserva aunque hoy no se reserve (la web lo muestra sin «Reservar»)
            if (serviceId is Guid sid && sid != servicioActual)
            {
                var s = await _context.Services.AsNoTracking().Where(x => x.ServiceId == sid && x.BusinessId == businessId)
                    .Select(x => new { x.Active, Hace = userId == null || x.UserServices.Any(us => us.UserId == userId) })
                    .FirstOrDefaultAsync();
                if (s == null || !s.Active) return (null, "Ese servicio no existe o está inactivo.");
                if (!s.Hace) return (null, "Elige un servicio que esta persona haga.");
            }
            return (new Clasificacion(serviceId, tag, caption), null);
        }

        // ------------------------------------------------------------------ Subir
        public async Task<ServiceResult<FotoTrabajoDto>> SubirAsync(Guid businessId, Guid? userId, IFormFile archivo, FotoTrabajoSubirDto dto, ActorFotos actor)
        {
            User? persona = null;
            if (userId is Guid uid)
            {
                (persona, var error) = await PersonaAsync(businessId, uid);
                if (error != null) return ServiceResult<FotoTrabajoDto>.NotFound(error);
            }
            var modo = await ModoAsync(businessId);
            if (userId != null && !PuedeEditar(actor, modo))
                return ServiceResult<FotoTrabajoDto>.Unauthorized("En tu empresa, las fotos de tu trabajo las sube quien gestiona el equipo.");

            if (archivo.Length == 0) return ServiceResult<FotoTrabajoDto>.BadRequest("El archivo está vacío.");
            if (archivo.Length > ArchivoMaximo) return ServiceResult<FotoTrabajoDto>.BadRequest($"La imagen no puede pesar más de {ArchivoMaximo / (1024 * 1024)} MB.");

            var (clas, errClas) = await ClasificarAsync(businessId, userId, dto.ServiceId, dto.Tag, dto.Caption, null);
            if (errClas != null) return ServiceResult<FotoTrabajoDto>.BadRequest(errClas);

            // La imagen se procesa fuera de la transacción (es lo más lento)
            ProcesadorImagenes.Resultado img;
            await using (var copia = new MemoryStream())
            {
                await using (var s = archivo.OpenReadStream()) await s.CopyToAsync(copia);
                copia.Position = 0;
                var (r, errImg) = await ProcesadorImagenes.ProcesarAsync(copia);
                if (errImg != null) return ServiceResult<FotoTrabajoDto>.BadRequest(errImg);
                img = r!;
            }

            var pendiente = userId != null && VaARevision(actor, modo);
            var foto = new WorkPhoto
            {
                PhotoId = Guid.NewGuid(),
                BusinessId = businessId,
                UserId = userId,
                ServiceId = clas!.ServiceId,
                Tag = clas.Tag,
                Caption = clas.Caption,
                IsCover = dto.IsCover,
                IsHidden = dto.IsHidden,
                Status = pendiente ? WorkPhotoStatuses.Pendiente : WorkPhotoStatuses.Publicada,
                Width = img.Ancho,
                Height = img.Alto,
                Bytes = img.Bytes,
                CreatedByUserId = actor.UserId == Guid.Empty ? null : actor.UserId,
                CreatedAt = DateTime.UtcNow
            };

            var guardadas = new List<string>();
            await using var tx = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            try
            {
                // Bloquea la fila de la empresa: dos subidas a la vez no pasan del tope
                await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT BusinessId FROM Businesses WHERE BusinessId = {businessId} FOR UPDATE");
                var orden = await DeGaleria(businessId, userId).Select(p => p.SortOrder).ToListAsync();
                var max = Maximo(userId);
                if (orden.Count >= max)
                    return ServiceResult<FotoTrabajoDto>.Conflict(userId == null
                        ? $"Ya tienes {max} de {max} fotos en la galería. Elimina una para subir otra."
                        : $"Ya hay {max} de {max} fotos. Elimina una para subir otra.");
                foto.SortOrder = orden.Count == 0 ? 0 : orden.Max() + 1;

                // Nombre con marca de tiempo: nunca se sobrescribe un archivo (caché inmutable de /archivos)
                var baseRuta = $"trabajos/{businessId}/{foto.PhotoId:N}-{DateTime.UtcNow.Ticks}";
                foto.UrlSmall = await GuardarAsync($"{baseRuta}-{ProcesadorImagenes.Chica.Sufijo}.webp", img.Chica, guardadas);
                foto.UrlMedium = await GuardarAsync($"{baseRuta}-{ProcesadorImagenes.Media.Sufijo}.webp", img.Media, guardadas);
                foto.UrlLarge = await GuardarAsync($"{baseRuta}-{ProcesadorImagenes.Grande.Sufijo}.webp", img.Grande, guardadas);

                if (foto.IsCover) await QuitarPortadaAsync(businessId, userId, foto.PhotoId);
                _context.WorkPhotos.Add(foto);
                if (userId == null && orden.Count == 0) await AgregarSeccionGaleriaAsync(businessId, false);
                else if (userId != null && !pendiente) await AgregarSeccionGaleriaAsync(businessId, true);
                if (persona != null) await AvisarSubidaAsync(businessId, persona, actor, pendiente);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                foreach (var url in guardadas) await _almacen.BorrarAsync(url);
                throw;
            }
            return ServiceResult<FotoTrabajoDto>.Ok(await DtoAsync(foto.PhotoId, userId));
        }

        private async Task<string> GuardarAsync(string ruta, byte[] datos, List<string> guardadas)
        {
            await using var ms = new MemoryStream(datos);
            var url = await _almacen.GuardarAsync(ruta, ms, "image/webp");
            guardadas.Add(url);
            return url;
        }

        private Task QuitarPortadaAsync(Guid businessId, Guid? userId, Guid excepto) =>
            DeGaleria(businessId, userId).Where(p => p.PhotoId != excepto && p.IsCover)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.IsCover, false));

        // La galería es una sección nueva: a quien ya guardó un orden de secciones (solo guarda las visibles) se le agrega
        // una sola vez, después de «Nuestra historia», al subir la primera foto. Después manda lo que elija en Orden.
        // También con la primera foto publicada del equipo, si la galería las incluye (GALERIAS.md §9).
        private async Task AgregarSeccionGaleriaAsync(Guid businessId, bool delEquipo)
        {
            var b = await _context.Businesses.FirstAsync(x => x.BusinessId == businessId);
            var c = PaginaService.Leer(b.PageJson);
            if (c.GallerySectionAdded || (delEquipo && !PaginaService.IncluyeEquipo(c))) return;
            c.GallerySectionAdded = true;
            if (c.Sections != null && !c.Sections.Contains(SeccionGaleria))
            {
                var i = c.Sections.IndexOf("nosotros");
                c.Sections.Insert(i >= 0 ? i + 1 : c.Sections.Count, SeccionGaleria);
            }
            b.PageJson = PaginaService.Escribir(c);
        }

        private async Task AvisarSubidaAsync(Guid businessId, User persona, ActorFotos actor, bool pendiente)
        {
            var nombre = PrimerNombre(persona.Name);
            if (pendiente)
            {
                var revisan = await _avisos.WithPermissionAsync(businessId, PermissionCodes.WorkPhotosManage);
                await _avisos.NotifyAsync(businessId, revisan, NotificationTypes.WorkPhotoPending,
                    $"{nombre} subió una foto de su trabajo para revisar", "Apruébala para que salga en su perfil de tu página.", EnlaceRevision, exceptUserId: actor.UserId);
            }
            else if (actor.EsPropia && !actor.EsDueno)
            {
                await _avisos.NotifyAsync(businessId, await _avisos.OwnersAsync(businessId), NotificationTypes.WorkPhotoAdded,
                    $"{nombre} publicó una foto de su trabajo", "Ya se ve en su perfil de tu página.", "equipo", exceptUserId: actor.UserId);
            }
            else if (!actor.EsPropia)
            {
                await _avisos.NotifyAsync(businessId, new[] { persona.UserId }, NotificationTypes.WorkPhotoAdded,
                    "Agregaron una foto a tu trabajo", "Ya se ve en tu perfil de la página. Puedes verla en Mi perfil.", "perfil", exceptUserId: actor.UserId);
            }
        }

        // ------------------------------------------------------------------ Editar, ordenar y borrar
        private async Task<(WorkPhoto? Foto, ServiceResult<T>? Error)> FotoEditableAsync<T>(Guid businessId, Guid? userId, Guid photoId, ActorFotos actor)
        {
            if (userId != null && !PuedeEditar(actor, await ModoAsync(businessId)))
                return (null, ServiceResult<T>.Unauthorized("En tu empresa, las fotos de tu trabajo las cambia quien gestiona el equipo."));
            var foto = await DeGaleria(businessId, userId).FirstOrDefaultAsync(p => p.PhotoId == photoId);
            return foto == null ? (null, ServiceResult<T>.NotFound("Foto no encontrada.")) : (foto, null);
        }

        public async Task<ServiceResult<FotoTrabajoDto>> EditarAsync(Guid businessId, Guid? userId, Guid photoId, FotoTrabajoEditarDto dto, ActorFotos actor)
        {
            var (foto, err) = await FotoEditableAsync<FotoTrabajoDto>(businessId, userId, photoId, actor);
            if (err != null) return err;
            var (clas, errClas) = await ClasificarAsync(businessId, userId, dto.ServiceId, dto.Tag, dto.Caption, foto!.ServiceId);
            if (errClas != null) return ServiceResult<FotoTrabajoDto>.BadRequest(errClas);

            foto.ServiceId = clas!.ServiceId;
            foto.Tag = clas.Tag;
            foto.Caption = clas.Caption;
            foto.IsHidden = dto.IsHidden;
            if (dto.IsCover && !foto.IsCover) await QuitarPortadaAsync(businessId, userId, foto.PhotoId);
            foto.IsCover = dto.IsCover;
            await _context.SaveChangesAsync();
            return ServiceResult<FotoTrabajoDto>.Ok(await DtoAsync(foto.PhotoId, userId));
        }

        public async Task<ServiceResult<bool>> OrdenarAsync(Guid businessId, Guid? userId, List<Guid> photoIds, ActorFotos actor)
        {
            if (userId != null && !PuedeEditar(actor, await ModoAsync(businessId)))
                return ServiceResult<bool>.Unauthorized("En tu empresa, las fotos de tu trabajo las cambia quien gestiona el equipo.");
            var fotos = await DeGaleria(businessId, userId).ToListAsync();
            if (photoIds.Count != fotos.Count || photoIds.Distinct().Count() != fotos.Count || fotos.Any(f => !photoIds.Contains(f.PhotoId)))
                return ServiceResult<bool>.BadRequest("La lista de fotos no coincide con la galería.");
            foreach (var f in fotos) f.SortOrder = photoIds.IndexOf(f.PhotoId);
            await _context.SaveChangesAsync();
            return ServiceResult<bool>.Ok(true);
        }

        public async Task<ServiceResult<bool>> BorrarAsync(Guid businessId, Guid? userId, Guid photoId, ActorFotos actor)
        {
            var (foto, err) = await FotoEditableAsync<bool>(businessId, userId, photoId, actor);
            if (err != null) return err;
            _context.WorkPhotos.Remove(foto!);
            await _context.SaveChangesAsync();
            await BorrarArchivosAsync(foto!);
            return ServiceResult<bool>.Ok(true);
        }

        private async Task BorrarArchivosAsync(WorkPhoto f)
        {
            foreach (var url in new[] { f.UrlSmall, f.UrlMedium, f.UrlLarge })
            {
                try { await _almacen.BorrarAsync(url); }
                catch (Exception ex) { _log.LogWarning(ex, "No se pudo borrar el archivo {Url}", url); }
            }
        }

        // ------------------------------------------------------------------ Revisión
        public Task<List<FotoTrabajoPendienteDto>> PendientesAsync(Guid businessId) =>
            _context.WorkPhotos.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.UserId != null && p.Status == WorkPhotoStatuses.Pendiente && p.User!.Active)
                .OrderBy(p => p.CreatedAt)
                .Select(p => new FotoTrabajoPendienteDto
                {
                    PhotoId = p.PhotoId,
                    UserId = p.UserId,
                    UserName = p.User!.Name,
                    UserPhotoUrl = p.User.PhotoUrl,
                    ServiceId = p.ServiceId,
                    ServiceName = p.Service != null ? p.Service.Name : null,
                    ServiceUnavailable = p.ServiceId != null && (!p.Service!.Active || !p.Service.UserServices.Any(us => us.UserId == p.UserId)),
                    Tag = p.Tag,
                    Caption = p.Caption,
                    SortOrder = p.SortOrder,
                    IsCover = p.IsCover,
                    IsHidden = p.IsHidden,
                    Status = p.Status,
                    UrlSmall = p.UrlSmall,
                    UrlMedium = p.UrlMedium,
                    UrlLarge = p.UrlLarge,
                    Width = p.Width,
                    Height = p.Height,
                    CreatedAt = p.CreatedAt
                }).ToListAsync();

        public async Task<ServiceResult<bool>> RevisarAsync(Guid businessId, Guid photoId, FotoTrabajoRevisarDto dto, ActorFotos actor)
        {
            var foto = await _context.WorkPhotos.Include(p => p.User)
                .FirstOrDefaultAsync(p => p.PhotoId == photoId && p.BusinessId == businessId && p.UserId != null);
            if (foto == null) return ServiceResult<bool>.NotFound("Foto no encontrada.");
            if (foto.Status != WorkPhotoStatuses.Pendiente) return ServiceResult<bool>.Conflict("Esa foto ya fue revisada.");
            var nota = Limpio(dto.Note);
            if (nota?.Length > 160) return ServiceResult<bool>.BadRequest("El motivo puede tener hasta 160 caracteres.");

            if (dto.Approve)
            {
                foto.Status = WorkPhotoStatuses.Publicada;
                foto.ReviewedByUserId = actor.UserId;
                foto.ReviewedAt = DateTime.UtcNow;
                if (foto.User!.Active && foto.User.ShowOnWeb) await AgregarSeccionGaleriaAsync(businessId, true);
                await _avisos.NotifyAsync(businessId, new[] { foto.UserId!.Value }, NotificationTypes.WorkPhotoReviewed,
                    "Aprobaron tu foto de trabajo", "Ya se ve en tu perfil de la página.", "perfil", exceptUserId: actor.UserId);
                await _context.SaveChangesAsync();
                return ServiceResult<bool>.Ok(true);
            }

            _context.WorkPhotos.Remove(foto);
            await _avisos.NotifyAsync(businessId, new[] { foto.UserId!.Value }, NotificationTypes.WorkPhotoReviewed,
                "No se publicó una foto de tu trabajo", nota ?? "Puedes subir otra cuando quieras.", "perfil", exceptUserId: actor.UserId);
            await _context.SaveChangesAsync();
            await BorrarArchivosAsync(foto);
            return ServiceResult<bool>.Ok(true);
        }

        public async Task<FotosTrabajoResumenDto> ResumenAsync(Guid businessId)
        {
            var filas = await _context.WorkPhotos.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.UserId != null)
                .GroupBy(p => p.UserId!.Value)
                .Select(g => new { UserId = g.Key, Total = g.Count(), Pendientes = g.Count(p => p.Status == WorkPhotoStatuses.Pendiente && p.User!.Active) })
                .ToListAsync();
            return new FotosTrabajoResumenDto
            {
                Pending = filas.Sum(f => f.Pendientes),
                Counts = filas.ToDictionary(f => f.UserId, f => f.Total)
            };
        }

        // ------------------------------------------------------------------ Web pública
        // Publicadas y no ocultas, la portada primero. bookable: el servicio está activo (y, por persona, ella lo hace).
        internal static async Task<List<PublicFotoTrabajoDto>> PublicasAsync(AgendaProDbContext context, Guid businessId, Guid? userId, bool reservasAbiertas)
        {
            var filas = await context.WorkPhotos.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.UserId == userId && p.Status == WorkPhotoStatuses.Publicada && !p.IsHidden)
                .OrderByDescending(p => p.IsCover).ThenBy(p => p.SortOrder).ThenBy(p => p.CreatedAt)
                .Select(p => new
                {
                    p.PhotoId, p.UrlSmall, p.UrlMedium, p.UrlLarge, p.Width, p.Height, p.Caption, p.ServiceId, p.Tag,
                    Servicio = p.Service != null ? p.Service.Name : null,
                    Categoria = p.Service != null && p.Service.Category != null && p.Service.Category.Active ? p.Service.Category.Name : null,
                    Activo = p.Service != null && p.Service.Active
                        && (userId == null || p.Service.UserServices.Any(us => us.UserId == userId))
                })
                .ToListAsync();
            return filas.Select(p => new PublicFotoTrabajoDto
            {
                PhotoId = p.PhotoId,
                UrlSmall = p.UrlSmall,
                UrlMedium = p.UrlMedium,
                UrlLarge = p.UrlLarge,
                Width = p.Width,
                Height = p.Height,
                Caption = p.Caption,
                ServiceId = p.Activo ? p.ServiceId : null,
                Label = p.Servicio ?? p.Tag,
                Group = p.Servicio != null ? (p.Categoria ?? p.Tag) : p.Tag,
                Bookable = reservasAbiertas && p.Activo,
                Source = userId == null ? FuentesFotoTrabajo.Empresa : FuentesFotoTrabajo.Equipo
            }).ToList();
        }

        // Fotos del equipo para la galería pública (GALERIAS.md §9): las de quienes salen en la web, en el orden del
        // equipo (la lista llega ya ordenada) y, dentro de cada persona, en su orden (la portada primero), con el autor.
        // Grupo: la categoría del servicio ligado o, con solo etiqueta libre, «Diseños».
        internal static async Task<List<PublicFotoTrabajoDto>> PublicasEquipoAsync(AgendaProDbContext context, Guid businessId,
            IReadOnlyList<(Guid UserId, string Nombre, string? Foto)> equipo, bool reservasAbiertas)
        {
            if (equipo.Count == 0) return new();
            var ids = equipo.Select(e => e.UserId).ToList();
            var filas = await context.WorkPhotos.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.UserId != null && ids.Contains(p.UserId.Value)
                    && p.Status == WorkPhotoStatuses.Publicada && !p.IsHidden)
                .OrderByDescending(p => p.IsCover).ThenBy(p => p.SortOrder).ThenBy(p => p.CreatedAt)
                .Select(p => new
                {
                    UserId = p.UserId!.Value,
                    p.PhotoId, p.UrlSmall, p.UrlMedium, p.UrlLarge, p.Width, p.Height, p.Caption, p.ServiceId, p.Tag,
                    Servicio = p.Service != null ? p.Service.Name : null,
                    Categoria = p.Service != null && p.Service.Category != null && p.Service.Category.Active ? p.Service.Category.Name : null,
                    Activo = p.Service != null && p.Service.Active && p.Service.UserServices.Any(us => us.UserId == p.UserId)
                })
                .ToListAsync();
            var porPersona = filas.ToLookup(f => f.UserId);
            return equipo.SelectMany(e => porPersona[e.UserId].Select(p => new PublicFotoTrabajoDto
            {
                PhotoId = p.PhotoId,
                UrlSmall = p.UrlSmall,
                UrlMedium = p.UrlMedium,
                UrlLarge = p.UrlLarge,
                Width = p.Width,
                Height = p.Height,
                Caption = p.Caption,
                ServiceId = p.Activo ? p.ServiceId : null,
                Label = p.Servicio ?? p.Tag,
                Group = p.Servicio != null ? (p.Categoria ?? p.Tag) : p.Tag != null ? FuentesFotoTrabajo.GrupoDisenos : null,
                Bookable = reservasAbiertas && p.Activo,
                Source = FuentesFotoTrabajo.Equipo,
                UserId = e.UserId,
                AuthorName = e.Nombre,
                AuthorPhotoUrl = e.Foto
            })).ToList();
        }

        // Fotos del equipo visibles en la web, agrupadas por persona en el orden del equipo (solo lectura para el panel:
        // «Ver las de mi equipo» en Mi página web › Galería)
        public async Task<List<GaleriaEquipoPersonaDto>> GaleriaEquipoAsync(Guid businessId)
        {
            var b = await _context.Businesses.AsNoTracking().FirstAsync(x => x.BusinessId == businessId);
            var equipo = await EquipoWebOrdenadoAsync(_context, b);
            var fotos = await PublicasEquipoAsync(_context, businessId, equipo, true);
            return equipo.Select(e => new GaleriaEquipoPersonaDto
            {
                UserId = e.UserId,
                Name = e.Nombre,
                PhotoUrl = e.Foto,
                Photos = fotos.Where(f => f.UserId == e.UserId).ToList()
            }).Where(p => p.Photos.Count > 0).ToList();
        }

        // Quienes salen en la web (activos, atienden y ShowOnWeb), en el orden de Mi página web › Orden del equipo
        internal static async Task<List<(Guid UserId, string Nombre, string? Foto)>> EquipoWebOrdenadoAsync(AgendaProDbContext context, Business b)
        {
            var personas = await PublicService.EquipoWeb(context, b.BusinessId)
                .OrderBy(u => u.Name)
                .Select(u => new PersonaOrden { UserId = u.UserId, Name = u.Name, PhotoUrl = u.PhotoUrl, IsOwner = u.UserId == b.OwnerUserId })
                .ToListAsync();
            var notas = await PublicService.NotasPorPersonaAsync(context, b.BusinessId);
            foreach (var p in personas)
                if (notas.TryGetValue(p.UserId, out var cal)) { p.RatingCount = cal.Count; p.RatingAverage = cal.Average; }
            return PaginaService.OrdenarEquipo(personas, PaginaService.Leer(b.PageJson))
                .Select(p => (p.UserId, p.Name, p.PhotoUrl)).ToList();
        }

        private sealed class PersonaOrden : IPersonaWeb
        {
            public Guid UserId { get; set; }
            public string Name { get; set; } = null!;
            public string? PhotoUrl { get; set; }
            public bool IsOwner { get; set; }
            public double RatingAverage { get; set; }
            public int RatingCount { get; set; }
        }

        // Cuántas fotos visibles tiene cada persona (para la etiqueta «Su trabajo» de la tarjeta del equipo)
        internal static async Task<Dictionary<Guid, int>> ConteoPublicoAsync(AgendaProDbContext context, Guid businessId) =>
            await context.WorkPhotos.AsNoTracking()
                .Where(p => p.BusinessId == businessId && p.UserId != null && p.Status == WorkPhotoStatuses.Publicada && !p.IsHidden)
                .GroupBy(p => p.UserId!.Value)
                .Select(g => new { g.Key, N = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.N);

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        private static string PrimerNombre(string nombre) => nombre.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? nombre;
    }
}
