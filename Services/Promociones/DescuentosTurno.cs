using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Promociones
{
    // Escribe en el turno el resultado del motor: precio de lista, neto, % de Horas Valle y una línea por
    // descuento (REGLAS-CONTABLES §5.3). Corre dentro de la transacción de quien llama; no guarda.
    public static class DescuentosTurno
    {
        // Turno nuevo: congela el precio y agrega sus líneas.
        public static void AplicarNuevo(AgendaProDbContext ctx, Appointment a, MotorDescuentos.Resultado r, Guid? byUserId)
        {
            Congelar(a, r);
            Agregar(ctx, a, r, r.Lineas, byUserId);
        }

        // Turno existente que se vuelve a cotizar (reprogramar, cambiar servicio): anula las líneas vigentes de
        // los orígenes que se recalculan y agrega las nuevas. Las de otros orígenes quedan como están.
        public static async Task RecalcularAsync(AgendaProDbContext ctx, Appointment a, MotorDescuentos.Resultado r,
            Guid? byUserId, string motivo, params string[] origenes)
        {
            var ahora = DateTime.UtcNow;
            var viejas = await ctx.AppointmentDiscounts
                .Where(d => d.AppointmentId == a.AppointmentId && d.VoidedAt == null && origenes.Contains(d.Origin))
                .ToListAsync();
            foreach (var v in viejas)
            {
                v.VoidedAt = ahora;
                v.VoidedByUserId = byUserId is { } u && u != Guid.Empty ? u : null;
                v.VoidReason = motivo;
            }
            Congelar(a, r);
            Agregar(ctx, a, r, r.Lineas.Where(l => origenes.Contains(l.Origen)), byUserId);
        }

        private static void Congelar(Appointment a, MotorDescuentos.Resultado r)
        {
            a.ListPrice = r.PrecioLista;
            a.Price = r.Neto;
            a.ValleyDiscountPct = r.PctValle;
        }

        private static void Agregar(AgendaProDbContext ctx, Appointment a, MotorDescuentos.Resultado r,
            IEnumerable<MotorDescuentos.Linea> lineas, Guid? byUserId)
        {
            foreach (var l in lineas)
                ctx.AppointmentDiscounts.Add(new AppointmentDiscount
                {
                    AppointmentDiscountId = Guid.NewGuid(),
                    BusinessId = a.BusinessId,
                    AppointmentId = a.AppointmentId,
                    Origin = l.Origen,
                    PromotionId = l.PromocionId,
                    Pct = l.Pct,
                    Amount = l.Monto,
                    BusinessAbsorbs = l.NegocioAsume,
                    CreatedByUserId = byUserId is { } u && u != Guid.Empty ? u : null
                });
        }
    }
}
