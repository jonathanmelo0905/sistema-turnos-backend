using AgendaApp.Context;
using AgendaApp.Services.Contabilidad;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    // Solo desarrollo: "dotnet run -- seed-contable [yyyy-MM-dd]" llena la Barbería Demo (recién creada con
    // scripts/seed-demo.mjs) con un periodo completo y coherente desde esa fecha (por defecto el 1 del mes) hasta hoy, sin
    // cierres de periodo:
    //  - turnos atendidos, cancelados y no asistidos de lunes a sábado, con reseñas;
    //  - una caja por día (abre con lo que quedó, cobros de todos los medios ligados a ella, gastos en efectivo, cierre con
    //    el conteo; deja 100.000 de base y el resto va a la caja fuerte); un día con un faltante explicado;
    //  - gastos del mes por transferencia o Nequi (arriendo, servicios públicos, publicidad);
    //  - caja fuerte a cargo de la encargada, con una entrega a la dueña y de vuelta (vacaciones), entregas semanales a la
    //    dueña, una consignación y una entrega a una persona de confianza;
    //  - la caja de HOY queda abierta (el cierre de periodo pide cerrarla primero).
    // No escribe bitácora (es una demo local). Se niega si la empresa ya tiene cajas o cobros.
    public static class DemoContableSeeder
    {
        private const string Empresa = "Barbería Demo";
        private const string Marca = "[demo-contable]";
        private const string Efectivo = "Efectivo";
        private const decimal BaseCaja = 100_000;

        private static DateTime Utc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), FechaColombia.Zona);
        private static decimal Mil(decimal v) => Math.Floor(v / 1000) * 1000;

        public static async Task RunAsync(AgendaProDbContext db, ILogger logger, DateTime? desdeArg)
        {
            var b = await db.Businesses.FirstOrDefaultAsync(x => x.Name == Empresa);
            if (b == null) { logger.LogError("No existe la empresa {Empresa}: créala con scripts/seed-demo.mjs.", Empresa); return; }
            var id = b.BusinessId;
            if (await db.CashSessions.AnyAsync(s => s.BusinessId == id) || await db.AppointmentPayments.AnyAsync(p => p.BusinessId == id))
            { logger.LogError("{Empresa} ya tiene cajas o cobros: límpiala primero (limpiar-local y seed-demo.mjs).", Empresa); return; }

            var hoy = FechaColombia.Hoy;
            var ahora = FechaColombia.Ahora;
            var desde = (desdeArg ?? new DateTime(hoy.Year, hoy.Month, 1)).Date;
            var duena = await db.Users.Where(u => u.BusinessId == id && u.Role == Roles.Owner).OrderBy(u => u.CreatedAt).FirstAsync();
            var enc = await db.Users.Where(u => u.BusinessId == id && u.Role == Roles.Encargado && u.Active).FirstOrDefaultAsync() ?? duena;
            var staff = await db.UserServices.Where(us => us.User.BusinessId == id && us.User.Active && us.Service.Active)
                .Select(us => new { us.UserId, us.ServiceId, us.Service.DurationMin, us.Service.Price }).ToListAsync();
            if (staff.Count == 0) { logger.LogError("La empresa no tiene servicios asignados al equipo."); return; }

            var rnd = new Random(2611);
            // ── Clientes
            var nombres = new[] { "Andrés Pérez", "Camila Rojas", "Felipe Gómez", "Sofía Torres", "Juan Martínez", "Valeria Díaz", "Carlos Ruiz",
                "Natalia Herrera", "Diego Castro", "Paula Moreno", "Sebastián Ortiz", "Laura Jiménez", "Mateo Vargas", "Isabella Romero",
                "Santiago López", "Daniela Ríos", "Tomás Mejía", "Mariana Cárdenas", "Nicolás Suárez", "Gabriela Peña" };
            var clientes = new List<Guid>();
            for (var i = 0; i < nombres.Length; i++)
            {
                var tel = $"31500{i:D5}";
                var c = await db.Clients.FirstOrDefaultAsync(x => x.BusinessId == id && x.Phone == tel);
                if (c == null) { c = new Client { ClientId = Guid.NewGuid(), BusinessId = id, Name = nombres[i], Phone = tel, CreatedAt = Utc(desde.AddDays(-20)) }; db.Clients.Add(c); }
                clientes.Add(c.ClientId);
            }

            // ── Categorías de gasto
            var cats = await db.ExpenseCategories.Where(c => c.BusinessId == id).ToListAsync();
            if (cats.Count == 0)
            {
                var orden = 0;
                foreach (var (nombre, icono) in ExpenseCategoriesSeed.Iniciales)
                {
                    var c = new ExpenseCategory { CategoryId = Guid.NewGuid(), BusinessId = id, Name = nombre, Icon = icono, Order = orden++ };
                    db.ExpenseCategories.Add(c); cats.Add(c);
                }
            }
            Guid Cat(string n) => cats.First(c => c.Name == n).CategoryId;
            var gastos = 0;
            void Gasto(DateTime dia, string cat, string concepto, decimal monto, string medio, Guid? sesion, string? proveedor = null)
            {
                db.Expenses.Add(new Expense
                {
                    ExpenseId = Guid.NewGuid(), BusinessId = id, Date = dia, CategoryId = Cat(cat), Concept = concepto, Supplier = proveedor, Amount = monto,
                    Method = medio, Note = Marca, RecordedByUserId = medio == Efectivo ? enc.UserId : duena.UserId, CreatedAt = Utc(dia.AddHours(15)),
                    CashSessionId = sesion
                });
                gastos++;
            }

            // ── Persona de confianza (esposo de la dueña)
            var esposo = new TrustedRecipient
            {
                RecipientId = Guid.NewGuid(), BusinessId = id, Name = "Carlos Ruiz", Relation = "Esposo de la dueña", Phone = "3007654321",
                DocumentNumber = "80123456", Active = true, CreatedAt = Utc(desde), CreatedByUserId = duena.UserId
            };
            db.TrustedRecipients.Add(esposo);

            // ── Caja fuerte: la encargada la recibe el primer día
            decimal fuerte = 0;
            Guid custodio = enc.UserId;
            void Custodia(DateTime cuando, Guid? de, Guid para, Guid pide)
            {
                db.SafeCustodyHandovers.Add(new SafeCustodyHandover
                {
                    HandoverId = Guid.NewGuid(), BusinessId = id, FromUserId = de, ToUserId = para, Expected = fuerte, Counted = fuerte, Difference = 0,
                    Note = de == null ? "Responsable desde el inicio" : null, Status = SafeCustodyStatus.Accepted, RequestedAt = Utc(cuando), RequestedByUserId = pide,
                    DecidedAt = Utc(cuando.AddMinutes(20)), DecidedByUserId = para
                });
                custodio = para;
            }
            Custodia(desde.AddHours(7), null, enc.UserId, duena.UserId);
            void Salida(DateTime dia, string tipo, decimal monto, string? referencia, string? nota, Guid? userId, TrustedRecipient? persona, string nombre)
            {
                if (monto <= 0 || monto > fuerte) return;
                db.SafeDeposits.Add(new SafeDeposit
                {
                    DepositId = Guid.NewGuid(), BusinessId = id, Date = dia, Amount = monto, Kind = tipo, Reference = referencia, Note = nota,
                    RecordedAt = Utc(dia.AddHours(19).AddMinutes(30)), RecordedByUserId = custodio, ReceiverName = nombre,
                    RecipientUserId = userId, RecipientId = persona?.RecipientId, RecipientPhone = persona?.Phone, RecipientDocument = persona?.DocumentNumber
                });
                fuerte -= monto;
            }

            // ── Día por día
            int[] pesoHora = { 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 4, 4, 1, 2, 3, 4, 5, 6, 5, 0 };
            string[] medios = { Efectivo, Efectivo, Efectivo, Efectivo, "Nequi", "Nequi", "Daviplata", "Tarjeta", "Transferencia" };
            var comentarios = new[] { "Excelente servicio, muy puntual.", "Me encantó el resultado.", "Buena atención.", "Todo bien, volveré.", null, "Muy amables." };
            int numero = 0, turnos = 0, cobros = 0;
            decimal quedo = 0;
            var faltanteHecho = false;
            for (var d = desde; d <= hoy; d = d.AddDays(1))
            {
                if (d.DayOfWeek == DayOfWeek.Sunday) continue;
                var esHoy = d == hoy;
                var cierreHora = d.DayOfWeek == DayOfWeek.Saturday ? 14 : 19;
                numero++;
                var s = new CashSession
                {
                    CashSessionId = Guid.NewGuid(), BusinessId = id, Number = numero, BusinessDate = d, Status = CashSessionStatus.Open,
                    OpenedAt = esHoy && ahora < d.AddHours(7).AddMinutes(45) ? DateTime.UtcNow.AddMinutes(-1) : Utc(d.AddHours(7).AddMinutes(45)), OpenedByUserId = enc.UserId, ResponsibleUserId = enc.UserId,
                    OpeningBase = numero == 1 ? BaseCaja : quedo, OpeningSuggested = numero == 1 ? null : quedo,
                    OpeningNote = numero == 1 ? "Base inicial que dejó la dueña" : null
                };
                db.CashSessions.Add(s);
                var esperado = s.OpeningBase;

                // Turnos del día (hoy, solo los de horas ya pasadas)
                var cupos = d.DayOfWeek == DayOfWeek.Saturday ? rnd.Next(12, 19) : rnd.Next(10, 17);
                var ocupado = new HashSet<(Guid, int)>();
                for (var n = 0; n < cupos; n++)
                {
                    var opciones = Enumerable.Range(8, cierreHora - 8).SelectMany(h => Enumerable.Repeat(h, pesoHora[h])).ToList();
                    var hora = opciones[rnd.Next(opciones.Count)];
                    var st = staff[rnd.Next(staff.Count)];
                    if (!ocupado.Add((st.UserId, hora))) continue;
                    var inicio = d.AddHours(hora).AddMinutes(rnd.Next(0, 2) * 30);
                    var fin = inicio.AddMinutes(st.DurationMin);
                    if (esHoy && fin > ahora) continue;
                    var r = rnd.NextDouble();
                    var estado = r < 0.07 ? AppointmentStatus.Cancelled : r < 0.11 ? AppointmentStatus.NoShow : AppointmentStatus.Completed;
                    var a = new Appointment
                    {
                        AppointmentId = Guid.NewGuid(), BusinessId = id, ClientId = clientes[(int)Math.Floor(Math.Pow(rnd.NextDouble(), 1.6) * clientes.Count)],
                        UserId = st.UserId, serviceId = st.ServiceId, DateTimeStart = inicio, DateTimeEnd = fin, Price = st.Price, ListPrice = st.Price,
                        Status = estado, Source = rnd.NextDouble() < 0.35 ? "Web" : "Mostrador", Notes = Marca,
                        CancelReason = estado == AppointmentStatus.Cancelled ? "Cliente canceló" : null,
                        CreatedAt = Utc(inicio.AddDays(-rnd.Next(1, 6))), StartedAt = estado == AppointmentStatus.Completed ? inicio : null,
                        CompletedAt = estado == AppointmentStatus.Completed ? fin : null
                    };
                    db.Appointments.Add(a);
                    turnos++;
                    if (estado != AppointmentStatus.Completed) continue;

                    // Cobro (en días pasados, 1 de cada 15 queda pendiente: el cliente debe)
                    if (!esHoy && rnd.Next(15) == 0)
                    {
                        a.ChargeStatus = ChargeStatuses.Pending; a.ChargeNote = "El cliente quedó de pagar después";
                        a.ChargeDecidedByUserId = enc.UserId; a.ChargeDecidedAt = Utc(fin.AddMinutes(10));
                        continue;
                    }
                    var medio = medios[rnd.Next(medios.Length)];
                    var propina = rnd.Next(5) == 0 ? 5000m : 0m;
                    db.AppointmentPayments.Add(new AppointmentPayment
                    {
                        PaymentId = Guid.NewGuid(), BusinessId = id, AppointmentId = a.AppointmentId, Amount = st.Price, Tip = propina,
                        TipStatus = propina > 0 ? TipStatuses.Held : null, Method = medio, PaidOn = d, CreatedAt = Utc(fin.AddMinutes(5)),
                        RecordedByUserId = enc.UserId, CashSessionId = s.CashSessionId
                    });
                    cobros++;
                    if (medio == Efectivo) esperado += st.Price + propina;
                    if (rnd.NextDouble() < 0.4)
                        db.Reviews.Add(new Review
                        {
                            ReviewId = Guid.NewGuid(), BusinessId = id, AppointmentId = a.AppointmentId, ClientId = a.ClientId, UserId = a.UserId,
                            ServiceId = a.serviceId, Rating = rnd.NextDouble() < 0.15 ? 4 : 5, Comment = comentarios[rnd.Next(comentarios.Length)], CreatedAt = Utc(fin.AddHours(2))
                        });
                }

                // Gastos en efectivo con la caja (insumos y aseo)
                if (rnd.NextDouble() < 0.35)
                {
                    var monto = Mil(rnd.Next(15, 61) * 1000m);
                    if (monto <= esperado) { Gasto(d, "Insumos", rnd.Next(2) == 0 ? "Cuchillas y talco" : "Toallas y capas desechables", monto, Efectivo, s.CashSessionId, "Distribuidora Barber"); esperado -= monto; }
                }
                if (d.DayOfWeek == DayOfWeek.Monday && esperado >= 25000) { Gasto(d, "Otros", "Aseo del local", 25000, Efectivo, s.CashSessionId); esperado -= 25000; }

                // Gastos del mes desde las cuentas
                if (d.Day == 2 || (d == desde && desde.Day > 2)) Gasto(d, "Arriendo", "Arriendo del local", 900_000, "Transferencia", null, "Inmobiliaria Centro");
                if (d.Day == 10) Gasto(d, "Servicios públicos", "Energía y agua", 185_000, "Nequi", null);
                if (d.Day == 12) Gasto(d, "Publicidad", "Pauta en redes sociales", 90_000, "Tarjeta", null);
                if (d.Day == 18) Gasto(d, "Servicios públicos", "Internet", 95_000, "Transferencia", null);

                if (esHoy) { logger.LogInformation("Caja de hoy ({Code}) abierta con base {Base}.", s.Code, s.OpeningBase); break; }

                // Cierre del día: lo contado, la base que queda y el resto a la caja fuerte
                var contado = esperado;
                string? nota = null;
                if (!faltanteHecho && d >= desde.AddDays(9) && esperado > 20000)
                { contado = esperado - 2000; nota = "Faltante de $ 2.000: cambio mal dado a un cliente, pendiente de identificar"; faltanteHecho = true; }
                var queda = Math.Min(contado, BaseCaja);
                var sale = contado - queda;
                s.Status = CashSessionStatus.Closed;
                s.ClosedAt = Utc(d.AddHours(cierreHora).AddMinutes(15));
                s.ClosedByUserId = enc.UserId;
                s.Expected = esperado; s.Counted = contado; s.Difference = contado - esperado; s.RetainedForNext = queda; s.CloseNote = nota;
                if (sale > 0)
                {
                    db.CashMovements.Add(new CashMovement
                    {
                        MovementId = Guid.NewGuid(), CashSessionId = s.CashSessionId, BusinessId = id, Type = CashMovementTypes.Out, Amount = sale,
                        Reason = $"Al cerrar {s.Code}", At = s.ClosedAt.Value, RecordedByUserId = enc.UserId, AtClose = true,
                        Nature = CashNatures.CashTransfer, Place = CashPlaces.Safe,
                        ReceiverName = custodio == enc.UserId ? enc.Name : duena.Name
                    });
                    fuerte += sale;
                }
                quedo = queda;

                // Caja fuerte: la encargada se va de vacaciones dos días (se la pasa a la dueña y luego la recibe de vuelta)
                if (d == desde.AddDays(6)) Custodia(d.AddHours(cierreHora).AddMinutes(30), enc.UserId, duena.UserId, enc.UserId);
                if (d == desde.AddDays(9)) Custodia(d.AddHours(cierreHora).AddMinutes(30), duena.UserId, enc.UserId, duena.UserId);
                // Los sábados: cuadre con la dueña (se le entrega la mayor parte); la segunda semana se consigna
                if (d.DayOfWeek == DayOfWeek.Saturday)
                {
                    var semana = (d - desde).Days / 7;
                    if (semana == 1) Salida(d, SafeOutKinds.Bank, Mil(fuerte * 0.7m), $"CNS-{d:MMdd}", "Consignación semanal", null, null, "Banco");
                    else Salida(d, SafeOutKinds.Person, Mil(fuerte * 0.8m), null, "Cuadre semanal: la dueña recibe el efectivo de la semana", duena.UserId, null, duena.Name);
                }
                // Una vez en el mes: la dueña autoriza entregarle a su esposo para comprar insumos al por mayor
                if (d == desde.AddDays(13)) Salida(d, SafeOutKinds.Person, Mil(Math.Min(fuerte, 300_000)), null,
                    "La dueña autorizó por teléfono entregarle a su esposo para comprar insumos", null, esposo, esposo.Name);
            }
            await db.SaveChangesAsync();
            logger.LogInformation("Demo contable: {Cajas} cajas desde el {Desde:dd/MM} (la de hoy abierta), {Turnos} turnos, {Cobros} cobros, {Gastos} gastos. Caja fuerte: {Fuerte:N0} a cargo de {Quien}.",
                numero, desde, turnos, cobros, gastos, fuerte, custodio == enc.UserId ? enc.Name : duena.Name);
        }
    }
}
