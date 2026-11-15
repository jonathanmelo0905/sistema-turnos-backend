namespace AgendaApp.Services.Contabilidad
{
    // T13 (REGLAS-CONTABLES §3.2, AZ-022, P-19): el precio de una cita es el congelado al reservar. Nunca se usa el precio
    // actual del catálogo como respaldo: si falta (Price nulo) es "precio histórico no disponible", cuenta como 0 en
    // las cifras y el turno no se cobra ni se modifica; si hay que reconocer un ingreso, va como ajuste de ingreso (T10).
    public static class PrecioHistorico
    {
        public const string NoDisponible =
            "Este turno no tiene precio histórico (precio histórico no disponible) y no se usa el precio actual del catálogo. " +
            "Si hay que reconocer ese ingreso, regístralo como ajuste de ingreso.";
    }
}
