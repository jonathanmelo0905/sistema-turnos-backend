namespace AgendaApp.Dtos
{
    // Estado de la cola de correos para el operador (GET api/platform/emails)
    public class ColaCorreosDto
    {
        public int Pending { get; set; }
        public int Failed { get; set; }
        public int SentLast24h { get; set; }
        public List<CorreoColaDto> Recent { get; set; } = new();
    }

    public class CorreoColaDto
    {
        public Guid Id { get; set; }
        public string To { get; set; } = null!;
        public string Subject { get; set; } = null!;
        public string Status { get; set; } = null!;
        public int Attempts { get; set; }
        public string? LastError { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? SentAt { get; set; }
        public DateTime NextAttemptAt { get; set; }
    }

    public class ReintentarCorreosDto
    {
        public int Requeued { get; set; }
    }
}
