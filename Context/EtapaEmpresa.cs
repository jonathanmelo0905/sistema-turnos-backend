namespace AgendaApp.Context
{
    // Etapa de una empresa aprobada (SuscripcionService):
    // Configuracion (días para dejarla lista, sin cobro) → Prueba (gratis, opcional) → Produccion (corre el plan).
    // Las empresas aprobadas antes de existir las etapas quedaron en Produccion.
    public static class EtapaEmpresa
    {
        public const string Configuracion = "Configuracion";
        public const string Prueba = "Prueba";
        public const string Produccion = "Produccion";

        public const int MaxDiasConfiguracion = 60;
        public const int MaxDiasPrueba = 90;
    }
}
