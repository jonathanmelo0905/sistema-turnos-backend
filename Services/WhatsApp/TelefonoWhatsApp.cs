namespace AgendaApp.Services.WhatsApp
{
    // Celular colombiano en E.164 para WhatsApp: +57 seguido de 10 dígitos que empiezan por 3.
    // Acepta lo guardado (10 dígitos, ver Telefonos.Normalizar) y también 57…, +57… o 0057… (12 dígitos con 573).
    // Lo que no sea un celular colombiano válido (fijos, extranjeros, incompletos) devuelve null y se omite.
    public static class TelefonoWhatsApp
    {
        public static string? E164(string? telefono)
        {
            if (string.IsNullOrWhiteSpace(telefono)) return null;
            var d = new string(telefono.Where(char.IsAsciiDigit).ToArray());
            if (d.StartsWith("00")) d = d[2..];
            if (d.Length == 12 && d.StartsWith("573")) d = d[2..];
            return d.Length == 10 && d[0] == '3' ? "+57" + d : null;
        }

        // Para los logs: solo los 4 últimos dígitos
        public static string Enmascarar(string? numero)
        {
            if (string.IsNullOrWhiteSpace(numero)) return "(sin número)";
            var d = new string(numero.Where(char.IsAsciiDigit).ToArray());
            return d.Length <= 4 ? "***" : "***" + d[^4..];
        }
    }
}
