using AgendaApp.Services.Almacen;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

namespace AgendaApp.Tests
{
    // Fotos de trabajo (docs/GALERIAS.md §6): orientación aplicada, sin metadatos, 3 tamaños WEBP sin agrandar y tope de píxeles.
    public class ProcesadorImagenesTests
    {
        private static MemoryStream Jpeg(int ancho, int alto, ushort? orientacion = null, bool conGps = false)
        {
            using var img = new Image<Rgb24>(ancho, alto, new Rgb24(200, 120, 140));
            if (orientacion != null || conGps)
            {
                var exif = new ExifProfile();
                if (orientacion != null) exif.SetValue(ExifTag.Orientation, orientacion.Value);
                if (conGps)
                {
                    exif.SetValue(ExifTag.GPSLatitudeRef, "N");
                    exif.SetValue(ExifTag.GPSLatitude, new[] { new Rational(4, 1), new Rational(36, 1), new Rational(0, 1) });
                    exif.SetValue(ExifTag.Make, "Telefono de prueba");
                }
                img.Metadata.ExifProfile = exif;
            }
            var ms = new MemoryStream();
            img.Save(ms, new JpegEncoder { Quality = 90 });
            ms.Position = 0;
            return ms;
        }

        private static Image Cargar(byte[] datos) => Image.Load(datos);

        private static bool EsWebp(byte[] d) =>
            d.Length > 12 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P';

        [Fact]
        public async Task Genera_los_tres_tamanos_en_webp_sin_agrandar()
        {
            await using var entrada = Jpeg(3000, 2000);
            var (r, error) = await ProcesadorImagenes.ProcesarAsync(entrada);

            Assert.Null(error);
            Assert.NotNull(r);
            Assert.True(EsWebp(r!.Chica) && EsWebp(r.Media) && EsWebp(r.Grande));
            using (var g = Cargar(r.Grande)) Assert.Equal((1600, 1067), (g.Width, g.Height));
            using (var m = Cargar(r.Media)) Assert.Equal((1080, 720), (m.Width, m.Height));
            using (var c = Cargar(r.Chica)) Assert.Equal((400, 267), (c.Width, c.Height));
            Assert.Equal((1600, 1067), (r.Ancho, r.Alto));
            Assert.Equal(r.Chica.Length + r.Media.Length + r.Grande.Length, r.Bytes);
            Assert.True(r.Chica.Length < r.Media.Length && r.Media.Length < r.Grande.Length);
        }

        [Fact]
        public async Task Una_foto_chica_no_se_agranda()
        {
            await using var entrada = Jpeg(300, 200);
            var (r, error) = await ProcesadorImagenes.ProcesarAsync(entrada);

            Assert.Null(error);
            foreach (var d in new[] { r!.Chica, r.Media, r.Grande })
                using (var i = Cargar(d)) Assert.Equal((300, 200), (i.Width, i.Height));
        }

        [Fact]
        public async Task Aplica_la_orientacion_y_borra_el_exif_con_la_ubicacion()
        {
            // Orientación 6: el celular guardó la foto "acostada" y pide girarla 90°
            await using var entrada = Jpeg(1200, 800, orientacion: 6, conGps: true);
            var (r, error) = await ProcesadorImagenes.ProcesarAsync(entrada);

            Assert.Null(error);
            Assert.Equal((800, 1200), (r!.Ancho, r.Alto));
            foreach (var d in new[] { r.Chica, r.Media, r.Grande })
            {
                using var i = Cargar(d);
                Assert.True(i.Height > i.Width);
                Assert.Null(i.Metadata.ExifProfile);
                Assert.Null(i.Metadata.XmpProfile);
                Assert.Null(i.Metadata.IccProfile);
            }
        }

        [Fact]
        public async Task Rechaza_lo_que_no_es_imagen()
        {
            await using var entrada = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("esto no es una imagen, es texto plano"));
            var (r, error) = await ProcesadorImagenes.ProcesarAsync(entrada);
            Assert.Null(r);
            Assert.Equal("Solo se aceptan imágenes JPG, PNG o WEBP.", error);
        }

        [Fact]
        public async Task Rechaza_una_imagen_danada()
        {
            var bytes = Jpeg(400, 300).ToArray();
            var cortada = bytes.Take(200).ToArray(); // cabecera JPG válida y el resto truncado
            await using var entrada = new MemoryStream(cortada);
            var (r, error) = await ProcesadorImagenes.ProcesarAsync(entrada);
            Assert.Null(r);
            Assert.NotNull(error);
        }

        [Fact]
        public async Task Rechaza_una_imagen_de_demasiados_pixeles_sin_decodificarla()
        {
            // PNG de 10.000 × 10.000 (100 MP) que solo trae la cabecera: se rechaza al leer el tamaño
            await using var entrada = new MemoryStream(PngSoloCabecera(10_000, 10_000));
            var (r, error) = await ProcesadorImagenes.ProcesarAsync(entrada);
            Assert.Null(r);
            Assert.Contains("40 megapíxeles", error);
        }

        [Theory]
        [InlineData(3000, 2000, 1600, 1600, 1067)]
        [InlineData(2000, 3000, 1080, 720, 1080)]
        [InlineData(500, 500, 1600, 500, 500)]
        [InlineData(4000, 10, 400, 400, 1)]
        public void Medida_respeta_el_lado_mayor(int w, int h, int lado, int ew, int eh) =>
            Assert.Equal((ew, eh), ProcesadorImagenes.Medida(w, h, lado));

        private static byte[] PngSoloCabecera(int ancho, int alto)
        {
            var ms = new MemoryStream();
            ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var ihdr = new List<byte>();
            ihdr.AddRange(BigEndian(ancho));
            ihdr.AddRange(BigEndian(alto));
            ihdr.AddRange(new byte[] { 8, 2, 0, 0, 0 }); // 8 bits, RGB
            Chunk(ms, "IHDR", ihdr.ToArray());
            Chunk(ms, "IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void Chunk(Stream s, string tipo, byte[] datos)
        {
            s.Write(BigEndian(datos.Length));
            var cuerpo = System.Text.Encoding.ASCII.GetBytes(tipo).Concat(datos).ToArray();
            s.Write(cuerpo);
            s.Write(BigEndian((int)Crc32(cuerpo)));
        }

        private static byte[] BigEndian(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

        private static uint Crc32(byte[] datos)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in datos)
            {
                crc ^= b;
                for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return ~crc;
        }
    }
}
