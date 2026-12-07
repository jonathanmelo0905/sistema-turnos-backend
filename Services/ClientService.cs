using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public class ClientService : IClientService
    {
        private readonly AgendaProDbContext _context;
        private readonly ILogger<ClientService> _logger;

        public ClientService(AgendaProDbContext context, ILogger<ClientService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<List<ClientsDto>> GetClientsAsync(Guid businessId)
        {
            return await _context.Clients
                .Where(x => x.BusinessId == businessId)
                .Select(x => new ClientsDto
                {
                    ClientId = x.ClientId,
                    Name = x.Name,
                    Phone = x.Phone,
                    Email = x.Email,
                    Notes = x.Notes,
                }).ToListAsync();
        }

        public async Task<ClientsDto?> GetClientAsync(Guid clientId)
        {
            return await _context.Clients
                .Where(x => x.ClientId == clientId)
                .Select(x => new ClientsDto
                {
                    ClientId = x.ClientId,
                    Name = x.Name,
                    Phone = x.Phone,
                    Email = x.Email,
                    Notes = x.Notes,
                }).FirstOrDefaultAsync();
        }

        public async Task<ServiceResult<ClientsDto>> CreateClientAsync(CreateClientDto client)
        {
            if (client.BusinessId == Guid.Empty)
                return ServiceResult<ClientsDto>.BadRequest("El BusinessId es obligatorio.");

            // Misma regla que la web y el panel: celular normalizado (Telefonos), correo en minúsculas
            var telefono = Telefonos.Normalizar(client.Phone);
            var email = string.IsNullOrWhiteSpace(client.Email) ? null : client.Email.Trim().ToLowerInvariant();
            if (telefono == null && email == null)
                return ServiceResult<ClientsDto>.BadRequest("Deja al menos un celular o un correo.");
            if (telefono != null && !Telefonos.Valido(telefono))
                return ServiceResult<ClientsDto>.BadRequest("El celular debe tener entre 7 y 15 dígitos.");

            if (telefono != null && await _context.Clients.AnyAsync(c => c.BusinessId == client.BusinessId && c.Phone == telefono))
            {
                _logger.LogWarning("Intento de crear cliente duplicado (teléfono) en negocio {BusinessId}.", client.BusinessId);
                return ServiceResult<ClientsDto>.Conflict("Ya existe un cliente con ese número de teléfono en este negocio.");
            }
            if (email != null && await _context.Clients.AnyAsync(c => c.BusinessId == client.BusinessId && c.Email == email))
                return ServiceResult<ClientsDto>.Conflict("Ya existe un cliente con ese correo en este negocio.");

            var cliente = new Client
            {
                ClientId = Guid.NewGuid(),
                BusinessId = client.BusinessId,
                Email = email,
                Name = client.Name?.Trim(),
                Phone = telefono,
                Notes = client.Notes,
                CreatedAt = DateTime.UtcNow
            };

            _context.Clients.Add(cliente);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Cliente {ClientId} creado en negocio {BusinessId}.", cliente.ClientId, cliente.BusinessId);

            var response = new ClientsDto
            {
                ClientId = cliente.ClientId,
                Name = cliente.Name,
                Phone = cliente.Phone,
                Email = cliente.Email,
                Notes = cliente.Notes
            };

            return ServiceResult<ClientsDto>.Ok(response);
        }

        public async Task<ServiceResult<bool>> UpdateClientAsync(Guid clientId, UpdateClientDto client)
        {
            var existingClient = await _context.Clients
                .FirstOrDefaultAsync(c => c.ClientId == clientId && c.BusinessId == client.BusinessId);

            if (existingClient == null)
                return ServiceResult.NotFound("No se encontró el cliente o no pertenece a este negocio.");

            // Igual que la reserva web: celular solo en dígitos, correo en minúsculas; al menos uno de los dos
            var nombre = client.Name?.Trim();
            var telefono = Telefonos.Normalizar(client.Phone);
            var correo = client.Email?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(nombre) || nombre.Length < 2)
                return ServiceResult.BadRequest("Escribe el nombre del cliente.");
            if (telefono == null && string.IsNullOrEmpty(correo))
                return ServiceResult.BadRequest("Deja al menos un celular o un correo.");
            if (telefono != null && !Telefonos.Valido(telefono))
                return ServiceResult.BadRequest("El celular debe tener entre 7 y 15 dígitos.");
            if (!string.IsNullOrEmpty(correo) && !NombreUsuario.CorreoValido(correo))
                return ServiceResult.BadRequest("El correo no es válido.");
            if (!Cumpleanos.EsValido(client.BirthDay, client.BirthMonth))
                return ServiceResult.BadRequest(Cumpleanos.Invalido);
            var email = string.IsNullOrEmpty(correo) ? null : correo;

            // Antes comparaba también los teléfonos vacíos (null == null) y chocaba con cualquier cliente sin celular
            if (telefono != null && await _context.Clients.AnyAsync(c => c.BusinessId == client.BusinessId && c.Phone == telefono && c.ClientId != clientId))
                return ServiceResult.Conflict("Ya existe otro cliente con ese celular en este negocio.");
            if (email != null && await _context.Clients.AnyAsync(c => c.BusinessId == client.BusinessId && c.Email == email && c.ClientId != clientId))
                return ServiceResult.Conflict("Ya existe otro cliente con ese correo en este negocio.");

            existingClient.Name = nombre;
            existingClient.Phone = telefono;
            existingClient.Email = email;
            existingClient.Notes = string.IsNullOrWhiteSpace(client.Notes) ? null : client.Notes.Trim();
            existingClient.BirthDay = client.BirthDay;
            existingClient.BirthMonth = client.BirthMonth;

            await _context.SaveChangesAsync();

            _logger.LogInformation("Cliente {ClientId} actualizado.", clientId);
            return ServiceResult.Ok();
        }

        public async Task<ServiceResult<bool>> DeleteClientAsync(Guid clientId, Guid businessId)
        {
            if (businessId == Guid.Empty)
                return ServiceResult.BadRequest("El parámetro 'businessId' es obligatorio.");

            var client = await _context.Clients
                .FirstOrDefaultAsync(c => c.ClientId == clientId && c.BusinessId == businessId);

            if (client == null)
                return ServiceResult.NotFound("No se encontró el cliente o no pertenece a este negocio.");

            _context.Clients.Remove(client);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Cliente {ClientId} eliminado.", clientId);
            return ServiceResult.Ok();
        }
            // ── Pestaña Clientes ──────────────────────────────────────────────────────────────
        // Empresas pequeñas: se traen clientes y turnos del negocio y se agrega en memoria (como StatsService).

        private static readonly string[] Abiertos =
            { AppointmentStatus.Pending, AppointmentStatus.Confirmed, AppointmentStatus.PendingOutOfHours, AppointmentStatus.InProgress };

        private const int DiasNuevo = 30, DiasInactivo = 60, VisitasFrecuente = 3, FaltasAviso = 2;

        private record TurnoMin(Guid AppointmentId, Guid ClientId, Guid UserId, Guid ServiceId, string Status, DateTime Start, decimal? Price, string Source, DateTime CreatedAt);

        // soloStaff: solo los turnos con esa persona (un colaborador ve solo los clientes que atendió y su historial con él)
        private async Task<(List<ClienteListaItemDto> Items, Dictionary<Guid, string> Staff)> ResumenesAsync(Guid businessId, Guid? soloCliente = null, Guid? soloStaff = null)
        {
            var clientes = await _context.Clients.AsNoTracking()
                .Where(c => c.BusinessId == businessId && (soloCliente == null || c.ClientId == soloCliente))
                .Select(c => new { c.ClientId, c.Name, c.Phone, c.Email, c.CreatedAt, Cuenta = c.Email != null || c.PasswordHash != null, c.Blocked, c.BirthDay, c.BirthMonth })
                .ToListAsync();
            var numeros = await NumerosAsync(businessId);
            var turnos = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && (soloCliente == null || a.ClientId == soloCliente) && (soloStaff == null || a.UserId == soloStaff))
                .Select(a => new TurnoMin(a.AppointmentId, a.ClientId, a.UserId, a.serviceId, a.Status, a.DateTimeStart, a.Price, a.Source, a.CreatedAt))
                .ToListAsync();
            var staff = await _context.Users.AsNoTracking().Where(u => u.BusinessId == businessId)
                .ToDictionaryAsync(u => u.UserId, u => u.Name);

            var ahora = DateTime.Now;
            var porCliente = turnos.GroupBy(t => t.ClientId).ToDictionary(g => g.Key, g => g.ToList());
            var items = new List<ClienteListaItemDto>();
            foreach (var c in clientes)
            {
                // Solo quien ha reservado al menos una vez
                if (!porCliente.TryGetValue(c.ClientId, out var ts)) continue;
                var completados = ts.Where(t => t.Status == AppointmentStatus.Completed).ToList();
                var desde = c.CreatedAt ?? ts.Min(t => t.CreatedAt);
                var favorito = ts.Where(t => !AppointmentFreeStatus.All.Contains(t.Status))
                    .GroupBy(t => t.UserId).OrderByDescending(g => g.Count()).Select(g => (Guid?)g.Key).FirstOrDefault();
                items.Add(new ClienteListaItemDto
                {
                    ClientId = c.ClientId,
                    Name = c.Name,
                    Phone = c.Phone,
                    Email = c.Email,
                    Since = desde,
                    HasAccount = c.Cuenta,
                    Blocked = c.Blocked,
                    IsNew = desde >= DateTime.UtcNow.AddDays(-DiasNuevo),
                    Visits = completados.Count,
                    NoShows = ts.Count(t => t.Status == AppointmentStatus.NoShow),
                    Cancelled = ts.Count(t => t.Status == AppointmentStatus.Cancelled),
                    Spent = completados.Sum(t => t.Price ?? 0),
                    LastVisit = completados.Count > 0 ? completados.Max(t => t.Start) : null,
                    NextAppointment = ts.Where(t => Abiertos.Contains(t.Status) && t.Start >= ahora).Select(t => (DateTime?)t.Start).Min(),
                    FavoriteStaff = favorito is Guid f && staff.TryGetValue(f, out var n) ? n : null,
                    FirstSource = ts.OrderBy(t => t.CreatedAt).First().Source,
                    Number = numeros.GetValueOrDefault(c.ClientId),
                    BirthDay = c.BirthDay,
                    BirthMonth = c.BirthMonth,
                    BirthdayInDays = Cumpleanos.DiasPara(c.BirthDay, c.BirthMonth, ahora)
                });
            }
            return (items, staff);
        }

        // Número de cliente: orden de llegada a la empresa (fecha de registro o, en los viejos sin ella, su primer turno),
        // contando a todos los clientes de la empresa. Se calcula, no se guarda: no cambia porque no se borran clientes.
        private async Task<Dictionary<Guid, int>> NumerosAsync(Guid businessId)
        {
            var registros = await _context.Clients.AsNoTracking().Where(c => c.BusinessId == businessId)
                .Select(c => new { c.ClientId, c.CreatedAt }).ToListAsync();
            var primerTurno = await _context.Appointments.AsNoTracking().Where(a => a.BusinessId == businessId)
                .GroupBy(a => a.ClientId).Select(g => new { ClientId = g.Key, Primero = g.Min(a => a.CreatedAt) })
                .ToDictionaryAsync(x => x.ClientId, x => x.Primero);
            return registros
                .OrderBy(c => c.CreatedAt ?? (primerTurno.TryGetValue(c.ClientId, out var p) ? p : DateTime.MaxValue))
                .ThenBy(c => c.ClientId)
                .Select((c, i) => (c.ClientId, Numero: i + 1))
                .ToDictionary(x => x.ClientId, x => x.Numero);
        }

        // Inicio: quién cumple años hoy o en los próximos días (solo clientes con algún turno; con soloStaff, los que
        // atendió esa persona; los bloqueados no)
        public async Task<List<ClienteCumpleDto>> CumpleanosAsync(Guid businessId, int dias, Guid? soloStaff = null)
        {
            dias = Math.Clamp(dias, 0, 31);
            var hoy = DateTime.Today;
            var clientes = await _context.Clients.AsNoTracking()
                .Where(c => c.BusinessId == businessId && !c.Blocked && c.BirthDay != null && c.BirthMonth != null)
                .Select(c => new { c.ClientId, c.Name, c.Phone, c.BirthDay, c.BirthMonth }).ToListAsync();
            var proximos = clientes.Select(c => new { c, En = Cumpleanos.DiasPara(c.BirthDay, c.BirthMonth, hoy) })
                .Where(x => x.En != null && x.En <= dias).ToList();
            if (proximos.Count == 0) return new();
            var ids = proximos.Select(x => x.c.ClientId).ToList();
            var turnos = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && ids.Contains(a.ClientId) && (soloStaff == null || a.UserId == soloStaff))
                .Select(a => new { a.ClientId, a.Status, a.DateTimeStart }).ToListAsync();
            var ahora = DateTime.Now;
            var porCliente = turnos.GroupBy(t => t.ClientId).ToDictionary(g => g.Key, g => g.ToList());
            return proximos.Where(x => porCliente.ContainsKey(x.c.ClientId))
                .Select(x =>
                {
                    var ts = porCliente[x.c.ClientId];
                    var hechos = ts.Where(t => t.Status == AppointmentStatus.Completed).ToList();
                    return new ClienteCumpleDto
                    {
                        ClientId = x.c.ClientId, Name = x.c.Name, Phone = x.c.Phone,
                        BirthDay = x.c.BirthDay!.Value, BirthMonth = x.c.BirthMonth!.Value, InDays = x.En!.Value,
                        Visits = hechos.Count,
                        LastVisit = hechos.Count > 0 ? hechos.Max(t => t.DateTimeStart) : null,
                        NextAppointment = ts.Where(t => Abiertos.Contains(t.Status) && t.DateTimeStart >= ahora).Select(t => (DateTime?)t.DateTimeStart).Min()
                    };
                })
                .OrderBy(x => x.InDays).ThenBy(x => x.Name).ToList();
        }

        private static bool Inactivo(ClienteListaItemDto c) =>
            c.LastVisit != null && c.LastVisit < DateTime.Now.AddDays(-DiasInactivo) && c.NextAppointment == null;

        private static bool EnSegmento(ClienteListaItemDto c, string segmento) => segmento switch
        {
            "nuevos" => c.IsNew,
            "frecuentes" => c.Visits >= VisitasFrecuente,
            "inactivos" => Inactivo(c),
            "cuenta" => c.HasAccount,
            "faltas" => c.NoShows >= FaltasAviso,
            "bloqueados" => c.Blocked,
            "cumple" => c.BirthdayInDays is <= 7,
            _ => true
        };

        private static string SinTildes(string? texto) =>
            new string((texto ?? "").Normalize(System.Text.NormalizationForm.FormD)
                .Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
                .ToArray()).ToLowerInvariant();

        public async Task<ClientesListaDto> ListarAsync(Guid businessId, ClientesFiltroDto f, Guid? soloStaff = null)
        {
            var (todos, _) = await ResumenesAsync(businessId, null, soloStaff);

            // Indicadores y conteos por segmento: sobre todos, no sobre el filtro
            var conVisita = todos.Count(c => c.Visits > 0);
            var recurrentes = todos.Count(c => c.Visits >= 2);
            var resultado = new ClientesListaDto
            {
                Kpis = new ClientesKpisDto
                {
                    Total = todos.Count,
                    NewRecent = todos.Count(c => c.IsNew),
                    WithAccount = todos.Count(c => c.HasAccount),
                    Recurring = recurrentes,
                    RecurringPct = conVisita == 0 ? 0 : (int)Math.Round(100.0 * recurrentes / conVisita),
                    Inactive = todos.Count(Inactivo)
                },
                Segments = new[] { "todos", "nuevos", "frecuentes", "inactivos", "cuenta", "faltas", "bloqueados", "cumple" }
                    .ToDictionary(s => s, s => todos.Count(c => EnSegmento(c, s)))
            };

            IEnumerable<ClienteListaItemDto> q = todos.Where(c => EnSegmento(c, f.Segment ?? "todos"));
            if (f.StaffId is Guid staffId)
            {
                var conEsaPersona = await _context.Appointments.AsNoTracking()
                    .Where(a => a.BusinessId == businessId && a.UserId == staffId).Select(a => a.ClientId).Distinct().ToListAsync();
                var set = conEsaPersona.ToHashSet();
                q = q.Where(c => set.Contains(c.ClientId));
            }
            var texto = SinTildes(f.Q?.Trim());
            if (texto.Length > 0)
            {
                var digitos = Telefonos.Digitos(texto);
                q = q.Where(c => SinTildes(c.Name).Contains(texto) || (c.Email ?? "").Contains(texto)
                    || (digitos.Length >= 3 && (c.Phone ?? "").Contains(digitos)));
            }
            q = (f.Sort ?? "ultima") switch
            {
                "visitas" => q.OrderByDescending(c => c.Visits).ThenBy(c => c.Name),
                "gasto" => q.OrderByDescending(c => c.Spent).ThenBy(c => c.Name),
                "nombre" => q.OrderBy(c => c.Name),
                "recientes" => q.OrderByDescending(c => c.Since),
                "numero" => q.OrderBy(c => c.Number),
                "cumple" => q.OrderBy(c => c.BirthdayInDays ?? int.MaxValue).ThenBy(c => c.Name),
                _ => q.OrderByDescending(c => c.LastVisit ?? c.NextAppointment ?? DateTime.MinValue).ThenBy(c => c.Name)
            };

            var lista = q.ToList();
            var size = Math.Clamp(f.Size, 1, 5000);
            var page = Math.Max(1, f.Page);
            resultado.Total = lista.Count;
            resultado.Items = lista.Skip((page - 1) * size).Take(size).ToList();
            return resultado;
        }

        public async Task<ClienteDetalleDto?> DetalleAsync(Guid businessId, Guid clientId, Guid? soloStaff = null)
        {
            var cliente = await _context.Clients.AsNoTracking()
                .FirstOrDefaultAsync(c => c.ClientId == clientId && c.BusinessId == businessId);
            if (cliente == null) return null;

            var (items, staff) = await ResumenesAsync(businessId, clientId, soloStaff);
            var resumen = items.FirstOrDefault() ?? new ClienteListaItemDto
            {
                ClientId = cliente.ClientId, Name = cliente.Name, Phone = cliente.Phone, Email = cliente.Email,
                Since = cliente.CreatedAt, HasAccount = cliente.Email != null || cliente.PasswordHash != null, Blocked = cliente.Blocked
            };

            var servicios = await _context.Services.AsNoTracking().Where(s => s.BusinessId == businessId)
                .ToDictionaryAsync(s => s.ServiceId, s => s.Name);
            var turnos = await _context.Appointments.AsNoTracking()
                .Where(a => a.BusinessId == businessId && a.ClientId == clientId && (soloStaff == null || a.UserId == soloStaff))
                .OrderByDescending(a => a.DateTimeStart)
                .Select(a => new { a.AppointmentId, a.DateTimeStart, a.serviceId, a.UserId, a.Status, a.Price, a.Source, a.BundleKind, a.GuestName, a.GuestRelation })
                .Take(300).ToListAsync();
            var resenas = await _context.Reviews.AsNoTracking()
                .Where(r => r.BusinessId == businessId && r.ClientId == clientId && (soloStaff == null || r.UserId == soloStaff))
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new { r.Rating, r.Comment, r.Reply, r.CreatedAt, r.UserId, r.ServiceId, r.Hidden })
                .ToListAsync();
            var ultimoAcceso = await _context.ClientSessions.AsNoTracking()
                .Where(s => s.ClientId == clientId).Select(s => (DateTime?)s.LastUsedAt).MaxAsync();

            string Nombre(Dictionary<Guid, string> d, Guid id) => d.TryGetValue(id, out var n) ? n : "—";
            var favoritoServicio = turnos.Where(t => !AppointmentFreeStatus.All.Contains(t.Status))
                .GroupBy(t => t.serviceId).OrderByDescending(g => g.Count()).Select(g => (Guid?)g.Key).FirstOrDefault();

            return new ClienteDetalleDto
            {
                Resumen = resumen,
                Notes = cliente.Notes,
                TermsAcceptedAt = cliente.TermsAcceptedAt,
                BirthDay = cliente.BirthDay,
                BirthMonth = cliente.BirthMonth,
                LastAccess = ultimoAcceso,
                BlockedAt = cliente.BlockedAt,
                BlockedReason = cliente.BlockedReason,
                WhatsAppOptIn = cliente.WhatsAppOptIn,
                WhatsAppOptInAt = cliente.WhatsAppOptInAt,
                WhatsAppOptOutAt = cliente.WhatsAppOptOutAt,
                AverageTicket = resumen.Visits == 0 ? 0 : Math.Round(resumen.Spent / resumen.Visits),
                AverageRating = resenas.Count == 0 ? null : Math.Round(resenas.Average(r => r.Rating), 1),
                FavoriteService = favoritoServicio is Guid fs ? Nombre(servicios, fs) : null,
                History = turnos.Select(t => new ClienteTurnoDto
                {
                    AppointmentId = t.AppointmentId, Start = t.DateTimeStart, Service = Nombre(servicios, t.serviceId),
                    Staff = Nombre(staff, t.UserId), Status = t.Status, Price = t.Price, Source = t.Source, BundleKind = t.BundleKind, GuestName = t.GuestName, GuestRelation = t.GuestRelation
                }).ToList(),
                Reviews = resenas.Select(r => new ClienteResenaDto
                {
                    Rating = r.Rating, Comment = r.Comment, Reply = r.Reply, CreatedAt = r.CreatedAt,
                    Staff = Nombre(staff, r.UserId), Service = Nombre(servicios, r.ServiceId), Hidden = r.Hidden
                }).ToList()
            };
        }

        public async Task<ServiceResult<bool>> BloquearAsync(Guid businessId, Guid clientId, bool bloquear, string? motivo)
        {
            var c = await _context.Clients.FirstOrDefaultAsync(x => x.ClientId == clientId && x.BusinessId == businessId);
            if (c == null) return ServiceResult.NotFound("No se encontró el cliente.");
            c.Blocked = bloquear;
            c.BlockedAt = bloquear ? DateTime.UtcNow : null;
            c.BlockedReason = bloquear && !string.IsNullOrWhiteSpace(motivo) ? motivo.Trim() : null;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Cliente {ClientId} {Accion}.", clientId, bloquear ? "bloqueado" : "desbloqueado");
            return ServiceResult.Ok();
        }

        public async Task<ServiceResult<bool>> ConsentimientoWhatsAppAsync(Guid businessId, Guid clientId, bool autoriza)
        {
            var c = await _context.Clients.FirstOrDefaultAsync(x => x.ClientId == clientId && x.BusinessId == businessId);
            if (c == null) return ServiceResult.NotFound("No se encontró el cliente.");
            if (c.WhatsAppOptIn == autoriza) return ServiceResult.Ok();
            c.WhatsAppOptIn = autoriza;
            if (autoriza) { c.WhatsAppOptInAt = DateTime.UtcNow; c.WhatsAppOptOutAt = null; }
            else c.WhatsAppOptOutAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogInformation("Cliente {ClientId}: WhatsApp {Accion} desde el panel.", clientId, autoriza ? "autorizado" : "dado de baja");
            return ServiceResult.Ok();
        }
    }
}
