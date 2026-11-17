using System.Globalization;
using AgendaApp.Context;
using AgendaApp.Services.Almacen;
using AgendaApp.Services.Contabilidad;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AgendaApp.Services.Regalos
{
    // P6 (docs/PROMOCIONES.md §C): certificado de la tarjeta de regalo en PDF (A5 horizontal, una página por tarjeta) con
    // el QR que lleva a la página pública del regalo ({App:ClienteUrl}/{slug}/regalo/{code}). Tres plantillas: Moderna (por
    // defecto), Clasica y Minimal; los colores son el de la tarjeta (con los otros dos calculados) o los tres de la marca
    // (Businesses.BrandPrimary/Secondary/Accent, ColoresMarca) y si no el índigo. QuestPDF con licencia Community (Program.cs).
    public interface ICertificadoRegalo
    {
        // null si alguna tarjeta no es de la empresa. conComprador: el "De" (en el panel sí; en la página pública no)
        Task<byte[]?> PdfAsync(Guid businessId, IReadOnlyList<Guid> ids, bool conComprador);
        Task<byte[]?> QrAsync(Guid businessId, Guid id);
        Task<string?> UrlAsync(Guid businessId, Guid id);
    }

    public class CertificadoRegalo : ICertificadoRegalo
    {
        public const string Indigo = "#4F46E5";
        public static readonly string[] Plantillas = { "Moderna", "Clasica", "Minimal" };
        private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-CO");

        private readonly AgendaProDbContext _context;
        private readonly IAlmacenArchivos _almacen;
        private readonly string _clienteUrl;

        public CertificadoRegalo(AgendaProDbContext context, IAlmacenArchivos almacen, IConfiguration config)
        {
            _context = context;
            _almacen = almacen;
            _clienteUrl = (config["App:ClienteUrl"] ?? "http://localhost:4400").TrimEnd('/');
        }

        public string Url(string slug, string code) => $"{_clienteUrl}/{slug}/regalo/{code}";

        private sealed record Empresa(string Nombre, string Slug, string? LogoUrl, string? Principal, string? Secundario, string? Acento, string? Telefono, string? Direccion);

        private async Task<Empresa> EmpresaAsync(Guid businessId) => await _context.Businesses.AsNoTracking()
            .Where(b => b.BusinessId == businessId)
            .Select(b => new Empresa(b.Name, b.Slug ?? "", b.LogoUrl, b.BrandPrimary, b.BrandSecondary, b.BrandAccent, b.WhatsApp ?? b.Phone, b.Address)).FirstAsync();

        public async Task<string?> UrlAsync(Guid businessId, Guid id)
        {
            var code = await _context.GiftCards.Where(c => c.GiftCardId == id && c.BusinessId == businessId).Select(c => c.Code).FirstOrDefaultAsync();
            return code == null ? null : Url((await EmpresaAsync(businessId)).Slug, code);
        }

        public static byte[] Qr(string texto, int pixeles = 12)
        {
            using var gen = new QRCodeGenerator();
            using var datos = gen.CreateQrCode(texto, QRCodeGenerator.ECCLevel.M);
            return new PngByteQRCode(datos).GetGraphic(pixeles);
        }

        public async Task<byte[]?> QrAsync(Guid businessId, Guid id) =>
            await UrlAsync(businessId, id) is { } url ? Qr(url) : null;

        public async Task<byte[]?> PdfAsync(Guid businessId, IReadOnlyList<Guid> ids, bool conComprador)
        {
            var tarjetas = await _context.GiftCards.AsNoTracking().Where(c => c.BusinessId == businessId && ids.Contains(c.GiftCardId))
                .OrderBy(c => c.Code).ToListAsync();
            if (tarjetas.Count == 0 || tarjetas.Count != ids.Distinct().Count()) return null;
            var e = await EmpresaAsync(businessId);
            var titulares = await _context.Clients.AsNoTracking()
                .Where(c => tarjetas.Select(t => t.HolderClientId).Contains(c.ClientId)).ToDictionaryAsync(c => c.ClientId, c => c.Name);

            // El logo solo si es una imagen que QuestPDF puede dibujar
            Image? logo = null;
            if (e.LogoUrl != null && await _almacen.LeerAsync(e.LogoUrl) is { } bytes)
                try { logo = Image.FromBinaryData(bytes); } catch { logo = null; }

            var paginas = tarjetas.Select(t => new Datos(t, e, logo, conComprador,
                t.HolderClientId is Guid h ? titulares.GetValueOrDefault(h) : null, Qr(Url(e.Slug, t.Code)))).ToList();
            return Document.Create(doc =>
            {
                foreach (var d in paginas)
                    doc.Page(p =>
                    {
                        p.Size(PageSizes.A5.Landscape());
                        p.Margin(0);
                        p.DefaultTextStyle(x => x.FontSize(10).FontColor("#1F2937"));
                        p.Content().Element(c =>
                        {
                            switch (d.Plantilla)
                            {
                                case "Clasica": Clasica(c, d); break;
                                case "Minimal": Minimal(c, d); break;
                                default: Moderna(c, d); break;
                            }
                        });
                    });
            }).WithMetadata(new DocumentMetadata { Title = $"Tarjeta de regalo · {e.Nombre}", Author = e.Nombre, Creator = "Azuenda" })
              .GeneratePdf();
        }

        // ── Datos de una página

        private sealed class Datos
        {
            public Datos(GiftCard t, Empresa e, Image? logo, bool conComprador, string? titular, byte[] qr)
            {
                Tarjeta = t; Empresa = e; Logo = logo; Qr = qr; Titular = titular;
                Plantilla = Plantillas.Contains(t.Design) ? t.Design! : "Moderna";
                // El color propio de la tarjeta manda (y de él salen los otros dos); si no, los tres de la marca
                var tema = ColorValido(t.AccentColor) is { } propio ? ColoresMarca.Resolver(propio, null, null)
                    : ColoresMarca.Resolver(e.Principal, e.Secundario, e.Acento);
                Acento = tema.Principal;
                Oscuro = tema.Secundario;
                Detalle = tema.Acento;
                SobreAcento = tema.TextoSobrePrincipal;
                De = conComprador ? t.BuyerName : null;
            }
            public GiftCard Tarjeta { get; }
            public Empresa Empresa { get; }
            public Image? Logo { get; }
            public byte[] Qr { get; }
            public string? Titular { get; }
            public string? De { get; }
            public string Plantilla { get; }
            public string Acento { get; }        // principal
            public string Oscuro { get; }        // secundario
            public string Detalle { get; }       // acento
            public string SobreAcento { get; }   // blanco u oscuro, lo que se lea sobre el principal
            public bool EsServicio => Tarjeta.Kind == GiftCardKinds.Service;
            public string Valor => EsServicio ? (Tarjeta.ServiceName ?? "Un servicio") : CalculoPago.Pesos(Tarjeta.FaceValue);
            public string Vigencia => Tarjeta.ExpiresOn is DateTime v
                ? $"Válida hasta el {v.ToString("d 'de' MMMM 'de' yyyy", Es)}"
                : $"Válida por {GiftCardTerms.MesesMinimos} meses o más desde la entrega";
            public string Como => $"Presenta este código o el QR al pagar en {Empresa.Nombre}." +
                (EsServicio ? " Cubre el servicio por su valor del día de la compra; si el precio subió, la diferencia se paga aparte."
                            : " Se usa en una o varias visitas hasta agotar el saldo.");
            public string Condiciones => (Titular != null ? $"Nominativa: solo la usa {Titular}. " : "Al portador: la usa quien tenga el código. ") +
                (Tarjeta.Origin == GiftCardOrigins.Promotional ? "Regalo promocional: no se cambia por dinero. " : "No se cambia por dinero, salvo devolución autorizada por el negocio. ") +
                $"Saldo y estado en la página del regalo. Términos v{Tarjeta.TermsVersion}.";
        }

        private static string? ColorValido(string? c) =>
            c != null && System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$") ? c.ToUpperInvariant() : null;

        // Mezcla el color con blanco (0 = el color, 1 = blanco)
        private static string Claro(string hex, double cuanto)
        {
            int C(int i) => (int)Math.Round(Convert.ToInt32(hex.Substring(i, 2), 16) * (1 - cuanto) + 255 * cuanto);
            return $"#{C(1):X2}{C(3):X2}{C(5):X2}";
        }

        // ── Bloques comunes

        private static void Codigo(IContainer c, Datos d, string colorTexto = "#111827", string colorEtiqueta = "#6B7280") => c.Column(col =>
        {
            col.Item().Text("CÓDIGO").FontSize(7).LetterSpacing(0.2f).FontColor(colorEtiqueta);
            col.Item().Text(d.Tarjeta.Code).FontSize(17).Bold().LetterSpacing(0.08f).FontColor(colorTexto);
        });

        private static void Qr(IContainer c, Datos d) => c.Width(92).Height(92).Background(Colors.White).Padding(4).Image(d.Qr).FitArea();

        private static void ParaDe(ColumnDescriptor col, Datos d, string colorEtiqueta, bool centrado = false)
        {
            IContainer Item(float arriba = 0) { var it = col.Item().PaddingTop(arriba); return centrado ? it.AlignCenter() : it; }
            if (d.Tarjeta.RecipientName != null)
                Item().Text(t => { t.Span("Para  ").FontSize(8).FontColor(colorEtiqueta); t.Span(d.Tarjeta.RecipientName).FontSize(14).SemiBold(); });
            if (d.De != null)
                Item().Text(t => { t.Span("De  ").FontSize(8).FontColor(colorEtiqueta); t.Span(d.De).FontSize(11); });
            if (d.Tarjeta.Message != null)
                Item(6).Text($"“{d.Tarjeta.Message}”").FontSize(10).Italic().FontColor("#374151");
        }

        private static void Logo(IContainer c, Datos d, string colorNombre, bool centrado)
        {
            (centrado ? c.AlignCenter() : c).Row(r =>
            {
                if (d.Logo != null) r.ConstantItem(40).Height(40).Image(d.Logo).FitArea();
                r.AutoItem().PaddingLeft(d.Logo != null ? 8 : 0).AlignMiddle()
                    .Text(d.Empresa.Nombre).FontSize(13).SemiBold().FontColor(colorNombre);
            });
        }

        // ── Moderna: banda de color a la izquierda con el valor; datos y QR a la derecha

        private static void Moderna(IContainer c, Datos d) => c.Row(row =>
        {
            row.RelativeItem(2).Background(d.Acento).Padding(26).Column(col =>
            {
                col.Item().Element(x => Logo(x, d, d.SobreAcento, false));
                col.Item().Height(290).AlignMiddle().Column(m =>
                {
                    m.Item().Text("TARJETA DE REGALO").FontSize(9).LetterSpacing(0.25f).FontColor(ColoresMarca.Mezclar(d.Acento, d.SobreAcento, 0.7));
                    m.Item().PaddingTop(4).Text(d.Valor).FontSize(d.EsServicio ? 22 : 34).Bold().FontColor(d.SobreAcento);
                    m.Item().PaddingTop(10).Width(40).Height(3).Background(d.Detalle);
                });
                col.Item().Text(d.Vigencia).FontSize(9).FontColor(ColoresMarca.Mezclar(d.Acento, d.SobreAcento, 0.75));
            });
            row.RelativeItem(3).Padding(26).AlignMiddle().Column(col =>
            {
                col.Spacing(4);
                ParaDe(col, d, "#6B7280");
                col.Item().PaddingTop(16).Row(r =>
                {
                    r.RelativeItem().AlignBottom().Element(x => Codigo(x, d));
                    r.ConstantItem(92).Element(x => Qr(x, d));
                });
                col.Item().PaddingTop(12).Text(d.Como).FontSize(8.5f).FontColor("#374151");
                col.Item().PaddingTop(4).Text(d.Condiciones).FontSize(7).FontColor("#9CA3AF");
            });
        });

        // ── Clásica: marco de color, todo centrado

        private static void Clasica(IContainer c, Datos d) => c.Padding(14).Border(2.5f).BorderColor(d.Acento).Padding(5)
            .Border(0.8f).BorderColor(d.Detalle).PaddingVertical(16).PaddingHorizontal(26).AlignMiddle().Column(col =>
            {
                col.Item().AlignCenter().Element(x => Logo(x, d, "#111827", true));
                col.Item().PaddingTop(10).AlignCenter().Text("TARJETA DE REGALO").FontSize(9).LetterSpacing(0.3f).FontColor(d.Oscuro);
                col.Item().AlignCenter().Text(d.Valor).FontSize(d.EsServicio ? 20 : 30).Bold();
                col.Item().PaddingTop(6).Column(pd => ParaDe(pd, d, "#6B7280", centrado: true));
                col.Item().PaddingTop(22).Row(r =>
                {
                    r.RelativeItem().AlignBottom().Column(cc =>
                    {
                        cc.Item().Element(x => Codigo(x, d));
                        cc.Item().Text(d.Vigencia).FontSize(8.5f).FontColor("#374151");
                        cc.Item().PaddingTop(4).Text(d.Como).FontSize(7.5f).FontColor("#4B5563");
                        cc.Item().PaddingTop(2).Text(d.Condiciones).FontSize(6.5f).FontColor("#9CA3AF");
                    });
                    r.ConstantItem(16);
                    r.ConstantItem(92).AlignBottom().Element(x => Qr(x, d));
                });
            });

        // ── Minimal: fondo tenue, alineado a la izquierda

        private static void Minimal(IContainer c, Datos d) => c.Background(Claro(d.Acento, 0.93)).Padding(30).AlignMiddle().Column(col =>
        {
            col.Item().Row(r =>
            {
                r.RelativeItem().Element(x => Logo(x, d, "#111827", false));
                r.ConstantItem(92).Element(x => Qr(x, d));
            });
            col.Item().PaddingTop(8).Text("Tarjeta de regalo").FontSize(11).FontColor(d.Oscuro).SemiBold();
            col.Item().Text(d.Valor).FontSize(d.EsServicio ? 22 : 32).Bold();
            col.Item().PaddingTop(4).Column(pd => ParaDe(pd, d, "#6B7280"));
            col.Item().PaddingTop(12).LineHorizontal(1.2f).LineColor(d.Detalle);
            col.Item().PaddingTop(8).Row(r =>
            {
                r.RelativeItem().Element(x => Codigo(x, d));
                r.RelativeItem().AlignBottom().AlignRight().Text(d.Vigencia).FontSize(9).FontColor("#374151");
            });
            col.Item().PaddingTop(6).Text(d.Como + " " + d.Condiciones).FontSize(7).FontColor("#6B7280");
        });
    }
}
