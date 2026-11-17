using System.Globalization;
using System.Text.RegularExpressions;

namespace AgendaApp.Services
{
    // Colores de marca de una empresa (hasta 3: principal, secundario y acento). Hoy se usan en el certificado y la página
    // del regalo; quedan listos para que la web de la empresa use sus colores en una fase futura.
    // Solo el principal es necesario: el secundario (inicio del degradado, más oscuro) y el acento (final del degradado,
    // un tono vecino) se calculan si faltan. Sin principal, el índigo de Azuenda. La misma regla está en el panel
    // (frontend-admin, shared/utils/colores.utils.ts) para la vista previa: si cambia una, cambiar la otra.
    public static class ColoresMarca
    {
        public const string Principal = "#4F46E5";
        public const string Secundario = "#312E81";
        public const string Acento = "#7C3AED";
        public const string TextoClaro = "#FFFFFF";
        public const string TextoOscuro = "#111827";

        public sealed record Tema(string Principal, string Secundario, string Acento, string TextoSobrePrincipal);

        public static bool EsValido(string? c) => c != null && Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$");
        public static string? Normalizar(string? c) => EsValido(c) ? c!.ToUpperInvariant() : null;

        // Los tres colores efectivos. Sin principal: el índigo de Azuenda (los otros dos se ignoran).
        public static Tema Resolver(string? principal, string? secundario, string? acento)
        {
            var p = Normalizar(principal);
            if (p == null) return new Tema(Principal, Secundario, Acento, TextoClaro);
            return new Tema(p, Normalizar(secundario) ?? Oscurecer(p), Normalizar(acento) ?? Vecino(p), TextoSobre(p));
        }

        // Secundario por defecto: el principal mezclado con negro al 40 %
        public static string Oscurecer(string hex) => Mezclar(hex, "#000000", 0.40);

        // Acento por defecto: el tono girado 30° en el círculo de color, un poco más claro
        public static string Vecino(string hex)
        {
            var (h, s, l) = AHsl(hex);
            return DeHsl((h + 30) % 360, s, Math.Min(0.72, l + 0.06));
        }

        // Blanco u oscuro, el que más contraste tenga sobre ese color (WCAG)
        public static string TextoSobre(string hex) =>
            Contraste(hex, TextoClaro) >= Contraste(hex, TextoOscuro) ? TextoClaro : TextoOscuro;

        public static double Contraste(string a, string b)
        {
            double la = Luminancia(a), lb = Luminancia(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static double Luminancia(string hex)
        {
            static double Canal(int v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            var (r, g, b) = Rgb(hex);
            return 0.2126 * Canal(r) + 0.7152 * Canal(g) + 0.0722 * Canal(b);
        }

        public static string Mezclar(string a, string b, double cuanto)
        {
            var (r1, g1, b1) = Rgb(a);
            var (r2, g2, b2) = Rgb(b);
            int M(int x, int y) => (int)Math.Round(x * (1 - cuanto) + y * cuanto);
            return Hex(M(r1, r2), M(g1, g2), M(b1, b2));
        }

        private static (int R, int G, int B) Rgb(string hex) => (
            int.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber),
            int.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber),
            int.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber));

        private static string Hex(int r, int g, int b) => $"#{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";

        private static (double H, double S, double L) AHsl(string hex)
        {
            var (ri, gi, bi) = Rgb(hex);
            double r = ri / 255.0, g = gi / 255.0, b = bi / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double l = (max + min) / 2, d = max - min;
            if (d == 0) return (0, 0, l);
            var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            double h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            return (h * 60, s, l);
        }

        private static string DeHsl(double h, double s, double l)
        {
            double F(double n)
            {
                var k = (n + h / 30) % 12;
                var a = s * Math.Min(l, 1 - l);
                return l - a * Math.Max(-1, Math.Min(k - 3, Math.Min(9 - k, 1)));
            }
            return Hex((int)Math.Round(F(0) * 255), (int)Math.Round(F(8) * 255), (int)Math.Round(F(4) * 255));
        }
    }
}
