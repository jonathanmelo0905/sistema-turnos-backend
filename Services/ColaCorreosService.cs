using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface IColaCorreosService
    {
        Task<ColaCorreosDto> ResumenAsync(string? status);
        Task<int> ReintentarFallidosAsync();
    }

    // Vista del operador sobre la cola de correos (Fase 10 T1)
    public class ColaCorreosService : IColaCorreosService
    {
        private readonly AgendaProDbContext _context;
        private readonly SenalCorreos _senal;

        public ColaCorreosService(AgendaProDbContext context, SenalCorreos senal)
        {
            _context = context;
            _senal = senal;
        }

        public async Task<ColaCorreosDto> ResumenAsync(string? status)
        {
            var hace24 = DateTime.UtcNow.AddHours(-24);
            var q = _context.EmailOutbox.AsNoTracking();
            var conteo = await q.GroupBy(e => e.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
            var lista = q;
            if (status is EmailOutboxStatus.Pending or EmailOutboxStatus.Sent or EmailOutboxStatus.Failed)
                lista = lista.Where(e => e.Status == status);

            return new ColaCorreosDto
            {
                Pending = conteo.FirstOrDefault(c => c.Key == EmailOutboxStatus.Pending)?.N ?? 0,
                Failed = conteo.FirstOrDefault(c => c.Key == EmailOutboxStatus.Failed)?.N ?? 0,
                SentLast24h = await q.CountAsync(e => e.Status == EmailOutboxStatus.Sent && e.SentAt >= hace24),
                Recent = await lista.OrderByDescending(e => e.CreatedAt).Take(30)
                    .Select(e => new CorreoColaDto
                    {
                        Id = e.EmailOutboxId,
                        To = e.To,
                        Subject = e.Subject,
                        Status = e.Status,
                        Attempts = e.Attempts,
                        LastError = e.LastError,
                        CreatedAt = e.CreatedAt,
                        SentAt = e.SentAt,
                        NextAttemptAt = e.NextAttemptAt
                    }).ToListAsync()
            };
        }

        // Vuelve a poner en cola los fallidos (p. ej. tras arreglar la configuración del correo)
        public async Task<int> ReintentarFallidosAsync()
        {
            var ahora = DateTime.UtcNow;
            var n = await _context.EmailOutbox
                .Where(e => e.Status == EmailOutboxStatus.Failed && e.Html != null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, EmailOutboxStatus.Pending)
                    .SetProperty(e => e.Attempts, 0)
                    .SetProperty(e => e.NextAttemptAt, ahora));
            if (n > 0) _senal.Avisar();
            return n;
        }
    }
}
