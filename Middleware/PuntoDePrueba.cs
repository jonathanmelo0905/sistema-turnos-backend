namespace AgendaApp.Middleware
{
    // Barrera para las pruebas de carreras (Finanzas 2 T2, scripts/finanzas2/t2-carreras.mjs). SOLO en Development:
    // una petición con la cabecera "X-Prueba-Pausa-Ms: 1500" se detiene ese tiempo en PuntoDePrueba.EsperarAsync(),
    // que las operaciones de dinero llaman justo antes de guardar (ya validadas y con sus bloqueos tomados).
    // Así otra petición (un cierre de caja o de periodo) llega exactamente en el momento crítico y la carrera se reproduce
    // siempre igual. En producción el middleware no se registra y EsperarAsync no hace nada.
    public static class PuntoDePrueba
    {
        public const string Cabecera = "X-Prueba-Pausa-Ms";
        private static readonly AsyncLocal<int> Pausa = new();

        public static Task EsperarAsync() => Pausa.Value > 0 ? Task.Delay(Pausa.Value) : Task.CompletedTask;

        public static IApplicationBuilder UsePuntoDePrueba(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
        {
            if (int.TryParse(ctx.Request.Headers[Cabecera], out var ms) && ms > 0)
                Pausa.Value = Math.Min(ms, 10_000);
            await next();
        });
    }
}
