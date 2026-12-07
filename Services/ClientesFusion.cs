using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Cuenta fácil T1: deja los clientes existentes con la regla única de contacto y junta los repetidos.
    // Corre al arrancar (después de las migraciones) y es idempotente: si todo está en orden no escribe nada.
    //  1. Celular con Telefonos.Normalizar y correo en minúsculas sin espacios (vacíos → null).
    //  2. Por empresa, los clientes que comparten celular o correo son la misma persona: se conserva el más
    //     antiguo, recibe los turnos, reseñas y sesiones de los demás, completa los datos que le falten y los
    //     demás se borran. Si el grupo tiene dos celulares o dos correos distintos (alguien que reservó para
    //     otro con su número) no se toca: queda en el log para revisarlo a mano. El log no lleva contactos.
    // Se hace en C# (no en SQL) para usar exactamente la misma regla que la API.
    // "dotnet run -- revisar-clientes" (o "dotnet AgendaApp.dll revisar-clientes") solo cuenta, sin escribir.
    public static class ClientesFusion
    {
        // Devuelve (con contacto por normalizar, repetidos que se fusionarían o fusionaron)
        public static async Task<(int Normalizados, int Fusionados)> RunAsync(AgendaProDbContext db, ILogger log, bool escribir = true)
        {
            var clientes = await db.Clients.ToListAsync();

            // 1. Normalizar
            var normalizados = 0;
            foreach (var c in clientes)
            {
                var tel = Telefonos.Normalizar(c.Phone);
                var correo = string.IsNullOrWhiteSpace(c.Email) ? null : c.Email.Trim().ToLowerInvariant();
                if (tel != c.Phone || correo != c.Email)
                {
                    c.Phone = tel;
                    c.Email = correo;
                    normalizados++;
                }
            }
            if (normalizados > 0 && escribir) await db.SaveChangesAsync();

            // 2. Grupos por empresa: unión de quienes comparten celular o correo
            var fusionados = 0;
            var aMano = 0;
            foreach (var empresa in clientes.GroupBy(c => c.BusinessId))
            {
                foreach (var grupo in Grupos(empresa.ToList()))
                {
                    if (grupo.Count < 2) continue;
                    var orden = grupo.OrderBy(c => c.CreatedAt ?? DateTime.MaxValue).ThenBy(c => c.ClientId).ToList();
                    var nombres = string.Join(" · ", orden.Select(c => $"{c.Name} ({c.ClientId})"));

                    // Solo es la misma persona si sus datos no se contradicen: dos celulares o dos correos
                    // distintos en el grupo (p. ej. alguien que reservó para un amigo con su número) → a mano
                    if (orden.Select(c => c.Phone).OfType<string>().Distinct().Count() > 1 ||
                        orden.Select(c => c.Email).OfType<string>().Distinct().Count() > 1)
                    {
                        aMano++;
                        log.LogWarning("Clientes que comparten un contacto pero tienen otro distinto en la empresa {BusinessId}; no se fusionan, revisar a mano: {Nombres}.",
                            empresa.Key, nombres);
                        continue;
                    }

                    var queda = orden[0];
                    var otros = orden.Skip(1).ToList();
                    if (escribir) await FusionarAsync(db, queda, otros);
                    fusionados += otros.Count;
                    log.LogWarning("Clientes repetidos en la empresa {BusinessId}: {N} {Accion} en el más antiguo: {Nombres}.",
                        empresa.Key, otros.Count, escribir ? "fusionado(s)" : "por fusionar", nombres);
                }
            }

            if (normalizados > 0 || fusionados > 0 || aMano > 0 || !escribir)
                log.LogInformation("Clientes: {Normalizados} con contacto {A}, {Fusionados} repetido(s) {B} y {AMano} grupo(s) para revisar a mano.",
                    normalizados, escribir ? "normalizado" : "por normalizar", fusionados, escribir ? "fusionado(s)" : "por fusionar", aMano);
            return (normalizados, fusionados);
        }

        // Componentes conexos: dos clientes van juntos si comparten celular o correo (también en cadena)
        private static List<List<Client>> Grupos(List<Client> lista)
        {
            var padre = Enumerable.Range(0, lista.Count).ToArray();
            int Raiz(int i) { while (padre[i] != i) i = padre[i] = padre[padre[i]]; return i; }
            void Unir(int a, int b) { a = Raiz(a); b = Raiz(b); if (a != b) padre[b] = a; }

            var porClave = new Dictionary<string, int>();
            for (var i = 0; i < lista.Count; i++)
            {
                foreach (var clave in new[] { lista[i].Phone is { } p ? "t:" + p : null, lista[i].Email is { } e ? "c:" + e : null })
                {
                    if (clave == null) continue;
                    if (porClave.TryGetValue(clave, out var j)) Unir(j, i); else porClave[clave] = i;
                }
            }
            return Enumerable.Range(0, lista.Count).GroupBy(Raiz).Select(g => g.Select(i => lista[i]).ToList()).ToList();
        }

        private static async Task FusionarAsync(AgendaProDbContext db, Client queda, List<Client> otros)
        {
            var ids = otros.Select(o => o.ClientId).ToList();
            await using var tx = await db.Database.BeginTransactionAsync();

            await db.Appointments.Where(a => ids.Contains(a.ClientId)).ExecuteUpdateAsync(s => s.SetProperty(a => a.ClientId, queda.ClientId));
            await db.Reviews.Where(r => ids.Contains(r.ClientId)).ExecuteUpdateAsync(s => s.SetProperty(r => r.ClientId, queda.ClientId));
            await db.ClientSessions.Where(x => ids.Contains(x.ClientId)).ExecuteUpdateAsync(s => s.SetProperty(x => x.ClientId, queda.ClientId));
            // Promociones (P2): los usos pasan al que queda; la lista de clientes de una promoción no se duplica
            await db.PromotionRedemptions.Where(x => ids.Contains(x.ClientId)).ExecuteUpdateAsync(s => s.SetProperty(x => x.ClientId, queda.ClientId));
            // P5: comprador y titular de las tarjetas de regalo
            await db.GiftCards.Where(x => x.BuyerClientId != null && ids.Contains(x.BuyerClientId.Value)).ExecuteUpdateAsync(s => s.SetProperty(x => x.BuyerClientId, queda.ClientId));
            await db.GiftCards.Where(x => x.HolderClientId != null && ids.Contains(x.HolderClientId.Value)).ExecuteUpdateAsync(s => s.SetProperty(x => x.HolderClientId, queda.ClientId));
            var listas = await db.PromotionClients.Where(x => ids.Contains(x.ClientId)).Select(x => x.PromotionId).Distinct().ToListAsync();
            var yaTiene = await db.PromotionClients.Where(x => x.ClientId == queda.ClientId).Select(x => x.PromotionId).ToListAsync();
            await db.PromotionClients.Where(x => ids.Contains(x.ClientId)).ExecuteDeleteAsync();
            foreach (var promo in listas.Except(yaTiene))
                db.PromotionClients.Add(new PromotionClient { PromotionId = promo, ClientId = queda.ClientId });

            // Completar lo que le falte al que queda (del más antiguo al más nuevo)
            foreach (var o in otros)
            {
                queda.Name ??= o.Name;
                queda.Phone ??= o.Phone;
                queda.Email ??= o.Email;
                queda.PasswordHash ??= o.PasswordHash;
                if (queda.BirthMonth == null) { queda.BirthDay = o.BirthDay; queda.BirthMonth = o.BirthMonth; }
                if (o.TermsAcceptedAt > (queda.TermsAcceptedAt ?? DateTime.MinValue)) queda.TermsAcceptedAt = o.TermsAcceptedAt;
                // WhatsApp: gana la decisión más reciente (autorizar o dar de baja)
                static DateTime Ultima(Client c) => new[] { c.WhatsAppOptInAt, c.WhatsAppOptOutAt }.Max() ?? DateTime.MinValue;
                if (Ultima(o) > Ultima(queda))
                {
                    queda.WhatsAppOptIn = o.WhatsAppOptIn;
                    queda.WhatsAppOptInAt = o.WhatsAppOptInAt;
                    queda.WhatsAppOptOutAt = o.WhatsAppOptOutAt;
                }
                if (!string.IsNullOrWhiteSpace(o.Notes) && (queda.Notes == null || !queda.Notes.Contains(o.Notes)))
                    queda.Notes = string.IsNullOrWhiteSpace(queda.Notes) ? o.Notes : queda.Notes + "\n" + o.Notes;
                if (o.Blocked && !queda.Blocked)
                {
                    queda.Blocked = true;
                    queda.BlockedAt = o.BlockedAt;
                    queda.BlockedReason = o.BlockedReason;
                }
            }

            db.Clients.RemoveRange(otros);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
    }
}
