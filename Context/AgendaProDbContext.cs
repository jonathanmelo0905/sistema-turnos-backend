using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Context
{
    public class AgendaProDbContext : DbContext
    {
        public AgendaProDbContext(DbContextOptions<AgendaProDbContext> options): base(options) 
        {

        }

        public DbSet<User> Users { get; set; }
        public DbSet<Business> Businesses { get; set; }
        public DbSet<Plan> Plans { get; set; }
        public DbSet<Client> Clients {  get; set; }
        public DbSet<ClientSession> ClientSessions { get; set; }
        public DbSet<Appointment> Appointments { get; set; }
        public DbSet<RefreshToken> RefreshTokens { get; set; }
        public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
        public DbSet<Service> Services { get; set; }
        public DbSet<UserService> UserServices { get; set; }
        public DbSet<BusinessSchedule> BusinessSchedules { get; set; }
        public DbSet<UserSchedule> UserSchedules { get; set; }
        public DbSet<UserScheduleException> UserScheduleExceptions { get; set; }
        public DbSet<Permission> Permissions { get; set; }
        public DbSet<UserPermission> UserPermissions { get; set; }
        public DbSet<Category> Categories { get; set; }
        public DbSet<TimeOffRequest> TimeOffRequests { get; set; }
        public DbSet<AppointmentHistory> AppointmentHistory { get; set; }
        public DbSet<StaffNotification> StaffNotifications { get; set; }
        public DbSet<AppointmentPayment> AppointmentPayments { get; set; }
        public DbSet<Extra> Extras { get; set; }
        public DbSet<ExtraCategory> ExtraCategories { get; set; }
        public DbSet<AppointmentExtra> AppointmentExtras { get; set; }
        public DbSet<AppointmentDiscount> AppointmentDiscounts { get; set; }
        public DbSet<Promotion> Promotions { get; set; }
        public DbSet<PromotionService> PromotionServices { get; set; }
        public DbSet<PromotionCategory> PromotionCategories { get; set; }
        public DbSet<PromotionClient> PromotionClients { get; set; }
        public DbSet<PromotionRedemption> PromotionRedemptions { get; set; }
        public DbSet<GiftCard> GiftCards { get; set; }
        public DbSet<GiftCardBatch> GiftCardBatches { get; set; }
        public DbSet<GiftCardMovement> GiftCardMovements { get; set; }
        public DbSet<ExpenseCategory> ExpenseCategories { get; set; }
        public DbSet<Expense> Expenses { get; set; }
        public DbSet<CashDay> CashDays { get; set; }
        public DbSet<WorkerPayProfile> WorkerPayProfiles { get; set; }
        public DbSet<WorkerServiceRate> WorkerServiceRates { get; set; }
        public DbSet<WorkerPayProfileVersion> WorkerPayProfileVersions { get; set; }
        public DbSet<WorkerPayout> WorkerPayouts { get; set; }
        public DbSet<PayClosureAdjustment> PayClosureAdjustments { get; set; }
        public DbSet<WorkerAdvance> WorkerAdvances { get; set; }
        public DbSet<PayClosure> PayClosures { get; set; }
        public DbSet<PayClosureWorker> PayClosureWorkers { get; set; }
        public DbSet<PayClosureLine> PayClosureLines { get; set; }
        public DbSet<Review> Reviews { get; set; }
        public DbSet<ValleyConfig> ValleyConfigs { get; set; }
        public DbSet<EmailOutbox> EmailOutbox { get; set; }
        public DbSet<WhatsAppOutbox> WhatsAppOutbox { get; set; }
        public DbSet<SiteSettings> SiteSettings { get; set; }
        public DbSet<SiteFaq> SiteFaqs { get; set; }
        public DbSet<ContactRequest> ContactRequests { get; set; }
        public DbSet<SiteAddon> SiteAddons { get; set; }
        public DbSet<SubscriptionPayment> SubscriptionPayments { get; set; }
        public DbSet<BusinessDateOverride> BusinessDateOverrides { get; set; }
        public DbSet<BusinessDateOverrideStaff> BusinessDateOverrideStaff { get; set; }
        public DbSet<UserScheduleProposal> UserScheduleProposals { get; set; }
        public DbSet<UserDayEnd> UserDayEnds { get; set; }
        public DbSet<UserDayBreak> UserDayBreaks { get; set; }
        public DbSet<ServiceExtraCategory> ServiceExtraCategories { get; set; }
        public DbSet<BusinessPhoto> BusinessPhotos { get; set; }
        public DbSet<BusinessPost> BusinessPosts { get; set; }
        public DbSet<WorkPhoto> WorkPhotos { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<CashSession> CashSessions { get; set; }
        public DbSet<CashHandover> CashHandovers { get; set; }
        public DbSet<CashMovement> CashMovements { get; set; }
        public DbSet<SafeDeposit> SafeDeposits { get; set; }
        public DbSet<TrustedRecipient> TrustedRecipients { get; set; }
        public DbSet<SafeCustodyHandover> SafeCustodyHandovers { get; set; }
        public DbSet<FinancialAdjustment> FinancialAdjustments { get; set; }
        public DbSet<BusinessCommissionBase> BusinessCommissionBases { get; set; }
        public DbSet<WorkerAdvanceApplication> WorkerAdvanceApplications { get; set; }
        public DbSet<AuditChainHead> AuditChainHeads { get; set; }
        public DbSet<AuditAnchor> AuditAnchors { get; set; }
        public DbSet<IdempotencyKey> IdempotencyKeys { get; set; }

        // ── Aislamiento multiempresa (docs/REGLAS-CONTABLES.md §10.4; Finanzas 2 T4, auditoría AZ-021).
        // Defensa en profundidad sobre el filtro explícito de cada consulta: con la empresa de la petición fijada (la pone
        // el middleware de Program.cs a partir del token del personal), TODA consulta de una entidad con BusinessId solo
        // ve esa empresa, aunque el código olvide filtrarla. Queda en null (sin filtro) para el operador de la plataforma,
        // la API pública, el login y los comandos y jobs, que trabajan con varias empresas a propósito.
        // Excepciones: Businesses (la empresa misma; la valida TenantGuard) y las consultas con IgnoreQueryFilters()
        // (los SELECT … FOR UPDATE en SQL, que ya filtran por su identificador y no deben envolverse en una subconsulta).
        public Guid? EmpresaActual { get; set; }

        // ── Auditoría (docs/FINANZAS.md, F1): las filas nuevas de AuditLog se sellan aquí, encadenadas por empresa.
        // La cabeza de la cadena se bloquea con FOR UPDATE dentro de la misma transacción del cambio, así dos
        // peticiones a la vez nunca bifurcan la cadena y la bitácora se guarda junto con el movimiento (o ninguno).
        public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
            SaveChangesAsync(acceptAllChangesOnSuccess).GetAwaiter().GetResult();

        public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            var nuevos = ChangeTracker.Entries<AuditLog>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
            if (nuevos.Count == 0) return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

            var propia = Database.CurrentTransaction == null;
            await using var tx = propia ? await Database.BeginTransactionAsync(cancellationToken) : null;
            foreach (var grupo in nuevos.GroupBy(x => x.BusinessId))
            {
                var b = grupo.Key;
                // Primero el candado exclusivo; solo si la empresa aún no tiene cabeza se crea (la migración ya la siembra
                // para las empresas existentes). Un INSERT IGNORE previo tomaría un candado compartido y dos peticiones
                // a la vez se bloquearían entre sí (deadlock).
                var cabeza = (await AuditChainHeads.FromSqlInterpolated($"SELECT * FROM AuditChainHeads WHERE BusinessId = {b} FOR UPDATE")
                    .IgnoreQueryFilters().AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault();
                if (cabeza == null)
                {
                    await Database.ExecuteSqlInterpolatedAsync(
                        $"INSERT IGNORE INTO AuditChainHeads (BusinessId, LastHash, Count) VALUES ({b}, {AuditoriaHash.Genesis(b)}, 0)", cancellationToken);
                    cabeza = (await AuditChainHeads.FromSqlInterpolated($"SELECT * FROM AuditChainHeads WHERE BusinessId = {b} FOR UPDATE")
                        .IgnoreQueryFilters().AsNoTracking().ToListAsync(cancellationToken)).Single();
                }
                var anterior = cabeza.LastHash;
                foreach (var fila in grupo)
                {
                    fila.At = AuditoriaHash.Truncar(fila.At == default ? DateTime.UtcNow : fila.At);
                    fila.PrevHash = anterior;
                    fila.HashVersion = AuditoriaHash.VersionActual;
                    fila.Hash = AuditoriaHash.Calcular(fila);
                    anterior = fila.Hash;
                }
                var n = grupo.Count();
                await Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE AuditChainHeads SET LastHash = {anterior}, Count = Count + {n} WHERE BusinessId = {b}", cancellationToken);
            }
            var r = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (tx != null) await tx.CommitAsync(cancellationToken);
            return r;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {

            base.OnModelCreating(modelBuilder);

            // 🔗 Relación uno a muchos: un Business tiene varios Users
            modelBuilder.Entity<Business>()
                .HasMany(b => b.Users)
                .WithOne(u => u.Business)
                .HasForeignKey(u => u.BusinessId);

            // Usuario único en todo el sistema (MySQL admite varios NULL en un índice único)
            modelBuilder.Entity<User>()
                .HasIndex(u => u.Username)
                .IsUnique();

            // Configuración adicional
            modelBuilder.Entity<Appointment>()
                .Property(a => a.Status)
                .HasDefaultValue("Pending");

            modelBuilder.Entity<Appointment>()
                .Property(a => a.CreatedAt)
                .HasDefaultValueSql("CURRENT_TIMESTAMP");

            // 🔹 UserService (clave compuesta)
            modelBuilder.Entity<UserService>()
                .HasKey(us => new { us.UserId, us.ServiceId });

            modelBuilder.Entity<UserService>()
                .HasOne(us => us.User)
                .WithMany(u => u.UserServices)
                .HasForeignKey(us => us.UserId);

            modelBuilder.Entity<UserService>()
                .HasOne(us => us.Service)
                .WithMany(s => s.UserServices)
                .HasForeignKey(us => us.ServiceId);

            // 🔹 Permission (catálogo)
            modelBuilder.Entity<Permission>()
                .HasIndex(p => p.Code)
                .IsUnique();

            modelBuilder.Entity<Permission>().HasData(
                PermissionCodes.Catalog.Select((kv, index) => new Permission
                {
                    PermissionId = index + 1,
                    Code = kv.Key,
                    Description = kv.Value
                })
            );

            // 🔹 UserPermission (clave compuesta)
            modelBuilder.Entity<UserPermission>()
                .HasKey(up => new { up.UserId, up.PermissionId });

            modelBuilder.Entity<UserPermission>()
                .HasOne(up => up.User)
                .WithMany(u => u.UserPermissions)
                .HasForeignKey(up => up.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserPermission>()
                .HasOne(up => up.Permission)
                .WithMany(p => p.UserPermissions)
                .HasForeignKey(up => up.PermissionId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<UserPermission>()
                .HasOne(up => up.GrantedByUser)
                .WithMany()
                .HasForeignKey(up => up.GrantedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            // 🔗 Relación uno a muchos: un Business tiene su horario semanal (7 filas, una por día)
            modelBuilder.Entity<Business>()
                .HasMany(b => b.BusinessSchedules)
                .WithOne(bs => bs.Business)
                .HasForeignKey(bs => bs.BusinessId);

            // 🔹 Category: al desaparecer una categoría, sus servicios quedan sin categoría
            modelBuilder.Entity<Category>()
                .HasOne(c => c.Business)
                .WithMany()
                .HasForeignKey(c => c.BusinessId);

            // Las tablas originales (scripts SQL) guardan los Guid como char(36) utf8mb4;
            // las columnas nuevas deben coincidir para que las FK sean compatibles.
            modelBuilder.Entity<ContactRequest>().Property(c => c.ContactRequestId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<ContactRequest>().HasIndex(c => new { c.Status, c.CreatedAt });
            modelBuilder.Entity<ContactRequest>().HasOne(c => c.Plan).WithMany().HasForeignKey(c => c.PlanId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<ContactRequest>().HasOne(c => c.Addon).WithMany().HasForeignKey(c => c.AddonId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<SiteSettings>().Property(s => s.Id).ValueGeneratedNever();

            modelBuilder.Entity<Category>().Property(c => c.CategoryId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Category>().Property(c => c.BusinessId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Service>().Property(s => s.CategoryId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Category>().Property(c => c.Audience).HasColumnType("varchar(10)");
            // "También aparece en" (otras categorías del servicio, solo para la web)
            modelBuilder.Entity<ServiceExtraCategory>().HasKey(x => new { x.ServiceId, x.CategoryId });
            Col<ServiceExtraCategory>(x => x.ServiceId); Col<ServiceExtraCategory>(x => x.CategoryId);
            modelBuilder.Entity<ServiceExtraCategory>().HasOne(x => x.Service).WithMany(s => s.AlsoCategories).HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<ServiceExtraCategory>().HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PasswordResetToken>().Property(t => t.PasswordResetTokenId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<PasswordResetToken>().Property(t => t.UserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<PasswordResetToken>().HasIndex(t => t.TokenHash).IsUnique().HasDatabaseName("IX_PasswordResetTokens_Hash");

            modelBuilder.Entity<Business>().HasIndex(b => b.Slug).IsUnique().HasDatabaseName("IX_Businesses_Slug");
            modelBuilder.Entity<Business>().Property(b => b.CancelLimitHours).HasDefaultValue(2);
            modelBuilder.Entity<Business>().Property(b => b.Status).HasDefaultValue(BusinessStatus.Approved);
            // Sin FK a Users (evita el ciclo Business ↔ User); se valida en UsersController
            modelBuilder.Entity<Business>().Property(b => b.OwnerUserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<EmailOutbox>().ToTable("EmailOutbox");
            modelBuilder.Entity<EmailOutbox>().Property(e => e.EmailOutboxId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<EmailOutbox>().HasIndex(e => new { e.Status, e.NextAttemptAt }).HasDatabaseName("IX_EmailOutbox_Status_Next");
            modelBuilder.Entity<WhatsAppOutbox>().ToTable("WhatsAppOutbox");
            modelBuilder.Entity<WhatsAppOutbox>().Property(e => e.WhatsAppOutboxId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<WhatsAppOutbox>().Property(e => e.BusinessId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<WhatsAppOutbox>().Property(e => e.AppointmentId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<WhatsAppOutbox>().Property(e => e.ClientId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<WhatsAppOutbox>().HasIndex(e => e.IdempotencyKey).IsUnique().HasDatabaseName("UX_WhatsAppOutbox_Key");
            modelBuilder.Entity<WhatsAppOutbox>().HasIndex(e => new { e.Status, e.NextAttemptAt }).HasDatabaseName("IX_WhatsAppOutbox_Status_Next");
            modelBuilder.Entity<ClientSession>().HasKey(s => s.ClientSessionId);
            modelBuilder.Entity<ClientSession>().Property(s => s.ClientSessionId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<ClientSession>().Property(s => s.ClientId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<ClientSession>().HasIndex(s => s.TokenHash).IsUnique().HasDatabaseName("IX_ClientSessions_TokenHash");
            modelBuilder.Entity<ClientSession>().HasOne(s => s.Client).WithMany().HasForeignKey(s => s.ClientId).OnDelete(DeleteBehavior.Cascade);

            foreach (var prop in new[] { "ReviewId", "BusinessId", "AppointmentId", "ClientId", "UserId", "ServiceId", "RepliedByUserId" })
                modelBuilder.Entity<Review>().Property(prop).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Review>().HasIndex(r => r.AppointmentId).IsUnique().HasDatabaseName("IX_Reviews_Appointment");
            modelBuilder.Entity<Review>().HasIndex(r => new { r.BusinessId, r.CreatedAt }).HasDatabaseName("IX_Reviews_Business");
            modelBuilder.Entity<Review>().HasOne(r => r.Appointment).WithMany().HasForeignKey(r => r.AppointmentId);
            modelBuilder.Entity<Review>().HasOne(r => r.Client).WithMany().HasForeignKey(r => r.ClientId);

            foreach (var prop in new[] { "NotificationId", "BusinessId", "UserId", "AppointmentId" })
                modelBuilder.Entity<StaffNotification>().Property(prop).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<StaffNotification>()
                .HasIndex(n => new { n.UserId, n.ReadAt, n.CreatedAt })
                .HasDatabaseName("IX_StaffNotifications_User");

            modelBuilder.Entity<AppointmentHistory>().Property(h => h.HistoryId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<AppointmentHistory>().Property(h => h.AppointmentId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<AppointmentHistory>().Property(h => h.ByUserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Appointment>().Property(a => a.CreatedByUserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Appointment>().Property(a => a.BundleId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<Appointment>().HasIndex(a => a.BundleId).HasDatabaseName("IX_Appointments_BundleId");
            modelBuilder.Entity<AppointmentHistory>()
                .HasOne(h => h.Appointment)
                .WithMany(a => a.History)
                .HasForeignKey(h => h.AppointmentId)
                .OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Appointment>()
                .HasIndex(a => new { a.BusinessId, a.DateTimeStart })
                .HasDatabaseName("IX_Appointments_Business_Start");

            modelBuilder.Entity<TimeOffRequest>().Property(t => t.TimeOffId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<TimeOffRequest>().Property(t => t.BusinessId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<TimeOffRequest>().Property(t => t.UserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<TimeOffRequest>().Property(t => t.CreatedByUserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<TimeOffRequest>().Property(t => t.ReviewedByUserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<TimeOffRequest>()
                .HasOne(t => t.User)
                .WithMany()
                .HasForeignKey(t => t.UserId);
            modelBuilder.Entity<TimeOffRequest>()
                .HasIndex(t => new { t.UserId, t.Status, t.StartDate })
                .HasDatabaseName("IX_TimeOff_User_Status_Start");
            modelBuilder.Entity<TimeOffRequest>()
                .HasIndex(t => new { t.BusinessId, t.Status })
                .HasDatabaseName("IX_TimeOff_Business_Status");

            modelBuilder.Entity<SubscriptionPayment>().Property(p => p.PaymentId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<SubscriptionPayment>().Property(p => p.BusinessId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<SubscriptionPayment>().Property(p => p.RecordedByUserId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<SubscriptionPayment>().HasIndex(p => new { p.BusinessId, p.PaidAt }).HasDatabaseName("IX_SubscriptionPayments_Business_PaidAt");
            modelBuilder.Entity<SubscriptionPayment>().HasIndex(p => p.PaidAt).HasDatabaseName("IX_SubscriptionPayments_PaidAt");
            modelBuilder.Entity<Business>().Property(b => b.BillingCycle).HasDefaultValue(BillingCycles.Monthly);

            modelBuilder.Entity<ValleyConfig>().Property(v => v.BusinessId).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            modelBuilder.Entity<ValleyConfig>().Property(v => v.Mode).HasDefaultValue(ValleyModes.Percent);

            modelBuilder.Entity<Service>()
                .HasOne(s => s.Category)
                .WithMany(c => c.Services)
                .HasForeignKey(s => s.CategoryId)
                .OnDelete(DeleteBehavior.SetNull);

            // ── Contabilidad: Guid con la collation de las tablas heredadas
            void Col<T>(System.Linq.Expressions.Expression<Func<T, Guid>> p) where T : class =>
                modelBuilder.Entity<T>().Property(p).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            void ColN<T>(System.Linq.Expressions.Expression<Func<T, Guid?>> p) where T : class =>
                modelBuilder.Entity<T>().Property(p).HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
            Col<AppointmentPayment>(x => x.PaymentId); Col<AppointmentPayment>(x => x.BusinessId); Col<AppointmentPayment>(x => x.AppointmentId);
            ColN<AppointmentPayment>(x => x.RecordedByUserId); ColN<AppointmentPayment>(x => x.VoidedByUserId);
            modelBuilder.Entity<AppointmentPayment>().HasOne(x => x.Appointment).WithMany(a => a.Payments).HasForeignKey(x => x.AppointmentId);
            modelBuilder.Entity<AppointmentPayment>().HasIndex(x => new { x.BusinessId, x.PaidOn }).HasDatabaseName("IX_AppointmentPayments_Business_PaidOn");
            Col<ExpenseCategory>(x => x.CategoryId); Col<ExpenseCategory>(x => x.BusinessId);
            modelBuilder.Entity<ExpenseCategory>().HasIndex(x => x.BusinessId);
            Col<Expense>(x => x.ExpenseId); Col<Expense>(x => x.BusinessId); Col<Expense>(x => x.CategoryId);
            ColN<Expense>(x => x.RecordedByUserId); ColN<Expense>(x => x.VoidedByUserId);
            modelBuilder.Entity<Expense>().HasIndex(x => new { x.BusinessId, x.Date }).HasDatabaseName("IX_Expenses_Business_Date");
            Col<CashDay>(x => x.CashDayId); Col<CashDay>(x => x.BusinessId); ColN<CashDay>(x => x.ClosedByUserId);
            modelBuilder.Entity<CashDay>().HasIndex(x => new { x.BusinessId, x.Date }).IsUnique().HasDatabaseName("IX_CashDays_Business_Date");
            Col<WorkerPayProfile>(x => x.UserId); Col<WorkerPayProfile>(x => x.BusinessId); ColN<WorkerPayProfile>(x => x.UpdatedByUserId);
            modelBuilder.Entity<WorkerPayProfile>().Property(x => x.Scheme).HasDefaultValue(PaySchemes.None);
            modelBuilder.Entity<WorkerPayProfile>().HasOne(x => x.User).WithOne().HasForeignKey<WorkerPayProfile>(x => x.UserId);
            // T14: documento y cuenta cifrados en la base (DatoPersonal); el texto cifrado no cabe en 30/120
            modelBuilder.Entity<WorkerPayProfile>().Property(x => x.DocumentNumber).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            modelBuilder.Entity<WorkerPayProfile>().Property(x => x.PaymentAccount).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            modelBuilder.Entity<WorkerServiceRate>().HasKey(x => new { x.UserId, x.ServiceId });
            Col<WorkerServiceRate>(x => x.UserId); Col<WorkerServiceRate>(x => x.ServiceId);
            modelBuilder.Entity<WorkerServiceRate>().HasOne(x => x.Profile).WithMany(p => p.ServiceRates).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            Col<WorkerAdvance>(x => x.AdvanceId); Col<WorkerAdvance>(x => x.BusinessId); Col<WorkerAdvance>(x => x.UserId);
            ColN<WorkerAdvance>(x => x.RecordedByUserId); ColN<WorkerAdvance>(x => x.ClosureId);
            modelBuilder.Entity<WorkerAdvance>().HasIndex(x => new { x.BusinessId, x.UserId, x.Date }).HasDatabaseName("IX_WorkerAdvances_Business_User_Date");
            Col<PayClosure>(x => x.ClosureId); Col<PayClosure>(x => x.BusinessId); ColN<PayClosure>(x => x.CreatedByUserId); ColN<PayClosure>(x => x.VoidedByUserId);
            modelBuilder.Entity<PayClosure>().HasIndex(x => new { x.BusinessId, x.Number }).IsUnique().HasDatabaseName("IX_PayClosures_Business_Number");
            modelBuilder.Entity<PayClosure>().HasIndex(x => new { x.BusinessId, x.From, x.To }).HasDatabaseName("IX_PayClosures_Business_Range");
            Col<PayClosureWorker>(x => x.ClosureWorkerId); Col<PayClosureWorker>(x => x.ClosureId); Col<PayClosureWorker>(x => x.BusinessId); Col<PayClosureWorker>(x => x.UserId);
            modelBuilder.Entity<PayClosureWorker>().HasOne(x => x.Closure).WithMany(c => c.Workers).HasForeignKey(x => x.ClosureId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PayClosureWorker>().HasIndex(x => new { x.BusinessId, x.UserId }).HasDatabaseName("IX_PayClosureWorkers_Business_User");
            modelBuilder.Entity<PayClosureWorker>().Property(x => x.DocumentNumber).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            modelBuilder.Entity<PayClosureWorker>().Property(x => x.PaymentAccount).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            Col<PayClosureLine>(x => x.LineId); Col<PayClosureLine>(x => x.ClosureWorkerId); Col<PayClosureLine>(x => x.AppointmentId);
            modelBuilder.Entity<PayClosureLine>().HasOne(x => x.Worker).WithMany(w => w.Lines).HasForeignKey(x => x.ClosureWorkerId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Business>().Property(b => b.TipsPaidInClosure).HasDefaultValue(true);

            // Festivos a elección, contacto protegido y visibilidad en la web
            // Fechas especiales (festivos y cierres o aperturas puntuales) y quién trabaja en ellas
            Col<BusinessDateOverride>(x => x.OverrideId); Col<BusinessDateOverride>(x => x.BusinessId);
            modelBuilder.Entity<BusinessDateOverride>().HasIndex(x => new { x.BusinessId, x.Date }).IsUnique().HasDatabaseName("IX_BusinessDateOverrides_Business_Date");
            modelBuilder.Entity<BusinessDateOverride>().HasOne(x => x.Business).WithMany(b => b.DateOverrides).HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<BusinessDateOverride>().Property(x => x.AllStaff).HasDefaultValue(true);
            modelBuilder.Entity<BusinessDateOverrideStaff>().HasKey(x => new { x.OverrideId, x.UserId });
            Col<BusinessDateOverrideStaff>(x => x.OverrideId); Col<BusinessDateOverrideStaff>(x => x.UserId);
            modelBuilder.Entity<BusinessDateOverrideStaff>().HasOne(x => x.Override).WithMany(o => o.Staff).HasForeignKey(x => x.OverrideId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<BusinessDateOverrideStaff>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);

            // Jornadas propuestas por el equipo (las aprueba la empresa) y "Finalizar mi día"
            Col<UserScheduleProposal>(x => x.ProposalId); Col<UserScheduleProposal>(x => x.BusinessId); Col<UserScheduleProposal>(x => x.UserId);
            ColN<UserScheduleProposal>(x => x.ReviewedByUserId);
            modelBuilder.Entity<UserScheduleProposal>().HasIndex(x => new { x.BusinessId, x.Status }).HasDatabaseName("IX_UserScheduleProposals_Business_Status");
            modelBuilder.Entity<UserScheduleProposal>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            Col<UserDayEnd>(x => x.DayEndId); Col<UserDayEnd>(x => x.BusinessId); Col<UserDayEnd>(x => x.UserId);
            modelBuilder.Entity<UserDayEnd>().HasIndex(x => new { x.UserId, x.Date }).HasDatabaseName("IX_UserDayEnds_User_Date");
            modelBuilder.Entity<UserDayEnd>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            // Almuerzo variable: uno por persona y fecha
            Col<UserDayBreak>(x => x.DayBreakId); Col<UserDayBreak>(x => x.BusinessId); Col<UserDayBreak>(x => x.UserId);
            ColN<UserDayBreak>(x => x.SetByUserId);
            modelBuilder.Entity<UserDayBreak>().HasIndex(x => new { x.UserId, x.Date }).IsUnique().HasDatabaseName("IX_UserDayBreaks_User_Date");
            modelBuilder.Entity<UserDayBreak>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<User>().Property(u => u.ShowOnWeb).HasDefaultValue(true);

            // Galería de la página web de la empresa
            Col<BusinessPhoto>(x => x.PhotoId); Col<BusinessPhoto>(x => x.BusinessId);
            modelBuilder.Entity<BusinessPhoto>().HasIndex(x => new { x.BusinessId, x.SortOrder }).HasDatabaseName("IX_BusinessPhotos_Business_Order");
            modelBuilder.Entity<BusinessPhoto>().HasOne(x => x.Business).WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);

            // Fotos de trabajo: «Su trabajo» por persona y Galería de la empresa (UserId null). docs/GALERIAS.md
            Col<WorkPhoto>(x => x.PhotoId); Col<WorkPhoto>(x => x.BusinessId); ColN<WorkPhoto>(x => x.UserId);
            ColN<WorkPhoto>(x => x.ServiceId); ColN<WorkPhoto>(x => x.CreatedByUserId); ColN<WorkPhoto>(x => x.ReviewedByUserId);
            modelBuilder.Entity<WorkPhoto>().HasIndex(x => new { x.BusinessId, x.UserId, x.SortOrder }).HasDatabaseName("IX_WorkPhotos_Business_User_Order");
            modelBuilder.Entity<WorkPhoto>().HasIndex(x => new { x.BusinessId, x.Status }).HasDatabaseName("IX_WorkPhotos_Business_Status");
            modelBuilder.Entity<WorkPhoto>().HasOne(x => x.Business).WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<WorkPhoto>().HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<WorkPhoto>().HasOne(x => x.Service).WithMany().HasForeignKey(x => x.ServiceId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<WorkPhoto>().Property(x => x.CreatedAt).HasColumnType("datetime(6)");

            // Publicaciones (Novedades de la página pública): el índice sirve al límite de 5, a la consulta pública y a la limpieza
            Col<BusinessPost>(x => x.PostId); Col<BusinessPost>(x => x.BusinessId); ColN<BusinessPost>(x => x.ServiceId);
            modelBuilder.Entity<BusinessPost>().HasIndex(x => new { x.BusinessId, x.Status, x.EndsAt }).HasDatabaseName("IX_BusinessPosts_Business_Status_Ends");
            modelBuilder.Entity<BusinessPost>().HasOne(x => x.Business).WithMany().HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);
            ColN<BusinessPost>(x => x.PromotionId);
            modelBuilder.Entity<BusinessPost>().HasOne(x => x.Promotion).WithMany().HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.SetNull);
            modelBuilder.Entity<BusinessPost>().Property(x => x.CreatedAt).HasColumnType("datetime(6)");
            modelBuilder.Entity<BusinessPost>().Property(x => x.UpdatedAt).HasColumnType("datetime(6)");

            // Adicionales (productos o comodidades que se suman al turno)
            Col<Extra>(x => x.ExtraId); Col<Extra>(x => x.BusinessId);
            modelBuilder.Entity<Extra>().HasIndex(x => x.BusinessId).HasDatabaseName("IX_Extras_Business");
            modelBuilder.Entity<Extra>().Property(x => x.AllCategories).HasDefaultValue(true);
            modelBuilder.Entity<ExtraCategory>().HasKey(x => new { x.ExtraId, x.CategoryId });
            Col<ExtraCategory>(x => x.ExtraId); Col<ExtraCategory>(x => x.CategoryId);
            modelBuilder.Entity<ExtraCategory>().HasOne(x => x.Extra).WithMany(e => e.Categories).HasForeignKey(x => x.ExtraId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<ExtraCategory>().HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Cascade);
            Col<AppointmentExtra>(x => x.AppointmentExtraId); Col<AppointmentExtra>(x => x.BusinessId); Col<AppointmentExtra>(x => x.AppointmentId);
            ColN<AppointmentExtra>(x => x.ExtraId); ColN<AppointmentExtra>(x => x.AddedByUserId); ColN<AppointmentExtra>(x => x.VoidedByUserId);
            modelBuilder.Entity<AppointmentExtra>().HasOne(x => x.Appointment).WithMany(a => a.Extras).HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<AppointmentExtra>().HasIndex(x => x.AppointmentId).HasDatabaseName("IX_AppointmentExtras_Appointment");

            // Líneas de descuento del turno (promociones P1, REGLAS-CONTABLES §5.3)
            Col<AppointmentDiscount>(x => x.AppointmentDiscountId); Col<AppointmentDiscount>(x => x.BusinessId); Col<AppointmentDiscount>(x => x.AppointmentId);
            ColN<AppointmentDiscount>(x => x.PromotionId); ColN<AppointmentDiscount>(x => x.GiftCardId);
            ColN<AppointmentDiscount>(x => x.CreatedByUserId); ColN<AppointmentDiscount>(x => x.VoidedByUserId);
            modelBuilder.Entity<AppointmentDiscount>().HasOne(x => x.Appointment).WithMany(a => a.Discounts).HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<AppointmentDiscount>().HasIndex(x => x.AppointmentId).HasDatabaseName("IX_AppointmentDiscounts_Appointment");
            modelBuilder.Entity<AppointmentDiscount>().HasIndex(x => new { x.BusinessId, x.Origin }).HasDatabaseName("IX_AppointmentDiscounts_Business_Origin");

            // Promociones (P2)
            Col<Promotion>(x => x.PromotionId); Col<Promotion>(x => x.BusinessId); ColN<Promotion>(x => x.CreatedByUserId);
            modelBuilder.Entity<Promotion>().HasIndex(x => new { x.BusinessId, x.Code }).IsUnique().HasDatabaseName("IX_Promotions_Business_Code");
            modelBuilder.Entity<Promotion>().Property(x => x.ChannelWeb).HasDefaultValue(true);
            modelBuilder.Entity<Promotion>().Property(x => x.ChannelPanel).HasDefaultValue(true);
            modelBuilder.Entity<Promotion>().Property(x => x.AllServices).HasDefaultValue(true);
            modelBuilder.Entity<Promotion>().Property(x => x.Active).HasDefaultValue(true);
            modelBuilder.Entity<PromotionService>().HasKey(x => new { x.PromotionId, x.ServiceId });
            Col<PromotionService>(x => x.PromotionId); Col<PromotionService>(x => x.ServiceId);
            modelBuilder.Entity<PromotionService>().HasOne(x => x.Promotion).WithMany(p => p.Services).HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PromotionCategory>().HasKey(x => new { x.PromotionId, x.CategoryId });
            Col<PromotionCategory>(x => x.PromotionId); Col<PromotionCategory>(x => x.CategoryId);
            modelBuilder.Entity<PromotionCategory>().HasOne(x => x.Promotion).WithMany(p => p.Categories).HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PromotionClient>().HasKey(x => new { x.PromotionId, x.ClientId });
            Col<PromotionClient>(x => x.PromotionId); Col<PromotionClient>(x => x.ClientId);
            modelBuilder.Entity<PromotionClient>().HasOne(x => x.Promotion).WithMany(p => p.Clients).HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Cascade);
            Col<PromotionRedemption>(x => x.RedemptionId); Col<PromotionRedemption>(x => x.BusinessId); Col<PromotionRedemption>(x => x.PromotionId);
            Col<PromotionRedemption>(x => x.AppointmentId); Col<PromotionRedemption>(x => x.ClientId);
            ColN<PromotionRedemption>(x => x.CreatedByUserId); ColN<PromotionRedemption>(x => x.ReleasedByUserId);
            modelBuilder.Entity<PromotionRedemption>().HasOne(x => x.Promotion).WithMany().HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PromotionRedemption>().HasIndex(x => new { x.PromotionId, x.ClientId, x.Status }).HasDatabaseName("IX_PromotionRedemptions_Promotion_Client");
            modelBuilder.Entity<PromotionRedemption>().HasIndex(x => x.AppointmentId).HasDatabaseName("IX_PromotionRedemptions_Appointment");

            // Tarjetas de regalo (P5): saldo del cliente con su libro de movimientos
            Col<GiftCard>(x => x.GiftCardId); Col<GiftCard>(x => x.BusinessId); ColN<GiftCard>(x => x.BatchId); ColN<GiftCard>(x => x.ServiceId);
            ColN<GiftCard>(x => x.BuyerClientId); ColN<GiftCard>(x => x.HolderClientId); ColN<GiftCard>(x => x.CreatedByUserId);
            modelBuilder.Entity<GiftCard>().HasIndex(x => x.Code).IsUnique().HasDatabaseName("IX_GiftCards_Code");
            modelBuilder.Entity<GiftCard>().HasIndex(x => new { x.BusinessId, x.Status }).HasDatabaseName("IX_GiftCards_Business_Status");
            modelBuilder.Entity<GiftCard>().HasIndex(x => x.BatchId).HasDatabaseName("IX_GiftCards_Batch");
            modelBuilder.Entity<GiftCard>().Property(x => x.TermsVersion).HasDefaultValue(GiftCardTerms.Version);
            Col<GiftCardBatch>(x => x.BatchId); Col<GiftCardBatch>(x => x.BusinessId); ColN<GiftCardBatch>(x => x.ServiceId); ColN<GiftCardBatch>(x => x.CreatedByUserId);
            modelBuilder.Entity<GiftCardBatch>().HasIndex(x => new { x.BusinessId, x.Number }).IsUnique().HasDatabaseName("IX_GiftCardBatches_Business_Number");
            Col<GiftCardMovement>(x => x.MovementId); Col<GiftCardMovement>(x => x.BusinessId); Col<GiftCardMovement>(x => x.GiftCardId);
            ColN<GiftCardMovement>(x => x.PaymentId); ColN<GiftCardMovement>(x => x.DiscountId); ColN<GiftCardMovement>(x => x.AppointmentId);
            ColN<GiftCardMovement>(x => x.ReversesMovementId); ColN<GiftCardMovement>(x => x.CashSessionId); ColN<GiftCardMovement>(x => x.ByUserId);
            modelBuilder.Entity<GiftCardMovement>().HasOne(x => x.GiftCard).WithMany(g => g.Movements).HasForeignKey(x => x.GiftCardId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<GiftCardMovement>().HasIndex(x => new { x.BusinessId, x.OccurredOn }).HasDatabaseName("IX_GiftCardMovements_Business_Date");
            modelBuilder.Entity<GiftCardMovement>().HasIndex(x => x.PaymentId).HasDatabaseName("IX_GiftCardMovements_Payment");
            modelBuilder.Entity<GiftCardMovement>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_GiftCardMovements_Session");
            ColN<AppointmentPayment>(x => x.GiftCardId);
            modelBuilder.Entity<Business>().Property(x => x.GiftCardValidityMonths).HasDefaultValue(GiftCardTerms.MesesMinimos);

            // Auditoría y anti-duplicados (docs/FINANZAS.md, F1)
            Col<AuditLog>(x => x.BusinessId); ColN<AuditLog>(x => x.UserId); ColN<AuditLog>(x => x.EntityId);
            modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.BusinessId, x.At }).HasDatabaseName("IX_AuditLogs_Business_At");
            modelBuilder.Entity<AuditLog>().HasIndex(x => new { x.BusinessId, x.Entity, x.EntityId }).HasDatabaseName("IX_AuditLogs_Business_Entity");
            Col<AuditChainHead>(x => x.BusinessId);
            // T14: anclas enviadas por correo (último hash y conteo de la cadena)
            Col<AuditAnchor>(x => x.BusinessId);
            modelBuilder.Entity<AuditAnchor>().HasIndex(x => new { x.BusinessId, x.SentAt }).HasDatabaseName("IX_AuditAnchors_Business_SentAt");
            modelBuilder.Entity<AuditLog>().Property(x => x.HashVersion).HasDefaultValue(1);
            Col<IdempotencyKey>(x => x.BusinessId);
            modelBuilder.Entity<IdempotencyKey>().HasIndex(x => new { x.BusinessId, x.Key }).IsUnique().HasDatabaseName("IX_IdempotencyKeys_Business_Key");
            modelBuilder.Entity<IdempotencyKey>().HasIndex(x => x.CreatedAt).HasDatabaseName("IX_IdempotencyKeys_CreatedAt");
            ColN<Expense>(x => x.UpdatedByUserId); ColN<WorkerAdvance>(x => x.VoidedByUserId);

            // Sesiones de caja (docs/FINANZAS.md, F3)
            Col<CashSession>(x => x.CashSessionId); Col<CashSession>(x => x.BusinessId); Col<CashSession>(x => x.ResponsibleUserId);
            ColN<CashSession>(x => x.OpenedByUserId); ColN<CashSession>(x => x.ClosedByUserId);
            modelBuilder.Entity<CashSession>().HasIndex(x => new { x.BusinessId, x.Number }).IsUnique().HasDatabaseName("IX_CashSessions_Business_Number");
            modelBuilder.Entity<CashSession>().HasIndex(x => new { x.BusinessId, x.BusinessDate }).HasDatabaseName("IX_CashSessions_Business_Date");
            Col<CashHandover>(x => x.HandoverId); Col<CashHandover>(x => x.CashSessionId); Col<CashHandover>(x => x.BusinessId);
            Col<CashHandover>(x => x.FromUserId); Col<CashHandover>(x => x.ToUserId); ColN<CashHandover>(x => x.RecordedByUserId);
            modelBuilder.Entity<CashHandover>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_CashHandovers_Session");
            Col<CashMovement>(x => x.MovementId); Col<CashMovement>(x => x.CashSessionId); Col<CashMovement>(x => x.BusinessId);
            ColN<CashMovement>(x => x.RecordedByUserId); ColN<CashMovement>(x => x.VoidedByUserId);
            // Caja fuerte T1: destinatario de la entrega; la cédula cifrada no cabe en 20
            ColN<CashMovement>(x => x.RecipientUserId); ColN<CashMovement>(x => x.RecipientId);
            modelBuilder.Entity<CashMovement>().Property(x => x.RecipientDocument).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            Col<TrustedRecipient>(x => x.RecipientId); Col<TrustedRecipient>(x => x.BusinessId);
            ColN<TrustedRecipient>(x => x.CreatedByUserId); ColN<TrustedRecipient>(x => x.UpdatedByUserId);
            modelBuilder.Entity<TrustedRecipient>().Property(x => x.DocumentNumber).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            modelBuilder.Entity<TrustedRecipient>().HasIndex(x => x.BusinessId).HasDatabaseName("IX_TrustedRecipients_Business");
            // Caja fuerte T2: responsable con entrega y aceptación
            Col<SafeCustodyHandover>(x => x.HandoverId); Col<SafeCustodyHandover>(x => x.BusinessId); Col<SafeCustodyHandover>(x => x.ToUserId);
            Col<SafeCustodyHandover>(x => x.RequestedByUserId); ColN<SafeCustodyHandover>(x => x.FromUserId); ColN<SafeCustodyHandover>(x => x.DecidedByUserId);
            modelBuilder.Entity<SafeCustodyHandover>().HasIndex(x => new { x.BusinessId, x.Status }).HasDatabaseName("IX_SafeCustody_Business_Status");
            modelBuilder.Entity<CashMovement>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_CashMovements_Session");
            modelBuilder.Entity<CashMovement>().Property(x => x.Nature).HasDefaultValue(CashNatures.Other);
            modelBuilder.Entity<CashMovement>().HasIndex(x => new { x.BusinessId, x.Place }).HasDatabaseName("IX_CashMovements_Business_Place");
            Col<SafeDeposit>(x => x.DepositId); Col<SafeDeposit>(x => x.BusinessId);
            ColN<SafeDeposit>(x => x.RecordedByUserId); ColN<SafeDeposit>(x => x.VoidedByUserId);
            // Caja fuerte T3: tipo de salida y destinatario (los registros anteriores son consignaciones)
            modelBuilder.Entity<SafeDeposit>().Property(x => x.Kind).HasDefaultValue(SafeOutKinds.Bank);
            ColN<SafeDeposit>(x => x.RecipientUserId); ColN<SafeDeposit>(x => x.RecipientId);
            modelBuilder.Entity<SafeDeposit>().Property(x => x.RecipientDocument).HasMaxLength(512).HasConversion(DatoPersonal.Convertidor);
            ColN<AppointmentPayment>(x => x.TipApprovedByUserId);
            ColN<AppointmentPayment>(x => x.RegularizationApprovedByUserId); ColN<AppointmentPayment>(x => x.CountedInSessionId);
            ColN<Appointment>(x => x.ChargeDecidedByUserId);
            ColN<AppointmentPayment>(x => x.AssignedByUserId); ColN<Business>(x => x.CashContingencyByUserId);
            Col<FinancialAdjustment>(x => x.AdjustmentId); Col<FinancialAdjustment>(x => x.BusinessId); Col<FinancialAdjustment>(x => x.SourceId);
            Col<FinancialAdjustment>(x => x.RecordedByUserId); Col<FinancialAdjustment>(x => x.AuthorizedByUserId);
            ColN<FinancialAdjustment>(x => x.CashSessionId); ColN<FinancialAdjustment>(x => x.VoidedByUserId);
            modelBuilder.Entity<FinancialAdjustment>().HasIndex(x => new { x.BusinessId, x.Number }).IsUnique().HasDatabaseName("IX_FinancialAdjustments_Business_Number");
            modelBuilder.Entity<FinancialAdjustment>().HasIndex(x => x.SourceId).HasDatabaseName("IX_FinancialAdjustments_Source");
            modelBuilder.Entity<FinancialAdjustment>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_FinancialAdjustments_CashSession");
            Col<BusinessCommissionBase>(x => x.Id); Col<BusinessCommissionBase>(x => x.BusinessId); ColN<BusinessCommissionBase>(x => x.CreatedByUserId);
            modelBuilder.Entity<BusinessCommissionBase>().HasIndex(x => new { x.BusinessId, x.ValidFrom }).HasDatabaseName("IX_BusinessCommissionBases_Business_From");
            ColN<PayClosureLine>(x => x.PaymentId);
            Col<WorkerAdvanceApplication>(x => x.ApplicationId); Col<WorkerAdvanceApplication>(x => x.BusinessId); Col<WorkerAdvanceApplication>(x => x.AdvanceId);
            Col<WorkerAdvanceApplication>(x => x.ClosureId); Col<WorkerAdvanceApplication>(x => x.UserId);
            modelBuilder.Entity<WorkerAdvanceApplication>().HasIndex(x => x.AdvanceId).HasDatabaseName("IX_WorkerAdvanceApplications_Advance");
            modelBuilder.Entity<WorkerAdvanceApplication>().HasIndex(x => x.ClosureId).HasDatabaseName("IX_WorkerAdvanceApplications_Closure");
            modelBuilder.Entity<WorkerAdvance>().Property(x => x.WorkerConsent).HasDefaultValue(true);
            modelBuilder.Entity<PayClosureLine>().Property(x => x.Base).HasDefaultValue(CommissionBases.Attended);
            modelBuilder.Entity<SafeDeposit>().HasIndex(x => new { x.BusinessId, x.Date }).HasDatabaseName("IX_SafeDeposits_Business_Date");
            ColN<AppointmentPayment>(x => x.CashSessionId); ColN<Expense>(x => x.CashSessionId); ColN<WorkerAdvance>(x => x.CashSessionId);
            modelBuilder.Entity<AppointmentPayment>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_AppointmentPayments_CashSession");
            modelBuilder.Entity<Expense>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_Expenses_CashSession");
            modelBuilder.Entity<WorkerAdvance>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_WorkerAdvances_CashSession");
            modelBuilder.Entity<Business>().Property(b => b.RequireOpenCash).HasDefaultValue(true);
            modelBuilder.Entity<Business>().Property(b => b.AskBirthday).HasDefaultValue(false);
            modelBuilder.Entity<Business>().Property(b => b.ShowServiceNotice).HasDefaultValue(false);

            // Cierres rectificativos y ajustes posteriores (docs/FINANZAS.md, F5)
            ColN<PayClosure>(x => x.ReplacesClosureId); ColN<PayClosure>(x => x.ReplacedByClosureId); ColN<PayClosure>(x => x.ReplacedByUserId);
            Col<PayClosureAdjustment>(x => x.AdjustmentId); Col<PayClosureAdjustment>(x => x.BusinessId); Col<PayClosureAdjustment>(x => x.OriginClosureId);
            Col<PayClosureAdjustment>(x => x.UserId); ColN<PayClosureAdjustment>(x => x.CreatedByUserId); ColN<PayClosureAdjustment>(x => x.AppliedInClosureId);
            ColN<PayClosureAdjustment>(x => x.VoidedByUserId);
            modelBuilder.Entity<PayClosureAdjustment>().HasIndex(x => x.OriginClosureId).HasDatabaseName("IX_PayClosureAdjustments_Origin");
            modelBuilder.Entity<PayClosureAdjustment>().HasIndex(x => new { x.BusinessId, x.AppliedInClosureId }).HasDatabaseName("IX_PayClosureAdjustments_Applied");

            // Pagos de nómina (docs/FINANZAS.md, F4)
            Col<WorkerPayout>(x => x.PayoutId); Col<WorkerPayout>(x => x.BusinessId); Col<WorkerPayout>(x => x.UserId); Col<WorkerPayout>(x => x.ClosureWorkerId);
            ColN<WorkerPayout>(x => x.CashSessionId); ColN<WorkerPayout>(x => x.RecordedByUserId); ColN<WorkerPayout>(x => x.VoidedByUserId);
            modelBuilder.Entity<WorkerPayout>().HasIndex(x => x.ClosureWorkerId).HasDatabaseName("IX_WorkerPayouts_ClosureWorker");
            modelBuilder.Entity<WorkerPayout>().HasIndex(x => new { x.BusinessId, x.UserId, x.PaidOn }).HasDatabaseName("IX_WorkerPayouts_Business_User_Date");
            modelBuilder.Entity<WorkerPayout>().HasIndex(x => x.CashSessionId).HasDatabaseName("IX_WorkerPayouts_CashSession");

            // Versiones del esquema de pago (docs/FINANZAS.md, F2)
            Col<WorkerPayProfileVersion>(x => x.VersionId); Col<WorkerPayProfileVersion>(x => x.BusinessId); Col<WorkerPayProfileVersion>(x => x.UserId);
            ColN<WorkerPayProfileVersion>(x => x.CreatedByUserId);
            modelBuilder.Entity<WorkerPayProfileVersion>().HasIndex(x => new { x.BusinessId, x.UserId, x.ValidFrom }).HasDatabaseName("IX_WorkerPayProfileVersions_Business_User_From");

            // 🔒 Índices para que el SELECT ... FOR UPDATE de no-solapamiento (CU-04) bloquee
            // solo el rango de fechas relevante por colaborador/cliente, no toda su historia.
            modelBuilder.Entity<Appointment>()
                .HasIndex(a => new { a.UserId, a.DateTimeStart })
                .HasDatabaseName("IX_Appointments_UserId_DateTimeStart");

            modelBuilder.Entity<Appointment>()
                .HasIndex(a => new { a.ClientId, a.DateTimeStart })
                .HasDatabaseName("IX_Appointments_ClientId_DateTimeStart");

            // 🔒 Filtro global por empresa (ver EmpresaActual): e => EmpresaActual == null || e.BusinessId == EmpresaActual
            foreach (var tipo in modelBuilder.Model.GetEntityTypes())
            {
                var prop = tipo.FindProperty("BusinessId");
                if (prop == null || tipo.ClrType == typeof(Business) || tipo.IsOwned()) continue;
                if (prop.ClrType != typeof(Guid) && prop.ClrType != typeof(Guid?)) continue;
                var e = System.Linq.Expressions.Expression.Parameter(tipo.ClrType, "e");
                var actual = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Constant(this), nameof(EmpresaActual));
                var suya = System.Linq.Expressions.Expression.Convert(
                    System.Linq.Expressions.Expression.Call(typeof(EF), nameof(EF.Property), new[] { prop.ClrType }, e,
                        System.Linq.Expressions.Expression.Constant("BusinessId")), typeof(Guid?));
                var cuerpo = System.Linq.Expressions.Expression.OrElse(
                    System.Linq.Expressions.Expression.Equal(actual, System.Linq.Expressions.Expression.Constant(null, typeof(Guid?))),
                    System.Linq.Expressions.Expression.Equal(suya, actual));
                modelBuilder.Entity(tipo.ClrType).HasQueryFilter(System.Linq.Expressions.Expression.Lambda(cuerpo, e));
            }
        }

        // Las relaciones obligatorias hacia entidades filtradas son siempre de la misma empresa: el aviso de EF no aplica
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
    }
}
