using System.Globalization;
using System.Text;
using AgendaApp.Dtos;

namespace AgendaApp.Services
{
    /// <summary>
    /// Turnos para otra persona: el cliente (titular, quien reserva y recibe los avisos) puede reservar para un
    /// acompañante (su mamá, una amiga…). Appointments.GuestName = null es la titular. Los choques del cliente se
    /// revisan por persona: la titular y «Mamá» pueden tener el mismo servicio a la misma hora.
    /// Lógica pura (con pruebas en AcompanantesTests).
    /// </summary>
    public static class Acompanantes
    {
        public const int NombreMin = 2;
        public const int NombreMax = 100;
        public const int MaxAcompanantes = 4;

        // Parentescos que ofrecen los chips (texto libre en "Otro"; no se valida contra la lista)
        public static readonly string[] Parentescos = { "Mamá", "Papá", "Pareja", "Hijo/a", "Hermano/a", "Amigo/a", "Otro" };

        /// <summary>Clave de la persona para comparar turnos del mismo cliente: null = la titular.</summary>
        public static string? Clave(string? guestName)
        {
            if (string.IsNullOrWhiteSpace(guestName)) return null;
            var formD = guestName.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            var espacio = false;
            foreach (var ch in formD)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsWhiteSpace(ch)) { espacio = true; continue; }
                if (espacio && sb.Length > 0) sb.Append(' ');
                espacio = false;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>¿Los dos turnos son de la misma persona del cliente? (los dos de la titular o del mismo acompañante)</summary>
        public static bool MismaPersona(string? a, string? b) => Clave(a) == Clave(b);

        /// <summary>Limpia y valida los datos del acompañante. Devuelve el error o null.</summary>
        public static string? Validar(GuestDto? g)
        {
            if (g == null) return null;
            g.Name = UnEspacio(g.Name);
            g.Relation = string.IsNullOrWhiteSpace(g.Relation) ? null : UnEspacio(g.Relation);
            g.Phone = string.IsNullOrWhiteSpace(g.Phone) ? null : Telefonos.Normalizar(g.Phone);
            if (g.Name.Length < NombreMin) return "Escribe el nombre de la persona que vendrá (o elige quién es).";
            if (g.Name.Length > NombreMax) return $"El nombre puede tener hasta {NombreMax} caracteres.";
            if (g.Relation is { Length: > 30 }) return "El parentesco puede tener hasta 30 caracteres.";
            if (g.Phone != null && !Telefonos.Valido(g.Phone)) return "Revisa el celular de la persona que vendrá.";
            return null;
        }

        /// <summary>«Ana (Mamá)», «Mamá» o «Ana».</summary>
        public static string Texto(string guestName, string? relation) =>
            string.IsNullOrWhiteSpace(relation) || Clave(relation) == Clave(guestName) ? guestName : $"{guestName} ({relation})";

        private static string UnEspacio(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
