using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    /// <summary>
    /// Qué festivos atiende cada empresa: la regla general (Businesses.ClosedOnHolidays) más los festivos puntuales
    /// que se apartan de ella (BusinessHolidayOverrides). Única fuente para la disponibilidad, la agenda y la web.
    /// </summary>
    public static class FestivosEmpresa
    {
        public record FestivoEmpresa(DateTime Fecha, string Nombre, bool Abre, bool Personalizado);

        /// <summary>El festivo de esa fecha si la empresa no lo atiende; null si no es festivo o si lo atiende.</summary>
        public static async Task<FestivosColombia.Festivo?> CerradoAsync(AgendaProDbContext context, Guid businessId, DateTime fecha)
        {
            var festivo = FestivosColombia.De(fecha);
            if (festivo == null) return null;
            var dia = fecha.Date;
            var excepcion = await context.BusinessHolidayOverrides.AsNoTracking()
                .Where(o => o.BusinessId == businessId && o.Date == dia).Select(o => (bool?)o.Open).FirstOrDefaultAsync();
            var abre = excepcion ?? !await context.Businesses.AsNoTracking()
                .Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstOrDefaultAsync();
            return abre ? null : festivo;
        }

        /// <summary>Festivos del periodo (inclusive) con lo que hace la empresa en cada uno.</summary>
        public static async Task<List<FestivoEmpresa>> DelPeriodoAsync(AgendaProDbContext context, Guid businessId, DateTime desde, DateTime hasta)
        {
            var festivos = FestivosColombia.Entre(desde.Date, hasta.Date);
            if (festivos.Count == 0) return new();
            var cierraTodos = await context.Businesses.AsNoTracking()
                .Where(b => b.BusinessId == businessId).Select(b => b.ClosedOnHolidays).FirstOrDefaultAsync();
            var d0 = desde.Date; var d1 = hasta.Date;
            var excepciones = await context.BusinessHolidayOverrides.AsNoTracking()
                .Where(o => o.BusinessId == businessId && o.Date >= d0 && o.Date <= d1)
                .ToDictionaryAsync(o => o.Date, o => o.Open);
            return festivos.Select(f =>
            {
                var personalizado = excepciones.TryGetValue(f.Fecha.Date, out var abre) && abre == cierraTodos;
                return new FestivoEmpresa(f.Fecha, f.Nombre, personalizado ? abre : !cierraTodos, personalizado);
            }).ToList();
        }
    }
}
