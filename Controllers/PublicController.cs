using AgendaApp.Dtos;
using AgendaApp.Middleware;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AgendaApp.Controllers
{
    // API para el front de clientes (sin iniciar sesión).
    [ApiController]
    [Route("api/public")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PublicoLectura)]
    public class PublicController : ControllerBase
    {
        private readonly IPublicService _public;
        private readonly IConfirmacionAsistencia _confirmacion;
        private readonly ISitioService _sitio;

        public PublicController(IPublicService publicService, IConfirmacionAsistencia confirmacion, ISitioService sitio)
        {
            _sitio = sitio;
            _public = publicService;
            _confirmacion = confirmacion;
        }

        // Confirmar asistencia desde el recordatorio (enlace firmado, sin sesión). El GET solo muestra:
        // los lectores de correo abren los enlaces y no deben confirmar por el cliente.
        [HttpGet("confirm")]
        public async Task<ActionResult<PublicConfirmDto>> VerConfirmacion([FromQuery] string? t) =>
            Map(await _confirmacion.VerAsync(t));

        [HttpPost("confirm")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicConfirmDto>> Confirmar([FromBody] PublicConfirmRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _confirmacion.ConfirmarAsync(dto.Token));
        }

        // Página web de la plataforma: textos, planes, preguntas frecuentes y logos que el operador marcó
        [HttpGet("site")]
        public async Task<ActionResult<PublicSiteDto>> Site() => Ok(await _sitio.PublicoAsync());

        // Formulario "Solicitar información" de la página web
        [HttpPost("contact")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        [Captcha]
        public async Task<ActionResult<bool>> Contact([FromBody] PublicContactDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _sitio.ContactoAsync(dto));
        }

        // Página de la empresa: datos, horario, servicios y equipo
        [HttpGet("businesses/{slug}")]
        public async Task<ActionResult<PublicBusinessDto>> Get(string slug)
        {
            var b = await _public.GetBusinessAsync(slug);
            return b == null ? NotFound("No encontramos esta empresa.") : Ok(b);
        }

        // Ficha de una persona del equipo: sus calificaciones y últimas reseñas
        [HttpGet("businesses/{slug}/staff/{userId:guid}")]
        public async Task<ActionResult<PublicStaffDetailDto>> Staff(string slug, Guid userId)
        {
            var d = await _public.StaffDetailAsync(slug, userId);
            return d == null ? NotFound("Esta persona no está disponible en la página.") : Ok(d);
        }

        // Experiencia completa: itinerarios por día para un paquete de servicios seguidos (una o varias personas)
        [HttpPost("businesses/{slug}/experience/options")]
        [EnableRateLimiting(RateLimitPolicies.PublicoLectura)]
        public async Task<ActionResult<ExperienciaOpcionesDto>> ExperienceOptions(string slug, [FromBody] ExperienciaOpcionesRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.ExperienciaOpcionesAsync(slug, dto));
        }

        // Experiencia compartida: opciones por día para quien reserva y sus acompañantes, todas a la misma hora
        [HttpPost("businesses/{slug}/shared/options")]
        [EnableRateLimiting(RateLimitPolicies.PublicoLectura)]
        public async Task<ActionResult<ExperienciaOpcionesDto>> SharedOptions(string slug, [FromBody] CompartidaOpcionesRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.CompartidaOpcionesAsync(slug, dto));
        }

        // Reserva como invitado
        [HttpPost("businesses/{slug}/book")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        [Captcha]
        public async Task<ActionResult<PublicBookResultDto>> Book(string slug, [FromHeader(Name = "X-Client-Token")] string? token, [FromBody] PublicBookDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.BookAsync(slug, token, dto));
        }

        // P6: página pública del regalo (el QR del certificado lleva aquí). Sin datos del comprador.
        [HttpGet("businesses/{slug}/gift/{code}")]
        public async Task<ActionResult<AgendaApp.Dtos.RegaloPublicoDto>> Gift(string slug, string code,
            [FromServices] AgendaApp.Services.Regalos.ITarjetasRegaloService regalos)
        {
            var r = await regalos.PublicoAsync(slug, code);
            return r == null ? NotFound("No encontramos este regalo. Revisa el código.") : Ok(r);
        }

        [HttpGet("businesses/{slug}/gift/{code}/certificate.pdf")]
        public async Task<ActionResult> GiftCertificate(string slug, string code,
            [FromServices] AgendaApp.Services.Regalos.ITarjetasRegaloService regalos, [FromServices] AgendaApp.Services.Regalos.ICertificadoRegalo cert)
        {
            if (await regalos.PublicoPdfAsync(slug, code) is not var (b, id)) return NotFound("No encontramos este regalo. Revisa el código.");
            var pdf = await cert.PdfAsync(b, new[] { id }, conComprador: false);
            return pdf == null ? NotFound("No encontramos este regalo.") : File(pdf, "application/pdf", $"regalo-{AgendaApp.Services.Regalos.SaldosRegalo.Normalizar(code)}.pdf");
        }

        // Revisar un código promocional antes de reservar (P2)
        [HttpPost("businesses/{slug}/promo/check")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PromotionCheckResultDto>> PromoCheck(string slug, [FromBody] PromotionCheckDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var r = await _public.PromoCheckAsync(slug, dto);
            return r == null ? NotFound("No encontramos esta empresa.") : Ok(r);
        }

        // Pista al salir del campo correo en Reservar (ya tiene reservas y los 4 últimos dígitos de su WhatsApp)
        [HttpPost("businesses/{slug}/contact-hint")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicContactHintResultDto>> ContactHint(string slug, [FromBody] PublicContactHintDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Ok(await _public.ContactHintAsync(slug, dto.Email));
        }

        // Mis turnos con el código que guarda el navegador
        [HttpGet("businesses/{slug}/me")]
        public async Task<ActionResult<PublicMyAppointmentsDto>> Me(string slug, [FromHeader(Name = "X-Client-Token")] string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return Unauthorized("Falta el código del cliente.");
            return Map(await _public.MyAppointmentsAsync(slug, token));
        }

        // "Para ti": sugerencias para el cliente reconocido en la página de la empresa
        [HttpGet("businesses/{slug}/me/insights")]
        public async Task<ActionResult<PublicInsightsDto>> Insights(string slug, [FromHeader(Name = "X-Client-Token")] string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return Unauthorized("Falta el código del cliente.");
            return Map(await _public.InsightsAsync(slug, token));
        }

        // Mis turnos con correo/teléfono + código de reserva
        [HttpPost("businesses/{slug}/lookup")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        [Captcha]
        public async Task<ActionResult<PublicMyAppointmentsDto>> Lookup(string slug, [FromBody] PublicLookupDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.LookupAsync(slug, dto));
        }

        // Pide un código de acceso con el correo o el WhatsApp; el código siempre llega al correo.
        // Siempre 200 y el mismo texto: no revela si el contacto es de un cliente ni cuál es su correo.
        [HttpPost("businesses/{slug}/access/request")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        [Captcha]
        public async Task<IActionResult> AccessRequest(string slug, [FromBody] PublicAccessRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var contacto = (dto.Contact ?? dto.Email ?? "").Trim();
            if (contacto.Length == 0) return BadRequest("Escribe tu correo o tu WhatsApp.");
            await _public.RequestAccessCodeAsync(slug, contacto);
            return Ok(new
            {
                message = contacto.Contains('@')
                    ? "Si ese correo tiene turnos aquí, te enviamos un código."
                    : "Si ese WhatsApp tiene turnos aquí, te enviamos un código al correo con el que reservaste."
            });
        }

        // Verifica el código y devuelve mis turnos con el AccessToken del cliente
        [HttpPost("businesses/{slug}/access/verify")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicMyAppointmentsDto>> AccessVerify(string slug, [FromBody] PublicAccessVerifyDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.VerifyAccessCodeAsync(slug, dto));
        }

        // Entrar con el enlace de acceso (correo de turnos, correo del código o WhatsApp del negocio).
        // Es POST a propósito: los lectores de correo abren los enlaces y no deben abrir sesiones.
        [HttpPost("businesses/{slug}/access/link")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicMyAppointmentsDto>> AccessLink(string slug, [FromBody] PublicConfirmRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.AccessWithLinkAsync(slug, dto.Token));
        }

        // Entrar con correo o celular + contraseña (opcional, creada desde Mis turnos)
        [HttpPost("businesses/{slug}/access/password")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        [Captcha]
        public async Task<ActionResult<PublicMyAppointmentsDto>> AccessPassword(string slug, [FromBody] PublicAccessPasswordDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.AccessWithPasswordAsync(slug, dto));
        }

        // Crear o cambiar la contraseña con el código que guarda el navegador
        [HttpPost("businesses/{slug}/me/password")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<IActionResult> SetPassword(string slug, [FromHeader(Name = "X-Client-Token")] string? token, [FromBody] PublicSetPasswordDto dto)
        {
            if (string.IsNullOrWhiteSpace(token)) return Unauthorized("Falta el código del cliente.");
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var r = await _public.SetPasswordAsync(slug, token, dto.Password);
            if (r.ErrorType == ServiceErrorType.NotFound) return NotFound(r.Error);
            if (r.ErrorType == ServiceErrorType.Unauthorized) return Unauthorized(r.Error);
            return Ok(new { message = "Listo: ya puedes entrar con tu contraseña." });
        }

        // "No soy yo": revoca la sesión de este navegador. Siempre 204
        [HttpPost("businesses/{slug}/access/logout")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<IActionResult> Logout(string slug, [FromHeader(Name = "X-Client-Token")] string? token)
        {
            if (!string.IsNullOrWhiteSpace(token)) await _public.LogoutAsync(token);
            return NoContent();
        }

        [HttpPost("businesses/{slug}/appointments/{id:guid}/cancel")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicAppointmentDto>> Cancel(string slug, Guid id, [FromHeader(Name = "X-Client-Token")] string? token, [FromBody] PublicCancelDto dto)
        {
            if (string.IsNullOrWhiteSpace(token)) return Unauthorized("Vuelve a entrar a tus turnos.");
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.CancelAsync(slug, token, id, dto));
        }

        // Reprogramar: otra hora con la misma persona
        [HttpPost("businesses/{slug}/appointments/{id:guid}/reschedule")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicAppointmentDto>> Reschedule(string slug, Guid id, [FromHeader(Name = "X-Client-Token")] string? token, [FromBody] PublicRescheduleDto dto)
        {
            if (string.IsNullOrWhiteSpace(token)) return Unauthorized("Vuelve a entrar a tus turnos.");
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.RescheduleAsync(slug, token, id, dto));
        }

        // Calificar una atención (solo turnos atendidos, una vez)
        [HttpPost("businesses/{slug}/appointments/{id:guid}/review")]
        [EnableRateLimiting(RateLimitPolicies.PublicoEscritura)]
        public async Task<ActionResult<PublicAppointmentDto>> Review(string slug, Guid id, [FromHeader(Name = "X-Client-Token")] string? token, [FromBody] PublicReviewCreateDto dto)
        {
            if (string.IsNullOrWhiteSpace(token)) return Unauthorized("Vuelve a entrar a tus turnos.");
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Map(await _public.ReviewAsync(slug, token, id, dto));
        }

        private ActionResult<T> Map<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.BadRequest => BadRequest(r.Error),
            // Con código (p. ej. MismaPersona: la web ofrece reservarlo a nombre de quien viene)
            ServiceErrorType.Conflict when r.Code != null => Conflict(new { message = r.Error, code = r.Code }),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => Unauthorized(r.Error),
            _ => Ok(r.Data)
        };
    }
}
