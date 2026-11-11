using System.Net.Mail;
using System.Text.RegularExpressions;

namespace AgendaApp.Services
{
    // Reglas del usuario con el que se entra al panel (Users.Username) y del correo opcional del equipo.
    public static partial class NombreUsuario
    {
        public const int Minimo = 4;
        public const int Maximo = 30;

        // Minúsculas, números, punto, guion y guion bajo; empieza con letra o número. Sin "@",
        // así el login distingue usuario de correo.
        [GeneratedRegex("^[a-z0-9][a-z0-9._-]*$")]
        private static partial Regex Formato();

        public static string? Normalizar(string? valor) =>
            string.IsNullOrWhiteSpace(valor) ? null : valor.Trim().ToLowerInvariant();

        // Devuelve el mensaje de error o null si es válido (recibe el valor ya normalizado).
        public static string? Validar(string usuario)
        {
            if (usuario.Length < Minimo || usuario.Length > Maximo)
                return $"El usuario debe tener entre {Minimo} y {Maximo} caracteres.";
            if (!Formato().IsMatch(usuario))
                return "El usuario solo puede tener letras minúsculas sin tildes, números, punto, guion y guion bajo, y debe empezar con letra o número.";
            return null;
        }

        public static bool CorreoValido(string correo)
        {
            if (correo.Length > 150 || correo.Contains(' ')) return false;
            return MailAddress.TryCreate(correo, out var m) && m.Address == correo && correo.Contains('.');
        }
    }
}
