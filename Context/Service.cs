using System.ComponentModel.DataAnnotations;

namespace AgendaApp.Context
{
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

        public Category? Category { get; set; }

        // 🔗 Relaciones
        public Business Business { get; set; } = null!;
        public ICollection<UserService> UserServices { get; set; } = new List<UserService>();
    }
}
