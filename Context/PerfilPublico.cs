namespace AgendaApp.Context
{
    // Reglas del perfil público de cada persona del equipo (descripción, apodo y etiqueta del dueño):
    // las comparten Equipo (UserService) y Mi perfil (PerfilService).
    public static class PerfilPublico
    {
        public const int MaxBio = 400;
        public const int MaxApodo = 30;
        public const int MaxEtiqueta = 40;

        private static readonly char[] Comillas = { '"', '\'', '«', '»', '“', '”', '‘', '’' };

        // null = no cambia (se devuelve el actual); "" o espacios = se quita. El apodo se guarda sin comillas:
        // las pone la vista («Juancho»).
        public static string? Normalizar(string? valor, string? actual, bool esApodo = false)
        {
            if (valor == null) return actual;
            var limpio = valor.Replace("\r\n", "\n").Trim();
            if (esApodo) limpio = limpio.Trim(Comillas).Trim();
            return limpio.Length == 0 ? null : limpio;
        }

        // Mensaje de error o null si todo cabe
        public static string? Validar(string? bio, string? apodo, string? etiqueta)
        {
            if (bio != null && bio.Length > MaxBio) return $"La descripción admite hasta {MaxBio} caracteres.";
            if (apodo != null && apodo.Length > MaxApodo) return $"El apodo admite hasta {MaxApodo} caracteres.";
            if (apodo != null && apodo.Contains('\n')) return "El apodo va en una sola línea.";
            if (etiqueta != null && etiqueta.Length > MaxEtiqueta) return $"La etiqueta admite hasta {MaxEtiqueta} caracteres.";
            if (etiqueta != null && etiqueta.Contains('\n')) return "La etiqueta va en una sola línea.";
            return null;
        }
    }
}
