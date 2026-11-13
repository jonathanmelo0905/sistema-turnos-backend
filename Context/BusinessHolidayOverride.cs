using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // Un festivo puntual que la empresa atiende distinto a su regla general (Businesses.ClosedOnHolidays).
    // Solo se guardan las diferencias: Open = true abre ese festivo aunque cierre todos; false lo cierra aunque los abra.
    public class BusinessHolidayOverride
    {
        [Key]
        public Guid OverrideId { get; set; }

        public Guid BusinessId { get; set; }

        [Column(TypeName = "date")]
        public DateTime Date { get; set; }

        public bool Open { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(BusinessId))]
        public Business Business { get; set; } = null!;
    }
}
