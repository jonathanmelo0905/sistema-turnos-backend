using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgendaApp.Services.WhatsApp
{
    public enum EventoWhatsApp { Confirmacion, PorAprobar, Reprogramacion, Cancelacion, Recordatorio, RecordatorioHoy }

    // Datos de la cita ya formateados (null = usar el texto de reserva). Los enlaces son el sufijo que va después de
    // https://azuenda.com/ en el botón (p. ej. "mi-spa/mis-turnos?t=…" o "confirmar?t=…").
    public sealed record DatosCitaWhatsApp
    {
        public string? Nombre { get; init; }
        public string? Empresa { get; init; }
        public string? Fecha { get; init; }
        // Hora o rango ("3:00 p. m." o "3:00 p. m. a 5:00 p. m."); HoraInicio solo la de inicio
        public string? Hora { get; init; }
        public string? HoraInicio { get; init; }
        public string? Servicio { get; init; }
        public string? Profesional { get; init; }
        public string? Valor { get; init; }
        public string? Direccion { get; init; }
        public string? Codigo { get; init; }
        public string? EnlaceGestion { get; init; }
        public string? EnlaceConfirmar { get; init; }
    }

    // Lo que se manda a Meta: nombre de la plantilla, variables del cuerpo ({{1}}..{{n}}) y el sufijo de cada botón URL (en orden)
    public sealed record MensajeWhatsApp(string Plantilla, IReadOnlyList<string> Cuerpo, IReadOnlyList<string> Botones)
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public string AJson() => JsonSerializer.Serialize(new { body = Cuerpo, buttons = Botones }, Json);

        public static MensajeWhatsApp? DeJson(string plantilla, string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var p = JsonSerializer.Deserialize<Parametros>(json, Json);
            return p == null ? null : new MensajeWhatsApp(plantilla, p.Body ?? new(), p.Buttons ?? new());
        }

        private sealed class Parametros
        {
            public List<string>? Body { get; set; }
            public List<string>? Buttons { get; set; }
        }
    }

    // Mapeo evento → plantilla aprobada en WhatsApp Manager (textos en docs/whatsapp-plantillas.md). Puro, con pruebas.
    // Si se cambia el orden o la cantidad de variables aquí, hay que cambiar la plantilla en Meta (y viceversa).
    public static class PlantillasWhatsApp
    {
        public const string Idioma = "es";
        public const string DominioBotones = "https://azuenda.com/";

        public const string CitaConfirmada = "cita_confirmada";
        public const string CitaPorAprobar = "cita_por_aprobar";
        public const string CitaReprogramada = "cita_reprogramada";
        public const string CitaCancelada = "cita_cancelada";
        public const string RecordatorioCita = "recordatorio_cita";
        public const string RecordatorioHoy = "recordatorio_hoy";

        // Textos de reserva: ninguna variable va vacía
        public const string SinNombre = "cliente";
        public const string SinEmpresa = "el negocio";
        public const string SinFecha = "por confirmar";
        public const string SinServicio = "tu servicio";
        public const string SinProfesional = "por asignar";
        public const string SinValor = "A cotizar";
        public const string SinCodigo = "sin código";

        // Tope por variable (Meta: el cuerpo completo admite 1024 caracteres)
        public const int MaxVariable = 120;

        private static readonly Regex Espacios = new(@"\s+", RegexOptions.Compiled);

        public static EventoWhatsApp Evento(TipoCorreoCita tipo, bool porAprobar) => tipo switch
        {
            TipoCorreoCita.Confirmacion => porAprobar ? EventoWhatsApp.PorAprobar : EventoWhatsApp.Confirmacion,
            TipoCorreoCita.Reprogramacion => EventoWhatsApp.Reprogramacion,
            TipoCorreoCita.Cancelacion => EventoWhatsApp.Cancelacion,
            TipoCorreoCita.RecordatorioHoy => EventoWhatsApp.RecordatorioHoy,
            _ => EventoWhatsApp.Recordatorio
        };

        public static string Nombre(EventoWhatsApp e) => e switch
        {
            EventoWhatsApp.Confirmacion => CitaConfirmada,
            EventoWhatsApp.PorAprobar => CitaPorAprobar,
            EventoWhatsApp.Reprogramacion => CitaReprogramada,
            EventoWhatsApp.Cancelacion => CitaCancelada,
            EventoWhatsApp.Recordatorio => RecordatorioCita,
            _ => RecordatorioHoy
        };

        // null si falta un enlace que la plantilla necesita en su botón (la empresa sin slug): el aviso se omite
        public static MensajeWhatsApp? Construir(EventoWhatsApp e, DatosCitaWhatsApp d)
        {
            var nombre = Limpiar(d.Nombre, SinNombre);
            var empresa = Limpiar(d.Empresa, SinEmpresa);
            var fecha = Limpiar(d.Fecha, SinFecha);
            var hora = Limpiar(d.Hora, SinFecha);
            var inicio = Limpiar(d.HoraInicio ?? d.Hora, SinFecha);
            var servicio = Limpiar(d.Servicio, SinServicio);
            var profesional = Limpiar(d.Profesional, SinProfesional);
            var valor = Limpiar(d.Valor, SinValor);
            var direccion = Limpiar(d.Direccion, empresa);
            var codigo = Limpiar(d.Codigo, SinCodigo);
            var gestion = Enlace(d.EnlaceGestion);
            var confirmar = Enlace(d.EnlaceConfirmar);

            if (gestion == null) return null;
            return e switch
            {
                EventoWhatsApp.Confirmacion => new(CitaConfirmada,
                    new[] { nombre, empresa, fecha, hora, servicio, profesional, valor, direccion, codigo }, new[] { gestion }),
                EventoWhatsApp.PorAprobar => new(CitaPorAprobar,
                    new[] { nombre, empresa, fecha, inicio, servicio }, new[] { gestion }),
                EventoWhatsApp.Reprogramacion => new(CitaReprogramada,
                    new[] { nombre, empresa, fecha, hora, servicio, profesional }, new[] { gestion }),
                EventoWhatsApp.Cancelacion => new(CitaCancelada,
                    new[] { nombre, empresa, fecha, inicio, servicio }, new[] { gestion }),
                EventoWhatsApp.Recordatorio => confirmar == null ? null : new(RecordatorioCita,
                    new[] { nombre, empresa, fecha, hora, servicio, profesional, direccion }, new[] { confirmar, gestion }),
                _ => new(RecordatorioHoy,
                    new[] { nombre, inicio, empresa, servicio, profesional, direccion }, new[] { gestion })
            };
        }

        // Una variable de plantilla: sin saltos de línea ni tabulaciones, sin espacios repetidos, nunca vacía y con tope
        public static string Limpiar(string? valor, string reserva)
        {
            var s = Espacios.Replace(valor ?? "", " ").Trim();
            if (s.Length == 0) s = Espacios.Replace(reserva ?? "", " ").Trim();
            if (s.Length == 0) s = "-";
            return s.Length <= MaxVariable ? s : s[..(MaxVariable - 1)].TrimEnd() + "…";
        }

        // Sufijo del botón URL a partir de un enlace completo (de cualquier entorno) o de un sufijo ya armado
        public static string? SufijoDe(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            var s = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.PathAndQuery : url.Trim();
            s = s.TrimStart('/');
            return s.Length == 0 ? null : s;
        }

        // Clave de idempotencia: turno + evento + marca (p. ej. la hora del recordatorio)
        public static string Clave(Guid appointmentId, EventoWhatsApp e, string marca)
        {
            var k = $"{appointmentId:N}:{e}:{marca}";
            return k.Length <= 200 ? k : k[..200];
        }

        private static string? Enlace(string? sufijo)
        {
            var s = SufijoDe(sufijo);
            return s == null || s.Any(char.IsWhiteSpace) ? null : s;
        }

        // Une nombres en una línea: "A", "A y B", "A, B y C"
        public static string Unir(IEnumerable<string?> partes)
        {
            var l = partes.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).Distinct().ToList();
            return l.Count switch
            {
                0 => "",
                1 => l[0],
                _ => string.Join(", ", l.Take(l.Count - 1)) + " y " + l[^1]
            };
        }
    }
}
