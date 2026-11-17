using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Middleware;
using AgendaApp.Services;
using AgendaApp.Services.Regalos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgendaApp.Controllers
{
    // Tarjetas de regalo (P5, docs/PROMOCIONES.md §B). Ver y administrar el inventario: giftcards.manage o ver la contabilidad.
    // Crear, entregar una promocional y anular del inventario: giftcards.manage. Vender: cash.operate o accounting.manage.
    // Devolver, anular una venta, decidir un vencimiento y anular un uso promocional: accounting.manage.
    // Revisar un código para cobrar: cualquiera del equipo (el cobro valida sus propios permisos).
    [ApiController]
    [Route("api/giftcards")]
    [Authorize]
    public class GiftCardsController : ControllerBase
    {
        private readonly ITarjetasRegaloService _svc;
        private readonly ITenantGuard _tenant;
        private readonly IWebHostEnvironment _env;

        public GiftCardsController(ITarjetasRegaloService svc, ITenantGuard tenant, IWebHostEnvironment env)
        {
            _svc = svc;
            _tenant = tenant;
            _env = env;
        }

        private Guid B => _tenant.BusinessId;
        private Guid U => _tenant.UserId;
        private Task<bool> Tiene(string p) => _tenant.HasPermissionAsync(p);
        private async Task<bool> Gestiona() => await Tiene(PermissionCodes.GiftCardsManage);
        private async Task<bool> Contabilidad() => await Tiene(PermissionCodes.AccountingManage);
        private async Task<bool> Ve() => await Gestiona() || await Contabilidad() || await Tiene(PermissionCodes.AccountingView) || await Tiene(PermissionCodes.CashOperate);

        private ObjectResult Prohibido(string m) => StatusCode(StatusCodes.Status403Forbidden, new { message = m });
        private ObjectResult SinPermiso() => Prohibido("No tienes permiso para esto. Pídeselo al dueño en Equipo › Permisos.");

        private ActionResult Responder<T>(ServiceResult<T> r) => r.ErrorType switch
        {
            ServiceErrorType.None => Ok(r.Data),
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.Conflict when r.Code != null => Conflict(new { message = r.Error, code = r.Code, amount = r.Amount }),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => Prohibido(r.Error!),
            _ => BadRequest(r.Error)
        };

        [HttpGet]
        public async Task<ActionResult> List([FromQuery] string? status, [FromQuery] string? origin, [FromQuery] Guid? batchId,
            [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int size = 20)
        {
            if (!await Ve()) return SinPermiso();
            return Ok(await _svc.ListarAsync(B, status, origin, batchId, q, page, size));
        }

        [HttpGet("{id:guid}")]
        public async Task<ActionResult> Get(Guid id)
        {
            if (!await Ve()) return SinPermiso();
            var t = await _svc.DetalleAsync(B, id);
            return t == null ? NotFound("Tarjeta no encontrada.") : Ok(t);
        }

        [HttpGet("batches")]
        public async Task<ActionResult> Batches()
        {
            if (!await Ve()) return SinPermiso();
            return Ok(await _svc.LotesAsync(B));
        }

        [HttpPost]
        public async Task<ActionResult> Create([FromBody] TarjetaCrearDto dto)
        {
            if (!await Gestiona()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.CrearAsync(B, U, dto));
        }

        [HttpPost("{id:guid}/sell"), Idempotente]
        public async Task<ActionResult> Sell(Guid id, [FromBody] TarjetaVenderDto dto)
        {
            if (!await Contabilidad() && !await Tiene(PermissionCodes.CashOperate))
                return Prohibido("Vender una tarjeta de regalo es un cobro: lo hace quien opera la caja o gestiona la contabilidad.");
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.VenderAsync(B, id, U, dto));
        }

        [HttpPost("{id:guid}/deliver")]
        public async Task<ActionResult> Deliver(Guid id, [FromBody] TarjetaEntregarDto dto)
        {
            if (!await Gestiona()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.EntregarAsync(B, id, U, dto));
        }

        [HttpPost("{id:guid}/cancel")]
        public async Task<ActionResult> Cancel(Guid id, [FromBody] TarjetaMotivoDto dto)
        {
            if (!await Gestiona()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.AnularInventarioAsync(B, id, U, dto.Reason));
        }

        [HttpPost("{id:guid}/void-sale"), Idempotente]
        public async Task<ActionResult> VoidSale(Guid id, [FromBody] TarjetaMotivoDto dto)
        {
            if (!await Contabilidad()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.AnularVentaAsync(B, id, U, dto.Reason));
        }

        [HttpPost("{id:guid}/refund"), Idempotente]
        public async Task<ActionResult> Refund(Guid id, [FromBody] TarjetaDevolverDto dto)
        {
            if (!await Contabilidad()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.DevolverAsync(B, id, U, dto));
        }

        [HttpPost("{id:guid}/decide")]
        public async Task<ActionResult> Decide(Guid id, [FromBody] TarjetaDecidirDto dto)
        {
            if (!await Contabilidad()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.DecidirAsync(B, id, U, dto));
        }

        [HttpPost("{id:guid}/promo-uses/{movementId:guid}/void")]
        public async Task<ActionResult> VoidPromoUse(Guid id, Guid movementId, [FromBody] TarjetaMotivoDto dto)
        {
            if (!await Contabilidad()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.AnularUsoPromocionalAsync(B, id, movementId, U, dto.Reason));
        }

        [HttpPost("check")]
        public async Task<ActionResult<TarjetaRevisarResultDto>> Check([FromBody] TarjetaRevisarDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Ok(await _svc.RevisarAsync(B, dto));
        }

        // ── P6: certificado en PDF, QR y lote para imprimir

        [HttpGet("{id:guid}/certificate.pdf")]
        public async Task<ActionResult> Certificate(Guid id, [FromServices] ICertificadoRegalo cert)
        {
            if (!await Ve()) return SinPermiso();
            var code = await _svc.DetalleAsync(B, id);
            var pdf = code == null ? null : await cert.PdfAsync(B, new[] { id }, conComprador: true);
            return pdf == null ? NotFound("Tarjeta no encontrada.") : File(pdf, "application/pdf", $"tarjeta-regalo-{code!.Code}.pdf");
        }

        // Solo el QR (para quien arma su propio diseño); con ?url=true devuelve también el enlace
        [HttpGet("{id:guid}/qr.png")]
        public async Task<ActionResult> Qr(Guid id, [FromServices] ICertificadoRegalo cert)
        {
            if (!await Ve()) return SinPermiso();
            var png = await cert.QrAsync(B, id);
            return png == null ? NotFound("Tarjeta no encontrada.") : File(png, "image/png");
        }

        [HttpGet("{id:guid}/link")]
        public async Task<ActionResult> Link(Guid id, [FromServices] ICertificadoRegalo cert)
        {
            if (!await Ve()) return SinPermiso();
            var url = await cert.UrlAsync(B, id);
            return url == null ? NotFound("Tarjeta no encontrada.") : Ok(new { url });
        }

        [HttpGet("batches/{batchId:guid}/certificates.pdf")]
        public async Task<ActionResult> BatchCertificates(Guid batchId, [FromServices] ICertificadoRegalo cert, [FromServices] AgendaProDbContext db)
        {
            if (!await Ve()) return SinPermiso();
            // Las anuladas del inventario no se imprimen
            var ids = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                db.GiftCards.Where(c => c.BatchId == batchId && c.BusinessId == B && c.Status != GiftCardStatuses.Cancelled).Select(c => c.GiftCardId));
            if (ids.Count == 0) return NotFound("Lote no encontrado o sin tarjetas para imprimir.");
            var pdf = await cert.PdfAsync(B, ids, conComprador: true);
            return pdf == null ? NotFound("Lote no encontrado.") : File(pdf, "application/pdf", "tarjetas-regalo-lote.pdf");
        }

        [HttpPost("{id:guid}/design")]
        public async Task<ActionResult> Design(Guid id, [FromBody] TarjetaDisenoDto dto)
        {
            if (!await Gestiona()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.DisenoAsync(B, id, dto));
        }

        [HttpGet("settings")]
        public async Task<ActionResult> Settings()
        {
            if (!await Ve()) return SinPermiso();
            return Ok(new TarjetaAjustesDto { ValidityMonths = await _svc.AjustesAsync(B) });
        }

        [HttpPut("settings")]
        public async Task<ActionResult> PutSettings([FromBody] TarjetaAjustesDto dto)
        {
            if (!_tenant.IsOwner && !await Contabilidad()) return SinPermiso();
            if (!ModelState.IsValid) return BadRequest(ModelState);
            return Responder(await _svc.GuardarAjustesAsync(B, U, dto.ValidityMonths));
        }

        // Solo Development: correr el vencimiento con otra fecha (pruebas)
        [HttpPost("expire/run")]
        public async Task<ActionResult> RunExpire([FromQuery] DateTime? today)
        {
            if (!_env.IsDevelopment()) return NotFound();
            if (!await Contabilidad()) return SinPermiso();
            return Ok(new { expired = await _svc.VencerAsync((today ?? FechaColombia.Hoy).Date) });
        }
    }
}
