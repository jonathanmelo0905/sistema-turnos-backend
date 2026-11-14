namespace AgendaApp.Dtos
{
    // Bitácora financiera (docs/FINANZAS.md, F1 y F6)
    public class RegistroAuditoriaDto
    {
        public long AuditId { get; set; }
        public DateTime At { get; set; }
        public Guid? UserId { get; set; }
        public string? UserName { get; set; }
        public string Entity { get; set; } = "";
        public Guid? EntityId { get; set; }
        public string Action { get; set; } = "";
        public decimal? Amount { get; set; }
        public string? Before { get; set; }
        public string? After { get; set; }
        public string? Reason { get; set; }
        public string? RequestKey { get; set; }
    }

    public class VerificacionAuditoriaDto
    {
        public int Records { get; set; }
        public bool Intact { get; set; }
        public string? Problem { get; set; }
    }
}
