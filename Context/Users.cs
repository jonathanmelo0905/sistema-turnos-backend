using System.ComponentModel.DataAnnotations.Schema;
using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    public class User
    {
        [Key]
        public Guid UserId { get; set; }

        [Required]
        public Guid BusinessId { get; set; }

        [Required, MaxLength(150)]
        public string Name { get; set; } = null!;

        // Opcional desde que existe Username: el colaborador puede no tener correo (sirve para avisos a futuro).
        // El dueño que registra la empresa siempre lo tiene (lo usa para restablecer su contraseña).
        [MaxLength(150)]
        public string? Email { get; set; }

        // Usuario único en todo el sistema para entrar al panel (ej. "jmelo0905"); ver NombreUsuario.
        // Los usuarios anteriores pueden no tenerlo: entran con su correo.
        [MaxLength(30)]
        public string? Username { get; set; }

        [Required, MaxLength(250)]
        public string PasswordHash { get; set; } = null!;

        [Required, MaxLength(50)]
        public string Role { get; set; } = Roles.Owner;

        [MaxLength(30)]
        public string? Phone { get; set; }

        // URL de la foto (la devuelve IAlmacenArchivos); null = sin foto, se muestran iniciales.
        [MaxLength(300)]
        public string? PhotoUrl { get; set; }

        // Perfil público (página del negocio): descripción, apodo junto al nombre y, solo para el propietario
        // principal, la etiqueta de su tarjeta (vacía = "Fundador(a)"). Ver PerfilPublico.
        [MaxLength(PerfilPublico.MaxBio)]
        public string? Bio { get; set; }

        [MaxLength(PerfilPublico.MaxApodo)]
        public string? Nickname { get; set; }

        [MaxLength(PerfilPublico.MaxEtiqueta)]
        public string? PublicTitle { get; set; }

        // Experiencia completa (web): cuántos servicios seguidos le hace a la misma clienta (1 a 6). Los demás del
        // paquete van con otra persona. Ver Itinerarios.
        public int MaxConsecutiveServices { get; set; } = 2;

        // Borrado lógico: un usuario inactivo no puede iniciar sesión ni recibir turnos.
        public bool Active { get; set; } = true;

        // Trabajador: atiende clientes y puede tener servicios; cuenta en el cupo Plan.MaxUsers.
        // Si no (administrativo), gestiona sin atender y cuenta en Plan.MaxStaff. Ver CuposService.
        public bool IsWorker { get; set; } = true;

        // Sigue el horario de la empresa: su jornada es siempre la de la empresa (BusinessScheduleService la mantiene
        // igual) y solo elige su almuerzo. false = horario propio, que propone y la empresa aprueba (UserScheduleProposal).
        public bool FollowsBusinessSchedule { get; set; }

        // Almuerzo variable: no tiene almuerzo fijo en su semana; lo marca cada día en Inicio (UserDayBreaks).
        // Solo cuenta si la empresa lo permite (Businesses.FlexibleLunch). Ver AlmuerzoVariable.
        public bool FlexibleLunch { get; set; }

        // Visible en la página web de la empresa: si es false sigue activo (entra al panel, atiende y recibe turnos
        // desde el panel, ocupa cupo) pero no sale en la web ni se le puede reservar en línea.
        public bool ShowOnWeb { get; set; } = true;

        // Bloqueo por intentos fallidos de login: desde el 5.º, espera creciente (LockedUntil en UTC).
        public int FailedLogins { get; set; }
        public DateTime? LockedUntil { get; set; }

        [Required]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // 🔗 Relaciones
        [ForeignKey("BusinessId")]
        public Business Business { get; set; } = null!;
        public ICollection<Appointment> Appointments { get; set; } = new List<Appointment>();
        public ICollection<UserService> UserServices { get; set; } = new List<UserService>();
        public ICollection<UserSchedule> UserSchedules { get; set; } = new List<UserSchedule>();
        public ICollection<UserScheduleException> UserScheduleExceptions { get; set; } = new List<UserScheduleException>();
        public ICollection<UserPermission> UserPermissions { get; set; } = new List<UserPermission>();
    }
}
