using AgendaApp.Context;

namespace AgendaApp.Services.WhatsApp
{
    // A quién va un aviso y, si no sale, por qué (puro, con pruebas).
    // Motivo null = se encola. Real = el número de la persona (E.164 si se pudo; si no, lo que tenía);
    // Efectivo = al que se manda (el mismo real: en pruebas solo si está en WHATSAPP_ALLOWED_RECIPIENTS).
    public sealed record DestinoResuelto(string? Motivo, string? Real, string? Efectivo);

    public static class DestinoWhatsApp
    {
        // Cliente: deshabilitado, sin consentimiento, sin teléfono, teléfono inválido, fuera de la lista de pruebas
        public static DestinoResuelto Resolver(OpcionesWhatsApp o, string? telefono, bool optIn, DateTime? optInAt, DateTime? optOutAt)
        {
            if (o.Enabled && !TieneConsentimiento(optIn, optInAt, optOutAt))
                return new(WhatsAppSkipReasons.SinConsentimiento, Crudo(telefono), null);
            return ResolverEquipo(o, telefono);
        }

        // Equipo (sin consentimiento del cliente): deshabilitado, sin teléfono, inválido, fuera de la lista de pruebas
        public static DestinoResuelto ResolverEquipo(OpcionesWhatsApp o, string? telefono)
        {
            var crudo = Crudo(telefono);
            if (!o.Enabled) return new(WhatsAppSkipReasons.Deshabilitado, crudo, null);
            if (crudo == null) return new(WhatsAppSkipReasons.SinTelefono, null, null);
            var real = TelefonoWhatsApp.E164(crudo);
            if (real == null) return new(WhatsAppSkipReasons.TelefonoInvalido, crudo, null);
            if (!o.Permitido(real)) return new(WhatsAppSkipReasons.FueraDeListaPruebas, real, null);
            return new(null, real, real);
        }

        // ¿Va copia? Solo con WHATSAPP_COPY_TO y si el destinatario no es ya ese número
        public static bool LlevaCopia(OpcionesWhatsApp o, string? efectivo) =>
            o.CopiaA != null && efectivo != null && efectivo != o.CopiaA;

        // Una baja posterior al último consentimiento lo anula
        public static bool TieneConsentimiento(bool optIn, DateTime? optInAt, DateTime? optOutAt) =>
            optIn && !(optOutAt != null && (optInAt == null || optOutAt >= optInAt));

        private static string? Crudo(string? telefono)
        {
            if (string.IsNullOrWhiteSpace(telefono)) return null;
            var t = telefono.Trim();
            return t.Length <= 30 ? t : t[..30];
        }
    }
}
