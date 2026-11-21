using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services.Auditoria;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Contabilidad
{
    // Caja fuerte T1 (docs/historico/CAJA-FUERTE.md): a quién se entrega efectivo y la lista de personas de confianza.
    // Regla: una entrega a una persona dice a quién (alguien del equipo —dueño o encargado—, una persona de confianza o una
    // persona nueva con nombre, teléfono y cédula) y por qué. La cédula va cifrada (DatoPersonal) y nunca entra a la bitácora.
    public interface IDestinatarios
    {
        Task<List<PersonaConfianzaDto>> ListarAsync(Guid businessId, bool inactivas);
        Task<ServiceResult<PersonaConfianzaDto>> GuardarAsync(Guid businessId, Guid? id, Guid byUserId, PersonaConfianzaGuardarDto dto);
        // Ver la cédula completa (queda en la bitácora como consulta de datos personales)
        Task<ServiceResult<string>> RevelarAsync(Guid businessId, Guid id, Guid byUserId);
        // Resuelve el destinatario de una entrega. Si es una persona nueva con SaveAsTrusted, la agrega al contexto (se guarda
        // con el movimiento, en la misma transacción). Lo llama quien ya tiene el bloqueo de la empresa.
        Task<(Destinatario? Datos, string? Error)> ResolverAsync(Guid businessId, DestinatarioDto? d, Guid byUserId);
    }

    public record Destinatario(string Name, Guid? UserId, Guid? RecipientId, string? Phone, string? Document);

    public static class TiposDestinatario
    {
        public const string Equipo = "Equipo";
        public const string Confianza = "Confianza";
        public const string Otra = "Otra";
        public static string? De(Guid? userId, Guid? recipientId, string? document) =>
            userId != null ? Equipo : recipientId != null ? Confianza : document != null ? Otra : null;
    }

    public class Destinatarios : IDestinatarios
    {
        // La nota de una entrega a una persona: por qué y quién la autorizó
        public const int MinNotaEntrega = 10;
        public const string PideNota = "Escribe por qué se entrega y quién lo autorizó (al menos 10 caracteres), por ejemplo: «La dueña autorizó por teléfono entregarle al hijo».";

        private readonly AgendaProDbContext _context;
        private readonly IAuditoria _audit;

        public Destinatarios(AgendaProDbContext context, IAuditoria audit)
        {
            _context = context;
            _audit = audit;
        }

        public static bool NotaDeEntrega(string? nota) => (nota?.Trim().Length ?? 0) >= MinNotaEntrega;

        private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        // Cédula: solo letras y dígitos (se quitan puntos, guiones y espacios), de 5 a 15
        public static string? Documento(string? texto)
        {
            var d = new string((texto ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            return d.Length is >= 5 and <= 15 ? d : null;
        }

        // Valida nombre, teléfono y cédula de una persona fuera del equipo. Devuelve los datos limpios o el error.
        private static (string Nombre, string Telefono, string Documento)? Persona(string? nombre, string? telefono, string? documento, out string? error)
        {
            error = null;
            var n = Limpio(nombre);
            if (n == null || n.Length < 3) { error = "Escribe el nombre completo de quien recibe."; return null; }
            var t = Telefonos.Normalizar(telefono);
            if (!Telefonos.Valido(t)) { error = "Escribe el teléfono de quien recibe (de 7 a 15 dígitos)."; return null; }
            var c = Documento(documento);
            if (c == null) { error = "Escribe la cédula de quien recibe (de 5 a 15 caracteres)."; return null; }
            return (n, t!, c);
        }

        private static PersonaConfianzaDto Dto(TrustedRecipient r) => new()
        {
            RecipientId = r.RecipientId, Name = r.Name, Relation = r.Relation, Phone = r.Phone,
            Document = DatoPersonal.Enmascarar(r.DocumentNumber), Active = r.Active
        };

        // Bitácora sin datos personales (T14): ni teléfono ni cédula
        private static object Foto(TrustedRecipient r) => new { r.Name, r.Relation, r.Active };

        public async Task<List<PersonaConfianzaDto>> ListarAsync(Guid businessId, bool inactivas) =>
            (await _context.TrustedRecipients.AsNoTracking()
                .Where(r => r.BusinessId == businessId && (inactivas || r.Active)).OrderBy(r => r.Name).ToListAsync())
            .Select(Dto).ToList();

        public async Task<ServiceResult<PersonaConfianzaDto>> GuardarAsync(Guid businessId, Guid? id, Guid byUserId, PersonaConfianzaGuardarDto dto)
        {
            TrustedRecipient? r = null;
            if (id != null)
            {
                r = await _context.TrustedRecipients.FirstOrDefaultAsync(x => x.RecipientId == id && x.BusinessId == businessId);
                if (r == null) return ServiceResult<PersonaConfianzaDto>.NotFound("Persona no encontrada.");
            }
            // Enmascarada = la cédula no cambia
            var documento = DatoPersonal.EsEnmascarado(dto.Document) && r != null ? r.DocumentNumber : dto.Document;
            if (Persona(dto.Name, dto.Phone, documento, out var error) is not { } p) return ServiceResult<PersonaConfianzaDto>.BadRequest(error!);
            var todas = await _context.TrustedRecipients.Where(x => x.BusinessId == businessId && x.RecipientId != id).ToListAsync();
            if (todas.Any(x => x.DocumentNumber == p.Documento))
                return ServiceResult<PersonaConfianzaDto>.Conflict("Ya hay una persona de confianza con esa cédula.");

            var antes = r == null ? null : Foto(r);
            if (r == null)
            {
                r = new TrustedRecipient { RecipientId = Guid.NewGuid(), BusinessId = businessId, CreatedAt = DateTime.UtcNow, CreatedByUserId = byUserId };
                _context.TrustedRecipients.Add(r);
            }
            else { r.UpdatedAt = DateTime.UtcNow; r.UpdatedByUserId = byUserId; }
            r.Name = p.Nombre;
            r.Relation = Limpio(dto.Relation);
            r.Phone = p.Telefono;
            r.DocumentNumber = p.Documento;
            r.Active = dto.Active;
            _audit.Registrar(businessId, byUserId, AuditEntities.TrustedRecipient, r.RecipientId, id == null ? AuditActions.Create : AuditActions.Update,
                null, antes, Foto(r));
            await _context.SaveChangesAsync();
            return ServiceResult<PersonaConfianzaDto>.Ok(Dto(r));
        }

        public async Task<ServiceResult<string>> RevelarAsync(Guid businessId, Guid id, Guid byUserId)
        {
            var r = await _context.TrustedRecipients.AsNoTracking().FirstOrDefaultAsync(x => x.RecipientId == id && x.BusinessId == businessId);
            if (r == null) return ServiceResult<string>.NotFound("Persona no encontrada.");
            _audit.Registrar(businessId, byUserId, AuditEntities.PersonalData, r.RecipientId, AuditActions.View, null, null,
                new { Source = "TrustedRecipient", Document = true });
            await _context.SaveChangesAsync();
            return ServiceResult<string>.Ok(r.DocumentNumber);
        }

        public async Task<(Destinatario? Datos, string? Error)> ResolverAsync(Guid businessId, DestinatarioDto? d, Guid byUserId)
        {
            if (d == null || (d.UserId == null && d.RecipientId == null && Limpio(d.Name) == null))
                return (null, "Elige a quién se entrega el efectivo: alguien del equipo, una persona de confianza u otra persona.");

            if (d.UserId is Guid u)
            {
                var usuario = await _context.Users.AsNoTracking()
                    .Where(x => x.UserId == u && x.BusinessId == businessId && x.Active && (x.Role == Roles.Owner || x.Role == Roles.Encargado))
                    .Select(x => new { x.Name, x.Phone }).FirstOrDefaultAsync();
                return usuario == null
                    ? (null, "Del equipo solo se le entrega a un dueño o a un encargado activo.")
                    : (new Destinatario(usuario.Name, u, null, Telefonos.Normalizar(usuario.Phone), null), null);
            }

            if (d.RecipientId is Guid rid)
            {
                var r = await _context.TrustedRecipients.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.RecipientId == rid && x.BusinessId == businessId && x.Active);
                return r == null
                    ? (null, "Esa persona de confianza no existe o está desactivada.")
                    : (new Destinatario(r.Name, null, r.RecipientId, r.Phone, r.DocumentNumber), null);
            }

            if (Persona(d.Name, d.Phone, d.Document, out var error) is not { } p) return (null, error);
            // Con la misma cédula de una persona de confianza, es esa persona (no se duplica)
            var existente = (await _context.TrustedRecipients.Where(x => x.BusinessId == businessId).ToListAsync())
                .FirstOrDefault(x => x.DocumentNumber == p.Documento);
            if (existente != null && existente.Active)
                return (new Destinatario(existente.Name, null, existente.RecipientId, p.Telefono, p.Documento), null);
            if (!d.SaveAsTrusted) return (new Destinatario(p.Nombre, null, null, p.Telefono, p.Documento), null);

            var nueva = new TrustedRecipient
            {
                RecipientId = Guid.NewGuid(), BusinessId = businessId, Name = p.Nombre, Relation = Limpio(d.Relation), Phone = p.Telefono,
                DocumentNumber = p.Documento, Active = true, CreatedAt = DateTime.UtcNow, CreatedByUserId = byUserId
            };
            _context.TrustedRecipients.Add(nueva);
            _audit.Registrar(businessId, byUserId, AuditEntities.TrustedRecipient, nueva.RecipientId, AuditActions.Create, null, null, Foto(nueva));
            return (new Destinatario(nueva.Name, null, nueva.RecipientId, nueva.Phone, nueva.DocumentNumber), null);
        }
    }
}
