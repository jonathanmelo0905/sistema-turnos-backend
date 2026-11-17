using System.Security.Cryptography;
using System.Text;
using AgendaApp.Context;
using AgendaApp.Services.Auditoria;
using AgendaApp.Services.Contabilidad;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Regalos
{
    // Núcleo del saldo de las tarjetas de regalo (P5, REGLAS-CONTABLES §12.2): bloquear la fila, validar un uso y escribir
    // cada movimiento con su saldo resultante y la bitácora. Lo usan el cobro (medio "Saldo"), anular un cobro y
    // TarjetasRegaloService. Quien llama ya tiene el bloqueo de la empresa (IBloqueoContable) y guarda los cambios.
    public interface ISaldosRegalo
    {
        // FOR UPDATE sobre la tarjeta (después del bloqueo de la empresa). Con seguimiento: se modifica en la misma transacción.
        Task<GiftCard?> BloquearPorCodigoAsync(Guid businessId, string codigo);
        Task<GiftCard?> BloquearAsync(Guid businessId, Guid giftCardId);
        // null si la tarjeta se puede usar hoy en ese turno; si no, el mensaje para el usuario
        Task<string?> NoUsableAsync(GiftCard c, Appointment? turno, DateTime hoy);
        GiftCardMovement Mover(GiftCard c, string tipo, decimal monto, Guid? porUsuario, DateTime ocurrio, Action<GiftCardMovement>? llenar = null);
        // Anular el uso de un cobro "Saldo": devuelve el saldo (RedeemReversal) en la misma transacción. null si se pudo;
        // si no (la tarjeta ya se devolvió o se reconoció como ingreso), el mensaje para responder 409
        Task<string?> AnularUsoAsync(Guid businessId, AppointmentPayment pago, Guid porUsuario, string motivo);
    }

    public class SaldosRegalo : ISaldosRegalo
    {
        private readonly AgendaProDbContext _context;
        private readonly IAuditoria _audit;

        public SaldosRegalo(AgendaProDbContext context, IAuditoria audit)
        {
            _context = context;
            _audit = audit;
        }

        // ── Código: 12 caracteres sin ambiguos (sin I, O, 0, 1), en grupos de 4 (San Isidro, corregido)
        public const string Alfabeto = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        public static string NuevoCodigo()
        {
            var sb = new StringBuilder(14);
            for (var i = 0; i < 12; i++)
            {
                if (i > 0 && i % 4 == 0) sb.Append('-');
                sb.Append(Alfabeto[RandomNumberGenerator.GetInt32(Alfabeto.Length)]);
            }
            return sb.ToString();
        }

        // Acepta minúsculas, espacios y sin guiones (lo que escriba la persona o el lector)
        public static string Normalizar(string? codigo)
        {
            var limpio = new string((codigo ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
            return limpio.Length == 12 ? $"{limpio[..4]}-{limpio[4..8]}-{limpio[8..]}" : limpio;
        }

        // Estado según el saldo (después de vender, usar o anular un uso). El vencimiento lo pone el job o la decisión.
        public static string EstadoPorSaldo(GiftCard c) =>
            c.Balance <= 0 ? GiftCardStatuses.Used : c.Balance < c.FaceValue ? GiftCardStatuses.PartiallyUsed : GiftCardStatuses.Active;

        public static bool VencidaPorFecha(GiftCard c, DateTime hoy) => c.ExpiresOn is DateTime v && v.Date < hoy.Date;

        public async Task<GiftCard?> BloquearPorCodigoAsync(Guid businessId, string codigo)
        {
            var c = Normalizar(codigo);
            var filas = await _context.GiftCards.FromSqlInterpolated(
                    $"SELECT * FROM GiftCards WHERE Code = {c} AND BusinessId = {businessId} FOR UPDATE")
                .IgnoreQueryFilters().ToListAsync();
            return filas.FirstOrDefault();
        }

        public async Task<GiftCard?> BloquearAsync(Guid businessId, Guid giftCardId)
        {
            var filas = await _context.GiftCards.FromSqlInterpolated(
                    $"SELECT * FROM GiftCards WHERE GiftCardId = {giftCardId} AND BusinessId = {businessId} FOR UPDATE")
                .IgnoreQueryFilters().ToListAsync();
            return filas.FirstOrDefault();
        }

        public async Task<string?> NoUsableAsync(GiftCard c, Appointment? turno, DateTime hoy)
        {
            switch (c.Status)
            {
                case GiftCardStatuses.Available:
                    return c.Origin == GiftCardOrigins.Promotional
                        ? "Esa tarjeta promocional aún no se ha entregado." : "Esa tarjeta aún no se ha vendido: véndela primero.";
                case GiftCardStatuses.Used: return "Esa tarjeta ya se usó por completo: no tiene saldo.";
                case GiftCardStatuses.Expired:
                case GiftCardStatuses.Breakage: return $"Esa tarjeta venció el {c.ExpiresOn:dd/MM/yyyy}.";
                case GiftCardStatuses.Cancelled:
                case GiftCardStatuses.Voided: return "Esa tarjeta está anulada.";
                case GiftCardStatuses.Refunded: return "El saldo de esa tarjeta ya se devolvió.";
            }
            if (VencidaPorFecha(c, hoy)) return $"Esa tarjeta venció el {c.ExpiresOn:dd/MM/yyyy}.";
            if (c.Balance <= 0) return "Esa tarjeta no tiene saldo.";
            if (turno != null)
            {
                if (c.HolderClientId is Guid titular && titular != turno.ClientId)
                {
                    var nombre = await _context.Clients.Where(x => x.ClientId == titular).Select(x => x.Name).FirstOrDefaultAsync();
                    return $"Esa tarjeta es nominativa: solo la puede usar {nombre ?? "su titular"}.";
                }
                if (c.Kind == GiftCardKinds.Service && c.ServiceId != turno.serviceId)
                    return $"Esa tarjeta es para el servicio «{c.ServiceName}»: no sirve para este turno.";
            }
            return null;
        }

        public GiftCardMovement Mover(GiftCard c, string tipo, decimal monto, Guid? porUsuario, DateTime ocurrio, Action<GiftCardMovement>? llenar = null)
        {
            c.Balance = Dinero.Redondear(c.Balance + monto);
            if (c.Balance < 0) throw new InvalidOperationException("El saldo de una tarjeta no puede quedar negativo.");
            var m = new GiftCardMovement
            {
                MovementId = Guid.NewGuid(), BusinessId = c.BusinessId, GiftCardId = c.GiftCardId, Kind = tipo,
                Amount = Dinero.Redondear(monto), BalanceAfter = c.Balance, OccurredOn = ocurrio.Date, CreatedAt = DateTime.UtcNow, ByUserId = porUsuario
            };
            llenar?.Invoke(m);
            _context.GiftCardMovements.Add(m);
            return m;
        }

        public static object Foto(GiftCard c) => new
        {
            c.Code, c.Kind, c.Origin, c.Status, c.FaceValue, c.Balance, c.ServiceId, c.HolderClientId, c.BuyerClientId,
            SoldOn = c.SoldOn?.ToString("yyyy-MM-dd"), ExpiresOn = c.ExpiresOn?.ToString("yyyy-MM-dd")
        };

        public async Task<string?> AnularUsoAsync(Guid businessId, AppointmentPayment pago, Guid porUsuario, string motivo)
        {
            if (pago.GiftCardId is not Guid id) return null;
            var c = await BloquearAsync(businessId, id) ?? throw new InvalidOperationException("La tarjeta del cobro no existe.");
            if (c.Status is GiftCardStatuses.Refunded or GiftCardStatuses.Breakage or GiftCardStatuses.Voided)
                return $"La tarjeta {c.Code} ya se cerró ({(c.Status == GiftCardStatuses.Refunded ? "su saldo se devolvió" : c.Status == GiftCardStatuses.Breakage ? "su saldo vencido se reconoció como ingreso" : "su venta se anuló")}): ese uso ya no se anula. Corrígelo con un ajuste.";
            var uso = await _context.GiftCardMovements.Where(m => m.PaymentId == pago.PaymentId && m.Kind == GiftMovementKinds.Redeem)
                .Select(m => (Guid?)m.MovementId).FirstOrDefaultAsync();
            var antes = Foto(c);
            Mover(c, GiftMovementKinds.RedeemReversal, pago.Amount, porUsuario, FechaColombia.Hoy, m =>
            {
                m.PaymentId = pago.PaymentId; m.AppointmentId = pago.AppointmentId; m.ReversesMovementId = uso;
                m.Reason = motivo.Length <= 300 ? motivo : motivo[..300];
            });
            // Un uso anulado devuelve el saldo; si la tarjeta ya pasó su fecha, queda vencida (va a la cola de decisión)
            c.Status = EstadoPorSaldo(c);
            if (VencidaPorFecha(c, FechaColombia.Hoy) && c.Balance > 0)
            {
                c.Status = GiftCardStatuses.Expired;
                Mover(c, GiftMovementKinds.Expire, 0, porUsuario, FechaColombia.Hoy, m => m.Reason = "Venció antes de anular el uso");
            }
            _audit.Registrar(businessId, porUsuario, AuditEntities.GiftCard, c.GiftCardId, AuditActions.RedeemReversal, pago.Amount, antes, Foto(c), motivo);
            return null;
        }
    }
}
