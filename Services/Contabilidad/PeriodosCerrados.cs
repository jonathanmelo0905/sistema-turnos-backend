using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Un cierre vigente congela todo lo que tenga fecha en su rango: turnos (estado, servicio, fecha),
    // cobros, gastos, anticipos y cuadres de caja. Se libera solo anulando el cierre.
    public interface IPeriodosCerrados
    {
        Task<PayClosure?> CierreEnAsync(Guid businessId, DateTime fecha);
        // null si el día está abierto; si no, el mensaje para responder 409
        Task<string?> BloqueoAsync(Guid businessId, DateTime fecha, string que = "Ese turno");
    }

    public class PeriodosCerrados : IPeriodosCerrados
    {
        private readonly AgendaProDbContext _context;

        public PeriodosCerrados(AgendaProDbContext context) => _context = context;

        public Task<PayClosure?> CierreEnAsync(Guid businessId, DateTime fecha)
        {
            var dia = fecha.Date;
            return _context.PayClosures.AsNoTracking()
                .Where(c => c.BusinessId == businessId && c.VoidedAt == null && c.From <= dia && c.To >= dia)
                .FirstOrDefaultAsync();
        }

        public async Task<string?> BloqueoAsync(Guid businessId, DateTime fecha, string que = "Ese turno")
        {
            var c = await CierreEnAsync(businessId, fecha);
            return c == null ? null
                : string.Format(CalculoPago.Co, "{0} es del {1:d 'de' MMMM}, que ya está en el cierre {2} ({3:d MMM} a {4:d MMM}). " +
                  "Un periodo cerrado no se modifica; si es de fuerza mayor, el dueño debe anular ese cierre.", que, fecha, c.Code, c.From, c.To);
        }
    }
}
