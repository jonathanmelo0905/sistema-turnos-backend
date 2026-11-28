using AgendaApp.Context;

namespace AgendaApp.Services
{
    /// <summary>
    /// Intercambiar dos turnos entre dos personas (2026-11-28): empiezan a la misma hora o se pisan, ninguno empezó y cada
    /// uno conserva su hora, su servicio y su precio; solo cambia quién atiende. Lógica pura (pruebas en IntercambioTurnosTests).
    /// </summary>
    public static class IntercambioTurnos
    {
        /// <summary>Antes de empezar: pendiente, confirmado o fuera de horario por aprobar (no en atención ni cerrado).</summary>
        public static bool Admite(string status) =>
            status is AppointmentStatus.Pending or AppointmentStatus.Confirmed or AppointmentStatus.PendingOutOfHours;

        /// <summary>Se cruzan: empiezan a la misma hora o uno empieza antes de que termine el otro.</summary>
        public static bool SeCruzan(DateTime iniA, DateTime finA, DateTime iniB, DateTime finB) =>
            iniA == iniB || (iniA < finB && iniB < finA);

        public const string NoAdmite = "Solo se intercambian turnos que aún no empiezan (pendientes o confirmados).";
        public const string NoSeCruzan = "Los dos turnos deben empezar a la misma hora o cruzarse.";
    }
}
