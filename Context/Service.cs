using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
    // Para quién es (2026-11-26). La categoría dice Women | Men | null (para todos); el servicio dice null = "como su
    // categoría", All = para todos (aunque la categoría diga otra cosa), o Women | Men. La web usa el efectivo.
    public static class ServiceAudience
    {
        public const string Women = "Women";
        public const string Men = "Men";
        public const string All = "All";
        public const string Invalido = "Indica si es para mujer, para hombre o para todos.";

        // Servicio: "" o null = como su categoría; All | Women | Men (sin importar mayúsculas)
        public static bool Normalizar(string? valor, out string? audiencia)
        {
            audiencia = null;
            if (string.IsNullOrWhiteSpace(valor)) return true;
            var v = valor.Trim();
            foreach (var ok in new[] { All, Women, Men })
                if (v.Equals(ok, StringComparison.OrdinalIgnoreCase)) { audiencia = ok; return true; }
            return false;
        }

        // Categoría: "", null o All = para todos (null); Women | Men
        public static bool NormalizarCategoria(string? valor, out string? audiencia)
        {
            if (!Normalizar(valor, out audiencia)) return false;
            if (audiencia == All) audiencia = null;
            return true;
        }

        // Para quién es en la práctica (la web filtra con esto): el del servicio o, si sigue a su categoría, el de ella
        public static string? Efectivo(string? delServicio, string? deLaCategoria) =>
            delServicio == All ? null : delServicio ?? deLaCategoria;
    }

    // Jornadas en que la web deja reservar un servicio (2026-11-28): banderas Mañana = 1, Tarde = 2, Noche = 4 (7 = todas,
    // por defecto). Cortes fijos, los mismos de la agenda y el exprés: Mañana antes de las 12:00, Tarde de 12:00 a 18:00 y
    // Noche desde las 18:00; decide la hora de inicio del turno. Solo la web (reservar y reprogramar del cliente) las
    // respeta: el panel agenda a cualquier hora y solo avisa.
    public static class JornadasServicio
    {
        public const byte Manana = 1;
        public const byte Tarde = 2;
        public const byte Noche = 4;
        public const byte Todas = 7;
        public const string Invalido = "Elige al menos una jornada (mañana, tarde o noche) en que se pueda reservar en la web.";

        public static readonly TimeSpan IniTarde = TimeSpan.FromHours(12);
        public static readonly TimeSpan IniNoche = TimeSpan.FromHours(18);

        // Las tres jornadas en orden, con el rango del día que cubren
        public static readonly (byte Bandera, TimeSpan Desde, TimeSpan Hasta)[] Lista =
        {
            (Manana, TimeSpan.Zero, IniTarde),
            (Tarde, IniTarde, IniNoche),
            (Noche, IniNoche, TimeSpan.FromDays(1))
        };

        public static byte De(TimeSpan inicio) => inicio < IniTarde ? Manana : inicio < IniNoche ? Tarde : Noche;

        public static bool Permite(byte banderas, TimeSpan inicio) => (Normal(banderas) & De(inicio)) != 0;

        // 0 o fuera de rango en la base se toma como todas (nunca deja un servicio sin poder reservarse)
        public static byte Normal(byte banderas) => banderas is >= 1 and <= Todas ? banderas : Todas;

        // Entrada de la API: null = no cambia (o todas al crear); 1..7 válido; otro valor, error
        public static bool Normalizar(int? valor, out byte banderas)
        {
            banderas = Todas;
            if (valor == null) return true;
            if (valor < 1 || valor > Todas) return false;
            banderas = (byte)valor.Value;
            return true;
        }

        // "la mañana y la tarde", "la noche", "la mañana, la tarde y la noche"
        public static string Texto(byte banderas)
        {
            var b = Normal(banderas);
            var partes = new List<string>();
            if ((b & Manana) != 0) partes.Add("la mañana");
            if ((b & Tarde) != 0) partes.Add("la tarde");
            if ((b & Noche) != 0) partes.Add("la noche");
            return partes.Count == 1 ? partes[0] : string.Join(", ", partes.Take(partes.Count - 1)) + " y " + partes[^1];
        }

        public static string Motivo(string servicio, byte banderas) => $"{servicio} solo se reserva en línea en {Texto(banderas)}.";
    }

    // "También aparece en": otras categorías donde la web muestra el servicio (solo para mostrar; la principal es
    // Services.CategoryId y es la que cuenta para promociones y adicionales)
    public class ServiceExtraCategory
    {
        public Guid ServiceId { get; set; }
        public Guid CategoryId { get; set; }

        public Service Service { get; set; } = null!;
        public Category Category { get; set; } = null!;
    }

    public class Service
    {
        [Key] 
        public Guid ServiceId { get; set; }
        public Guid BusinessId { get; set; }
        public string Name { get; set; } = null!;
        public string? Description { get; set; }
        public int DurationMin { get; set; }
        public decimal Price { get; set; }
        public bool Active { get; set; } = true;
        public Guid? CategoryId { get; set; }
        // Un mismo cliente puede tomarlo a la vez con otro servicio marcado igual, con colaboradores distintos
        public bool AllowsSimultaneous { get; set; }
        // Precio a cotizar (REGLAS-CONTABLES §5.4): la web no muestra el precio y ofrece cotizar por WhatsApp.
        // Price es el precio base: al cobrar se fija el valor final, nunca menor. Sin Horas Valle ni promociones.
        public bool QuoteOnly { get; set; }
        // Para quién es (2026-11-26): ServiceAudience.Women | Men | null = para todos. La web lo usa para filtrar.
        [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "varchar(10)")]
        public string? Audience { get; set; }
        // Jornadas en que la web deja reservarlo (JornadasServicio: Mañana 1, Tarde 2, Noche 4; 7 = todas)
        public byte AllowedShifts { get; set; } = JornadasServicio.Todas;


        public Category? Category { get; set; }

        // 🔗 Relaciones
        public Business Business { get; set; } = null!;
        public ICollection<UserService> UserServices { get; set; } = new List<UserService>();
        public ICollection<ServiceExtraCategory> AlsoCategories { get; set; } = new List<ServiceExtraCategory>();
    }
}
