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
        // T14: versión del cálculo del hash (1 = filas de antes de T14; las nuevas, AuditoriaHash.VersionActual).
        // La cadena no se reinicia: cada fila se verifica con la versión con la que se selló.
        public int HashVersion { get; set; } = 1;
    }

    // T14 (REGLAS-CONTABLES §10.5): ancla externa de la cadena. Un correo al dueño con el último hash y el conteo;
    // la verificación compara la cadena contra las anclas enviadas (borrar filas del final y ajustar la cabeza se nota)
    // y el dueño puede verificar con los datos de su correo (accounting/audit/verify-anchor), aunque alguien borre esta tabla.
    public class AuditAnchor
    {
        [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public long AnchorId { get; set; }
        [Required] public Guid BusinessId { get; set; }
        public DateTime SentAt { get; set; } = DateTime.UtcNow;
        public int Count { get; set; }
        [MaxLength(64)] public string LastHash { get; set; } = "";
        // Destinatario enmascarado (j•••@gmail.com)
        [MaxLength(120)] public string? SentTo { get; set; }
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
        public const string View = "View";             // T14: alguien vio el documento o la cuenta completos
        // P5: movimientos de una tarjeta de regalo
        public const string Sell = "Sell";
        public const string Deliver = "Deliver";
        public const string Redeem = "Redeem";
        public const string RedeemReversal = "RedeemReversal";
        public const string Refund = "Refund";
        public const string Expire = "Expire";
        public const string Decide = "Decide";
        public const string Quote = "Quote";           // 2026-11-25: valor fijado de un servicio a cotizar (REGLAS §5.4)
        public const string Discount = "Discount";     // 2026-12-04: cobro menor al valor, descuento manual (REGLAS §5.5)
        public const string Correct = "Correct";       // 2026-11-24: corrección del servicio de un turno finalizado
    }

    public static class AuditEntities
    {
        public const string Payment = "Payment";
        public const string Appointment = "Appointment"; // 2026-11-24: corrección del servicio (y del precio) de un turno finalizado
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
        public const string PersonalData = "PersonalData";
        public const string Service = "Service";       // 2026-11-28: crear, editar o desactivar un servicio (precio, duración, jornadas…)
        public const string Promotion = "Promotion";   // P2: crear, editar o activar una promoción (cambia precios futuros)
        public const string GiftCard = "GiftCard";     // P5: crear, vender, usar, devolver, vencer o anular una tarjeta de regalo
        public const string Export = "Export";         // T16: exportación para el contador (con el hash del manifiesto)
        public const string TrustedRecipient = "TrustedRecipient";
        public const string SafeCustody = "SafeCustody";             // Caja fuerte T2: ofrecer, aceptar, rechazar o cancelar la entrega   // Caja fuerte T1: persona de confianza (sin teléfono ni cédula)
    }

    // Hash de cada fila de la bitácora: SHA-256 de sus datos + el hash de la fila anterior de la empresa
    public static class AuditoriaHash
    {
        public static string Genesis(Guid businessId) => Sha("azuenda-auditoria|" + businessId.ToString("D"));

        // MySQL guarda datetime(6); se trunca al milisegundo para que el hash sea igual al releer la fila
        public static DateTime Truncar(DateTime d) => new(d.Ticks - d.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

        public const int VersionActual = 2;

        public static string Calcular(AuditLog f) => f.HashVersion switch
        {
            1 => CalcularV1(f),
            2 => CalcularV2(f),
            _ => throw new InvalidOperationException($"Versión de hash desconocida: {f.HashVersion}.")
        };

        // v2 (T14): cada campo con su largo delante (sin ambigüedad aunque un texto traiga el separador) y la versión
        // dentro del hash. Mismos campos que v1.
        private static string CalcularV2(AuditLog f)
        {
            var sb = new StringBuilder("azuenda-auditoria-v2");
            foreach (var c in new[]
            {
                f.BusinessId.ToString("D"), f.At.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture),
                f.UserId?.ToString("D") ?? "", f.Category, f.Entity, f.EntityId?.ToString("D") ?? "", f.Action,
                f.Amount?.ToString("0.00", CultureInfo.InvariantCulture) ?? "", f.BeforeJson ?? "", f.AfterJson ?? "",
                f.Reason ?? "", f.Ip ?? "", f.RequestKey ?? "", f.PrevHash
            })
                sb.Append('|').Append(c.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(c);
            return Sha(sb.ToString());
        }

        // v1 (F1): filas de antes de T14; no se cambia nunca
        private static string CalcularV1(AuditLog f) => Sha(string.Join('',
            f.BusinessId.ToString("D"), f.At.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture),
            f.UserId?.ToString("D") ?? "", f.Category, f.Entity, f.EntityId?.ToString("D") ?? "", f.Action,
            f.Amount?.ToString("0.00", CultureInfo.InvariantCulture) ?? "", f.BeforeJson ?? "", f.AfterJson ?? "",
            f.Reason ?? "", f.Ip ?? "", f.RequestKey ?? "", f.PrevHash));

        private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    }
}
