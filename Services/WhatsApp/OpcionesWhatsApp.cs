namespace AgendaApp.Services.WhatsApp
{
    // Configuración de WhatsApp (Cloud API de Meta), solo por variables de entorno (o user-secrets en local):
    //   WHATSAPP_ENABLED              true/false (por defecto false: no sale nada)
    //   WHATSAPP_PHONE_NUMBER_ID      id del número emisor en Meta
    //   WHATSAPP_ACCESS_TOKEN         token de acceso (secreto: nunca va al código, a git ni a los logs)
    //   WHATSAPP_API_VERSION          por defecto v25.0
    //   WHATSAPP_DRY_RUN              true = solo registrar (estado DryRun), nunca llamar a Meta; tiene prioridad sobre el envío
    //   WHATSAPP_ALLOWED_RECIPIENTS   lista separada por comas. Con números = PRUEBAS: nada sale a un número fuera de la lista.
    //                                 Vacía = producción (sale a quien corresponda, si la empresa tiene el complemento)
    //   WHATSAPP_COPY_TO              copia de cada mensaje que sale (en pruebas, el número del dueño de la plataforma)
    //   WHATSAPP_CLIENTS_ENABLED      true = también avisa a los clientes (por defecto false: hoy solo al equipo)
    public sealed class OpcionesWhatsApp
    {
        public bool Enabled { get; init; }
        public bool DryRun { get; init; }
        public string? PhoneNumberId { get; init; }
        public string? AccessToken { get; init; }
        public string ApiVersion { get; init; } = "v25.0";
        public IReadOnlySet<string> Permitidos { get; init; } = new HashSet<string>();
        public string? CopiaA { get; init; }
        public bool ClientesEnabled { get; init; }

        public bool Configurado => !string.IsNullOrWhiteSpace(PhoneNumberId) && !string.IsNullOrWhiteSpace(AccessToken);

        // Con lista de números permitidos estamos en pruebas
        public bool EnPruebas => Permitidos.Count > 0;

        // En pruebas solo los de la lista (y la copia); en producción, cualquiera
        public bool Permitido(string? e164) =>
            e164 != null && (!EnPruebas || Permitidos.Contains(e164) || e164 == CopiaA);

        public static OpcionesWhatsApp Desde(IConfiguration c) => new()
        {
            Enabled = Si(c["WHATSAPP_ENABLED"]),
            DryRun = Si(c["WHATSAPP_DRY_RUN"]),
            PhoneNumberId = Valor(c["WHATSAPP_PHONE_NUMBER_ID"]),
            AccessToken = Valor(c["WHATSAPP_ACCESS_TOKEN"]),
            ApiVersion = Valor(c["WHATSAPP_API_VERSION"]) ?? "v25.0",
            Permitidos = Lista(c["WHATSAPP_ALLOWED_RECIPIENTS"]),
            CopiaA = Numero(c["WHATSAPP_COPY_TO"]),
            ClientesEnabled = Si(c["WHATSAPP_CLIENTS_ENABLED"])
        };

        // Lista de números separados por coma o punto y coma; los que no son válidos se ignoran
        public static IReadOnlySet<string> Lista(string? valor) =>
            (valor ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Numero).Where(n => n != null).Select(n => n!).ToHashSet();

        // Celular colombiano o cualquier número internacional de 8 a 15 dígitos con +
        public static string? Numero(string? numero)
        {
            if (string.IsNullOrWhiteSpace(numero)) return null;
            var co = TelefonoWhatsApp.E164(numero);
            if (co != null) return co;
            var t = numero.Trim();
            var d = new string(t.Where(char.IsAsciiDigit).ToArray());
            return t.StartsWith('+') && d.Length is >= 8 and <= 15 ? "+" + d : null;
        }

        // Para el log de arranque: nunca incluye el token (solo si está o no)
        public string Describir()
        {
            if (!Enabled) return "deshabilitado (WHATSAPP_ENABLED=false)";
            var modo = DryRun ? "simulado (WHATSAPP_DRY_RUN: no se envía nada)" : "envío real";
            var destino = EnPruebas
                ? $"PRUEBAS: solo a {Permitidos.Count} número(s) permitido(s) ({string.Join(", ", Permitidos.Select(TelefonoWhatsApp.Enmascarar))})"
                : "PRODUCCIÓN: a quien corresponda (empresas con el complemento)";
            var copia = CopiaA == null ? "sin copia" : $"copia a {TelefonoWhatsApp.Enmascarar(CopiaA)}";
            var clientes = ClientesEnabled ? "equipo y clientes" : "solo equipo (clientes apagado)";
            var config = Configurado ? $"API {ApiVersion}, número y token configurados" : "FALTA el id del número o el token";
            return $"{modo}; {destino}; {copia}; {clientes}; {config}";
        }

        private static bool Si(string? v) =>
            v != null && (v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) || v.Trim() == "1"
                || v.Trim().Equals("si", StringComparison.OrdinalIgnoreCase) || v.Trim().Equals("sí", StringComparison.OrdinalIgnoreCase));

        private static string? Valor(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }
}
