using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace AgendaApp.Services.Almacen
{
    // Fotos de trabajo (docs/GALERIAS.md §6): toda foto se vuelve a codificar en el servidor, aunque el navegador ya
    // la haya achicado, para garantizar que (1) quede derecha (orientación EXIF aplicada), (2) no lleve metadatos
    // (EXIF con la ubicación, XMP, IPTC, ICC) y (3) existan los 3 tamaños WEBP que usa la web con srcset.
    // Puro (sin base ni disco): lo prueban las pruebas unitarias.
    public static class ProcesadorImagenes
    {
        public sealed record Tamano(string Sufijo, int LadoMax, int Calidad);

        // Grilla, perfil/celular y visor a pantalla completa
        public static readonly Tamano Chica = new("400", 400, 80);
        public static readonly Tamano Media = new("1080", 1080, 80);
        public static readonly Tamano Grande = new("1600", 1600, 82);
        public static readonly IReadOnlyList<Tamano> Tamanos = new[] { Chica, Media, Grande };

        // Una imagen trampa (pequeña en bytes, enorme en píxeles) no debe tumbar la API: se revisa antes de decodificar
        public const long PixelesMaximos = 40_000_000;

        public sealed record Resultado(byte[] Chica, byte[] Media, byte[] Grande, int Ancho, int Alto)
        {
            public int Bytes => Chica.Length + Media.Length + Grande.Length;
        }

        public static async Task<(Resultado? Imagen, string? Error)> ProcesarAsync(Stream entrada, CancellationToken ct = default)
        {
            try
            {
                if (await Imagenes.DetectarAsync(entrada) == null)
                    return (null, "Solo se aceptan imágenes JPG, PNG o WEBP.");

                var info = await Image.IdentifyAsync(entrada, ct);
                entrada.Position = 0;
                if ((long)info.Width * info.Height > PixelesMaximos)
                    return (null, "La imagen es demasiado grande. Usa una foto de menos de 40 megapíxeles.");

                using var imagen = await Image.LoadAsync(new DecoderOptions { MaxFrames = 1 }, entrada, ct);
                imagen.Mutate(x => x.AutoOrient());
                LimpiarMetadatos(imagen);

                var grande = await CodificarAsync(imagen, Grande, ct);
                var media = await CodificarAsync(imagen, Media, ct);
                var chica = await CodificarAsync(imagen, Chica, ct);
                var (ancho, alto) = Medida(imagen.Width, imagen.Height, Grande.LadoMax);
                return (new Resultado(chica, media, grande, ancho, alto), null);
            }
            catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException or ImageFormatException)
            {
                return (null, "No pudimos leer la imagen. Prueba con otra foto (JPG, PNG o WEBP).");
            }
        }

        // Tamaño final sin agrandar nunca: el lado mayor queda en ladoMax como mucho
        public static (int Ancho, int Alto) Medida(int ancho, int alto, int ladoMax)
        {
            var mayor = Math.Max(ancho, alto);
            if (mayor <= ladoMax) return (ancho, alto);
            var escala = ladoMax / (double)mayor;
            return (Math.Max(1, (int)Math.Round(ancho * escala)), Math.Max(1, (int)Math.Round(alto * escala)));
        }

        private static async Task<byte[]> CodificarAsync(Image origen, Tamano t, CancellationToken ct)
        {
            var (w, h) = Medida(origen.Width, origen.Height, t.LadoMax);
            using var copia = origen.Clone(x => { if (w != origen.Width || h != origen.Height) x.Resize(w, h, KnownResamplers.Lanczos3); });
            LimpiarMetadatos(copia);
            await using var ms = new MemoryStream();
            await copia.SaveAsync(ms, new WebpEncoder { Quality = t.Calidad, FileFormat = WebpFileFormatType.Lossy }, ct);
            return ms.ToArray();
        }

        private static void LimpiarMetadatos(Image imagen)
        {
            var m = imagen.Metadata;
            m.ExifProfile = null;
            m.XmpProfile = null;
            m.IptcProfile = null;
            m.IccProfile = null;
            foreach (var cuadro in imagen.Frames)
            {
                cuadro.Metadata.ExifProfile = null;
                cuadro.Metadata.XmpProfile = null;
                cuadro.Metadata.IptcProfile = null;
                cuadro.Metadata.IccProfile = null;
            }
        }
    }
}
