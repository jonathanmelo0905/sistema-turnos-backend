using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    public class Business
    {
        [Key]
        public Guid BusinessId { get; set; }

        [Required, MaxLength(150)]
        public string Name { get; set; } = null!;

        [Required, MaxLength(150)]
        public string Email { get; set; } = null!;

        [MaxLength(30)]
        public string? Phone { get; set; }

        [MaxLength(250)]
        public string? Address { get; set; }

        [MaxLength(500)]
        public string? Description { get; set; }

        // Dirección pública de la página de reservas: /{Slug}
        [MaxLength(80)]
        public string? Slug { get; set; }

        // Horas mínimas de anticipación para que el cliente cancele en línea
        public int CancelLimitHours { get; set; } = 2;

        // Políticas de reserva (Fase 8). Antelación y días adelante solo limitan la reserva pública;
        // el margen entre turnos aplica siempre (panel y web).
        public int MinAdvanceMinutes { get; set; } = 30;

        public int BufferMinutes { get; set; } = 0;

        public int MaxDaysAhead { get; set; } = 8;

        // Cada cuántos minutos ofrece la web las horas (IntervaloReservas): 0 = Automático (según el
        // servicio más corto de cada persona más el margen), 15, 30 o 60. El panel siempre cada 15.
        public int SlotIntervalMin { get; set; } = 0;

        // Al reprogramar: true = se recotiza con Horas Valle; false = precio de lista
        public bool ValleyOnReschedule { get; set; } = false;

        // true = la empresa no atiende los festivos de Colombia (FestivosColombia)
        public bool ClosedOnHolidays { get; set; } = false;

        // Fechas especiales: festivos que se apartan de ClosedOnHolidays y días que se cierran o se abren. Ver DiaEmpresa
        public ICollection<BusinessDateOverride> DateOverrides { get; set; } = new List<BusinessDateOverride>();

        // Almuerzo del equipo: duración mínima y máxima en minutos (null = libre). Lo valida SchedulesService.ValidarDia
        public int? LunchMinMin { get; set; }
        public int? LunchMaxMin { get; set; }

        // Modo del almuerzo (2026-12-07, ver Services/Almuerzo.cs): true = Libre (cada día se ajusta en Inicio sobre la
        // hora fija), false = Obligatorio (rige la hora fija; en Inicio solo los días sin hora fija o con una cita encima).
        // Rango opcional donde va todo almuerzo (fijo o del día).
        public bool FlexibleLunch { get; set; }
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "varchar(8)")]
        public string? LunchWindowStart { get; set; }
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "varchar(8)")]
        public string? LunchWindowEnd { get; set; }

        // Recordatorio automático por correo al cliente (Fase 10 T2): 24 h antes y, opcional, 2 h antes
        public bool AutoReminder24h { get; set; } = true;

        public bool AutoReminder2h { get; set; } = false;

        // Redes y contacto público (se muestran en la página de reservas del cliente)
        [MaxLength(30)]
        public string? WhatsApp { get; set; }

        [MaxLength(200)]
        public string? Instagram { get; set; }

        [MaxLength(200)]
        public string? Facebook { get; set; }

        [MaxLength(200)]
        public string? TikTok { get; set; }

        // Imágenes (URL de IAlmacenArchivos); null = sin imagen, se usa la inicial / el degradado.
        [MaxLength(300)]
        public string? LogoUrl { get; set; }

        [MaxLength(300)]
        public string? CoverUrl { get; set; }

        // Pending / Approved / Rejected (BusinessStatus). Solo las aprobadas entran al panel y salen en la web pública
        [Required, MaxLength(20)]
        public string Status { get; set; } = BusinessStatus.Approved;

        // Visibilidad en la web pública: la decide el dueño (una empresa recién aprobada empieza oculta
        // hasta que la configure). Sale a los clientes solo si está Approved y publicada
        public bool IsPublished { get; set; } = false;

        // El operador decide si su logo sale en la página web de la plataforma ("Empresas que confían en nosotros")
        public bool ShowOnLanding { get; set; } = false;

        // Complemento WhatsApp (de pago; lo activa el operador): avisos de citas por WhatsApp al equipo.
        // WhatsAppPrice: valor mensual en COP (por ahora 0; todavía no entra al cobro de la suscripción)
        public bool WhatsAppEnabled { get; set; } = false;
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(12,2)")]
        public decimal WhatsAppPrice { get; set; }
        public DateTime? WhatsAppEnabledAt { get; set; }

        // Revisión del operador (T9): cuándo se aprobó o rechazó y el motivo del rechazo
        public DateTime? ReviewedAt { get; set; }

        [MaxLength(500)]
        public string? RejectionReason { get; set; }

        // Pausa del servicio (p. ej. falta de pago): desde PausedFrom (UTC) no se reciben reservas nuevas, ni en la
        // web ni en el panel; antes de esa fecha es el plazo de gracia y todo funciona con un aviso en el panel.
        // El equipo sigue entrando y gestiona los turnos que ya existen. null = sin pausa. La pone el operador.
        public DateTime? PausedFrom { get; set; }

        [MaxLength(300)]
        public string? PauseNote { get; set; }

        public bool EstaPausada(DateTime ahoraUtc) => PausedFrom.HasValue && PausedFrom.Value <= ahoraUtc;

        // Suscripción (SuscripcionService): ciclo elegido al registrarse; al aprobarla empieza el plan y se congela
        // el precio por ciclo (ContractPrice) hasta PriceLockedUntil (12 meses); en cada aniversario pasa al precio
        // publicado. PaidUntil = hasta cuándo está pagado (null = nunca ha pagado: el próximo pago es PlanStartedAt).
        [MaxLength(10)]
        public string BillingCycle { get; set; } = BillingCycles.Monthly;
        public DateTime? PlanStartedAt { get; set; }
        [Column(TypeName = "decimal(12,2)")]
        public decimal? ContractPrice { get; set; }
        public DateTime? PriceLockedUntil { get; set; }
        public DateTime? PaidUntil { get; set; }
        // Aviso al dueño (30 días antes del aniversario) de que su precio va a cambiar
        public DateTime? PriceNoticeSentAt { get; set; }

        // Etapa (EtapaEmpresa): configuración hasta SetupEndsAt, prueba gratis hasta TrialEndsAt (días de Colombia).
        // TrialDays = prueba planeada al terminar la configuración (0 = sin prueba); TrialRequested = la pidió al registrarse.
        [MaxLength(20)]
        public string Stage { get; set; } = EtapaEmpresa.Produccion;
        public DateTime? StageChangedAt { get; set; }
        public DateTime? SetupEndsAt { get; set; }
        public int TrialDays { get; set; }
        public DateTime? TrialEndsAt { get; set; }
        public bool TrialRequested { get; set; }
        // Ya se avisó al dueño que la prueba terminó sin pago
        public bool TrialEndedNotified { get; set; }
        // La pausa la programó el inicio del plan sin el primer pago: registrar el pago la quita sola
        public bool AutoPaused { get; set; }

        // Terminó la prueba gratis sin pago: la página pública no se ve y no se reciben reservas nuevas
        public bool PruebaVencida(DateTime hoy) =>
            Stage == EtapaEmpresa.Prueba && TrialEndsAt.HasValue && hoy.Date >= TrialEndsAt.Value.Date;

        public bool ReservasBloqueadas(DateTime ahoraUtc, DateTime hoy) => EstaPausada(ahoraUtc) || PruebaVencida(hoy);

        [NotMapped]
        public DateTime? ProximoPago => Status == BusinessStatus.Approved ? PaidUntil ?? PlanStartedAt : null;

        // Aceptación de los términos al registrarse desde /registro
        public DateTime? TermsAcceptedAt { get; set; }

        [Required]
        public int PlanId { get; set; } = 1;

        [Required]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Política de flexibilidad (CU-05): permite crear citas fuera del horario declarado
        // del colaborador en estado "PendingOutOfHours", sujetas a aprobación.
        public bool AllowOutOfHoursBooking { get; set; } = false;

        // Si es true, el colaborador aprueba o rechaza sus propios turnos fuera de horario;
        // si no, solo quien tiene flexibility.approve (Fase 9 T7).
        public bool CollaboratorApprovesOutOfHours { get; set; } = false;

        // Si es true, cada persona del equipo cambia en Mi perfil su nombre y su foto (los que ven los clientes);
        // si no, solo el dueño los cambia desde Equipo. Teléfono, correo y contraseña los cambia siempre cada uno.
        public bool TeamEditsPublicProfile { get; set; } = true;

        // Fotos de «Su trabajo» (docs/GALERIAS.md, TeamWorkPhotosModes): 0 = solo quien tiene workphotos.manage,
        // 1 = cada persona sube las suyas con aprobación, 2 = las sube y salen al momento (por defecto)
        public int TeamWorkPhotos { get; set; } = TeamWorkPhotosModes.DeUnaVez;

        // Contacto protegido: si es true, solo el dueño y quien tiene clients.contacts.view ven el teléfono y el correo
        // de los clientes (quien atiende el turno deja de verlos). Ver ContactoCliente.
        public bool ProtectClientContact { get; set; } = false;

        // Formulario de reserva web: pedir el cumpleaños (día y mes, opcional para el cliente)
        public bool AskBirthday { get; set; } = false;
        // Mensaje junto al cumpleaños en el formulario (p. ej. "nos gustaría tener un detalle en tu día"); null = sin mensaje
        [MaxLength(200)]
        public string? BirthdayMessage { get; set; }
        // Aviso al elegir servicio (p. ej. "precio base, puede tener adicionales"): título en negrita y explicación con "Ver más"
        public bool ShowServiceNotice { get; set; } = false;
        [MaxLength(90)]
        public string? ServiceNoticeTitle { get; set; }
        [MaxLength(600)]
        public string? ServiceNoticeText { get; set; }

        // Contabilidad: NIT o documento que sale en los comprobantes y si las propinas se entregan en el cierre
        // (true: se suman al pago del trabajador; false: ya se le entregaron al momento y solo se informan)
        [MaxLength(40)]
        public string? TaxId { get; set; }
        public bool TipsPaidInClosure { get; set; } = true;
        // F3: sin caja abierta no se registra ningún cobro (de ningún medio), ni gastos o anticipos en efectivo del día
        public bool RequireOpenCash { get; set; } = true;
        // T5: base objetivo de la caja (lo que se deja para la próxima; puede ser 0). Null = lo que quedó.
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(12,2)")] public decimal? CashTargetBase { get; set; }
        // T6: tope de propina entregada en el momento en un pago parcial; por encima, pide aprobación. Null = toda pide aprobación.
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(12,2)")] public decimal? TipDeliveredCap { get; set; }
        // T12: tope de descuentos por liquidación (descuentos, cobros al trabajador y anticipos); null = sin tope
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(12,2)")] public decimal? DeductionCap { get; set; }
        // T8 (REGLAS-CONTABLES §6.5): modo contingencia de caja. La caja se exige siempre; solo el dueño enciende la
        // contingencia (con motivo) y vence sola al abrir la siguiente caja o a las 24 h. Mientras está vigente se cobra sin
        // caja y esos cobros quedan marcados (AppointmentPayments.WithoutCash) para regularizarlos después.
        public DateTime? CashContingencyFrom { get; set; }          // UTC
        public DateTime? CashContingencyUntil { get; set; }         // UTC (vence)
        public DateTime? CashContingencyEndedAt { get; set; }       // UTC (terminó: a mano, al abrir caja o al vencer)
        public Guid? CashContingencyByUserId { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(300)] public string? CashContingencyReason { get; set; }

        // P5: vigencia de las tarjetas de regalo vendidas, en meses desde la venta (mínimo 12, SIC; solo se sube)
        public int GiftCardValidityMonths { get; set; } = 12;

        // Colores de la marca (#RRGGBB), hasta 3 (Services/ColoresMarca.cs). Se usan en el certificado, la página del regalo
        // y, con BrandOnWeb, en la web de la empresa. Solo el principal hace falta: los otros se calculan. null = el índigo de Azuenda
        [System.ComponentModel.DataAnnotations.MaxLength(9)] public string? BrandPrimary { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(9)] public string? BrandSecondary { get; set; }
        [System.ComponentModel.DataAnnotations.MaxLength(9)] public string? BrandAccent { get; set; }
        // La página web de la empresa usa sus colores (si hay principal); si no, el índigo de Azuenda
        public bool BrandOnWeb { get; set; }

        // Página web propia (eslogan, anuncio, destacados, sobre nosotros, preguntas y orden de secciones) como JSON
        // de PaginaConfigDto; lo edita "Mi página web" del panel (PaginaService). Las fotos van en BusinessPhotos.
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "longtext")] public string? PageJson { get; set; }

        // Propietario principal (quien registró la empresa): ningún otro Owner lo desactiva ni le quita el rol.
        public Guid? OwnerUserId { get; set; }

        // 🔗 Relación con Users
        public ICollection<User> Users { get; set; } = new List<User>();


        // 🔗 Relaciones
        //public ICollection<User> Users { get; set; } = new List<User>();
        public ICollection<Client> Clients { get; set; } = new List<Client>();
        public ICollection<Appointment> Appointments { get; set; } = new List<Appointment>();
        public ICollection<BusinessSchedule> BusinessSchedules { get; set; } = new List<BusinessSchedule>();
    }
}
