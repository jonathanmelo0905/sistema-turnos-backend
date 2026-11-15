using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AgendaApp.Services
{
    // Solo desarrollo: "dotnet run -- limpiar-local --conservar "Empresa A|Empresa B" --confirmar"
    // Deja la base local limpia: borra todas las empresas menos las nombradas y la interna del operador (Status Internal),
    // con todo lo que cuelga de ellas, y la cola de correos. Recorre el modelo de EF:
    //  1) toda tabla con BusinessId: borra las filas de empresas que no se conservan;
    //  2) tablas sin BusinessId: borra las filas huérfanas por sus claves foráneas OBLIGATORIAS (repite hasta que no quede
    //     ninguna). Las claves opcionales no se tocan.
    // No toca planes, textos del sitio, preguntas frecuentes, complementos, permisos ni migraciones. Sin --confirmar solo cuenta.
    public static class LimpiezaLocal
    {
        public static async Task<int> RunAsync(AgendaProDbContext db, ILogger logger, string[] args)
        {
            var i = Array.IndexOf(args, "--conservar");
            var nombres = i >= 0 ? (args.ElementAtOrDefault(i + 1) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            var confirmar = args.Contains("--confirmar");

            var empresas = await db.Businesses.IgnoreQueryFilters().AsNoTracking().Select(b => new { b.BusinessId, b.Name, b.Status }).ToListAsync();
            var conservar = empresas.Where(b => b.Status == BusinessStatus.Internal || nombres.Contains(b.Name)).ToList();
            var faltan = nombres.Where(n => !empresas.Any(b => b.Name == n)).ToList();
            if (faltan.Count > 0) { logger.LogError("No existen: {Faltan}. No se borró nada.", string.Join(", ", faltan)); return 1; }

            logger.LogInformation("Se conservan {N} empresa(s): {Lista}", conservar.Count, string.Join(", ", conservar.Select(c => $"{c.Name} ({c.Status})")));
            logger.LogInformation("Se borran {N} empresa(s).", empresas.Count - conservar.Count);
            if (!confirmar) { logger.LogWarning("Sin --confirmar: no se borró nada."); return 0; }

            var ids = string.Join(",", conservar.Select(c => $"'{c.BusinessId:D}'"));
            var tipos = db.Model.GetEntityTypes().Where(t => !t.IsOwned() && t.GetTableName() != null).ToList();
            var conEmpresa = tipos.Where(t => t.FindProperty("BusinessId") != null && t.ClrType != typeof(Business)).ToList();
            var sinEmpresa = tipos.Where(t => t.FindProperty("BusinessId") == null && t.ClrType != typeof(Business)).ToList();

            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS = 0;");
            long total = 0;
            foreach (var t in conEmpresa)
            {
                var col = t.FindProperty("BusinessId")!.GetColumnName();
                var n = await db.Database.ExecuteSqlRawAsync($"DELETE FROM `{t.GetTableName()}` WHERE `{col}` NOT IN ({ids});");
                if (n > 0) logger.LogInformation("{Tabla}: {N}", t.GetTableName(), n);
                total += n;
            }
            total += await db.Database.ExecuteSqlRawAsync($"DELETE FROM `Businesses` WHERE `BusinessId` NOT IN ({ids});");
            total += await db.Database.ExecuteSqlRawAsync("DELETE FROM `EmailOutbox`;");

            // Huérfanos por claves obligatorias (en cadena: una sesión de un cliente borrado, etc.)
            for (var vuelta = 0; vuelta < 6; vuelta++)
            {
                long esta = 0;
                foreach (var t in sinEmpresa)
                    foreach (var fk in t.GetForeignKeys().Where(f => f.IsRequired && f.Properties.Count == 1 && f.PrincipalEntityType.GetTableName() != null))
                    {
                        var dep = fk.Properties[0].GetColumnName();
                        var pTabla = fk.PrincipalEntityType.GetTableName();
                        var pCol = fk.PrincipalKey.Properties[0].GetColumnName();
                        var n = await db.Database.ExecuteSqlRawAsync(
                            $"DELETE FROM `{t.GetTableName()}` WHERE `{dep}` IS NOT NULL AND `{dep}` NOT IN (SELECT `{pCol}` FROM `{pTabla}`);");
                        if (n > 0) logger.LogInformation("{Tabla} (huérfanos por {Col}): {N}", t.GetTableName(), dep, n);
                        esta += n;
                    }
                total += esta;
                if (esta == 0) break;
            }
            await db.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS = 1;");
            await tx.CommitAsync();
            logger.LogInformation("Listo: {Total} fila(s) borradas.", total);
            return 0;
        }
    }
}
