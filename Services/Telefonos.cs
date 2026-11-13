namespace AgendaApp.Services
{
    // Única regla para guardar y comparar celulares de clientes (cuenta fácil T1).
    // Solo dígitos y, para Colombia, sin el indicativo: "+57 300 123 4567", "573001234567",
    // "0057 3001234567" y "300-123-4567" quedan todos en "3001234567". Otros países conservan sus dígitos.
    public static class Telefonos
    {
        public const int MinDigitos = 7;
        public const int MaxDigitos = 15;

        // null si no queda ningún dígito
        public static string? Normalizar(string? texto)
        {
            var d = new string((texto ?? "").Where(char.IsDigit).ToArray());
            if (d.StartsWith("00")) d = d[2..];
            if (d.Length == 12 && d.StartsWith("57")) d = d[2..];
            return d.Length == 0 ? null : d;
        }

        // Normalizado, sin null (para búsquedas parciales)
        public static string Digitos(string? texto) => Normalizar(texto) ?? "";

        public static bool Valido(string? normalizado) =>
            normalizado != null && normalizado.Length >= MinDigitos && normalizado.Length <= MaxDigitos;
    }
}
