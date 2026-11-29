namespace AgendaApp.Services
{
    // Dónde ofrece la web cada experiencia (banderas en PageJson). Las dos se encienden y se ubican por separado.
    public static class LugaresExperiencia
    {
        public const int Banner = 1;       // tarjeta destacada en la página de la empresa
        public const int AlReservar = 2;   // opción al empezar a reservar (paso de elegir servicio)
        public const int AlTerminar = 4;   // en la confirmación de una reserva
        public const int Todos = Banner | AlReservar | AlTerminar;

        // La completa se ofrecía en el banner y al reservar; la compartida, en los tres
        public const int PorDefectoCompleta = Banner | AlReservar;
        public const int PorDefectoCompartida = Todos;

        public static int Limpio(int lugares) => lugares & Todos;
    }
}
