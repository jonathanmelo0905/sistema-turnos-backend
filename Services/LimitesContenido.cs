namespace AgendaApp.Services
{
    // Topes de contenido de la página de cada empresa, en un solo lugar (docs/IDEA-MIS-TRABAJOS.md, etapa 2).
    // Iguales para todas las empresas y todos los planes de suscripción (decisión del usuario, 2026-11-19); los
    // "planes de espacio" los ampliarán más adelante desde aquí.
    public static class LimitesContenido
    {
        // Fotos de «Su trabajo» por persona del equipo
        public const int FotosTrabajoPorPersona = 7;

        // Fotos de la Galería de la empresa
        public const int FotosGaleria = 15;
    }
}
