using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class BusinessesController : ControllerBase
    {
        private readonly IBusinessService _businessService;
        private readonly IBusinessScheduleService _businessScheduleService;
        private readonly ITenantGuard _tenant;
        private readonly IBusinessImageService _imagenes;
        private readonly AgendaProDbContext _context;
        private readonly IPaginaService _pagina;

        public BusinessesController(IBusinessService businessService, IBusinessScheduleService businessScheduleService, ITenantGuard tenant, IBusinessImageService imagenes, AgendaProDbContext context, IPaginaService pagina)
        {
            _pagina = pagina;
            _context = context;
            _businessService = businessService;
            _businessScheduleService = businessScheduleService;
            _tenant = tenant;
            _imagenes = imagenes;
        }

        [HttpGet("{businessId:guid}")]
        [Authorize]
        public async Task<ActionResult<BusinessResponseDto>> Get(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _businessService.GetBusinessAsync(businessId);
            if (result.ErrorType == ServiceErrorType.NotFound)
                return NotFound(new { message = result.Error });

            return Ok(result.Data);
        }

        // GET /api/businesses/{id}/qr.png — QR de la página de reservas de la empresa ({App:ClienteUrl}/{slug}) para
        // imprimir o compartir (Inicio). Cualquiera del equipo.
        [HttpGet("{businessId:guid}/qr.png")]
        [Authorize]
        public async Task<ActionResult> Qr(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var result = await _businessService.GetBusinessAsync(businessId);
            if (result.Data is not { } b || string.IsNullOrWhiteSpace(b.Slug)) return NotFound(new { message = "La empresa aún no tiene dirección web." });
            var url = $"{b.ClientUrl?.TrimEnd('/')}/{b.Slug}";
            return File(Services.Regalos.CertificadoRegalo.Qr(url, 16), "image/png", $"qr-{b.Slug}.png");
        }

        // Perfil público, contacto y políticas de la empresa
        [HttpPut("{businessId:guid}")]
        [Authorize(Policy = "business.edit")]
        public async Task<ActionResult<BusinessResponseDto>> Update(Guid businessId, [FromBody] BusinessUpdateDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _businessService.UpdateBusinessAsync(businessId, dto);
            return result.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.Conflict => Conflict(result.Error),
                _ => Ok(result.Data)
            };
        }

        // GET: api/businesses/{id}/setup — pasos de la guía "Configura tu empresa"
        [HttpGet("{businessId:guid}/setup")]
        [Authorize(Policy = "business.edit")]
        public async Task<ActionResult<BusinessSetupDto>> Setup(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _businessService.GetSetupAsync(businessId);
            return result.Success ? Ok(result.Data) : NotFound(result.Error);
        }

        // PUT: api/businesses/{id}/visibility { published } — mostrar u ocultar la empresa a los clientes
        [HttpPut("{businessId:guid}/visibility")]
        [Authorize(Policy = "business.edit")]
        public async Task<ActionResult<BusinessResponseDto>> SetVisibility(Guid businessId, [FromBody] BusinessVisibilityDto dto)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _businessService.SetVisibilityAsync(businessId, dto.Published);
            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                _ => Ok(result.Data)
            };
        }

        // POST: api/businesses/{id}/launch — "Lanzar página": publica y termina la configuración (empieza la prueba o el plan)
        [HttpPost("{businessId:guid}/launch")]
        [Authorize(Policy = "business.edit")]
        public async Task<IActionResult> Lanzar(Guid businessId, [FromServices] ISuscripcionService suscripcion)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();
            var r = await suscripcion.LanzarAsync(businessId);
            return r.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                _ => NoContent()
            };
        }

        // POST: api/businesses/{id}/logo y /cover — multipart "file" (JPG, PNG o WEBP; logo 2 MB, portada 5 MB)
        [HttpPost("{businessId:guid}/logo")]
        [Authorize(Policy = "business.edit")]
        [RequestSizeLimit(BusinessImageService.LogoMaximo + 64 * 1024)]
        public Task<IActionResult> UploadLogo(Guid businessId, IFormFile file) => SubirImagen(businessId, BusinessImage.Logo, file);

        [HttpPost("{businessId:guid}/cover")]
        [Authorize(Policy = "business.edit")]
        [RequestSizeLimit(BusinessImageService.PortadaMaxima + 64 * 1024)]
        public Task<IActionResult> UploadCover(Guid businessId, IFormFile file) => SubirImagen(businessId, BusinessImage.Cover, file);

        [HttpDelete("{businessId:guid}/logo")]
        [Authorize(Policy = "business.edit")]
        public Task<IActionResult> DeleteLogo(Guid businessId) => QuitarImagen(businessId, BusinessImage.Logo);

        [HttpDelete("{businessId:guid}/cover")]
        [Authorize(Policy = "business.edit")]
        public Task<IActionResult> DeleteCover(Guid businessId) => QuitarImagen(businessId, BusinessImage.Cover);

        private async Task<IActionResult> SubirImagen(Guid businessId, BusinessImage tipo, IFormFile file)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _imagenes.SubirAsync(businessId, tipo, file);
            return result.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.NotFound => NotFound(result.Error),
                _ => Ok(new { url = result.Data })
            };
        }

        private async Task<IActionResult> QuitarImagen(Guid businessId, BusinessImage tipo)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            return await _imagenes.QuitarAsync(businessId, tipo) ? NoContent() : NotFound();
        }

        // ---- Mi página web: bloques propios de la página pública ----
        [HttpGet("{businessId:guid}/page")]
        [Authorize(Policy = "business.edit")]
        public async Task<ActionResult<PaginaDto>> GetPage(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var p = await _pagina.GetAsync(businessId);
            return p == null ? NotFound() : Ok(p);
        }

        [HttpPut("{businessId:guid}/page")]
        [Authorize(Policy = "business.edit")]
        public async Task<ActionResult<PaginaDto>> SavePage(Guid businessId, [FromBody] PaginaConfigDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var r = await _pagina.GuardarAsync(businessId, dto);
            return r.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                ServiceErrorType.NotFound => NotFound(r.Error),
                _ => Ok(r.Data)
            };
        }

        // POST: api/businesses/{id}/page/photos — multipart "file" (JPG, PNG o WEBP; 1.5 MB; máximo 6 fotos)
        [HttpPost("{businessId:guid}/page/photos")]
        [Authorize(Policy = "business.edit")]
        [RequestSizeLimit(PaginaService.FotoMaxima + 64 * 1024)]
        public async Task<ActionResult<PaginaFotoDto>> UploadPagePhoto(Guid businessId, IFormFile file)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var r = await _pagina.SubirFotoAsync(businessId, file);
            return r.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                _ => Ok(r.Data)
            };
        }

        [HttpDelete("{businessId:guid}/page/photos/{photoId:guid}")]
        [Authorize(Policy = "business.edit")]
        public async Task<IActionResult> DeletePagePhoto(Guid businessId, Guid photoId)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            return await _pagina.QuitarFotoAsync(businessId, photoId) ? NoContent() : NotFound();
        }

        [HttpPut("{businessId:guid}/page/photos/order")]
        [Authorize(Policy = "business.edit")]
        public async Task<IActionResult> OrderPagePhotos(Guid businessId, [FromBody] PaginaOrdenFotosDto dto)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var r = await _pagina.OrdenarFotosAsync(businessId, dto.PhotoIds);
            return r.ErrorType == ServiceErrorType.BadRequest ? BadRequest(r.Error) : NoContent();
        }

        // GET: api/businesses/{id}/holidays?from=yyyy-MM-dd&days=365 — festivos de Colombia del periodo
        [HttpGet("{businessId:guid}/holidays")]
        [Authorize]
        public async Task<ActionResult<List<HolidayDto>>> GetHolidays(Guid businessId, [FromQuery] DateTime? from, [FromQuery] int days = 365)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var desde = (from ?? DateTime.Today).Date;
            var festivos = await FestivosEmpresa.DelPeriodoAsync(_context, businessId, desde, desde.AddDays(Math.Clamp(days, 1, 730)));
            return Ok(festivos.Select(f => new HolidayDto { Date = f.Fecha, Name = f.Nombre, Open = f.Abre, Custom = f.Personalizado }).ToList());
        }

        [HttpGet("{businessId:guid}/schedule")]
        [Authorize]
        public async Task<ActionResult<BusinessScheduleResponseDto>> GetSchedule(Guid businessId)
        {
            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _businessScheduleService.GetScheduleAsync(businessId);

            if (result.ErrorType == ServiceErrorType.NotFound)
                return NotFound(result.Error);

            return Ok(result.Data);
        }

        [HttpPut("{businessId:guid}/schedule")]
        [Authorize(Policy = "business.edit")]
        public async Task<ActionResult<BusinessScheduleResponseDto>> UpdateSchedule(Guid businessId, [FromBody] BusinessScheduleUpdateDto dto)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);

            if (!_tenant.IsOwnBusiness(businessId))
                return Forbid();

            var result = await _businessScheduleService.UpdateScheduleAsync(businessId, dto);

            return result.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(result.Error),
                ServiceErrorType.BadRequest => BadRequest(result.Error),
                ServiceErrorType.Conflict => Conflict(new TurnosAfectadosDto { Message = result.Error!, Appointments = result.Data?.Conflicts ?? new() }),
                _ => Ok(result.Data)
            };
        }

        // ---- Fechas especiales: cerrar un día, abrir uno cerrado (o un festivo) y quién trabaja ----

        // GET api/businesses/{id}/schedule/dates?from=&days=
        [HttpGet("{businessId:guid}/schedule/dates")]
        [Authorize]
        public async Task<IActionResult> GetDates(Guid businessId, [FromQuery] DateTime? from, [FromQuery] int days = 400)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var desde = (from ?? DateTime.Today).Date;
            return Ok(await _businessScheduleService.FechasAsync(businessId, desde, desde.AddDays(Math.Clamp(days, 1, 800))));
        }

        // PUT api/businesses/{id}/schedule/dates — 409 { message, code: "TurnosPorResolver", appointments } si quedan turnos por fuera
        [HttpPut("{businessId:guid}/schedule/dates")]
        [Authorize(Policy = "business.edit")]
        public async Task<IActionResult> SaveDate(Guid businessId, [FromBody] FechaEspecialDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var r = await _businessScheduleService.GuardarFechaAsync(businessId, dto, _tenant.UserId);
            return r.ErrorType switch
            {
                ServiceErrorType.BadRequest => BadRequest(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Conflicto),
                _ => Ok(r.Data)
            };
        }

        // DELETE api/businesses/{id}/schedule/dates/{yyyy-MM-dd} — vuelve al día normal
        [HttpDelete("{businessId:guid}/schedule/dates/{date:datetime}")]
        [Authorize(Policy = "business.edit")]
        public async Task<IActionResult> DeleteDate(Guid businessId, DateTime date)
        {
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var r = await _businessScheduleService.QuitarFechaAsync(businessId, date);
            return r.ErrorType switch
            {
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Conflicto),
                _ => NoContent()
            };
        }

        // PUT api/businesses/{id}/schedule/lunch { lunchMinMin, lunchMaxMin } (null = libre)
        [HttpPut("{businessId:guid}/schedule/lunch")]
        [Authorize(Policy = "business.edit")]
        public async Task<IActionResult> SaveLunch(Guid businessId, [FromBody] AlmuerzoEquipoDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (!_tenant.IsOwnBusiness(businessId)) return Forbid();
            var r = await _businessScheduleService.GuardarAlmuerzoAsync(businessId, dto);
            return r.ErrorType == ServiceErrorType.BadRequest ? BadRequest(r.Error) : Ok(r.Data);
        }
    }
}
