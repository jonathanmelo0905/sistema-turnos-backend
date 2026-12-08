using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Dtos
{
    // ---- Página pública de la empresa ----
    public class PublicBusinessDto
    {
        public Guid BusinessId { get; set; }
        public string Slug { get; set; } = null!;
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public string? Address { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? WhatsApp { get; set; }
        public string? Instagram { get; set; }
        public string? Facebook { get; set; }
        public string? TikTok { get; set; }
        public string? LogoUrl { get; set; }
        public string? CoverUrl { get; set; }
        public int CancelLimitHours { get; set; }
        public int MaxDaysAhead { get; set; }
        // Festivos en que la empresa no atiende (solo dentro de MaxDaysAhead)
        public List<HolidayDto> ClosedHolidays { get; set; } = new();
        // Fechas especiales que abren un día que normalmente no se atiende (las cerradas van en ClosedHolidays)
        public List<DateTime> OpenDates { get; set; } = new();
        public int MinAdvanceMinutes { get; set; }
        public List<BusinessScheduleDayDto> Schedule { get; set; } = new();
        public List<PublicCategoryDto> Categories { get; set; } = new();
        public List<PublicServiceDto> Services { get; set; } = new();
        public List<PublicStaffDto> Staff { get; set; } = new();
        public double RatingAverage { get; set; }
        public int RatingCount { get; set; }
        public List<PublicReviewDto> Reviews { get; set; } = new();

        // Horas Valle activas (null si la empresa no las usa o no hay datos suficientes)
        public PublicValleyDto? Valley { get; set; }
        // Promociones automáticas vigentes (P2)
        public List<PublicPromotionDto> Promotions { get; set; } = new();

        // Reservas en línea en pausa (servicio de la empresa pausado): la página se ve, pero sin servicios ni equipo
        public bool BookingPaused { get; set; }
        // Etapa de configuración: la web muestra la franja "Sitio en etapa de configuración"
        public bool SetupMode { get; set; }
        // Prueba gratis terminada sin pago: la página no está disponible (solo nombre y logo)
        public bool Unavailable { get; set; }

        // Formulario de reserva: pedir el cumpleaños (opcional para el cliente) y aviso al elegir servicio (null = sin aviso)
        public bool AskBirthday { get; set; }
        // Solo cuando se pide el cumpleaños
        public string? BirthdayMessage { get; set; }
        public PublicServiceNoticeDto? ServiceNotice { get; set; }
        // Experiencia completa (paquete de servicios seguidos); null = la empresa no la ofrece
        public PublicExperienceDto? Experience { get; set; }
        public PublicSharedDto? Shared { get; set; }

        // Colores de la marca para la web (null = el índigo de Azuenda)
        public PublicThemeDto? Theme { get; set; }

        // Página propia del negocio (null = sin configurar)
        public PublicPageDto? Page { get; set; }

        // Publicaciones vigentes (sección "Novedades"; vacía si la sección está oculta o la empresa en pausa)
        public List<PublicPostDto> Posts { get; set; } = new();
    }

    public class PublicThemeDto
    {
        public string Primary { get; set; } = null!;
        public string Secondary { get; set; } = null!;
        public string Accent { get; set; } = null!;
        // Texto legible sobre el principal (blanco u oscuro)
        public string OnPrimary { get; set; } = null!;

        // Solo si la empresa lo pidió y tiene principal
        public static PublicThemeDto? De(bool enWeb, string? principal, string? secundario, string? acento)
        {
            if (!enWeb || !AgendaApp.Services.ColoresMarca.EsValido(principal)) return null;
            var t = AgendaApp.Services.ColoresMarca.Resolver(principal, secundario, acento);
            return new PublicThemeDto { Primary = t.Principal, Secondary = t.Secundario, Accent = t.Acento, OnPrimary = t.TextoSobrePrincipal };
        }
    }

    public class PublicServiceNoticeDto
    {
        public string Title { get; set; } = null!;
        public string? Text { get; set; }
    }

    public class PublicCategoryDto
    {
        public Guid CategoryId { get; set; }
        public string Name { get; set; } = null!;
        // Women | Men | null = para todos
        public string? Audience { get; set; }
    }

    public class PublicServiceDto
    {
        public Guid ServiceId { get; set; }
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public int DurationMin { get; set; }
        // Null en un servicio a cotizar (§5.4)
        public decimal? Price { get; set; }
        public bool QuoteOnly { get; set; }
        // Para quién es en la práctica (el del servicio o el de su categoría): Women | Men | null = para todos
        public string? Audience { get; set; }
        // Jornadas en que se reserva en línea (Mañana 1, Tarde 2, Noche 4; 7 = todas)
        public byte AllowedShifts { get; set; } = 7;
        // "También aparece en" (categorías activas)
        public List<Guid> AlsoCategoryIds { get; set; } = new();
        public Guid? CategoryId { get; set; }
        public bool AllowsSimultaneous { get; set; }
        public List<Guid> StaffIds { get; set; } = new();
    }

    public class PublicExperienceDto
    {
        public int MaxServices { get; set; }
        // Dónde se ofrece (LugaresExperiencia: 1 banner, 2 al empezar a reservar, 4 al terminar una reserva)
        public int Placements { get; set; }
    }

    // Experiencia compartida: quien reserva y de 1 a MaxGuests acompañantes, cada una con 1 a MaxServices servicios
    public class PublicSharedDto
    {
        public int MaxGuests { get; set; }
        public int MaxServices { get; set; }
        public int Placements { get; set; }
    }

    public class PublicStaffDto : IPersonaWeb
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = null!;
        public string? PhotoUrl { get; set; }
        public List<Guid> ServiceIds { get; set; } = new();
        // Perfil público: apodo (sin comillas, las pone la vista) y descripción
        public string? Nickname { get; set; }
        public string? Bio { get; set; }
        // Propietario principal de la empresa (Business.OwnerUserId): su tarjeta se distingue y va primero.
        // OwnerTitle es su etiqueta (null = la vista pone "Fundador(a)").
        public bool IsOwner { get; set; }
        public string? OwnerTitle { get; set; }
        // Experiencia completa: cuántos servicios seguidos hace con la misma clienta
        public int MaxConsecutive { get; set; }
        // Calificaciones visibles de quien atendió (Reviews.UserId)
        public double RatingAverage { get; set; }
        public int RatingCount { get; set; }
        // Fotos visibles de «Su trabajo» (la tarjeta muestra la etiqueta si hay alguna; las fotos vienen en la ficha)
        public int WorkPhotoCount { get; set; }
    }

    // GET public/businesses/{slug}/staff/{userId}: calificaciones de una persona para su ficha
    // (la foto, el apodo, la descripción y los servicios ya vienen en PublicStaffDto)
    public class PublicStaffDetailDto
    {
        public Guid UserId { get; set; }
        public double RatingAverage { get; set; }
        public int RatingCount { get; set; }
        // Cuántas reseñas de 1, 2, 3, 4 y 5 estrellas (índice 0 = 1 estrella)
        public int[] Distribution { get; set; } = new int[5];
        public List<PublicReviewDto> Reviews { get; set; } = new();
        // «Su trabajo»: publicadas y no ocultas, la portada primero
        public List<PublicFotoTrabajoDto> WorkPhotos { get; set; } = new();
    }

    // ---- Reserva como invitado ----
    public class PublicClientDto
    {
        // Obligatorio salvo con un correo ya registrado sin código: ahí se conserva el nombre guardado
        [MaxLength(150)]
        public string? Name { get; set; }

        // En la web los dos son obligatorios (cuenta fácil T2): WhatsApp para avisos, correo para entrar.
        // Opcionales aquí porque "Saved" (datos guardados) puede traer clientes viejos sin uno de los dos.
        [MaxLength(30)]
        public string? Phone { get; set; }

        [EmailAddress, MaxLength(150)]
        public string? Email { get; set; }

        // Cumpleaños opcional (solo si la empresa lo pide); van los dos o ninguno
        public byte? BirthDay { get; set; }
        public byte? BirthMonth { get; set; }
    }

    public class PublicBookDto
    {
        [Required]
        public Guid ServiceId { get; set; }

        // Servicios seguidos con la misma persona (2 a 4, en orden; el primero = ServiceId). Vacío = solo ServiceId.
        public List<Guid>? ServiceIds { get; set; }

        // Experiencia completa: el itinerario elegido (2 o más pasos seguidos, cada uno con su persona y hora).
        // Con Steps, ServiceId, UserId y Start se toman del primero.
        public List<PublicBookStepDto>? Steps { get; set; }

        // Vacío = "cualquiera": se asigna quien tenga libre esa hora
        public Guid? UserId { get; set; }

        [Required]
        public DateTime Start { get; set; }

        [Required]
        public PublicClientDto Client { get; set; } = null!;

        [MaxLength(300)]
        public string? Notes { get; set; }

        // Casilla de términos y privacidad (obligatoria)
        public bool AcceptTerms { get; set; }

        // Casilla "Quiero recibir los avisos de mi cita por WhatsApp" (desmarcada por defecto). true = da el consentimiento;
        // false no lo quita (la baja va por la ficha del cliente o, más adelante, respondiendo BAJA)
        public bool WhatsAppOptIn { get; set; }

        // Con sesión y datos distintos a los guardados: true los actualiza, false los conserva, null pregunta
        public bool? UpdateMyData { get; set; }

        // Código de 6 números que llegó al correo cuando la reserva respondió Requires = "Codigo":
        // si es correcto, se abre la sesión y se reserva en la misma llamada
        [MaxLength(6)]
        public string? AccessCode { get; set; }

        // Correo ya registrado: usar el WhatsApp guardado (el cliente solo vio los 4 últimos dígitos)
        public bool UsePhoneOnFile { get; set; }

        // Contraseña opcional al reservar la primera vez (solo se guarda en un cliente creado en esta
        // reserva, o con sesión o código; nunca sobre una cuenta ajena sin verificar)
        [MinLength(8), MaxLength(100)]
        public string? Password { get; set; }

        // Código promocional (P2); si no aplica, la reserva responde 400 con el motivo
        [MaxLength(30)]
        public string? PromoCode { get; set; }

        // Para otra persona: el turno (o los seguidos, o la experiencia completa) es de un acompañante de quien reserva
        public GuestDto? Guest { get; set; }

        // Experiencia compartida: los acompañantes (Steps[i].GuestSlot 1..n apunta aquí; 0 = quien reserva)
        public List<GuestDto>? Guests { get; set; }
    }

    // Pista al salir del campo correo en Reservar: si ya tiene reservas y los 4 últimos dígitos de su WhatsApp
    public class PublicContactHintDto
    {
        [Required, MaxLength(150)]
        public string Email { get; set; } = null!;
    }

    public class PublicContactHintResultDto
    {
        public bool Known { get; set; }
        public string? PhoneHint { get; set; }   // "••• ••• 4567"
        // Datos guardados para rellenar el formulario de Reservar (decisión del usuario: con el correo se rellenan)
        public string? Name { get; set; }
        public byte? BirthDay { get; set; }
        public byte? BirthMonth { get; set; }
        public bool HasBirthday { get; set; }
    }

    public class PublicAppointmentDto
    {
        public Guid AppointmentId { get; set; }
        public string Code { get; set; } = null!;
        public string Status { get; set; } = null!;
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = null!;
        public decimal? Price { get; set; }
        public decimal? ListPrice { get; set; }
        public int? ValleyDiscountPct { get; set; }
        // A cotizar (§5.4): sin valor fijado, Price y ListPrice van en null
        public bool IsQuoted { get; set; }
        // Promoción aplicada (P3): nombre y descuento en pesos
        public string? PromotionName { get; set; }
        public decimal? PromotionDiscount { get; set; }
        public Guid UserId { get; set; }
        public string StaffName { get; set; } = null!;
        public bool CanCancel { get; set; }
        // Mismo límite que cancelar (CancelLimitHours)
        public bool CanReschedule { get; set; }
        public string? CancelReason { get; set; }
        public bool CanReview { get; set; }
        public int? MyRating { get; set; }
        // Para otra persona (null = quien reservó) y paquete (Experiencia | Compartida | Seguidos)
        public string? GuestName { get; set; }
        public string? GuestRelation { get; set; }
        public string? BundleKind { get; set; }
    }

    public class PublicBookResultDto
    {
        // Si la reserva no se hizo porque falta un paso:
        //  "Codigo": ya no se usa al reservar (desde 2026-11-13 un correo registrado reserva sin código,
        //            sin sesión y con CanSignIn). Se conserva por compatibilidad.
        //  "ConfirmarDatos": con sesión, lo escrito difiere de lo guardado (ver Saved). Si la sesión se acaba
        //            de abrir con el código, AccessToken ya viene: guardarlo y repetir con él.
        public string? Requires { get; set; }
        public PublicClientDto? Saved { get; set; }
        public string? CodeSentTo { get; set; }      // correo enmascarado: j***@gmail.com

        // Reservado para un cliente que ya existía con ese WhatsApp y sin correo: no se abre sesión
        // (el correo escrito no se le asigna solo). El negocio le puede enviar su enlace de acceso.
        public bool NoAccess { get; set; }

        // Reservó con un correo ya registrado sin código: no se abre sesión, pero puede entrar con el
        // código que se le envía a CodeSentTo (se ofrece en la pantalla final, es opcional)
        public bool CanSignIn { get; set; }

        public PublicAppointmentDto? Appointment { get; set; }
        // Todos los turnos reservados (servicios seguidos); con uno solo, el mismo de Appointment
        public List<PublicAppointmentDto> Appointments { get; set; } = new();
        public string? AccessToken { get; set; }
        public string? ClientName { get; set; }
        public bool HasPassword { get; set; }
    }

    // ---- Mis turnos ----
    public class PublicLookupDto
    {
        [Required, MaxLength(150)]
        public string Contact { get; set; } = null!;   // correo o teléfono

        [Required, MinLength(6), MaxLength(6)]
        public string Code { get; set; } = null!;      // código de cualquiera de sus reservas
    }

    // Acceso con código por correo. Contact = correo o WhatsApp (con WhatsApp, el código va al correo
    // guardado de ese cliente). Email se acepta por compatibilidad con el front anterior.
    public class PublicAccessRequestDto
    {
        [MaxLength(150)]
        public string? Contact { get; set; }

        [MaxLength(150)]
        public string? Email { get; set; }
    }

    public class PublicAccessVerifyDto
    {
        [MaxLength(150)]
        public string? Contact { get; set; }

        [MaxLength(150)]
        public string? Email { get; set; }

        [Required, MinLength(6), MaxLength(6)]
        public string Code { get; set; } = null!;
    }

    public class PublicAccessPasswordDto
    {
        // Correo o celular
        [Required, MaxLength(150)]
        public string Contact { get; set; } = null!;

        [Required, MaxLength(100)]
        public string Password { get; set; } = null!;
    }

    public class PublicSetPasswordDto
    {
        [Required, MinLength(8), MaxLength(100)]
        public string Password { get; set; } = null!;
    }

    // "Para ti" en la página de la empresa (cliente reconocido por su sesión)
    public class PublicInsightsDto
    {
        public string FirstName { get; set; } = "";
        public PublicInsightNextDto? Next { get; set; }
        public PublicInsightRetouchDto? Retouch { get; set; }
        public PublicInsightFavoriteDto? Favorite { get; set; }
        public PublicInsightReviewDto? Review { get; set; }
    }

    public class PublicInsightNextDto
    {
        public Guid AppointmentId { get; set; }
        public DateTime Start { get; set; }
        public string ServiceName { get; set; } = "";
        public string StaffName { get; set; } = "";
        public string Status { get; set; } = "";
    }

    public class PublicInsightRetouchDto
    {
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = "";
        public Guid UserId { get; set; }
        public string StaffName { get; set; } = "";
        public DateTime LastVisit { get; set; }
        public int TypicalDays { get; set; }
        public int DaysSince { get; set; }
        public DateTime? NextSlot { get; set; }
    }

    public class PublicInsightFavoriteDto
    {
        public Guid UserId { get; set; }
        public string StaffName { get; set; } = "";
        public string? PhotoUrl { get; set; }
        public int Visits { get; set; }
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = "";
        public DateTime? TodaySlot { get; set; }
        public DateTime? NextSlot { get; set; }
    }

    public class PublicInsightReviewDto
    {
        public Guid AppointmentId { get; set; }
        public string ServiceName { get; set; } = "";
        public string StaffName { get; set; } = "";
        public DateTime Date { get; set; }
    }

    public class PublicSuggestionDto
    {
        public Guid ServiceId { get; set; }
        public string ServiceName { get; set; } = null!;
        public Guid UserId { get; set; }
        public string StaffName { get; set; } = null!;
        public DateTime? NextSlot { get; set; }
    }

    public class PublicMyAppointmentsDto
    {
        public string ClientName { get; set; } = null!;
        public string AccessToken { get; set; } = null!;
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public bool HasPassword { get; set; }
        public List<PublicAppointmentDto> Upcoming { get; set; } = new();
        public List<PublicAppointmentDto> Past { get; set; } = new();
        public PublicSuggestionDto? Suggestion { get; set; }
    }

    public class PublicCancelDto
    {
        [MaxLength(250)]
        public string? Reason { get; set; }
    }

    public class PublicRescheduleDto
    {
        [Required]
        public DateTime Start { get; set; }
    }
}

namespace AgendaApp.Dtos
{
    // Página "Confirmar asistencia" del enlace del recordatorio (Fase 10 T2)
    public class PublicConfirmDto
    {
        public string BusinessName { get; set; } = null!;
        public string? Slug { get; set; }
        public string? LogoUrl { get; set; }
        public string? Address { get; set; }
        public Guid AppointmentId { get; set; }
        public string Code { get; set; } = null!;
        public string ClientFirstName { get; set; } = "";
        public string ServiceName { get; set; } = null!;
        public string StaffName { get; set; } = null!;
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Status { get; set; } = null!;
        public bool Confirmed { get; set; }
        public bool CanConfirm { get; set; }
        public PublicThemeDto? Theme { get; set; }
    }

    public class PublicConfirmRequestDto
    {
        [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(200)]
        public string Token { get; set; } = null!;
    }
}
