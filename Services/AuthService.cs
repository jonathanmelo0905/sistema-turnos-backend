using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace AgendaApp.Services
{
    public class AuthService : IAuthService
    {
        private readonly AgendaProDbContext _context;
        private readonly IConfiguration _config;
        private readonly ILogger<AuthService> _logger;
        private readonly IEmailService _email;

        public AuthService(AgendaProDbContext context, IConfiguration config, ILogger<AuthService> logger, IEmailService email)
        {
            _context = context;
            _config = config;
            _logger = logger;
            _email = email;
        }

        // Registro desde /registro: la empresa queda Pending hasta que el operador la apruebe (T9)
        public async Task<ServiceResult<RegisterBusinessResultDto>> RegisterBusinessAsync(RegisterBusinessDto dto)
        {
            if (!dto.AcceptTerms)
                return ServiceResult<RegisterBusinessResultDto>.BadRequest("Acepta los términos y la política de privacidad para enviar la solicitud.");

            var pruebaPlan = await _context.Plans.Where(p => p.PlanId == dto.PlanId && p.Active && p.IsPublic).Select(p => (int?)p.TrialDays).FirstOrDefaultAsync();
            if (pruebaPlan == null)
                return ServiceResult<RegisterBusinessResultDto>.BadRequest("Elige uno de los planes disponibles.");

            if (!BillingCycles.EsValido(dto.BillingCycle))
                return ServiceResult<RegisterBusinessResultDto>.BadRequest("Elige pago mensual o anual.");

            var correoEmpresa = dto.BusinessEmail.Trim().ToLowerInvariant();
            var correoDueno = dto.AdminEmail.Trim().ToLowerInvariant();

            if (await _context.Businesses.AnyAsync(b => b.Email == correoEmpresa))
                return ServiceResult<RegisterBusinessResultDto>.Conflict("Ya hay una empresa registrada con ese correo. Si es la tuya, inicia sesión.");

            if (await _context.Users.AnyAsync(u => u.Email == correoDueno))
                return ServiceResult<RegisterBusinessResultDto>.Conflict("Ya hay una cuenta con tu correo. Inicia sesión o usa otro correo.");

            var business = new Business
            {
                BusinessId = Guid.NewGuid(),
                Name = dto.BusinessName.Trim(),
                Email = correoEmpresa,
                Phone = string.IsNullOrWhiteSpace(dto.Phone) ? null : dto.Phone.Trim(),
                Address = string.IsNullOrWhiteSpace(dto.Address) ? null : dto.Address.Trim(),
                PlanId = dto.PlanId,
                BillingCycle = dto.BillingCycle,
                TrialRequested = dto.TrialRequested && pruebaPlan > 0,
                Stage = EtapaEmpresa.Configuracion,
                Slug = await SlugHelper.UniqueAsync(_context, dto.BusinessName),
                Status = BusinessStatus.Pending,
                TermsAcceptedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };

            var user = new User
            {
                UserId = Guid.NewGuid(),
                BusinessId = business.BusinessId,
                Name = dto.AdminName.Trim(),
                Email = correoDueno,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
                Role = Roles.Owner,
                CreatedAt = DateTime.UtcNow,
                Business = business
            };

            business.OwnerUserId = user.UserId;   // propietario principal
            _context.Businesses.Add(business);
            _context.Users.Add(user);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Negocio {BusinessId} y usuario admin {UserId} registrados (pendiente de aprobación).", business.BusinessId, user.UserId);
            await AvisarRegistroAsync(business, user);

            return ServiceResult<RegisterBusinessResultDto>.Ok(new RegisterBusinessResultDto
            {
                BusinessId = business.BusinessId,
                UserId = user.UserId
            });
        }

        private Task<string?> EstadoEmpresaAsync(Guid businessId) =>
            _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.Status).FirstOrDefaultAsync();

        // El operador vive en la empresa interna (Status Internal) y entra aunque no esté "Approved"
        private static bool EsOperador(User u, string? estado) => u.Role == Roles.PlatformAdmin && estado == BusinessStatus.Internal;

        private static string MensajeEstado(string? estado) => estado switch
        {
            BusinessStatus.Pending => "Tu empresa está en revisión. Te avisaremos por correo cuando la aprobemos (normalmente en menos de un día hábil).",
            BusinessStatus.Rejected => "La solicitud de tu empresa no fue aprobada. Revisa el correo que te enviamos o escríbenos para más información.",
            _ => "No encontramos tu empresa. Escríbenos para revisarlo."
        };

        // Correos del registro: al dueño ("recibimos tu solicitud") y al operador. Nunca interrumpen el registro
        private async Task AvisarRegistroAsync(Business b, User dueno)
        {
            static string H(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
            string Caja(string titulo, string cuerpo) => $"""
                <div style="font-family:Segoe UI,Arial,sans-serif;max-width:520px;margin:0 auto;padding:28px;color:#0f172a">
                  <h2 style="margin:0 0 12px;color:#4f46e5">{titulo}</h2>
                  {cuerpo}
                  <p style="margin:24px 0 0;font-size:12px;color:#64748b">Azuenda · Agenda en línea para tu negocio</p>
                </div>
                """;

            try
            {
                var nombre = dueno.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                await _email.SendAsync(dueno.Email!, "Recibimos la solicitud de " + b.Name, Caja("Recibimos tu solicitud",
                    $"""
                    <p>Hola {H(nombre)}, gracias por registrar <strong>{H(b.Name)}</strong>.</p>
                    <p>Vamos a revisar los datos y te escribiremos a este correo cuando la empresa esté aprobada, normalmente en menos de un día hábil.
                    Desde ese momento podrás entrar al panel con <strong>{H(dueno.Email)}</strong> y la contraseña que elegiste.</p>
                    """), remitente: EmailSenders.Plataforma);
            }
            catch (Exception ex) { _logger.LogError(ex, "No se pudo enviar el correo de registro al dueño {UserId}.", dueno.UserId); }

            var operador = _config["Plataforma:CorreoOperador"] ?? _config["Smtp:From"];
            if (string.IsNullOrWhiteSpace(operador)) return;
            try
            {
                await _email.SendAsync(operador, "Nueva empresa por aprobar: " + b.Name, Caja("Nueva empresa por aprobar",
                    $"""
                    <p><strong>{H(b.Name)}</strong> · {H(b.Email)}{(b.Phone != null ? " · " + H(b.Phone) : "")}</p>
                    <p>Dirección: {H(b.Address ?? "—")}</p>
                    <p>Dueño: {H(dueno.Name)} · {H(dueno.Email)}</p>
                    <p>Apruébala o recházala desde el panel de plataforma.</p>
                    """), remitente: EmailSenders.Plataforma);
            }
            catch (Exception ex) { _logger.LogError(ex, "No se pudo avisar al operador del registro de {BusinessId}.", b.BusinessId); }
        }

        // Desde el 5.º intento fallido seguido la cuenta espera 1, 2, 4, 8 y luego 15 minutos como máximo.
        private const int IntentosAntesDeBloquear = 5;
        private const int BloqueoMaximoMinutos = 15;

        // Hash ficticio con el mismo costo que los reales: si el correo no existe se verifica contra él
        // para que la respuesta tarde lo mismo y no revele qué correos son del personal.
        private static readonly string HashFicticio = BCrypt.Net.BCrypt.HashPassword("hash-ficticio-" + Guid.NewGuid());

        private static int MinutosDeBloqueo(int fallidos) =>
            Math.Min(BloqueoMaximoMinutos, 1 << Math.Min(fallidos - IntentosAntesDeBloquear, 4));

        private static ServiceResult<AuthResponseDto> Bloqueada(DateTime hasta)
        {
            var segundos = Math.Max(1, (int)Math.Ceiling((hasta - DateTime.UtcNow).TotalSeconds));
            var minutos = (int)Math.Ceiling(segundos / 60.0);
            var espera = minutos <= 1 ? "1 minuto" : $"{minutos} minutos";
            return ServiceResult<AuthResponseDto>.TooManyRequests(
                $"Por seguridad pausamos el acceso a esta cuenta tras varios intentos fallidos. Intenta de nuevo en {espera}.", segundos);
        }

        public async Task<ServiceResult<AuthResponseDto>> LoginAsync(LoginDto dto)
        {
            // Usuario o correo: el usuario nunca lleva "@", así se sabe por cuál buscar
            var acceso = (dto.Usuario ?? dto.Email ?? "").Trim().ToLowerInvariant();
            var user = acceso.Length == 0 ? null : acceso.Contains('@')
                ? await _context.Users.FirstOrDefaultAsync(u => u.Email == acceso)
                : await _context.Users.FirstOrDefaultAsync(u => u.Username == acceso);

            if (user?.LockedUntil is DateTime hasta && hasta > DateTime.UtcNow)
            {
                _logger.LogWarning("Login de {UserId} rechazado: cuenta en pausa hasta {Hasta:u}.", user.UserId, hasta);
                return Bloqueada(hasta);
            }

            var claveOk = BCrypt.Net.BCrypt.Verify(dto.Password ?? "", user?.PasswordHash ?? HashFicticio);
            if (user == null || !claveOk)
            {
                _logger.LogWarning("Intento de login fallido para {Acceso}.", acceso);
                if (user == null)
                    return ServiceResult<AuthResponseDto>.Unauthorized("Usuario o contraseña incorrectos");

                user.FailedLogins++;
                if (user.FailedLogins >= IntentosAntesDeBloquear)
                {
                    user.LockedUntil = DateTime.UtcNow.AddMinutes(MinutosDeBloqueo(user.FailedLogins));
                    await _context.SaveChangesAsync();
                    _logger.LogWarning("Cuenta {UserId} en pausa hasta {Hasta:u} tras {Fallidos} intentos fallidos.", user.UserId, user.LockedUntil, user.FailedLogins);
                    return Bloqueada(user.LockedUntil.Value);
                }
                await _context.SaveChangesAsync();
                var quedan = IntentosAntesDeBloquear - user.FailedLogins;
                var textoQuedan = quedan == 1 ? "Te queda 1 intento" : $"Te quedan {quedan} intentos";
                return ServiceResult<AuthResponseDto>.Unauthorized(quedan <= 2
                    ? $"Usuario o contraseña incorrectos. {textoQuedan} antes de que pausemos el acceso unos minutos."
                    : "Usuario o contraseña incorrectos");
            }

            if (user.FailedLogins != 0 || user.LockedUntil != null)
            {
                user.FailedLogins = 0;
                user.LockedUntil = null;
                await _context.SaveChangesAsync();
            }

            if (!user.Active)
            {
                _logger.LogWarning("Intento de login de usuario inactivo {UserId}.", user.UserId);
                return ServiceResult<AuthResponseDto>.Unauthorized("Tu usuario está inactivo. Habla con el administrador de tu empresa.");
            }

            var estado = await EstadoEmpresaAsync(user.BusinessId);
            if (estado != BusinessStatus.Approved && !EsOperador(user, estado))
            {
                _logger.LogWarning("Login de {UserId} con empresa en estado {Estado}.", user.UserId, estado);
                return ServiceResult<AuthResponseDto>.Unauthorized(MensajeEstado(estado));
            }

            var token = GenerateJwtToken(user);
            var refreshToken = await CreateRefreshTokenAsync(user);

            _logger.LogInformation("Login exitoso para usuario {UserId}.", user.UserId);

            return ServiceResult<AuthResponseDto>.Ok(new AuthResponseDto
            {
                Token = token,
                Name = user.Name,
                Username = user.Username,
                Email = user.Email,
                Role = user.Role,
                BusinessId = user.BusinessId,
                UserId = user.UserId,
                RefreshToken = refreshToken.Valor,
                RefreshTokenExpiration = refreshToken.Expiration
            });
        }

        public async Task<ServiceResult<RefreshResultDto>> RefreshTokenAsync(string refreshToken)
        {
            var hash = HashToken(refreshToken);
            var existingToken = await _context.RefreshTokens
                .Include(r => r.User)
                .FirstOrDefaultAsync(r => r.Token == hash && !r.Revoked);

            if (existingToken == null || existingToken.Expiration < DateTime.UtcNow || !existingToken.User.Active
                || await EstadoEmpresaAsync(existingToken.User.BusinessId) is var estado
                   && estado != BusinessStatus.Approved && !EsOperador(existingToken.User, estado))
            {
                _logger.LogWarning("Intento de refresh con token inválido o expirado.");
                return ServiceResult<RefreshResultDto>.Unauthorized("Refresh token inválido o expirado.");
            }

            var newJwt = GenerateJwtToken(existingToken.User);
            var newRefresh = await CreateRefreshTokenAsync(existingToken.User);

            existingToken.Revoked = true;
            _context.RefreshTokens.Update(existingToken);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Refresh token rotado para usuario {UserId}.", existingToken.UserId);

            return ServiceResult<RefreshResultDto>.Ok(new RefreshResultDto
            {
                Token = newJwt,
                RefreshToken = newRefresh.Valor,
                RefreshTokenExpiration = newRefresh.Expiration
            });
        }

        // Solo revoca refresh tokens del propio usuario: con el de otro responde igual que si no existiera
        public async Task<ServiceResult<bool>> LogoutAsync(Guid userId, string refreshToken)
        {
            var hash = HashToken(refreshToken);
            var token = await _context.RefreshTokens.FirstOrDefaultAsync(r => r.Token == hash && r.UserId == userId);
            if (token == null)
                return ServiceResult.NotFound("Refresh token no encontrado.");

            token.Revoked = true;
            _context.RefreshTokens.Update(token);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Logout: refresh token revocado para usuario {UserId}.", token.UserId);
            return ServiceResult.Ok();
        }

        private string GenerateJwtToken(User user)
        {
            var claims = new List<Claim>
            {
                new Claim(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("BusinessId", user.BusinessId.ToString())
            };
            // El correo es opcional para el equipo: el claim solo va si existe (nadie lo lee)
            if (!string.IsNullOrEmpty(user.Email))
                claims.Add(new Claim(JwtRegisteredClaimNames.Email, user.Email));

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer: _config["Jwt:Issuer"],
                audience: _config["Jwt:Audience"],
                claims: claims,
                expires: DateTime.UtcNow.AddHours(2),
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        internal static string HashToken(string? token) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""))).ToLowerInvariant();

        // En la base queda solo el hash; el valor (32 bytes aleatorios) se entrega una vez al cliente
        private async Task<(string Valor, DateTime Expiration)> CreateRefreshTokenAsync(User user)
        {
            var valor = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var refresh = new RefreshToken
            {
                TokenId = Guid.NewGuid(),
                UserId = user.UserId,
                Token = HashToken(valor),
                Expiration = DateTime.UtcNow.AddDays(7),
                Revoked = false
            };

            _context.RefreshTokens.Add(refresh);
            await _context.SaveChangesAsync();

            return (valor, refresh.Expiration);
        }
    }
}
