using System.Text.Json;

namespace AgendaApp.Middleware
{
    public class ExceptionHandlingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;

        public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (ex.InnerException is MySqlConnector.MySqlException { ErrorCode: MySqlConnector.MySqlErrorCode.DuplicateKeyEntry })
            {
                // Dos peticiones iguales a la vez chocaron con un índice único (p. ej. dos cuadres del mismo día)
                _logger.LogWarning("Registro repetido en {Method} {Path}: {Mensaje}", context.Request.Method, context.Request.Path, ex.InnerException.Message);
                if (context.Response.HasStarted) throw;
                context.Response.ContentType = "application/json";
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    message = "Esa operación ya se había registrado (llegó dos veces). Actualiza la pantalla para ver cómo quedó."
                }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Excepción no manejada en {Method} {Path}", context.Request.Method, context.Request.Path);

                context.Response.ContentType = "application/json";
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;

                var payload = JsonSerializer.Serialize(new
                {
                    message = "Ocurrió un error interno inesperado. Intenta nuevamente más tarde."
                });

                await context.Response.WriteAsync(payload);
            }
        }
    }

    public static class ExceptionHandlingMiddlewareExtensions
    {
        public static IApplicationBuilder UseAppExceptionHandling(this IApplicationBuilder app)
        {
            return app.UseMiddleware<ExceptionHandlingMiddleware>();
        }
    }
}
