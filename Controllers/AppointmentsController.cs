using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Controllers
{
    // Turnos de la empresa del token. Cada colaborador gestiona los suyos; quien tiene
    // collaborators.manage (o el dueño) gestiona los de todo el equipo.
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    [ServiceFilter(typeof(ContactoClienteFilter))]
    public class AppointmentsController : ControllerBase
    {
        private readonly IAppointmentService _appointments;
        private readonly ITenantGuard _tenant;
        private readonly IReminderService _reminders;
        private readonly IWebHostEnvironment _env;
        private readonly AvailabilityService _availability;
        private readonly AgendaProDbContext _context;
        private readonly INotificationService _notifications;

        public AppointmentsController(IAppointmentService appointments, ITenantGuard tenant, IReminderService reminders, IWebHostEnvironment env, AvailabilityService availability,
            AgendaProDbContext context, INotificationService notifications)
        {
            _context = context;
            _notifications = notifications;
            _availability = availability;
            _appointments = appointments;
            _tenant = tenant;
            _reminders = reminders;
            _env = env;
        }

        private Task<bool> GestionaEquipo() => _tenant.HasPermissionAsync(PermissionCodes.CollaboratorsManage);

        // Agendar desde el panel: el dueño, el Encargado y quien gestiona el equipo agendan a cualquiera (sin
        // permiso extra); el colaborador solo a sí mismo y con appointments.book.
        // El turno exprés va con su propio permiso (appointments.express) y las mismas reglas.
        private async Task<ActionResult?> SinPermisoParaAgendar(Guid paraQuien, string codigo = PermissionCodes.AppointmentsBook)
        {
            if (_tenant.Role == Roles.Encargado || await GestionaEquipo()) return null;
            if (paraQuien != _tenant.UserId)
                return StatusCode(403, new { message = "Solo puedes agendar turnos en tu propia agenda." });
            return await SinPermisoPropio(codigo);
        }

        // Modificar un turno: el suyo, o con collaborators.manage; los del dueño solo otro dueño
        private async Task<ActionResult?> SinPermisoSobre(Guid duenoDelTurno)
        {
            if (await _tenant.EsDuenoAjenoAsync(duenoDelTurno))
                return StatusCode(403, new { message = "Los turnos del dueño solo los gestiona un dueño." });
            if (duenoDelTurno != _tenant.UserId && !await GestionaEquipo()) return Forbid();
            return null;
        }

        // Acciones extra sobre los turnos propios (cancelar, reprogramar, ceder…): quien gestiona el equipo
        // (y el Owner) puede todo; el resto necesita el permiso de esa acción.
        private static readonly Dictionary<string, string> AccionDe = new()
        {
            [PermissionCodes.AppointmentsCancel] = "cancelar turnos",
            [PermissionCodes.AppointmentsNoShow] = "marcar \"No asistió\"",
            [PermissionCodes.AppointmentsReschedule] = "reprogramar turnos",
            [PermissionCodes.AppointmentsTransfer] = "ceder turnos a un compañero",
            [PermissionCodes.AppointmentsChangeService] = "cambiar el servicio de un turno",
            [PermissionCodes.AppointmentsBook] = "agendar turnos desde el panel",
            [PermissionCodes.AppointmentsExpress] = "registrar turnos exprés"
        };

        // Cambiar el servicio: en un turno abierto, como las demás acciones propias; en uno finalizado es una corrección
        // que toca el precio y el cobro: solo el dueño o quien tenga appointments.correctservice (gestionar el equipo no basta).
        private async Task<ActionResult?> SinPermisoCambioServicio(string estado)
        {
            if (estado != AppointmentStatus.Completed) return await SinPermisoPropio(PermissionCodes.AppointmentsChangeService);
            if (await _tenant.HasPermissionAsync(PermissionCodes.AppointmentsCorrectService)) return null;
            return StatusCode(403, new { message = "Corregir el servicio de un turno finalizado es del dueño o de quien tenga ese permiso. Pídeselo al dueño en Equipo › Permisos." });
        }

        private async Task<ActionResult?> SinPermisoPropio(string codigo)
        {
            if (await GestionaEquipo() || await _tenant.HasPermissionAsync(codigo)) return null;
            return StatusCode(403, new { message = $"No tienes permiso para {AccionDe[codigo]}. Pídeselo al dueño en Equipo › Permisos." });
        }

        // GET /api/appointments?from=&to=&userId=&status=
        [HttpGet]
        public async Task<ActionResult<List<AppointmentDto>>> List(
            [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] Guid? userId, [FromQuery] string? status)
        {
            if (!await GestionaEquipo()) userId = _tenant.UserId;
            var desde = from ?? DateTime.Today;
            var hasta = to ?? desde;
            if (hasta < desde) return BadRequest("La fecha final no puede ser anterior a la inicial.");

            return Ok(await _appointments.ListAsync(_tenant.BusinessId, desde, hasta, userId, status));
        }

        // GET /api/appointments/days?from=&to=&userId= — días con turnos y cuántos (calendario de Turnos).
        // Mismo alcance que la lista: sin collaborators.manage, solo los propios.
        [HttpGet("days")]
        public async Task<ActionResult<List<AppointmentDayCountDto>>> Days(
            [FromQuery] DateTime from, [FromQuery] DateTime to, [FromQuery] Guid? userId)
        {
            if (!await GestionaEquipo()) userId = _tenant.UserId;
            if (to < from) return BadRequest("La fecha final no puede ser anterior a la inicial.");
            if ((to.Date - from.Date).TotalDays > 400) return BadRequest("El rango no puede pasar de 400 días.");
            return Ok(await _appointments.CountByDayAsync(_tenant.BusinessId, from, to, userId));
        }

        // GET /api/appointments/agenda-blocks?date= — franjas en que cada colaborador no recibe turnos
        // (empresa cerrada, fuera de jornada, pausa, bloqueos y ausencias aprobadas) para sombrear la agenda.
        // Quien gestiona el equipo ve a todos y sus motivos; el resto, solo lo suyo.
        [HttpGet("agenda-blocks")]
        public async Task<ActionResult<List<AgendaUserBlocksDto>>> AgendaBlocks([FromQuery] DateTime? date)
        {
            var gestiona = await GestionaEquipo();
            var yo = _tenant.UserId;
            var usuarios = gestiona ? null : new List<Guid> { yo };
            return Ok(await _availability.GetAgendaBlocksAsync(_tenant.BusinessId, date ?? DateTime.Today, usuarios,
                u => gestiona || u == yo));
        }

        [HttpGet("{id:guid}")]
        public async Task<ActionResult<AppointmentDetailDto>> Get(Guid id)
        {
            var a = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (a == null) return NotFound();
            if (a.UserId != _tenant.UserId && !await GestionaEquipo()) return Forbid();
            return Ok(a);
        }

        // POST /api/appointments/book — reserva desde el panel (mostrador)
        [HttpPost("book")]
        public async Task<ActionResult<AppointmentDto>> Book([FromBody] AppointmentBookDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (await SinPermisoParaAgendar(dto.UserId) is { } sinAgendar) return sinAgendar;
            // Ajustar el tiempo al agendar: mismo permiso que «Ajustar duración» (gestionar el equipo no lo reemplaza)
            if (dto.DurationMin is int pedida && await _availability.DuracionServicioAsync(_tenant.BusinessId, dto.ServiceId) is int delServicio
                && pedida != delServicio && !await _tenant.HasPermissionAsync(PermissionCodes.AppointmentsAdjustDuration))
                return StatusCode(403, new { message = "No tienes permiso para ajustar la duración de los turnos. Pídeselo al dueño en Equipo › Permisos." });

            var actualizarContacto = await _tenant.HasPermissionAsync(PermissionCodes.ClientsContactsView);
            return Map(await _appointments.BookAsync(_tenant.BusinessId, _tenant.UserId, "Mostrador", dto, actualizarContacto));
        }

        // POST /api/appointments/express — turno exprés: cliente que llega sin reserva (solo hoy, queda Confirmado)
        [HttpPost("express")]
        public async Task<ActionResult<AppointmentDto>> Express([FromBody] AppointmentExpressDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            if (await SinPermisoParaAgendar(dto.UserId, PermissionCodes.AppointmentsExpress) is { } sinAgendar) return sinAgendar;

            if (dto.ClientId == null && (dto.ClientName?.Trim().Length ?? 0) < 2)
                return BadRequest(new { message = "Escribe el nombre del cliente o elige uno existente." });
            var book = new AppointmentBookDto
            {
                ClientId = dto.ClientId,
                NewClient = dto.ClientId != null ? null : new NewClientDto { Name = dto.ClientName!.Trim(), Phone = dto.Phone, Email = dto.Email },
                UserId = dto.UserId,
                ServiceId = dto.ServiceId,
                Start = dto.Start,
                Notes = dto.Notes,
                OverBreak = dto.OverBreak
            };
            // Con un teléfono o correo que ya existe se usa ese cliente, sin tocar sus datos
            return Map(await _appointments.BookAsync(_tenant.BusinessId, _tenant.UserId, "Expres", book, actualizarContacto: false, expres: true, yaFinalizo: dto.Finished));
        }

        // GET /api/appointments/express/slots?userId=&serviceId= — horas de inicio libres hoy para un turno exprés
        [HttpGet("express/slots")]
        public async Task<ActionResult<List<ExpressSlotDto>>> ExpressSlots([FromQuery] Guid userId, [FromQuery] Guid serviceId)
        {
            if (await SinPermisoParaAgendar(userId, PermissionCodes.AppointmentsExpress) is { } sinAgendar) return sinAgendar;
            var duracion = await _availability.DuracionServicioAsync(_tenant.BusinessId, serviceId);
            if (duracion == null) return NotFound(new { message = "El servicio no existe o está desactivado." });
            return Ok(await _availability.ExpressSlotsAsync(_tenant.BusinessId, userId, duracion.Value, DateTime.Now));
        }

        // Contrato anterior (fin explícito): se mantiene por compatibilidad
        [HttpPost]
        public async Task<ActionResult<AppointmentDto>> Create([FromBody] AppointmentCreateDto dto)
        {
            if (dto == null) return BadRequest("Los datos de la cita son requeridos.");
            if (await SinPermisoParaAgendar(dto.UserId) is { } sinAgendar) return sinAgendar;

            dto.BusinessId = _tenant.BusinessId;
            return Map(await _appointments.CreateAppointmentAsync(dto, _tenant.UserId));
        }

        // POST /api/appointments/{id}/reschedule — otra hora y/o ceder a otro colaborador
        [HttpPost("{id:guid}/reschedule")]
        public async Task<ActionResult<AppointmentDto>> Reschedule(Guid id, [FromBody] AppointmentRescheduleDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();

            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            // Ceder a otra persona: la propia colaboradora puede ceder sus turnos a una compañera
            if (dto.UserId.HasValue && !await _tenant.UserInBusinessAsync(dto.UserId.Value)) return NotFound("Colaborador no encontrado.");
            // Ceder y mover la hora son permisos distintos (un mismo pedido puede necesitar los dos)
            if (dto.UserId.HasValue && dto.UserId.Value != actual.UserId
                && await SinPermisoPropio(PermissionCodes.AppointmentsTransfer) is { } sinCeder) return sinCeder;
            if (Minuto(dto.Start) != Minuto(actual.DateTimeStart)
                && await SinPermisoPropio(PermissionCodes.AppointmentsReschedule) is { } sinMover) return sinMover;

            return Map(await _appointments.RescheduleAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // POST /api/appointments/{id}/reschedule/preview { start, userId } — qué turnos del mismo cliente se corren o qué lo impide
        [HttpPost("{id:guid}/reschedule/preview")]
        public async Task<ActionResult<ReschedulePreviewDto>> PreviewReschedule(Guid id, [FromBody] ReschedulePreviewRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (dto.UserId.HasValue && !await _tenant.UserInBusinessAsync(dto.UserId.Value)) return NotFound("Colaborador no encontrado.");
            if (dto.UserId.HasValue && dto.UserId.Value != actual.UserId
                && await SinPermisoPropio(PermissionCodes.AppointmentsTransfer) is { } sinCeder) return sinCeder;
            if (Minuto(dto.Start) != Minuto(actual.DateTimeStart)
                && await SinPermisoPropio(PermissionCodes.AppointmentsReschedule) is { } sinMover) return sinMover;

            var r = await _appointments.PreviewRescheduleAsync(_tenant.BusinessId, id, dto);
            return r.ErrorType switch
            {
                ServiceErrorType.None => Ok(r.Data),
                ServiceErrorType.NotFound => NotFound(r.Error),
                _ => BadRequest(r.Error)
            };
        }

        // POST /api/appointments/{id}/duration { minutes, note } — la profesional ya sabe cuánto tarda: el resto queda libre.
        // Gestionar el equipo no reemplaza este permiso (el dueño sí lo tiene siempre); lo ajeno exige además gestionar el equipo.
        [HttpPost("{id:guid}/duration")]
        public async Task<ActionResult<AppointmentDto>> AdjustDuration(Guid id, [FromBody] AppointmentDurationDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (!await _tenant.HasPermissionAsync(PermissionCodes.AppointmentsAdjustDuration))
                return StatusCode(403, new { message = "No tienes permiso para ajustar la duración de los turnos. Pídeselo al dueño en Equipo › Permisos." });

            return Map(await _appointments.AdjustDurationAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // GET /api/appointments/{id}/change-professional/options — quién puede tomar el turno a la misma hora
        [HttpGet("{id:guid}/change-professional/options")]
        public async Task<ActionResult<List<ProfessionalOptionDto>>> ProfessionalOptions(Guid id)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (await SinPermisoPropio(PermissionCodes.AppointmentsTransfer) is { } sinCeder) return sinCeder;

            var r = await _appointments.ProfessionalOptionsAsync(_tenant.BusinessId, id);
            return r.ErrorType switch
            {
                ServiceErrorType.None => Ok(r.Data),
                ServiceErrorType.NotFound => NotFound(r.Error),
                _ => BadRequest(r.Error)
            };
        }

        // POST /api/appointments/{id}/change-professional { userId, note } — otra persona atiende, misma hora (aunque ya haya pasado)
        [HttpPost("{id:guid}/change-professional")]
        public async Task<ActionResult<AppointmentDto>> ChangeProfessional(Guid id, [FromBody] ChangeProfessionalDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (!await _tenant.UserInBusinessAsync(dto.UserId)) return NotFound("Colaborador no encontrado.");
            if (await SinPermisoPropio(PermissionCodes.AppointmentsTransfer) is { } sinCeder) return sinCeder;

            return Map(await _appointments.ChangeProfessionalAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // Intercambiar turnos (2026-11-28): appointments.swap siempre (gestionar el equipo no lo reemplaza; el dueño sí lo
        // tiene) y poder modificar los turnos de las dos personas (los del dueño solo otro dueño).
        private async Task<ActionResult?> SinPermisoIntercambio(Guid duenoDelTurno)
        {
            if (await SinPermisoSobre(duenoDelTurno) is { } prohibido) return prohibido;
            if (!await _tenant.HasPermissionAsync(PermissionCodes.AppointmentsSwap))
                return StatusCode(403, new { message = "No tienes permiso para intercambiar turnos. Pídeselo al dueño en Equipo › Permisos." });
            return null;
        }

        // GET /api/appointments/{id}/swap/options — turnos de otras personas que se cruzan con este y si se pueden intercambiar
        [HttpGet("{id:guid}/swap/options")]
        public async Task<ActionResult<List<SwapOptionDto>>> SwapOptions(Guid id)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoIntercambio(actual.UserId) is { } prohibido) return prohibido;

            var r = await _appointments.SwapOptionsAsync(_tenant.BusinessId, id);
            if (!r.Success) return r.ErrorType == ServiceErrorType.NotFound ? NotFound(r.Error) : BadRequest(r.Error);
            // Solo los turnos de personas que quien llama puede gestionar (los del dueño, solo otro dueño)
            var lista = new List<SwapOptionDto>();
            foreach (var o in r.Data!)
                if (!await _tenant.EsDuenoAjenoAsync(o.UserId)) lista.Add(o);
            return Ok(lista);
        }

        // POST /api/appointments/{id}/swap { otherAppointmentId, note } — los dos turnos cambian de persona, misma hora
        [HttpPost("{id:guid}/swap")]
        public async Task<ActionResult<AppointmentDto>> Swap(Guid id, [FromBody] SwapAppointmentsDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            var otro = await _appointments.GetDetailAsync(_tenant.BusinessId, dto.OtherAppointmentId);
            if (actual == null || otro == null) return NotFound("Turno no encontrado.");
            if (await SinPermisoIntercambio(actual.UserId) is { } prohibido) return prohibido;
            if (await SinPermisoSobre(otro.UserId) is { } prohibidoOtro) return prohibidoOtro;

            return Map(await _appointments.SwapAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // POST /api/appointments/{id}/change-service/preview { serviceId } — calcula sin guardar
        [HttpPost("{id:guid}/change-service/preview")]
        public async Task<ActionResult<ChangeServicePreviewDto>> PreviewChangeService(Guid id, [FromBody] ChangeServicePreviewRequestDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (await SinPermisoCambioServicio(actual.Status) is { } sinCambio) return sinCambio;

            var r = await _appointments.PreviewChangeServiceAsync(_tenant.BusinessId, id, dto.ServiceId);
            return r.ErrorType switch
            {
                ServiceErrorType.None => Ok(r.Data),
                ServiceErrorType.NotFound => NotFound(r.Error),
                ServiceErrorType.Conflict => Conflict(r.Error),
                _ => BadRequest(r.Error)
            };
        }

        // POST /api/appointments/{id}/change-service { serviceId, applyValley, overlap, notify, note }
        // POST /api/appointments/{id}/promotion { code } — aplicar un código a un turno sin cobros (P2)
        [HttpPost("{id:guid}/promotion")]
        public async Task<ActionResult<AppointmentDto>> ApplyPromotion(Guid id, [FromBody] AppointmentPromotionDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (await SinPermisoPropio(PermissionCodes.AppointmentsChangeService) is { } sinCambio) return sinCambio;
            return Map(await _appointments.ApplyPromotionAsync(_tenant.BusinessId, id, _tenant.UserId, dto.Code));
        }

        // POST /api/appointments/{id}/promotion/remove — quitar la promoción (libera el uso y recotiza Horas Valle)
        [HttpPost("{id:guid}/promotion/remove")]
        public async Task<ActionResult<AppointmentDto>> RemovePromotion(Guid id)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (await SinPermisoPropio(PermissionCodes.AppointmentsChangeService) is { } sinCambio) return sinCambio;
            return Map(await _appointments.RemovePromotionAsync(_tenant.BusinessId, id, _tenant.UserId));
        }

        [HttpPost("{id:guid}/change-service")]
        public async Task<ActionResult<AppointmentDto>> ChangeService(Guid id, [FromBody] AppointmentChangeServiceDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (await SinPermisoCambioServicio(actual.Status) is { } sinCambio) return sinCambio;

            return Map(await _appointments.ChangeServiceAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // REGLAS §5.6: corregir un turno atendido (Finalizado o No asistió): quién lo atendió, cuándo o si se atendió.
        // Solo el dueño o quien tenga appointments.correctpast (gestionar el equipo no basta); los turnos de un dueño, otro dueño.
        [HttpPost("{id:guid}/correct")]
        public async Task<ActionResult<AppointmentDto>> CorrectPast(Guid id, [FromBody] CorreccionTurnoDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (!await _tenant.HasPermissionAsync(PermissionCodes.AppointmentsCorrectPast))
                return StatusCode(403, new { message = "Corregir un turno atendido es del dueño o de quien tenga ese permiso. Pídeselo al dueño en Equipo › Permisos." });
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            if (dto.UserId is Guid nuevo && nuevo != actual.UserId)
            {
                if (!await _tenant.UserInBusinessAsync(nuevo)) return BadRequest("Esa persona no es de la empresa.");
                if (await SinPermisoSobre(nuevo) is { } prohibidoNuevo) return prohibidoNuevo;
            }
            return Map(await _appointments.CorregirAtendidoAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // POST /api/appointments/{id}/status { status, note }
        [HttpPost("{id:guid}/status")]
        public async Task<ActionResult<AppointmentDto>> ChangeStatus(Guid id, [FromBody] AppointmentStatusDto dto)
        {
            if (!ModelState.IsValid) return BadRequest(ModelState);
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            var permiso = dto.Status == AppointmentStatus.Cancelled ? PermissionCodes.AppointmentsCancel
                : dto.Status == AppointmentStatus.NoShow ? PermissionCodes.AppointmentsNoShow : null;
            if (permiso != null && await SinPermisoPropio(permiso) is { } sinEstado) return sinEstado;

            return Map(await _appointments.ChangeStatusAsync(_tenant.BusinessId, id, _tenant.UserId, dto));
        }

        // Cancelar (antes era un borrado físico): DELETE /api/appointments/{id}?reason=
        [HttpDelete("{id:guid}")]
        public Task<ActionResult<AppointmentDto>> Cancel(Guid id, [FromQuery] string? reason) =>
            ChangeStatus(id, new AppointmentStatusDto { Status = AppointmentStatus.Cancelled, Note = reason ?? "Cancelado desde el panel." });

        // GET /api/appointments/to-contact — turnos por avisar al cliente (propios o del equipo)
        [HttpGet("to-contact")]
        public async Task<ActionResult<List<AppointmentDto>>> ToContact()
        {
            // Con el contacto protegido, quien tiene el permiso de ver contactos también avisa por el equipo
            var deTodos = await GestionaEquipo()
                || (await _tenant.HasPermissionAsync(PermissionCodes.ClientsContactsView)
                    && await _context.Businesses.AnyAsync(b => b.BusinessId == _tenant.BusinessId && b.ProtectClientContact));
            Guid? userId = deTodos ? null : _tenant.UserId;
            return Ok(await _appointments.ToContactAsync(_tenant.BusinessId, userId));
        }

        // GET /api/appointments/recover?days=7 — Inicio: clientes con un No asistió o Cancelado reciente que no volvieron
        // a agendar (mismo alcance que to-contact: del equipo con gestionar o con ver contactos y contacto protegido)
        [HttpGet("recover")]
        public async Task<ActionResult<List<AppointmentDto>>> Recover([FromQuery] int days = 7)
        {
            var deTodos = await GestionaEquipo()
                || (await _tenant.HasPermissionAsync(PermissionCodes.ClientsContactsView)
                    && await _context.Businesses.AnyAsync(b => b.BusinessId == _tenant.BusinessId && b.ProtectClientContact));
            return Ok(await _appointments.ToRecoverAsync(_tenant.BusinessId, deTodos ? null : _tenant.UserId, days));
        }

        // GET /api/appointments/unclosed?days=30 — Inicio: turnos de días anteriores sin cerrar (abiertos o finalizados sin
        // cobro ni decisión). Propios, o del equipo con gestionar el equipo. Quien gestiona la contabilidad recibe además
        // los cobros que el trabajador declaró (Pendiente de cobro) para registrarlos con su fecha real.
        [HttpGet("unclosed")]
        public async Task<ActionResult<List<UnclosedAppointmentDto>>> Unclosed([FromQuery] int days = 30)
        {
            Guid? userId = await GestionaEquipo() ? null : _tenant.UserId;
            var regulariza = await _tenant.HasPermissionAsync(PermissionCodes.AccountingManage);
            return Ok(await _appointments.UnclosedAsync(_tenant.BusinessId, userId, days, regulariza));
        }

        // POST /api/appointments/{id}/contacted { note }
        [HttpPost("{id:guid}/contacted")]
        public async Task<ActionResult<AppointmentDto>> Contacted(Guid id, [FromBody] AppointmentStatusDto? dto)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            // Quien ve los contactos (y avisa por el equipo con el contacto protegido) también lo marca
            if (!await _tenant.HasPermissionAsync(PermissionCodes.ClientsContactsView)
                && await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            return Map(await _appointments.MarkContactedAsync(_tenant.BusinessId, id, _tenant.UserId, dto?.Note));
        }

        // POST /api/appointments/{id}/request-contact { reason, note } — quien no ve el contacto del cliente pide
        // a quienes sí pueden (dueños y clients.contacts.view) que le avisen. Una solicitud por turno cada 30 min.
        [HttpPost("{id:guid}/request-contact")]
        public async Task<ActionResult<object>> RequestContact(Guid id, [FromBody] AppointmentRequestContactDto dto)
        {
            var turno = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (turno == null) return NotFound();
            if (turno.UserId != _tenant.UserId && !await GestionaEquipo()) return Forbid();

            var destinatarios = (await _notifications.WithPermissionAsync(_tenant.BusinessId, PermissionCodes.ClientsContactsView))
                .Where(u => u != _tenant.UserId).ToList();
            if (destinatarios.Count == 0)
                return Conflict("No hay nadie más en el equipo que pueda contactar al cliente. Pídele al dueño que dé el permiso \"Ver contactos de clientes\".");

            var hace30 = DateTime.UtcNow.AddMinutes(-30);
            if (await _context.StaffNotifications.AnyAsync(n => n.AppointmentId == id && n.Type == NotificationTypes.ContactRequested && n.CreatedAt >= hace30))
                return Conflict("Ya se pidió avisar a este cliente hace menos de 30 minutos. Espera a que alguien lo haga.");

            var motivo = dto.Reason switch
            {
                "Recordar" => "Recordarle su turno",
                "Reprogramado" => "Avisarle el cambio de su turno",
                _ => "Contactarlo"
            };
            var quien = await _context.Users.Where(u => u.UserId == _tenant.UserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "Alguien del equipo";
            var nota = string.IsNullOrWhiteSpace(dto.Note) ? "" : $" Nota: {dto.Note.Trim()}";
            await _notifications.NotifyAsync(_tenant.BusinessId, destinatarios, NotificationTypes.ContactRequested,
                $"{quien.Split(' ')[0]} pide avisar a {turno.ClientName ?? "un cliente"}",
                $"{motivo}: {turno.ServiceName} el {turno.DateTimeStart:dd/MM} a las {turno.DateTimeStart:h:mm tt}.{nota}",
                $"turnos?fecha={turno.DateTimeStart:yyyy-MM-dd}", id);
            await _context.SaveChangesAsync();
            return Ok(new { sentTo = destinatarios.Count });
        }

        // POST /api/appointments/{id}/reminder { channel: "WhatsApp" | "Email" } — recordatorio del día anterior
        [HttpPost("{id:guid}/reminder")]
        public async Task<ActionResult<AppointmentDto>> Reminder(Guid id, [FromBody] AppointmentReminderDto dto)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (!await _tenant.HasPermissionAsync(PermissionCodes.ClientsContactsView)
                && await SinPermisoSobre(actual.UserId) is { } prohibido) return prohibido;
            return Map(await _reminders.RecordarAsync(_tenant.BusinessId, id, _tenant.UserId, dto.Channel));
        }

        // POST /api/appointments/reminders/run — solo Development: corre el job de recordatorios (pruebas)
        [HttpPost("reminders/run")]
        public async Task<ActionResult<object>> RunReminders()
        {
            if (!_env.IsDevelopment()) return NotFound();
            var emails = await _reminders.AutomaticosAsync();
            var created = await _reminders.GenerarAsync();
            return Ok(new { emails, created, professionals = await _reminders.ProfesionalesAsync() });
        }

        // Aprobar / rechazar turnos fuera de horario: quien tenga flexibility.approve; el colaborador
        // del turno solo si la empresa activó CollaboratorApprovesOutOfHours (lo decide el servicio)
        [HttpPost("{id:guid}/approve")]
        public async Task<ActionResult<AppointmentDto>> ApproveOutOfHours(Guid id)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await _tenant.EsDuenoAjenoAsync(actual.UserId))
                return StatusCode(403, new { message = "Los turnos del dueño solo los gestiona un dueño." });
            var puede = await _tenant.HasPermissionAsync(PermissionCodes.FlexibilityApprove);
            return Map(await _appointments.ApproveOutOfHoursAsync(id, _tenant.UserId, puede));
        }

        [HttpPost("{id:guid}/reject")]
        public async Task<ActionResult<AppointmentDto>> RejectOutOfHours(Guid id)
        {
            var actual = await _appointments.GetDetailAsync(_tenant.BusinessId, id);
            if (actual == null) return NotFound();
            if (await _tenant.EsDuenoAjenoAsync(actual.UserId))
                return StatusCode(403, new { message = "Los turnos del dueño solo los gestiona un dueño." });
            var puede = await _tenant.HasPermissionAsync(PermissionCodes.FlexibilityApprove);
            return Map(await _appointments.RejectOutOfHoursAsync(id, _tenant.UserId, puede));
        }

        private static DateTime Minuto(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0);

        private ActionResult<AppointmentDto> Map(ServiceResult<AppointmentDto> r) => r.ErrorType switch
        {
            ServiceErrorType.NotFound => NotFound(r.Error),
            ServiceErrorType.BadRequest => BadRequest(r.Error),
            ServiceErrorType.Conflict when r.Code != null => Conflict(new { message = r.Error, code = r.Code, amount = r.Amount, detail = r.Detail }),
            ServiceErrorType.Conflict => Conflict(r.Error),
            ServiceErrorType.Unauthorized => StatusCode(403, new { message = r.Error }),
            _ => Ok(r.Data)
        };
    }
}
