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

        public Category? Category { get; set; }

        // 🔗 Relaciones
        public Business Business { get; set; } = null!;
        public ICollection<UserService> UserServices { get; set; } = new List<UserService>();
        public ICollection<ServiceExtraCategory> AlsoCategories { get; set; } = new List<ServiceExtraCategory>();
    }
}
