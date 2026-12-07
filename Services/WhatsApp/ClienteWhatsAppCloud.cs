using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgendaApp.Services.WhatsApp
{
    // Ok con el wamid; si no, si vale la pena reintentar (solo 5xx, 429, tiempo agotado o red) y el error legible
    public sealed record ResultadoEnvioWhatsApp(bool Ok, string? WaMessageId, bool Reintentable, string? Error);

    public interface IClienteWhatsApp
    {
        // destino en E.164 (+57…). Nunca lanza salvo cancelación del proceso.
        Task<ResultadoEnvioWhatsApp> EnviarPlantillaAsync(string destino, MensajeWhatsApp mensaje, CancellationToken ct = default);
    }

    // Error de Meta: { "error": { "message", "type", "code", "error_subcode", "error_data": { "details" }, "fbtrace_id" } }
    public sealed record ErrorMeta(int? Code, int? Subcode, string? Message, string? Details, string? FbTraceId)
    {
        public static ErrorMeta? Leer(string? cuerpo)
        {
            if (string.IsNullOrWhiteSpace(cuerpo)) return null;
            try
            {
                using var doc = JsonDocument.Parse(cuerpo);
                if (!doc.RootElement.TryGetProperty("error", out var e) || e.ValueKind != JsonValueKind.Object) return null;
                static int? Num(JsonElement x, string p) => x.TryGetProperty(p, out var v) && v.TryGetInt32(out var n) ? n : null;
                static string? Txt(JsonElement x, string p) => x.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var detalles = e.TryGetProperty("error_data", out var d) && d.ValueKind == JsonValueKind.Object ? Txt(d, "details") : null;
                return new ErrorMeta(Num(e, "code"), Num(e, "error_subcode"), Txt(e, "message"), detalles, Txt(e, "fbtrace_id"));
            }
            catch (JsonException) { return null; }
        }

        public string Describir(int http) =>
            $"HTTP {http} · code {Code?.ToString() ?? "?"}{(Subcode != null ? $"/{Subcode}" : "")} · {Message ?? "sin mensaje"}"
            + (string.IsNullOrWhiteSpace(Details) ? "" : $" · {Details}")
            + $" · fbtrace_id {FbTraceId ?? "?"}";
    }

    // POST https://graph.facebook.com/{WHATSAPP_API_VERSION}/{WHATSAPP_PHONE_NUMBER_ID}/messages con "type":"template".
    // El token solo va en la cabecera Authorization de cada petición: nunca en la URL ni en un log.
    public class ClienteWhatsAppCloud : IClienteWhatsApp
    {
        public static readonly TimeSpan Limite = TimeSpan.FromSeconds(15);

        private readonly HttpClient _http;
        private readonly OpcionesWhatsApp _o;
        private readonly ILogger<ClienteWhatsAppCloud> _log;

        public ClienteWhatsAppCloud(HttpClient http, OpcionesWhatsApp o, ILogger<ClienteWhatsAppCloud> log)
        {
            _http = http;
            _o = o;
            _log = log;
        }

        public async Task<ResultadoEnvioWhatsApp> EnviarPlantillaAsync(string destino, MensajeWhatsApp mensaje, CancellationToken ct = default)
        {
            if (!_o.Configurado) return new(false, null, false, "Falta WHATSAPP_PHONE_NUMBER_ID o WHATSAPP_ACCESS_TOKEN.");
            var url = $"https://graph.facebook.com/{Uri.EscapeDataString(_o.ApiVersion)}/{Uri.EscapeDataString(_o.PhoneNumberId!)}/messages";
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(Cuerpo(destino, mensaje)) };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.AccessToken);

            using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limite.CancelAfter(Limite);
            try
            {
                using var resp = await _http.SendAsync(req, limite.Token);
                var texto = await resp.Content.ReadAsStringAsync(limite.Token);
                var http = (int)resp.StatusCode;
                if (resp.IsSuccessStatusCode)
                {
                    var id = LeerWamid(texto);
                    _log.LogInformation("WhatsApp {Plantilla} enviado a {Destino} (wamid {Wamid}).",
                        mensaje.Plantilla, TelefonoWhatsApp.Enmascarar(destino), id);
                    return new(true, id, false, null);
                }

                var error = ErrorMeta.Leer(texto);
                var reintentable = http >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests;
                _log.LogWarning("WhatsApp {Plantilla} a {Destino} rechazado por Meta: HTTP {Http}, code {Code}, subcode {Subcode}, fbtrace_id {FbTrace}: {Mensaje} {Detalle}{Reintento}",
                    mensaje.Plantilla, TelefonoWhatsApp.Enmascarar(destino), http, error?.Code, error?.Subcode, error?.FbTraceId,
                    error?.Message, error?.Details, reintentable ? " (se reintenta)" : "");
                var descripcion = error?.Describir(http) ?? $"HTTP {http} · {Cortar(texto, 300)}";
                return new(false, null, reintentable, descripcion);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _log.LogWarning("WhatsApp {Plantilla} a {Destino}: Meta no respondió en {Seg} s (se reintenta).",
                    mensaje.Plantilla, TelefonoWhatsApp.Enmascarar(destino), Limite.TotalSeconds);
                return new(false, null, true, $"Tiempo agotado ({Limite.TotalSeconds} s).");
            }
            catch (HttpRequestException ex)
            {
                _log.LogWarning("WhatsApp {Plantilla} a {Destino}: error de red ({Error}) (se reintenta).",
                    mensaje.Plantilla, TelefonoWhatsApp.Enmascarar(destino), ex.Message);
                return new(false, null, true, "Error de red: " + Cortar(ex.Message, 300));
            }
        }

        // Cuerpo de la petición (público para las pruebas). "to" sin el +: solo dígitos.
        public static object Cuerpo(string destino, MensajeWhatsApp m)
        {
            var componentes = new List<object>
            {
                new { type = "body", parameters = m.Cuerpo.Select(t => new { type = "text", text = t }).ToArray() }
            };
            for (var i = 0; i < m.Botones.Count; i++)
                componentes.Add(new
                {
                    type = "button",
                    sub_type = "url",
                    index = i.ToString(),
                    parameters = new[] { new { type = "text", text = m.Botones[i] } }
                });
            return new
            {
                messaging_product = "whatsapp",
                recipient_type = "individual",
                to = new string(destino.Where(char.IsAsciiDigit).ToArray()),
                type = "template",
                template = new
                {
                    name = m.Plantilla,
                    language = new { code = PlantillasWhatsApp.Idioma },
                    components = componentes
                }
            };
        }

        private static string? LeerWamid(string texto)
        {
            try
            {
                using var doc = JsonDocument.Parse(texto);
                return doc.RootElement.TryGetProperty("messages", out var m) && m.ValueKind == JsonValueKind.Array && m.GetArrayLength() > 0
                    && m[0].TryGetProperty("id", out var id) ? id.GetString() : null;
            }
            catch (JsonException) { return null; }
        }

        private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max];
    }
}
