namespace AgendaApp.Middleware
{
    // Barreras para las pruebas de carreras y de caídas (Finanzas 2 T2 y T3: scripts/finanzas2/t2-carreras.mjs y
    // t3-idempotencia.mjs). SOLO en Development; en producción el middleware no se registra y nada de esto actúa.
    //  · "X-Prueba-Pausa-Ms: 1500": la petición se detiene ese tiempo en PuntoDePrueba.EsperarAsync(), que las operaciones
    //    de dinero llaman justo antes de guardar (ya validadas y con sus bloqueos tomados). Así otra petición (un cierre)
    //    llega exactamente en el momento crítico y la carrera se reproduce siempre igual.
    //  · "X-Prueba-Caida: antes | despues": IdempotenteFilter corta la conexión sin responder, justo antes o justo después
    //    de confirmar la transacción, como si el servidor se cayera o la red se perdiera (P-16 de la auditoría).
    public static class PuntoDePrueba
    {
        public const string Cabecera = "X-Prueba-Pausa-Ms";
        public const string CabeceraCaida = "X-Prueba-Caida";
        private static readonly AsyncLocal<int> Pausa = new();
        private static readonly AsyncLocal<string?> CaidaPedida = new();

        public static Task EsperarAsync() => Pausa.Value > 0 ? Task.Delay(Pausa.Value) : Task.CompletedTask;

        // "antes", "despues" o null
        public static string? Caida => CaidaPedida.Value;

        public static IApplicationBuilder UsePuntoDePrueba(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
        {
            if (int.TryParse(ctx.Request.Headers[Cabecera], out var ms) && ms > 0)
                Pausa.Value = Math.Min(ms, 10_000);
            var caida = ctx.Request.Headers[CabeceraCaida].ToString();
            if (caida is "antes" or "despues") CaidaPedida.Value = caida;
            await next();
        });
    }
}
