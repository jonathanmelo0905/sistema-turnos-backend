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
        public DbSet<ExpenseCategory> ExpenseCategories { get; set; }
        public DbSet<Expense> Expenses { get; set; }
        public DbSet<CashDay> CashDays { get; set; }
        public DbSet<WorkerPayProfile> WorkerPayProfiles { get; set; }
        public DbSet<WorkerServiceRate> WorkerServiceRates { get; set; }
        public DbSet<WorkerAdvance> WorkerAdvances { get; set; }
        public DbSet<PayClosure> PayClosures { get; set; }
        public DbSet<PayClosureWorker> PayClosureWorkers { get; set; }
        public DbSet<PayClosureLine> PayClosureLines { get; set; }
        public DbSet<Review> Reviews { get; set; }
        public DbSet<ValleyConfig> ValleyConfigs { get; set; }
        public DbSet<EmailOutbox> EmailOutbox { get; set; }
        public DbSet<SiteSettings> SiteSettings { get; set; }
        public DbSet<SiteFaq> SiteFaqs { get; set; }
        public DbSet<ContactRequest> ContactRequests { get; set; }
        public DbSet<SiteAddon> SiteAddons { get; set; }
        public DbSet<SubscriptionPayment> SubscriptionPayments { get; set; }
        public DbSet<BusinessHolidayOverride> BusinessHolidayOverrides { get; set; }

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
            Col<PayClosureLine>(x => x.LineId); Col<PayClosureLine>(x => x.ClosureWorkerId); Col<PayClosureLine>(x => x.AppointmentId);
            modelBuilder.Entity<PayClosureLine>().HasOne(x => x.Worker).WithMany(w => w.Lines).HasForeignKey(x => x.ClosureWorkerId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<Business>().Property(b => b.TipsPaidInClosure).HasDefaultValue(true);

            // Festivos a elección, contacto protegido y visibilidad en la web
            Col<BusinessHolidayOverride>(x => x.OverrideId); Col<BusinessHolidayOverride>(x => x.BusinessId);
            modelBuilder.Entity<BusinessHolidayOverride>().HasIndex(x => new { x.BusinessId, x.Date }).IsUnique().HasDatabaseName("IX_BusinessHolidayOverrides_Business_Date");
            modelBuilder.Entity<BusinessHolidayOverride>().HasOne(x => x.Business).WithMany(b => b.HolidayOverrides).HasForeignKey(x => x.BusinessId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<User>().Property(u => u.ShowOnWeb).HasDefaultValue(true);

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

            // 🔒 Índices para que el SELECT ... FOR UPDATE de no-solapamiento (CU-04) bloquee
            // solo el rango de fechas relevante por colaborador/cliente, no toda su historia.
            modelBuilder.Entity<Appointment>()
                .HasIndex(a => new { a.UserId, a.DateTimeStart })
                .HasDatabaseName("IX_Appointments_UserId_DateTimeStart");

            modelBuilder.Entity<Appointment>()
                .HasIndex(a => new { a.ClientId, a.DateTimeStart })
                .HasDatabaseName("IX_Appointments_ClientId_DateTimeStart");
        }
    }
}
