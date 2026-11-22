using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Almacen;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Página web propia de la empresa: eslogan, anuncio, destacados, sobre nosotros + galería, preguntas y orden de secciones.
    // La configuración vive como JSON en Businesses.PageJson; las fotos en BusinessPhotos (máximo FotosMaximas).
    public interface IPaginaService
    {
        Task<PaginaDto?> GetAsync(Guid businessId);
        Task<ServiceResult<PaginaDto>> GuardarAsync(Guid businessId, PaginaConfigDto dto);
        Task<ServiceResult<PaginaFotoDto>> SubirFotoAsync(Guid businessId, IFormFile archivo);
        Task<bool> QuitarFotoAsync(Guid businessId, Guid photoId);
        Task<ServiceResult<bool>> OrdenarFotosAsync(Guid businessId, List<Guid> photoIds);
    }

    public class PaginaService : IPaginaService
    {
        // Pocas fotos y livianas: el panel las achica a WEBP (~150–300 KB) antes de subir
        public const int FotosMaximas = 6;
        public const long FotoMaxima = 1536 * 1024;

        // Experiencia completa: servicios por paquete
        public const int ExperienciaMaxDefecto = 4, ExperienciaMaxMin = 2, ExperienciaMaxTope = 6;

        // Máximo de servicios de la experiencia completa; null = apagada
        public static int? Experiencia(string? json)
        {
            var c = Leer(json);
            return c.ExperienceEnabled ? Math.Clamp(c.ExperienceMaxServices, ExperienciaMaxMin, ExperienciaMaxTope) : null;
        }

        public static readonly string[] Secciones = { "equipo", "publicaciones", "servicios", "destacados", "nosotros", "resenas", "preguntas" };

        // Íconos permitidos en los destacados (Material Symbols): lista cerrada, la misma del panel
        public static readonly HashSet<string> Iconos = new()
        {
            "star", "verified", "favorite", "spa", "content_cut", "face", "brush", "local_parking", "credit_card",
            "wifi", "coffee", "child_care", "pets", "accessible", "schedule", "eco", "workspace_premium", "emoji_events",
            "health_and_safety", "local_offer", "chair", "air", "music_note", "location_on"
        };

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly AgendaProDbContext _context;
        private readonly IAlmacenArchivos _almacen;

        public PaginaService(AgendaProDbContext context, IAlmacenArchivos almacen)
        {
            _context = context;
            _almacen = almacen;
        }

        public static PaginaConfigDto Leer(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new PaginaConfigDto();
            try { return JsonSerializer.Deserialize<PaginaConfigDto>(json, Json) ?? new PaginaConfigDto(); }
            catch (JsonException) { return new PaginaConfigDto(); }
        }

        public async Task<PaginaDto?> GetAsync(Guid businessId)
        {
            var b = await _context.Businesses.AsNoTracking().Where(x => x.BusinessId == businessId)
                .Select(x => new { x.PageJson }).FirstOrDefaultAsync();
            if (b == null) return null;
            return new PaginaDto { Config = Leer(b.PageJson), Photos = await FotosAsync(businessId), MaxPhotos = FotosMaximas };
        }

        public async Task<ServiceResult<PaginaDto>> GuardarAsync(Guid businessId, PaginaConfigDto dto)
        {
            var b = await _context.Businesses.FirstOrDefaultAsync(x => x.BusinessId == businessId);
            if (b == null) return ServiceResult<PaginaDto>.NotFound("Empresa no encontrada.");

            var url = Limpio(dto.AnnouncementUrl);
            if (url != null && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)))
                return ServiceResult<PaginaDto>.BadRequest("El enlace del anuncio debe ser una dirección web completa (https://…).");
            if (dto.AnnouncementActive && Limpio(dto.AnnouncementText) == null)
                return ServiceResult<PaginaDto>.BadRequest("Escribe el texto del anuncio o apágalo.");
            if (dto.Highlights.Any(h => !Iconos.Contains(h.Icon)))
                return ServiceResult<PaginaDto>.BadRequest("Ese ícono no está disponible.");

            // Secciones: solo las conocidas, sin repetir y en el orden recibido
            var secciones = dto.Sections?.Where(s => Secciones.Contains(s)).Distinct().ToList();

            var limpio = new PaginaConfigDto
            {
                Tagline = Limpio(dto.Tagline),
                AnnouncementActive = dto.AnnouncementActive,
                AnnouncementText = Limpio(dto.AnnouncementText),
                AnnouncementUrl = url,
                AboutTitle = Limpio(dto.AboutTitle),
                AboutText = Limpio(dto.AboutText),
                Highlights = dto.Highlights
                    .Select(h => new PaginaDestacadoDto { Icon = h.Icon, Text = h.Text.Trim() })
                    .Where(h => h.Text.Length > 0).Take(4).ToList(),
                Faqs = dto.Faqs
                    .Select(f => new PaginaPreguntaDto { Question = f.Question.Trim(), Answer = f.Answer.Trim() })
                    .Where(f => f.Question.Length > 0 && f.Answer.Length > 0).Take(6).ToList(),
                Sections = secciones,
                ExperienceEnabled = dto.ExperienceEnabled,
                ExperienceMaxServices = Math.Clamp(dto.ExperienceMaxServices, ExperienciaMaxMin, ExperienciaMaxTope)
            };
            b.PageJson = JsonSerializer.Serialize(limpio, Json);
            await _context.SaveChangesAsync();

            return ServiceResult<PaginaDto>.Ok(new PaginaDto { Config = limpio, Photos = await FotosAsync(businessId), MaxPhotos = FotosMaximas });
        }

        public async Task<ServiceResult<PaginaFotoDto>> SubirFotoAsync(Guid businessId, IFormFile archivo)
        {
            await using var stream = archivo.OpenReadStream();
            var (error, extension) = await Imagenes.ValidarAsync(archivo, stream, FotoMaxima);
            if (error != null) return ServiceResult<PaginaFotoDto>.BadRequest(error);

            if (!await _context.Businesses.AnyAsync(x => x.BusinessId == businessId))
                return ServiceResult<PaginaFotoDto>.NotFound("Empresa no encontrada.");

            var actuales = await _context.BusinessPhotos.Where(p => p.BusinessId == businessId).Select(p => p.SortOrder).ToListAsync();
            if (actuales.Count >= FotosMaximas)
                return ServiceResult<PaginaFotoDto>.Conflict($"Ya tienes {FotosMaximas} fotos, que es el máximo. Quita una para subir otra.");

            // Nombre con marca de tiempo: nunca se sobrescribe un archivo (caché inmutable de /archivos)
            var url = await _almacen.GuardarAsync($"galeria/{businessId}/{DateTime.UtcNow.Ticks}{extension}", stream, archivo.ContentType);
            var foto = new BusinessPhoto
            {
                PhotoId = Guid.NewGuid(),
                BusinessId = businessId,
                Url = url,
                SortOrder = actuales.Count == 0 ? 0 : actuales.Max() + 1
            };
            _context.BusinessPhotos.Add(foto);
            await _context.SaveChangesAsync();
            return ServiceResult<PaginaFotoDto>.Ok(new PaginaFotoDto { PhotoId = foto.PhotoId, Url = foto.Url });
        }

        public async Task<bool> QuitarFotoAsync(Guid businessId, Guid photoId)
        {
            var foto = await _context.BusinessPhotos.FirstOrDefaultAsync(p => p.PhotoId == photoId && p.BusinessId == businessId);
            if (foto == null) return false;
            _context.BusinessPhotos.Remove(foto);
            await _context.SaveChangesAsync();
            await _almacen.BorrarAsync(foto.Url);
            return true;
        }

        public async Task<ServiceResult<bool>> OrdenarFotosAsync(Guid businessId, List<Guid> photoIds)
        {
            var fotos = await _context.BusinessPhotos.Where(p => p.BusinessId == businessId).ToListAsync();
            if (photoIds.Count != fotos.Count || photoIds.Distinct().Count() != fotos.Count || fotos.Any(f => !photoIds.Contains(f.PhotoId)))
                return ServiceResult<bool>.BadRequest("La lista de fotos no coincide con las de la empresa.");
            foreach (var f in fotos) f.SortOrder = photoIds.IndexOf(f.PhotoId);
            await _context.SaveChangesAsync();
            return ServiceResult<bool>.Ok(true);
        }

        // Para la web pública: solo lo activo y con contenido
        public static PublicPageDto? Publica(string? json, List<PaginaFotoDto> fotos)
        {
            var c = Leer(json);
            var anuncio = c.AnnouncementActive && c.AnnouncementText != null
                ? new PublicAnnouncementDto { Text = c.AnnouncementText, Url = c.AnnouncementUrl } : null;
            var nosotros = c.AboutText != null || c.AboutTitle != null ? new PublicAboutDto { Title = c.AboutTitle, Text = c.AboutText } : null;
            if (c.Tagline == null && anuncio == null && nosotros == null && c.Highlights.Count == 0 && c.Faqs.Count == 0
                && fotos.Count == 0 && c.Sections == null)
                return null;
            return new PublicPageDto
            {
                Tagline = c.Tagline,
                Announcement = anuncio,
                Highlights = c.Highlights,
                About = nosotros,
                Photos = fotos,
                Faqs = c.Faqs,
                Sections = c.Sections ?? Secciones.ToList()
            };
        }

        public Task<List<PaginaFotoDto>> FotosAsync(Guid businessId) =>
            _context.BusinessPhotos.AsNoTracking().Where(p => p.BusinessId == businessId)
                .OrderBy(p => p.SortOrder).ThenBy(p => p.CreatedAt)
                .Select(p => new PaginaFotoDto { PhotoId = p.PhotoId, Url = p.Url }).ToListAsync();

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}
