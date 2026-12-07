using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.WhatsApp
{
    public class ColaWhatsAppDto
    {
        // Modo actual (sin el token): deshabilitado, simulado, a qué número…
        public string Mode { get; set; } = null!;
        public Dictionary<string, int> Counts { get; set; } = new();
        public List<AvisoWhatsAppDto> Recent { get; set; } = new();
    }

    public class AvisoWhatsAppDto
    {
        public Guid Id { get; set; }
        public Guid? BusinessId { get; set; }
        public Guid? AppointmentId { get; set; }
        public string Event { get; set; } = null!;
        public string Template { get; set; } = null!;
        public string? RealRecipient { get; set; }
        public string? EffectiveRecipient { get; set; }
        public string Status { get; set; } = null!;
        public string? SkipReason { get; set; }
        public string? WaMessageId { get; set; }
        public string? Error { get; set; }
        public int Attempts { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? SentAt { get; set; }
        public DateTime? NextAttemptAt { get; set; }
    }

    public interface IColaWhatsAppService
    {
        // Para el operador: modo, conteo por estado y los últimos 50 (sin los parámetros, que traen enlaces)
        Task<ColaWhatsAppDto> ResumenAsync(string? status);
    }

    public class ColaWhatsAppService : IColaWhatsAppService
    {
        private readonly AgendaProDbContext _context;
        private readonly OpcionesWhatsApp _o;

        public ColaWhatsAppService(AgendaProDbContext context, OpcionesWhatsApp o)
        {
            _context = context;
            _o = o;
        }

        public async Task<ColaWhatsAppDto> ResumenAsync(string? status)
        {
            // Operador de la plataforma: ve los avisos de todas las empresas
            var q = _context.WhatsAppOutbox.AsNoTracking().IgnoreQueryFilters();
            var conteo = await q.GroupBy(x => x.Status).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
            var lista = string.IsNullOrWhiteSpace(status) ? q : q.Where(x => x.Status == status);
            return new ColaWhatsAppDto
            {
                Mode = _o.Describir(),
                Counts = conteo.ToDictionary(c => c.Key, c => c.N),
                Recent = await lista.OrderByDescending(x => x.CreatedAt).Take(50).Select(x => new AvisoWhatsAppDto
                {
                    Id = x.WhatsAppOutboxId, BusinessId = x.BusinessId, AppointmentId = x.AppointmentId,
                    Event = x.Event, Template = x.Template, RealRecipient = x.RealRecipient, EffectiveRecipient = x.EffectiveRecipient,
                    Status = x.Status, SkipReason = x.SkipReason, WaMessageId = x.WaMessageId, Error = x.Error,
                    Attempts = x.Attempts, CreatedAt = x.CreatedAt, SentAt = x.SentAt, NextAttemptAt = x.NextAttemptAt
                }).ToListAsync()
            };
        }
    }
}
