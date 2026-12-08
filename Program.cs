using AgendaApp.Authorization;
using AgendaApp.Context;
using AgendaApp.Middleware;
using AgendaApp.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using UserServiceImpl = AgendaApp.Services.UserService;

var builder = WebApplication.CreateBuilder(args);

// Agrega la política de CORS con whitelist explícita de orígenes
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(options =>
{
    options.AddPolicy("AppCorsPolicy", policy =>
    {
        // En Development también se aceptan los fronts abiertos desde la red local (celular, tablet)
        if (builder.Environment.IsDevelopment())
            policy.SetIsOriginAllowed(origen => allowedOrigins.Contains(origen) || EsOrigenRedLocal(origen));
        else
            policy.WithOrigins(allowedOrigins);

        policy
            .AllowAnyMethod()
            .AllowAnyHeader();
    });
});

// Límite de peticiones para la API pública (por IP, ventana de 1 minuto). Valores en "RateLimit:*".
// Los usuarios con sesión (panel del negocio) no se limitan.
var limiteLectura = builder.Configuration.GetValue("RateLimit:LecturaPorMinuto", 120);
var limiteEscritura = builder.Configuration.GetValue("RateLimit:EscrituraPorMinuto", 20);
var limiteAcceso = builder.Configuration.GetValue("RateLimit:AccesoPorMinuto", 20);
builder.Services.AddRateLimiter(options =>
{
    RateLimitPartition<string> PorIp(HttpContext ctx, string politica, int limite) =>
        ctx.User.Identity?.IsAuthenticated == true
            ? RateLimitPartition.GetNoLimiter($"{politica}:sesion")
            : RateLimitPartition.GetFixedWindowLimiter($"{politica}:{ctx.Connection.RemoteIpAddress}", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limite,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });

    options.AddPolicy(RateLimitPolicies.PublicoLectura, ctx => PorIp(ctx, RateLimitPolicies.PublicoLectura, limiteLectura));
    options.AddPolicy(RateLimitPolicies.PublicoEscritura, ctx => PorIp(ctx, RateLimitPolicies.PublicoEscritura, limiteEscritura));
    // Login y refresh: siempre por IP (el refresh llega con el JWT vencido o sin él)
    options.AddPolicy(RateLimitPolicies.Acceso, ctx => RateLimitPartition.GetFixedWindowLimiter(
        $"{RateLimitPolicies.Acceso}:{ctx.Connection.RemoteIpAddress}", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limiteAcceso,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var espera))
            context.HttpContext.Response.Headers.RetryAfter = ((int)espera.TotalSeconds).ToString();
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Hiciste demasiadas solicitudes seguidas. Espera un momento e intenta de nuevo." }, token);
    };
});

// Registrar DbContext
builder.Services.AddDbContext<AgendaProDbContext>(options =>
{
    options.UseMySql(builder.Configuration.GetConnectionString("TurnosConnection"),
    new MySqlServerVersion(new Version(8, 0, 2)));
});

builder.Services.AddHttpClient<ITurnstileService, TurnstileService>();
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserService, UserServiceImpl>();
builder.Services.AddScoped<IClientService, ClientService>();
builder.Services.AddScoped<IServiceService, ServiceService>();
builder.Services.AddScoped<IAppointmentService, AppointmentService>();
builder.Services.AddScoped<IBusinessService, BusinessService>();
builder.Services.AddScoped<IBusinessScheduleService, BusinessScheduleService>();
builder.Services.AddScoped<IPlanService, PlanService>();
builder.Services.AddScoped<ISchedulesService, SchedulesService>();
builder.Services.AddScoped<AlmuerzoService>();
builder.Services.AddScoped<IUserServicesService, UserServicesService>();
builder.Services.AddScoped<ICuposService, CuposService>();
builder.Services.AddScoped<ISuscripcionService, SuscripcionService>();
builder.Services.AddScoped<IPermissionService, PermissionService>();
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<ITimeOffService, TimeOffService>();
builder.Services.AddScoped<IPublicService, PublicService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IStatsService, StatsService>();
builder.Services.AddScoped<AgendaApp.Services.Auditoria.IAuditoria, AgendaApp.Services.Auditoria.Auditoria>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.INominaService, AgendaApp.Services.Contabilidad.NominaService>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.ICajaService, AgendaApp.Services.Contabilidad.CajaService>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IDestinatarios, AgendaApp.Services.Contabilidad.Destinatarios>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IFlujoDinero, AgendaApp.Services.Contabilidad.FlujoDineroService>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IAjustesService, AgendaApp.Services.Contabilidad.AjustesService>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IPeriodosCerrados, AgendaApp.Services.Contabilidad.PeriodosCerrados>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IBloqueoContable, AgendaApp.Services.Contabilidad.BloqueoContable>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.ICierresService, AgendaApp.Services.Contabilidad.CierresService>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IExportacionContable, AgendaApp.Services.Contabilidad.ExportacionContable>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IContabilidadService, AgendaApp.Services.Contabilidad.ContabilidadService>();
builder.Services.AddScoped<AgendaApp.Services.Contabilidad.IAdicionalesService, AgendaApp.Services.Contabilidad.AdicionalesService>();
builder.Services.AddScoped<IValleyService, ValleyService>();
builder.Services.AddScoped<AgendaApp.Services.Promociones.IPromocionesService, AgendaApp.Services.Promociones.PromocionesService>();
builder.Services.AddScoped<AgendaApp.Services.Regalos.ISaldosRegalo, AgendaApp.Services.Regalos.SaldosRegalo>();
builder.Services.AddScoped<AgendaApp.Services.Regalos.ITarjetasRegaloService, AgendaApp.Services.Regalos.TarjetasRegaloService>();
builder.Services.AddScoped<AgendaApp.Services.Regalos.ICertificadoRegalo, AgendaApp.Services.Regalos.CertificadoRegalo>();
// P6: certificados de regalo en PDF. Licencia Community de QuestPDF (gratis para ingresos anuales menores a US$1M)
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
builder.Services.AddHostedService<AgendaApp.Services.Regalos.TarjetasRegaloJob>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IEnvioCorreo, EnvioSmtp>();
builder.Services.AddSingleton<SenalCorreos>();
builder.Services.AddScoped<IColaCorreosService, ColaCorreosService>();
builder.Services.AddHostedService<EmailOutboxJob>();
builder.Services.AddScoped<ICorreoCitasService, CorreoCitasService>();
// WhatsApp (Cloud API de Meta) como segundo canal de avisos de citas. Config solo por variables de entorno
// (WHATSAPP_*, ver OpcionesWhatsApp); por defecto deshabilitado. Los puntos que avisan al cliente llaman a
// INotificadorCitas, que manda el correo y registra el WhatsApp en WhatsAppOutbox (lo envía WhatsAppOutboxJob).
builder.Services.AddSingleton(sp => AgendaApp.Services.WhatsApp.OpcionesWhatsApp.Desde(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<AgendaApp.Services.WhatsApp.SenalWhatsApp>();
builder.Services.AddHttpClient<AgendaApp.Services.WhatsApp.IClienteWhatsApp, AgendaApp.Services.WhatsApp.ClienteWhatsAppCloud>();
builder.Services.AddScoped<AgendaApp.Services.WhatsApp.IWhatsAppCitasService, AgendaApp.Services.WhatsApp.WhatsAppCitasService>();
builder.Services.AddScoped<AgendaApp.Services.WhatsApp.IWhatsAppEquipoService, AgendaApp.Services.WhatsApp.WhatsAppEquipoService>();
builder.Services.AddScoped<AgendaApp.Services.WhatsApp.IColaWhatsAppService, AgendaApp.Services.WhatsApp.ColaWhatsAppService>();
builder.Services.AddScoped<INotificadorCitas, NotificadorCitas>();
builder.Services.AddHostedService<AgendaApp.Services.WhatsApp.WhatsAppOutboxJob>();
builder.Services.AddScoped<IReminderService, ReminderService>();
builder.Services.AddSingleton<IEnlaceFirmado, EnlaceFirmado>();
builder.Services.AddSingleton<IEnlaceAccesoCliente, EnlaceAccesoCliente>();
builder.Services.AddScoped<IConfirmacionAsistencia, ConfirmacionAsistencia>();
builder.Services.AddScoped<IUserPhotoService, UserPhotoService>();
builder.Services.AddScoped<IPerfilService, PerfilService>();
builder.Services.AddScoped<IBusinessImageService, BusinessImageService>();
builder.Services.AddScoped<IPaginaService, PaginaService>();
builder.Services.AddScoped<IFotosTrabajoService, FotosTrabajoService>();
builder.Services.AddScoped<IPublicacionesService, PublicacionesService>();
builder.Services.AddHostedService<PublicacionesJob>();
builder.Services.AddScoped<IPlatformService, PlatformService>();
builder.Services.AddScoped<ISitioService, SitioService>();
builder.Services.AddScoped<IPasswordResetService, PasswordResetService>();
// Archivos subidos: disco local por ahora. Al desplegar, registrar aquí la implementación
// de almacenamiento de objetos (S3/R2/Azure Blob) según "Almacen:Tipo".
builder.Services.AddSingleton<AgendaApp.Services.Almacen.IAlmacenArchivos, AgendaApp.Services.Almacen.AlmacenLocal>();
builder.Services.AddHostedService<ReminderJob>();
builder.Services.AddHostedService<SuscripcionesJob>();
// Finanzas 2 T14: ancla diaria de la bitácora por correo al dueño
builder.Services.AddScoped<AgendaApp.Services.Auditoria.IAnclaAuditoria, AgendaApp.Services.Auditoria.AnclaAuditoria>();
builder.Services.AddHostedService<AgendaApp.Services.Auditoria.AnclaAuditoriaJob>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ITenantGuard, TenantGuard>();
builder.Services.AddScoped<ContactoClienteFilter>();

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IPermissionCache, PermissionCache>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

// Configuraci�n de JWT Authentication
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]))
        };
        // Cada petición con sesión se compara con la base: usuario activo, mismo rol y empresa aprobada
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = SesionVigente.ValidarAsync,
            OnChallenge = SesionVigente.ResponderAsync
        };
    });

builder.Services.AddAuthorization(options =>
{
    foreach (var code in PermissionCodes.Catalog.Keys)
    {
        options.AddPolicy(code, policy => policy.Requirements.Add(new PermissionRequirement(code)));
    }
    // Panel de plataforma: solo operadores
    options.AddPolicy("platform", policy => policy.RequireRole(Roles.PlatformAdmin));
});

// Add services to the container.

builder.Services.AddControllers(o => o.Filters.Add<MensajeErrorFilter>());
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Detrás de un proxy (nginx en Docker) la conexión llega con la IP del proxy: se toma la real de
// X-Forwarded-For, pero solo si viene de una red de confianza ("Proxy:RedesConocidas", p. ej.
// "172.28.0.0/16"). Sin configurar, solo se confía en localhost (valor por defecto de ASP.NET).
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    // nginx agrega la IP con la que le llegó la petición; si antes pasó por otro proxy de la red
    // conocida (Tailscale Funnel entra por la puerta de enlace de Docker), se salta uno más
    options.ForwardLimit = 2;
    foreach (var red in (builder.Configuration["Proxy:RedesConocidas"] ?? "")
                 .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var partes = red.Split('/');
        options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(
            System.Net.IPAddress.Parse(partes[0]), partes.Length > 1 ? int.Parse(partes[1]) : 32));
    }
});

var app = builder.Build();

// Finanzas 2 T14: clave del cifrado del documento y la cuenta de pago (Cifrado:Clave o, si no está, derivada de Jwt:Key)
AgendaApp.Context.DatoPersonal.Configurar(app.Configuration);

if (string.IsNullOrWhiteSpace(app.Configuration["Turnstile:SecretKey"]))
    app.Logger.LogWarning("Captcha desactivado: falta Turnstile:SecretKey. Configurarlo antes de publicar.");

// Producción (Railway): con Db:MigrarAlIniciar=true aplica las migraciones pendientes al arrancar,
// antes que cualquier otra cosa que lea la base
if (app.Configuration.GetValue<bool>("Db:MigrarAlIniciar") && !args.Contains("crear-operador") && !args.Contains("probar-correo")
    && !args.Contains("revisar-contabilidad") && !args.Contains("limpiar-local"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AgendaProDbContext>();
    var pendientes = db.Database.GetPendingMigrations().ToList();
    if (pendientes.Count > 0)
    {
        app.Logger.LogInformation("Aplicando {N} migración(es): {Lista}", pendientes.Count, string.Join(", ", pendientes));
        db.Database.Migrate();
    }
}

// "dotnet AgendaApp.dll revisar-contabilidad [--salida <archivo>]": solo lee y termina (docs/FINANZAS.md, F0).
// Va antes de todo lo que escribe al arrancar (direcciones y fusión de clientes) y no aplica migraciones.
if (args.Contains("revisar-contabilidad"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AgendaProDbContext>();
    var pendientes = db.Database.GetPendingMigrations().ToList();
    // Con migraciones pendientes (p. ej. la huella "antes" de un despliegue) se revisa igual, sin la bitácora
    if (pendientes.Count > 0)
        Console.Error.WriteLine($"Aviso: la base tiene {pendientes.Count} migración(es) pendiente(s) ({string.Join(", ", pendientes)}): no se revisa la bitácora.");
    Environment.ExitCode = await AgendaApp.Services.Contabilidad.RevisionContable.RunAsync(db, args, conBitacora: pendientes.Count == 0);
    return;
}

// Empresas sin dirección pública (creadas antes de la Fase 4) reciben una
using (var scope = app.Services.CreateScope())
{
    await SlugHelper.BackfillAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>());
}

// Clientes con el celular y el correo en la regla única, y repetidos fusionados (idempotente).
// "revisar-clientes" solo cuenta lo que haría y termina.
using (var scope = app.Services.CreateScope())
{
    var soloRevisar = args.Contains("revisar-clientes");
    await ClientesFusion.RunAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Clientes"), escribir: !soloRevisar);
    if (soloRevisar) return;
}

// Finanzas 2 T14: documento y cuenta en texto plano → cifrados; copias de cierres → enmascaradas (idempotente)
using (var scope = app.Services.CreateScope())
{
    await AgendaApp.Services.Auditoria.DatosPersonalesCifrado.RunAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatosPersonales"));
}

// Solo desarrollo: "dotnet run -- seed-historial" genera historial demo y termina
if (args.Contains("seed-historial") && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    await DemoHistorySeeder.RunAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Seed"));
    return;
}

// Solo desarrollo: "dotnet run -- limpiar-local --conservar "A|B" [--confirmar]" deja la base local limpia (Services/LimpiezaLocal.cs)
if (args.Contains("limpiar-local") && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    Environment.ExitCode = await LimpiezaLocal.RunAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Limpieza"), args);
    return;
}

// Solo desarrollo: "dotnet run -- seed-contable [yyyy-MM-dd]" llena la Barbería Demo recién creada con un periodo contable
// coherente hasta hoy, sin cierres, con la caja de hoy abierta (Services/DemoContableSeeder.cs)
if (args.Contains("seed-contable") && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var texto = args.ElementAtOrDefault(Array.IndexOf(args, "seed-contable") + 1);
    DateTime? desde = DateTime.TryParse(texto, out var f) ? f.Date : null;
    await DemoContableSeeder.RunAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Seed"), desde);
    return;
}

// Solo desarrollo: "dotnet run -- seed-sin-cobro [n]" repone turnos atendidos sin cobro en la Barbería Demo (para las pruebas)
if (args.Contains("seed-sin-cobro") && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var n = int.TryParse(args.ElementAtOrDefault(Array.IndexOf(args, "seed-sin-cobro") + 1), out var cuantos) ? cuantos : 12;
    await DemoHistorySeeder.SinCobroAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Seed"), n);
    return;
}

// Solo desarrollo: "dotnet run -- seed-en-curso [minutosAtras] [duracion] [Confirmed]" crea un turno de hoy ya en atención en la
// Barbería Demo e imprime "TURNO=<id>" (prueba scripts/mejoras/fin-anticipado.mjs)
if (args.Contains("seed-en-curso") && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var i = Array.IndexOf(args, "seed-en-curso");
    var atras = int.TryParse(args.ElementAtOrDefault(i + 1), out var at) ? at : 10;
    var duracion = int.TryParse(args.ElementAtOrDefault(i + 2), out var du) ? du : 60;
    var estado = args.ElementAtOrDefault(i + 3) == AppointmentStatus.Confirmed ? AppointmentStatus.Confirmed : AppointmentStatus.InProgress;
    var id = await DemoHistorySeeder.EnCursoAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Seed"), atras, duracion, estado);
    Console.WriteLine(id is Guid g ? $"TURNO={g}" : "TURNO=");
    return;
}

// Solo desarrollo: "dotnet run -- seed-atrasado [dias] [Pending|Confirmed|InProgress|Completed] [usuario]" crea un turno de hace
// N días sin cerrar en la Barbería Demo e imprime "TURNO=<id>" y "USUARIO=<id>" (prueba scripts/mejoras/turnos-sin-cerrar.mjs)
if (args.Contains("seed-atrasado") && app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var i = Array.IndexOf(args, "seed-atrasado");
    var dias = int.TryParse(args.ElementAtOrDefault(i + 1), out var d) ? d : 1;
    var pedido = args.ElementAtOrDefault(i + 2);
    var estado = pedido is AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.InProgress or AppointmentStatus.Completed
        ? pedido : AppointmentStatus.Confirmed;
    var r = await DemoHistorySeeder.AtrasadoAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Seed"), dias, estado, args.ElementAtOrDefault(i + 3));
    Console.WriteLine(r is { } t ? $"TURNO={t.Turno} USUARIO={t.Usuario}" : "TURNO=");
    return;
}

// "dotnet run -- crear-operador <correo> <contraseña> [nombre]" crea un operador de plataforma y termina
if (args.Contains("crear-operador"))
{
    using var scope = app.Services.CreateScope();
    Environment.ExitCode = await OperadorSeeder.RunAsync(scope.ServiceProvider.GetRequiredService<AgendaProDbContext>(),
        scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Operador"), args);
    return;
}

// "dotnet AgendaApp.dll probar-correo <destino>" envía un correo de prueba con la configuración SMTP actual y termina
// (directo, sin pasar por la cola)
var iProbar = Array.IndexOf(args, "probar-correo");
if (iProbar >= 0)
{
    if (iProbar + 1 >= args.Length) { Console.Error.WriteLine("Uso: probar-correo <destino>"); Environment.ExitCode = 1; return; }
    var destino = args[iProbar + 1];
    using var scope = app.Services.CreateScope();
    try
    {
        var dePlataforma = args.Length > iProbar + 2 && args[iProbar + 2] == "plataforma";
        await scope.ServiceProvider.GetRequiredService<IEnvioCorreo>().EnviarAsync(destino, "Prueba de correo · SistemaTurnos",
            $"<p>Si lees esto, el envío de correos de SistemaTurnos funciona ({app.Environment.EnvironmentName}, {DateTime.Now:yyyy-MM-dd HH:mm}).</p>",
            null, null, dePlataforma ? EmailSenders.Plataforma : null);
        var desde = dePlataforma && !string.IsNullOrWhiteSpace(app.Configuration["Smtp:FromPlataforma"])
            ? app.Configuration["Smtp:FromPlataforma"] : app.Configuration["Smtp:From"];
        Console.WriteLine($"Correo de prueba enviado a {destino} desde {desde}");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"No se pudo enviar: {ex.GetType().Name}: {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Primero de todo: el límite de peticiones y los logs ya ven la IP real
app.UseForwardedHeaders();
app.UseAppExceptionHandling();

// En Development no se redirige: el celular entra por http (puerto 5232), sin el certificado de localhost
if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();
app.UseCors("AppCorsPolicy");
// Archivos de AlmacenLocal (fotos del personal) en /archivos. Se crea la carpeta para
// que se sirva aunque aún no se haya subido nada.
var carpetaArchivos = Path.Combine(app.Environment.ContentRootPath, "wwwroot", "archivos");
Directory.CreateDirectory(carpetaArchivos);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(carpetaArchivos),
    RequestPath = "/archivos",
    OnPrepareResponse = ctx =>
    {
        // El navegador no adivina el tipo: una imagen nunca se interpreta como HTML o script
        ctx.Context.Response.Headers.XContentTypeOptions = "nosniff";
        // Cada imagen nueva se guarda con otro nombre (marca de tiempo), así que un archivo nunca
        // cambia: el navegador lo guarda un año y no lo vuelve a pedir
        ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
    }
});
// Barrera de las pruebas de carreras (solo Development; ver Middleware/PuntoDePrueba.cs)
if (app.Environment.IsDevelopment()) app.UsePuntoDePrueba();
app.UseAuthentication();
// 🔒 Aislamiento multiempresa (Finanzas 2 T4): con sesión del personal, toda consulta de una entidad con BusinessId
// queda limitada a la empresa del token (AgendaProDbContext.EmpresaActual). El operador de la plataforma, la API
// pública y lo anónimo siguen sin filtro (trabajan con varias empresas a propósito).
app.Use(async (ctx, next) =>
{
    var u = ctx.User;
    if (u.Identity?.IsAuthenticated == true && u.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value != Roles.PlatformAdmin
        && Guid.TryParse(u.FindFirst("BusinessId")?.Value, out var empresa) && empresa != Guid.Empty)
        ctx.RequestServices.GetRequiredService<AgendaProDbContext>().EmpresaActual = empresa;
    await next();
});
app.UseRateLimiter();
app.UseAuthorization(); 

app.MapControllers();

// Salud para Railway (y monitoreo): 200 si la API responde y llega a la base
app.MapGet("/health", async (AgendaProDbContext db) =>
    await db.Database.CanConnectAsync() ? Results.Ok(new { ok = true }) : Results.StatusCode(503))
    .AllowAnonymous();

app.Run();


// Origen http(s) de una IP privada (192.168.x.x, 10.x.x.x, 172.16-31.x.x)
static bool EsOrigenRedLocal(string origen)
{
    if (!Uri.TryCreate(origen, UriKind.Absolute, out var uri) ||
        !System.Net.IPAddress.TryParse(uri.Host, out var ip)) return false;
    var b = ip.GetAddressBytes();
    return b.Length == 4 && (b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31));
}
