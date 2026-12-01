using AgendaApp.Context;

namespace AgendaApp.Services
{
    // Turnos de días anteriores que nadie cerró (Inicio › «Turnos sin cerrar»). Lógica pura, con pruebas en CierreTardioTests.
    public static class CierreTardio
    {
        public const string NotaAtendido = "Registrado después del día del turno.";
        public const string NotaCerrado = "cerrado después del día del turno";

        // Tipos de la lista de Inicio
        public const string SinCerrar = "SinCerrar";       // sigue Pendiente, Confirmado o En atención
        public const string SinCobro = "SinCobro";         // finalizado con saldo y sin decisión de cobro
        public const string PorRegistrar = "PorRegistrar"; // el trabajador lo dejó Pendiente de cobro (declaró el pago)

        public static bool EsAtrasado(DateTime inicio, DateTime hoy) => inicio.Date < hoy.Date;

        // Un turno de otro día que no se inició se registra como atendido en un solo paso (no se puede iniciar otro día)
        public static bool RegistraAtendido(string desde, string hacia, DateTime inicio, DateTime hoy) =>
            hacia == AppointmentStatus.Completed && desde is AppointmentStatus.Pending or AppointmentStatus.Confirmed
            && EsAtrasado(inicio, hoy);

        // Horas que quedan al cerrarlo tarde: las agendadas (como el exprés ya finalizado), para no inventar una
        // duración real de días. Si se inició después de la hora de fin, termina cuando se inició.
        public static (DateTime Inicio, DateTime Fin) Horas(DateTime? iniciado, DateTime inicio, DateTime fin)
        {
            var desde = iniciado ?? inicio;
            return (desde, fin > desde ? fin : desde);
        }

        // ¿Qué le falta a un turno de un día anterior? null = nada
        public static string? Tipo(string estado, decimal saldo, string? estadoCobro) => estado switch
        {
            AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.InProgress => SinCerrar,
            AppointmentStatus.Completed when saldo > 0 && estadoCobro == null => SinCobro,
            AppointmentStatus.Completed when saldo > 0 && estadoCobro == ChargeStatuses.Pending => PorRegistrar,
            _ => null
        };
    }
}
