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

    // T14: verificar la cadena con los datos de un correo de ancla
    public class VerificarAnclaDto
    {
        public int Count { get; set; }
        public string Hash { get; set; } = "";
    }

    // T14: documento y cuenta completos (solo con permiso; queda en la bitácora)
    public class DatosPersonalesDto
    {
        public string? DocumentNumber { get; set; }
        public string? PaymentAccount { get; set; }
    }
}
