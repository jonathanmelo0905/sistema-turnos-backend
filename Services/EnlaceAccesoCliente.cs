namespace AgendaApp.Services
{
    // Enlace para que el cliente entre a "Mis turnos" sin escribir nada (cuenta fácil T3).
    // Va en los correos de turnos y del código, y el negocio lo manda por WhatsApp desde el panel.
    // Lleva el ClientId firmado (IEnlaceFirmado, propósito "entrar"); la página del cliente lo canjea con
    // POST public/businesses/{slug}/access/link (un GET no abre sesión: los lectores de correo abren enlaces).
    public interface IEnlaceAccesoCliente
    {
        // {App:ClienteUrl}/{slug}/mis-turnos?t=…[&turno=…]
        string Url(string slug, Guid clientId, DateTime venceUtc, Guid? turno = null);

        // El ClientId si el token es válido y no venció
        Guid? Validar(string? token);
    }

    public class EnlaceAccesoCliente : IEnlaceAccesoCliente
    {
        public const string Proposito = "entrar";
        public static readonly TimeSpan Vigencia = TimeSpan.FromHours(48);
        public static readonly TimeSpan VigenciaMaxima = TimeSpan.FromDays(30);

        private readonly IEnlaceFirmado _enlaces;
        private readonly IConfiguration _config;

        public EnlaceAccesoCliente(IEnlaceFirmado enlaces, IConfiguration config)
        {
            _enlaces = enlaces;
            _config = config;
        }

        // Vencimiento para los correos de un turno: hasta un día después del turno, entre 48 h y 30 días
        public static DateTime VenceParaTurno(DateTime inicioLocal)
        {
            var ahora = DateTime.UtcNow;
            var hasta = DateTime.SpecifyKind(inicioLocal, DateTimeKind.Local).ToUniversalTime().AddDays(1);
            if (hasta < ahora + Vigencia) return ahora + Vigencia;
            return hasta > ahora + VigenciaMaxima ? ahora + VigenciaMaxima : hasta;
        }

        public string Url(string slug, Guid clientId, DateTime venceUtc, Guid? turno = null)
        {
            var clienteUrl = (_config["App:ClienteUrl"] ?? "http://localhost:4400").TrimEnd('/');
            var t = Uri.EscapeDataString(_enlaces.Crear(clientId, Proposito, venceUtc));
            return $"{clienteUrl}/{slug}/mis-turnos?t={t}" + (turno is Guid id ? $"&turno={id}" : "");
        }

        public Guid? Validar(string? token) => _enlaces.Validar(token, Proposito)?.Id;
    }
}
