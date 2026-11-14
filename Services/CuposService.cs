using AgendaApp.Context;
using AgendaApp.Dtos;
using Microsoft.EntityFrameworkCore;

namespace AgendaApp.Services
{
    public interface ICuposService
    {
        Task<CuposDto> CuposAsync(Guid businessId);
        // null = hay cupo para una persona activa más de ese tipo (sin contar a "excepto"); si no, el mensaje
        Task<string?> SinCupoAsync(Guid businessId, bool esTrabajador, Guid? excepto = null);
        // null = los activos de la empresa caben en el plan; si no, el mensaje (para cambiar de plan)
        Task<string?> NoCabenEnPlanAsync(Guid businessId, Plan plan);
    }

    // Cupos del plan: trabajadores activos (Plan.MaxUsers) y administrativos activos (Plan.MaxStaff).
    // Las personas desactivadas no ocupan cupo; se pueden crear de más, pero quedan desactivadas.
    public class CuposService : ICuposService
    {
        private readonly AgendaProDbContext _context;

        public CuposService(AgendaProDbContext context) => _context = context;

        public async Task<CuposDto> CuposAsync(Guid businessId)
        {
            var plan = await PlanDeAsync(businessId);
            var b = await _context.Businesses.AsNoTracking().FirstAsync(x => x.BusinessId == businessId);
            var activos = await _context.Users.AsNoTracking()
                .Where(u => u.BusinessId == businessId && u.Active)
                .GroupBy(u => u.IsWorker).Select(g => new { g.Key, N = g.Count() })
                .ToListAsync();
            return new CuposDto
            {
                PlanId = plan.PlanId,
                PlanName = plan.Name,
                Workers = activos.FirstOrDefault(a => a.Key)?.N ?? 0,
                MaxWorkers = plan.MaxUsers,
                Staff = activos.FirstOrDefault(a => !a.Key)?.N ?? 0,
                MaxStaff = plan.MaxStaff,
                BillingCycle = b.BillingCycle,
                ContractPrice = b.ContractPrice,
                PriceLockedUntil = b.PriceLockedUntil,
                PlanStartedAt = b.PlanStartedAt,
                NextPaymentDue = b.ProximoPago,
                PaymentStatus = PaymentStatus.De(b.ProximoPago, FechaColombia.Hoy),
                Stage = b.Stage,
                SetupEndsAt = b.SetupEndsAt,
                TrialDays = b.TrialDays,
                TrialEndsAt = b.TrialEndsAt,
                TrialExpired = b.PruebaVencida(FechaColombia.Hoy),
                IsPublished = b.IsPublished
            };
        }

        public async Task<string?> SinCupoAsync(Guid businessId, bool esTrabajador, Guid? excepto = null)
        {
            var plan = await PlanDeAsync(businessId);
            var usados = await _context.Users.CountAsync(u => u.BusinessId == businessId && u.Active
                && u.IsWorker == esTrabajador && u.UserId != excepto);
            var maximo = esTrabajador ? plan.MaxUsers : plan.MaxStaff;
            if (usados < maximo) return null;
            return esTrabajador
                ? $"Tu plan {plan.Name} permite {maximo} {Plural(maximo, "trabajador activo", "trabajadores activos")} y ya los tienes. Desactiva a alguien o cambia de plan."
                : $"Tu plan {plan.Name} permite {maximo} {Plural(maximo, "administrativo activo", "administrativos activos")} y ya los tienes. Desactiva a alguien o cambia de plan.";
        }

        public async Task<string?> NoCabenEnPlanAsync(Guid businessId, Plan plan)
        {
            var c = await CuposAsync(businessId);
            var sobranT = c.Workers - plan.MaxUsers;
            var sobranA = c.Staff - plan.MaxStaff;
            if (sobranT <= 0 && sobranA <= 0) return null;
            var partes = new List<string>();
            if (sobranT > 0) partes.Add($"{c.Workers} trabajadores activos (el plan permite {plan.MaxUsers})");
            if (sobranA > 0) partes.Add($"{c.Staff} administrativos activos (el plan permite {plan.MaxStaff})");
            return $"La empresa tiene {string.Join(" y ", partes)}. Debe desactivar a {Math.Max(sobranT, 0) + Math.Max(sobranA, 0)} antes de pasar al plan {plan.Name}.";
        }

        private async Task<Plan> PlanDeAsync(Guid businessId)
        {
            var planId = await _context.Businesses.Where(b => b.BusinessId == businessId).Select(b => b.PlanId).FirstAsync();
            return await _context.Plans.AsNoTracking().FirstAsync(p => p.PlanId == planId);
        }

        private static string Plural(int n, string uno, string varios) => n == 1 ? uno : varios;
    }
}
