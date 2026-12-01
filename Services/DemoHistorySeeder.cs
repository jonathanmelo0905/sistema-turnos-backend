using AgendaApp.Context;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Solo desarrollo: genera ~2 meses de historial para "Barbería Demo" (turnos atendidos,
    // cancelados, no asistidos y reseñas) para poder ver estadísticas con datos.
    // Uso: dotnet run -- seed-historial
    public static class DemoHistorySeeder
    {
        private const string Empresa = "Barbería Demo";
        private const string Marca = "[historial-demo]";

        public static async Task RunAsync(AgendaProDbContext db, ILogger logger)
        {
            var b = await db.Businesses.FirstOrDefaultAsync(x => x.Name == Empresa) ?? await db.Businesses.FirstOrDefaultAsync(x => x.Name.StartsWith(Empresa));
            if (b == null) { logger.LogWarning("No existe la empresa {Empresa}.", Empresa); return; }
            if (await db.Appointments.AnyAsync(a => a.BusinessId == b.BusinessId && a.Notes == Marca))
            {
                logger.LogInformation("El historial demo ya existe; no se duplica.");
                await CobrosAsync(db, b.BusinessId, logger);
                return;
            }

            var staff = await db.UserServices.Where(us => us.User.BusinessId == b.BusinessId && us.User.Active && us.Service.Active)
                .Select(us => new { us.UserId, us.ServiceId, us.Service.DurationMin, us.Service.Price }).ToListAsync();
            if (staff.Count == 0) return;

            var rnd = new Random(42);
            var nombres = new[] { "Andrés Pérez", "Camila Rojas", "Felipe Gómez", "Sofía Torres", "Juan Martínez", "Valeria Díaz", "Carlos Ruiz",
                "Natalia Herrera", "Diego Castro", "Paula Moreno", "Sebastián Ortiz", "Laura Jiménez", "Mateo Vargas", "Isabella Romero",
                "Santiago López", "Daniela Ríos", "Tomás Mejía", "Mariana Cárdenas", "Nicolás Suárez", "Gabriela Peña" };

            // Clientes demo (reutiliza los que existan por teléfono)
            var clientes = new List<Guid>();
            for (var i = 0; i < nombres.Length; i++)
            {
                var tel = $"31000{i:D5}";
                var c = await db.Clients.FirstOrDefaultAsync(x => x.BusinessId == b.BusinessId && x.Phone == tel);
                if (c == null)
                {
                    c = new Client { ClientId = Guid.NewGuid(), BusinessId = b.BusinessId, Name = nombres[i], Phone = tel, CreatedAt = DateTime.UtcNow.AddDays(-70) };
                    db.Clients.Add(c);
                }
                clientes.Add(c.ClientId);
            }
            await db.SaveChangesAsync();

            // Demanda realista: más tarde y fines de semana; mediodía y primeras horas flojas
            int[] pesoHora = { 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 4, 4, 1, 2, 3, 4, 5, 6, 5, 0 }; // índice = hora
            var comentarios = new[] { "Excelente servicio, muy puntual.", "Me encantó el resultado.", "Buena atención.", "Todo bien, volveré.",
                "Un poco de espera pero quedó perfecto.", null, null, "Muy amables.", "El mejor corte que me han hecho." };

            var creados = 0;
            var hoy = DateTime.Today;
            for (var d = hoy.AddDays(-60); d < hoy; d = d.AddDays(1))
            {
                var dow = d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;
                if (dow == 7) continue;
                var cupos = dow == 6 ? rnd.Next(6, 10) : rnd.Next(3, 8);
                var ocupado = new HashSet<(Guid, int)>();
                for (var n = 0; n < cupos; n++)
                {
                    var hora = ElegirHora(rnd, pesoHora, dow == 6 ? 14 : 19);
                    var s = staff[rnd.Next(staff.Count)];
                    if (!ocupado.Add((s.UserId, hora))) continue;

                    var inicio = d.AddHours(hora).AddMinutes(rnd.Next(0, 2) * 30);
                    var r = rnd.NextDouble();
                    var estado = r < 0.08 ? AppointmentStatus.Cancelled : r < 0.13 ? AppointmentStatus.NoShow : AppointmentStatus.Completed;
                    var a = new Appointment
                    {
                        AppointmentId = Guid.NewGuid(),
                        BusinessId = b.BusinessId,
                        ClientId = clientes[(int)Math.Floor(Math.Pow(rnd.NextDouble(), 1.6) * clientes.Count)], // algunos vuelven seguido
                        UserId = s.UserId,
                        serviceId = s.ServiceId,
                        DateTimeStart = inicio,
                        DateTimeEnd = inicio.AddMinutes(s.DurationMin),
                        Price = s.Price,
                        Status = estado,
                        Source = rnd.NextDouble() < 0.35 ? "Web" : "Mostrador",
                        Notes = Marca,
                        CancelReason = estado == AppointmentStatus.Cancelled ? "Cliente canceló" : null,
                        CreatedAt = inicio.AddDays(-rnd.Next(1, 6)).ToUniversalTime(),
                        CompletedAt = estado == AppointmentStatus.Completed ? inicio.AddMinutes(s.DurationMin) : null
                    };
                    db.Appointments.Add(a);
                    creados++;

                    if (estado == AppointmentStatus.Completed && rnd.NextDouble() < 0.45)
                    {
                        var estrellas = rnd.NextDouble() switch { < 0.05 => 2, < 0.15 => 3, < 0.45 => 4, _ => 5 };
                        db.Reviews.Add(new Review
                        {
                            ReviewId = Guid.NewGuid(),
                            BusinessId = b.BusinessId,
                            AppointmentId = a.AppointmentId,
                            ClientId = a.ClientId,
                            UserId = a.UserId,
                            ServiceId = a.serviceId,
                            Rating = estrellas,
                            Comment = comentarios[rnd.Next(comentarios.Length)],
                            CreatedAt = inicio.AddHours(3).ToUniversalTime()
                        });
                    }
                }
            }
            await db.SaveChangesAsync();
            logger.LogInformation("Historial demo creado: {N} turnos en los últimos 60 días.", creados);
            await CobrosAsync(db, b.BusinessId, logger);
        }

        // Solo desarrollo: "dotnet run -- seed-sin-cobro [n]" agrega n turnos atendidos SIN cobro en días pasados (8 a 25
        // días atrás, por defecto 12) a la Barbería Demo. Las pruebas de cobro los van gastando: este comando los repone.
        public static async Task SinCobroAsync(AgendaProDbContext db, ILogger logger, int n)
        {
            var b = await db.Businesses.FirstOrDefaultAsync(x => x.Name == Empresa);
            if (b == null) { logger.LogWarning("No existe la empresa {Empresa}.", Empresa); return; }
            var staff = await db.UserServices.Where(us => us.User.BusinessId == b.BusinessId && us.User.Active && us.Service.Active)
                .Select(us => new { us.UserId, us.ServiceId, us.Service.DurationMin, us.Service.Price }).ToListAsync();
            var clientes = await db.Clients.Where(c => c.BusinessId == b.BusinessId).Select(c => c.ClientId).ToListAsync();
            if (staff.Count == 0 || clientes.Count == 0) return;
            var rnd = new Random();
            var hoy = FechaColombia.Hoy;
            for (var i = 0; i < n; i++)
            {
                var s = staff[rnd.Next(staff.Count)];
                var inicio = hoy.AddDays(-rnd.Next(8, 26)).AddHours(rnd.Next(9, 17)).AddMinutes(15 * rnd.Next(4));
                db.Appointments.Add(new Appointment
                {
                    AppointmentId = Guid.NewGuid(), BusinessId = b.BusinessId, ClientId = clientes[rnd.Next(clientes.Count)], UserId = s.UserId,
                    serviceId = s.ServiceId, DateTimeStart = inicio, DateTimeEnd = inicio.AddMinutes(s.DurationMin), Price = s.Price,
                    Status = AppointmentStatus.Completed, Source = "Mostrador", Notes = Marca,
                    CreatedAt = inicio.AddDays(-1).ToUniversalTime(), CompletedAt = inicio.AddMinutes(s.DurationMin)
                });
            }
            await db.SaveChangesAsync();
            logger.LogInformation("Turnos atendidos sin cobro agregados: {N}.", n);
        }

        // Solo desarrollo (pruebas de "terminó antes"): un turno de hoy que empezó hace `atras` minutos, dura `duracion` y está
        // en atención, con alguien de la Barbería Demo que tenga esa franja libre. Devuelve su id (null si no hay a quién).
        // estado: InProgress (por defecto) o Confirmed (para probar "No asistió")
        public const string MarcaEnCurso = "[prueba-en-curso]";

        public static async Task<Guid?> EnCursoAsync(AgendaProDbContext db, ILogger logger, int atras, int duracion, string estado = AppointmentStatus.InProgress)
        {
            var b = await db.Businesses.FirstOrDefaultAsync(x => x.Name == Empresa);
            if (b == null) { logger.LogWarning("No existe la empresa {Empresa}.", Empresa); return null; }
            var ahora = DateTime.Now;
            var inicio = new DateTime(ahora.Year, ahora.Month, ahora.Day, ahora.Hour, ahora.Minute, 0).AddMinutes(-atras);
            var fin = inicio.AddMinutes(duracion);
            var staff = await db.UserServices.Where(us => us.User.BusinessId == b.BusinessId && us.User.Active && us.Service.Active)
                .Select(us => new { us.UserId, us.ServiceId, us.Service.Price }).ToListAsync();
            var cliente = await db.Clients.Where(c => c.BusinessId == b.BusinessId).Select(c => c.ClientId).FirstOrDefaultAsync();
            // Libera la agenda de corridas anteriores de la prueba: cancela los turnos que este comando creó hoy (marca propia,
            // o la del historial creada hoy por las primeras versiones del comando) y que no tienen cobros
            var hoyIni = ahora.Date;
            var previos = await db.Appointments.Where(a => a.BusinessId == b.BusinessId && a.DateTimeStart >= hoyIni && a.DateTimeStart < hoyIni.AddDays(1)
                    && a.Status != AppointmentStatus.Cancelled && !a.Payments.Any()
                    && (a.Notes == MarcaEnCurso || (a.Notes == Marca && a.CreatedAt > DateTime.UtcNow.AddHours(-12))))
                .ToListAsync();
            foreach (var p in previos) { p.Status = AppointmentStatus.Cancelled; p.CancelReason = "Limpieza de la prueba de fin anticipado"; }
            if (previos.Count > 0) await db.SaveChangesAsync();
            foreach (var s in staff)
            {
                var ocupado = await db.Appointments.AnyAsync(a => a.UserId == s.UserId && !AppointmentFreeStatus.All.Contains(a.Status)
                    && a.DateTimeStart < fin.AddHours(1) && a.DateTimeEnd > inicio);
                if (ocupado) continue;
                var a = new Appointment
                {
                    AppointmentId = Guid.NewGuid(), BusinessId = b.BusinessId, ClientId = cliente, UserId = s.UserId, serviceId = s.ServiceId,
                    DateTimeStart = inicio, DateTimeEnd = fin, Price = s.Price, ListPrice = s.Price, Status = estado,
                    Source = "Mostrador", Notes = MarcaEnCurso, CreatedAt = DateTime.UtcNow, StartedAt = estado == AppointmentStatus.InProgress ? (inicio < ahora ? inicio : ahora) : null
                };
                db.Appointments.Add(a);
                await db.SaveChangesAsync();
                logger.LogInformation("Turno en curso creado: {Id} ({Inicio:HH:mm}–{Fin:HH:mm}).", a.AppointmentId, inicio, fin);
                return a.AppointmentId;
            }
            logger.LogWarning("Nadie de {Empresa} tiene libre la franja {Inicio:HH:mm}–{Fin:HH:mm}.", Empresa, inicio, fin.AddHours(1));
            return null;
        }

        // Solo desarrollo (pruebas de «Turnos sin cerrar»): un turno de hace `dias` días en `estado` (Pending, Confirmed,
        // InProgress o Completed sin cobro) con quien tenga libre una hora de ese día; `usuario` (nombre de usuario) lo fija a
        // esa persona. Devuelve el id y quién atiende (null si no hay franja).
        public const string MarcaAtrasado = "[prueba-atrasado]";

        public static async Task<(Guid Turno, Guid Usuario)?> AtrasadoAsync(AgendaProDbContext db, ILogger logger, int dias, string estado, string? usuario)
        {
            var b = await db.Businesses.FirstOrDefaultAsync(x => x.Name == Empresa);
            if (b == null) { logger.LogWarning("No existe la empresa {Empresa}.", Empresa); return null; }
            var dia = DateTime.Today.AddDays(-Math.Max(1, dias));
            var staff = await db.UserServices.Where(us => us.User.BusinessId == b.BusinessId && us.User.Active && us.Service.Active
                    && (usuario == null || us.User.Username == usuario || us.User.Email == usuario))
                .Select(us => new { us.UserId, us.ServiceId, us.Service.Price, us.Service.DurationMin }).ToListAsync();
            var cliente = await db.Clients.Where(c => c.BusinessId == b.BusinessId).Select(c => c.ClientId).FirstOrDefaultAsync();
            for (var hora = 6; hora <= 21; hora++)
                foreach (var s in staff)
                {
                    var inicio = dia.AddHours(hora);
                    var fin = inicio.AddMinutes(Math.Max(15, s.DurationMin));
                    var ocupado = await db.Appointments.AnyAsync(a => a.UserId == s.UserId && !AppointmentFreeStatus.All.Contains(a.Status)
                        && a.DateTimeStart < fin && a.DateTimeEnd > inicio);
                    if (ocupado) continue;
                    var a = new Appointment
                    {
                        AppointmentId = Guid.NewGuid(), BusinessId = b.BusinessId, ClientId = cliente, UserId = s.UserId, serviceId = s.ServiceId,
                        DateTimeStart = inicio, DateTimeEnd = fin, Price = s.Price, ListPrice = s.Price, Status = estado,
                        Source = "Mostrador", Notes = MarcaAtrasado, CreatedAt = DateTime.UtcNow,
                        StartedAt = estado is AppointmentStatus.InProgress or AppointmentStatus.Completed ? inicio : null,
                        CompletedAt = estado == AppointmentStatus.Completed ? fin : null
                    };
                    db.Appointments.Add(a);
                    await db.SaveChangesAsync();
                    logger.LogInformation("Turno atrasado creado: {Id} ({Inicio:yyyy-MM-dd HH:mm}, {Estado}).", a.AppointmentId, inicio, estado);
                    return (a.AppointmentId, s.UserId);
                }
            logger.LogWarning("Nadie de {Empresa} tiene una hora libre el {Dia:yyyy-MM-dd}.", Empresa, dia);
            return null;
        }

        // Contabilidad: cobra los turnos atendidos del historial que aún no tienen cobro (medios y propinas variados)
        private static async Task CobrosAsync(AgendaProDbContext db, Guid businessId, ILogger logger)
        {
            var sinCobro = await db.Appointments
                .Where(a => a.BusinessId == businessId && a.Notes == Marca && a.Status == AppointmentStatus.Completed && !a.Payments.Any())
                .Select(a => new { a.AppointmentId, a.DateTimeStart, Precio = a.Price ?? 0 })
                .ToListAsync();
            var rnd = new Random(7);
            string[] medios = { "Efectivo", "Efectivo", "Efectivo", "Nequi", "Nequi", "Daviplata", "Tarjeta", "Transferencia" };
            var cobrados = 0;
            foreach (var a in sinCobro)
            {
                // Uno de cada diez queda sin cobro (como en la vida real; las pruebas de cobro los usan)
                if (rnd.Next(10) == 0) continue;
                var propina = rnd.Next(5) == 0 ? 5000 : 0;
                db.AppointmentPayments.Add(new AppointmentPayment
                {
                    PaymentId = Guid.NewGuid(), BusinessId = businessId, AppointmentId = a.AppointmentId, Amount = a.Precio,
                    Tip = propina, TipStatus = propina > 0 ? TipStatuses.Held : null, Method = medios[rnd.Next(medios.Length)],
                    PaidOn = a.DateTimeStart.Date, CreatedAt = DateTime.UtcNow
                });
                cobrados++;
            }
            await db.SaveChangesAsync();
            if (sinCobro.Count > 0) logger.LogInformation("Cobros demo: {N} de {T} turnos atendidos del historial quedaron cobrados (el resto, sin cobro).", cobrados, sinCobro.Count);
        }

        private static int ElegirHora(Random rnd, int[] peso, int cierre)
        {
            var opciones = Enumerable.Range(8, cierre - 8).SelectMany(h => Enumerable.Repeat(h, peso[h])).ToList();
            return opciones[rnd.Next(opciones.Count)];
        }
    }
}
