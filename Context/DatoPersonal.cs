using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AgendaApp.Context
{
    // Finanzas 2 T14 (REGLAS-CONTABLES §10.5, decisión 13, H-19): el documento y la cuenta de pago de una persona del
    // equipo van cifrados en la base (AES-256-GCM) y salen de la API enmascarados (••••4521). Verlos completos exige
    // permiso y queda en la bitácora (AccountingController, "personal-data").
    //
    // La clave sale de Cifrado:Clave o, si no está, de Jwt:Key (derivada con HMAC, como los enlaces firmados).
    // Cambiar esa clave deja ilegibles los datos ya cifrados: antes hay que descifrarlos con la vieja.
    // Un valor sin el prefijo "enc:v1:" es texto plano de antes de T14 (se lee tal cual; DatosPersonalesCifrado lo cifra al arrancar).
    public static class DatoPersonal
    {
        public const string Prefijo = "enc:v1:";
        public const string Mascara = "••••";
        public const string Ilegible = "(no se pudo descifrar)";

        private static byte[]? _clave;

        public static void Configurar(IConfiguration config)
        {
            var origen = config["Cifrado:Clave"];
            if (string.IsNullOrWhiteSpace(origen)) origen = config["Jwt:Key"] ?? throw new InvalidOperationException("Falta Jwt:Key.");
            _clave = HMACSHA256.HashData(Encoding.UTF8.GetBytes(origen), Encoding.UTF8.GetBytes("datos-personales-v1"));
        }

        // Para las pruebas unitarias
        public static void ConfigurarClave(string origen) =>
            _clave = HMACSHA256.HashData(Encoding.UTF8.GetBytes(origen), Encoding.UTF8.GetBytes("datos-personales-v1"));

        private static byte[] Clave => _clave ?? throw new InvalidOperationException("DatoPersonal sin configurar (falta DatoPersonal.Configurar al arrancar).");

        public static bool EstaCifrado(string? s) => s != null && s.StartsWith(Prefijo, StringComparison.Ordinal);

        public static string? Cifrar(string? texto)
        {
            if (string.IsNullOrEmpty(texto) || EstaCifrado(texto)) return texto;
            var plano = Encoding.UTF8.GetBytes(texto);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cifrado = new byte[plano.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(Clave, 16)) aes.Encrypt(nonce, plano, cifrado, tag);
            return Prefijo + Convert.ToBase64String(nonce.Concat(cifrado).Concat(tag).ToArray());
        }

        public static string? Descifrar(string? guardado)
        {
            if (!EstaCifrado(guardado)) return guardado;
            try
            {
                var datos = Convert.FromBase64String(guardado![Prefijo.Length..]);
                var nonce = datos[..12];
                var tag = datos[^16..];
                var cifrado = datos[12..^16];
                var plano = new byte[cifrado.Length];
                using (var aes = new AesGcm(Clave, 16)) aes.Decrypt(nonce, cifrado, tag, plano);
                return Encoding.UTF8.GetString(plano);
            }
            catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException)
            {
                return Ilegible;
            }
        }

        // ••••4521: solo los 4 últimos caracteres que son letra o número (si hay menos de 6, solo la máscara)
        public static string? Enmascarar(string? valor)
        {
            if (string.IsNullOrWhiteSpace(valor)) return null;
            if (valor.StartsWith(Mascara, StringComparison.Ordinal)) return valor;
            var utiles = valor.Where(char.IsLetterOrDigit).ToArray();
            return utiles.Length < 6 ? Mascara : Mascara + new string(utiles[^4..]);
        }

        // Lo que llega del panel enmascarado (el formulario muestra ••••4521) significa "no cambió"
        public static bool EsEnmascarado(string? valor) => valor != null && valor.TrimStart().StartsWith(Mascara, StringComparison.Ordinal);

        public static readonly ValueConverter<string?, string?> Convertidor =
            new(v => Cifrar(v), v => Descifrar(v));

        // Bitácora de antes de T14 y copias de cierres: enmascara en un JSON toda propiedad documentNumber / paymentAccount
        public static readonly string[] Propiedades = { "documentNumber", "paymentAccount" };

        public static string? EnmascararJson(string? json)
        {
            if (string.IsNullOrEmpty(json) || !Propiedades.Any(p => json.Contains(p, StringComparison.OrdinalIgnoreCase))) return json;
            try
            {
                var nodo = JsonNode.Parse(json);
                if (nodo == null) return json;
                Recorrer(nodo);
                return nodo.ToJsonString(AgendaApp.Services.Auditoria.Auditoria.Json);
            }
            catch (System.Text.Json.JsonException) { return json; }
        }

        private static void Recorrer(JsonNode nodo)
        {
            if (nodo is JsonObject o)
            {
                foreach (var (k, v) in o.ToList())
                {
                    if (Propiedades.Any(p => string.Equals(p, k, StringComparison.OrdinalIgnoreCase)) && v is JsonValue jv && jv.TryGetValue<string>(out var s))
                        o[k] = Enmascarar(s);
                    else if (v != null) Recorrer(v);
                }
            }
            else if (nodo is JsonArray a)
                foreach (var v in a) if (v != null) Recorrer(v);
        }
    }
}
