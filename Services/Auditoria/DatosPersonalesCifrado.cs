using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services.Auditoria
{
    // Finanzas 2 T14: corre al arrancar (idempotente, como ClientesFusion). La clave de cifrado vive en la configuración,
    // así que esto no puede ir en una migración SQL:
    //   1. cifra el documento y la cuenta que sigan en texto plano (esquemas de pago y copias de los cierres);
    //   2. enmascara el documento y la cuenta dentro de la copia en JSON de cada liquidación (DetailJson): los datos
    //      completos quedan solo en sus columnas cifradas. Cambia el hash de esos cierres en la huella de
    //      revisar-contabilidad (esperado, una sola vez); las cifras no cambian.
    // La bitácora (AuditLogs) no se reescribe: rompería la cadena. Sus filas viejas se enmascaran al leerlas.
    public static class DatosPersonalesCifrado
    {
        private record Fila(Guid Id, string? DocumentNumber, string? PaymentAccount);
        private record Detalle(Guid Id, string DetailJson);

        public static async Task RunAsync(AgendaProDbContext db, ILogger log)
        {
            var perfiles = await db.Database.SqlQueryRaw<Fila>(
                "SELECT UserId AS Id, DocumentNumber, PaymentAccount FROM WorkerPayProfiles " +
                "WHERE (DocumentNumber IS NOT NULL AND DocumentNumber NOT LIKE 'enc:v1:%') OR (PaymentAccount IS NOT NULL AND PaymentAccount NOT LIKE 'enc:v1:%')")
                .ToListAsync();
            foreach (var f in perfiles)
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE WorkerPayProfiles SET DocumentNumber = {DatoPersonal.Cifrar(f.DocumentNumber)}, PaymentAccount = {DatoPersonal.Cifrar(f.PaymentAccount)} WHERE UserId = {f.Id}");

            var liquidaciones = await db.Database.SqlQueryRaw<Fila>(
                "SELECT ClosureWorkerId AS Id, DocumentNumber, PaymentAccount FROM PayClosureWorkers " +
                "WHERE (DocumentNumber IS NOT NULL AND DocumentNumber NOT LIKE 'enc:v1:%') OR (PaymentAccount IS NOT NULL AND PaymentAccount NOT LIKE 'enc:v1:%')")
                .ToListAsync();
            foreach (var f in liquidaciones)
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE PayClosureWorkers SET DocumentNumber = {DatoPersonal.Cifrar(f.DocumentNumber)}, PaymentAccount = {DatoPersonal.Cifrar(f.PaymentAccount)} WHERE ClosureWorkerId = {f.Id}");

            var detalles = await db.Database.SqlQueryRaw<Detalle>(
                "SELECT ClosureWorkerId AS Id, DetailJson FROM PayClosureWorkers " +
                "WHERE DetailJson LIKE '%\"documentNumber\":\"%' OR DetailJson LIKE '%\"paymentAccount\":\"%'")
                .ToListAsync();
            var copias = 0;
            foreach (var d in detalles)
            {
                var nuevo = DatoPersonal.EnmascararJson(d.DetailJson);
                if (nuevo == null || nuevo == d.DetailJson) continue;
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE PayClosureWorkers SET DetailJson = {nuevo} WHERE ClosureWorkerId = {d.Id}");
                copias++;
            }

            if (perfiles.Count + liquidaciones.Count + copias > 0)
                log.LogInformation("Datos personales: {P} esquema(s) y {L} liquidación(es) cifrados; {C} copia(s) de cierre enmascaradas.",
                    perfiles.Count, liquidaciones.Count, copias);
        }
    }
}
