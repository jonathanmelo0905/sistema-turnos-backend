using AgendaApp.Context;

namespace AgendaApp.Services.WhatsApp
{
    // Arma las filas de WhatsAppOutbox de un aviso (puro, con pruebas): la principal (Pending, o Skipped con su motivo)
    // y, si la principal sale y hay WHATSAPP_COPY_TO distinto del destinatario, una copia con la misma plantilla.
    public static class FilasWhatsApp
    {
        public static List<WhatsAppOutbox> Crear(OpcionesWhatsApp o, Guid? businessId, Guid? appointmentId, Guid? clientId,
            string evento, string plantilla, string clave, DestinoResuelto destino, MensajeWhatsApp? mensaje, string? motivo, DateTime ahoraUtc)
        {
            var sale = motivo == null && mensaje != null;
            var principal = new WhatsAppOutbox
            {
                WhatsAppOutboxId = Guid.NewGuid(),
                BusinessId = businessId,
                AppointmentId = appointmentId,
                ClientId = clientId,
                Event = Cortar(evento, 40),
                Template = Cortar(plantilla, 60),
                IdempotencyKey = Cortar(clave, 194), // deja lugar a ":copia"
                RealRecipient = destino.Real is { } r ? Cortar(r, 30) : null,
                EffectiveRecipient = sale ? destino.Efectivo : null,
                ParametersJson = sale ? mensaje!.AJson() : null,
                Status = sale ? WhatsAppOutboxStatus.Pending : WhatsAppOutboxStatus.Skipped,
                SkipReason = sale ? null : motivo ?? WhatsAppSkipReasons.SinEnlace,
                NextAttemptAt = sale ? ahoraUtc : null,
                CreatedAt = ahoraUtc
            };
            var filas = new List<WhatsAppOutbox> { principal };
            if (sale && DestinoWhatsApp.LlevaCopia(o, destino.Efectivo))
            {
                filas.Add(new WhatsAppOutbox
                {
                    WhatsAppOutboxId = Guid.NewGuid(),
                    BusinessId = businessId,
                    AppointmentId = appointmentId,
                    ClientId = clientId,
                    Event = principal.Event,
                    Template = principal.Template,
                    IdempotencyKey = principal.IdempotencyKey + ":copia",
                    RealRecipient = principal.RealRecipient,
                    EffectiveRecipient = o.CopiaA,
                    ParametersJson = principal.ParametersJson,
                    Status = WhatsAppOutboxStatus.Pending,
                    NextAttemptAt = ahoraUtc,
                    CreatedAt = ahoraUtc
                });
            }
            return filas;
        }

        private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max];
    }
}
