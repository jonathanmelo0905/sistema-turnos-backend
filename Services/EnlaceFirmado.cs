using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace AgendaApp.Services
{
    public interface IEnlaceFirmado
    {
        // Token para un enlace de un solo propósito (p. ej. "confirmar") sobre un turno, válido hasta "venceUtc"
        string Crear(Guid id, string proposito, DateTime venceUtc);

        // El id y el vencimiento si la firma es válida, coincide el propósito y no venció; si no, null
        (Guid Id, DateTime VenceUtc)? Validar(string? token, string proposito);
    }

    // HMAC-SHA256 con una clave derivada de Jwt:Key (no depende de claves guardadas en disco, así
    // los enlaces de los correos siguen sirviendo tras un redespliegue). Formato: datos.firma en base64url,
    // datos = 16 bytes del id + 8 del vencimiento (segundos Unix).
    public class EnlaceFirmado : IEnlaceFirmado
    {
        private readonly byte[] _clave;

        public EnlaceFirmado(IConfiguration config)
        {
            var jwt = config["Jwt:Key"] ?? throw new InvalidOperationException("Falta Jwt:Key.");
            _clave = HMACSHA256.HashData(Encoding.UTF8.GetBytes(jwt), Encoding.UTF8.GetBytes("enlaces-firmados-v1"));
        }

        public string Crear(Guid id, string proposito, DateTime venceUtc)
        {
            var datos = new byte[24];
            id.TryWriteBytes(datos.AsSpan(0, 16));
            BitConverter.TryWriteBytes(datos.AsSpan(16, 8), new DateTimeOffset(DateTime.SpecifyKind(venceUtc, DateTimeKind.Utc)).ToUnixTimeSeconds());
            return $"{WebEncoders.Base64UrlEncode(datos)}.{WebEncoders.Base64UrlEncode(Firmar(proposito, datos))}";
        }

        public (Guid Id, DateTime VenceUtc)? Validar(string? token, string proposito)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > 200) return null;
            var partes = token.Split('.');
            if (partes.Length != 2) return null;
            try
            {
                var datos = WebEncoders.Base64UrlDecode(partes[0]);
                var firma = WebEncoders.Base64UrlDecode(partes[1]);
                if (datos.Length != 24 || !CryptographicOperations.FixedTimeEquals(firma, Firmar(proposito, datos))) return null;
                var vence = DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToInt64(datos, 16));
                if (vence < DateTimeOffset.UtcNow) return null;
                return (new Guid(datos.AsSpan(0, 16)), vence.UtcDateTime);
            }
            catch (FormatException) { return null; }
        }

        private byte[] Firmar(string proposito, byte[] datos) =>
            HMACSHA256.HashData(_clave, Encoding.UTF8.GetBytes(proposito + ":").Concat(datos).ToArray());
    }
}
