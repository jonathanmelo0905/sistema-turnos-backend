using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgendaApp.Context
{
    // ─────────────────────────────────────────────── Auditoría y anti-duplicados (docs/FINANZAS.md, F1)

    // Bitácora de solo inserción: quién hizo qué, cuándo, por cuánto y cómo estaba antes y después.
    // Cada fila lleva el hash de la anterior de su empresa (cadena): borrar o cambiar una fila a mano se detecta
    // con "revisar-contabilidad". Las filas las sella AgendaProDbContext.SaveChangesAsync; nadie las edita.
    public class AuditLog
    {
        [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public long AuditId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public DateTime At { get; set; }
        public Guid? UserId { get; set; }
        [MaxLength(20)] public string Category { get; set; } = AuditCategories.Finanzas;
        [MaxLength(40)] public string Entity { get; set; } = null!;
        public Guid? EntityId { get; set; }
        [MaxLength(30)] public string Action { get; set; } = null!;
        [Column(TypeName = "decimal(14,2)")] public decimal? Amount { get; set; }
        [Column(TypeName = "longtext")] public string? BeforeJson { get; set; }
        [Column(TypeName = "longtext")] public string? AfterJson { get; set; }
        [MaxLength(500)] public string? Reason { get; set; }
        [MaxLength(45)] public string? Ip { get; set; }
        [MaxLength(80)] public string? RequestKey { get; set; }
        [MaxLength(64)] public string PrevHash { get; set; } = "";
        [MaxLength(64)] public string Hash { get; set; } = "";
    }

    // Último eslabón de la cadena de cada empresa (se bloquea con FOR UPDATE al sellar filas nuevas)
    public class AuditChainHead
    {
        [Key] public Guid BusinessId { get; set; }
        [MaxLength(64)] public string LastHash { get; set; } = "";
        public int Count { get; set; }
    }

    // Clave de idempotencia de un POST financiero (cabecera Idempotency-Key): la misma clave con el mismo
    // cuerpo devuelve la respuesta guardada en vez de registrar dos veces. Se purgan a las 48 h.
    public class IdempotencyKey
    {
        [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public long Id { get; set; }
        [Required] public Guid BusinessId { get; set; }
        [Required, MaxLength(80)] public string Key { get; set; } = null!;
        [MaxLength(64)] public string RequestHash { get; set; } = "";
        public int StatusCode { get; set; }                          // 0 = en curso
        [Column(TypeName = "longtext")] public string? ResponseJson { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    public static class AuditCategories
    {
        public const string Finanzas = "Finanzas";
    }

    public static class AuditActions
    {
        public const string Create = "Create";
        public const string Update = "Update";
        public const string Void = "Void";
        public const string Close = "Close";
        public const string Config = "Config";
        public const string Open = "Open";
        public const string Handover = "Handover";
        public const string Replace = "Replace";
    }

    public static class AuditEntities
    {
        public const string Payment = "Payment";
        public const string Expense = "Expense";
        public const string ExpenseCategory = "ExpenseCategory";
        public const string Advance = "Advance";
        public const string PayProfile = "PayProfile";
        public const string CashDay = "CashDay";
        public const string Closure = "Closure";
        public const string Extra = "Extra";
        public const string Settings = "AccountingSettings";
        public const string CashSession = "CashSession";
        public const string CashMovement = "CashMovement";
        public const string SafeDeposit = "SafeDeposit";
        public const string ChargeStatus = "ChargeStatus";
        public const string CashContingency = "CashContingency";
        public const string FinancialAdjustment = "FinancialAdjustment";
        public const string Payout = "Payout";
        public const string ClosureAdjustment = "ClosureAdjustment";
    }

    // Hash de cada fila de la bitácora: SHA-256 de sus datos + el hash de la fila anterior de la empresa
    public static class AuditoriaHash
    {
        public static string Genesis(Guid businessId) => Sha("azuenda-auditoria|" + businessId.ToString("D"));

        // MySQL guarda datetime(6); se trunca al milisegundo para que el hash sea igual al releer la fila
        public static DateTime Truncar(DateTime d) => new(d.Ticks - d.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

        public static string Calcular(AuditLog f) => Sha(string.Join('',
            f.BusinessId.ToString("D"), f.At.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture),
            f.UserId?.ToString("D") ?? "", f.Category, f.Entity, f.EntityId?.ToString("D") ?? "", f.Action,
            f.Amount?.ToString("0.00", CultureInfo.InvariantCulture) ?? "", f.BeforeJson ?? "", f.AfterJson ?? "",
            f.Reason ?? "", f.Ip ?? "", f.RequestKey ?? "", f.PrevHash));

        private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    }
}
