using System.Globalization;

namespace AgendaApp.Services
{
    /// <summary>
    /// Reprogramar corriendo los turnos del mismo cliente (2026-11-28). Al pasar un turno a otra hora, los turnos siguientes
    /// del mismo cliente con esa persona que quedarían pisados se corren en cadena (seguidos, sin margen entre ellos);
    /// un turno de otro cliente (o uno que ya empezó o cerró) que quedaría pisado lo impide y se dice cuál es; y si la
    /// cadena se sale de la jornada (cierre, pausa, ausencia) también se impide. Al adelantar, nada se arrastra: los del
    /// mismo cliente solo se mueven si estorban. Lógica pura (pruebas en CorrimientoTurnosTests).
    /// </summary>
    public static class CorrimientoTurnos
    {
        /// <summary>Un turno de la persona ese día (sin el que se reprograma). Movible = aún no empieza.</summary>
        public sealed record Turno(Guid Id, DateTime Ini, DateTime Fin, Guid ClienteId, bool Movible);

        public sealed record Corrido(Guid Id, DateTime Ini, DateTime Fin, DateTime IniAntes, DateTime FinAntes)
        {
            public int Minutos => (int)Math.Round((Ini - IniAntes).TotalMinutes);
        }

        public sealed class Plan
        {
            public List<Corrido> Corridos { get; } = new();
            /// <summary>Turno que lo impide (otro cliente, o uno que ya empezó o cerró).</summary>
            public Turno? Bloquea { get; set; }
            /// <summary>El choque con <see cref="Bloquea"/> es solo por el margen entre turnos (no se pisan).</summary>
            public bool SoloMargen { get; set; }
            /// <summary>Turno corrido que se saldría de la jornada (cierre, pausa o ausencia).</summary>
            public Corrido? FueraDeHorario { get; set; }
            public bool Ok => Bloquea == null && FueraDeHorario == null;
        }

        /// <param name="cabe">¿El tramo cabe en la jornada de la persona ese día? Solo se pregunta por los turnos corridos.</param>
        public static Plan Planear(DateTime ini, DateTime fin, Guid clienteId, int margenMin, IEnumerable<Turno> turnos,
            Func<DateTime, DateTime, bool> cabe)
        {
            var plan = new Plan();
            var margen = TimeSpan.FromMinutes(Math.Max(0, margenMin));
            TimeSpan M(Turno t) => t.ClienteId == clienteId ? TimeSpan.Zero : margen;
            var orden = turnos.OrderBy(t => t.Ini).ThenBy(t => t.Fin).ToList();

            // Los que empiezan antes: no se arrastran hacia atrás; si se cruzan (con su margen), lo impiden
            foreach (var t in orden.Where(t => t.Ini < ini))
                if (t.Fin + M(t) > ini && t.Ini < fin + M(t))
                    return Bloqueado(plan, t, ini, fin);

            // Los que empiezan a la misma hora o después: los del mismo cliente se corren detrás; otro cliente lo impide
            var cursor = fin;
            foreach (var t in orden.Where(t => t.Ini >= ini))
            {
                if (t.Ini >= cursor + M(t)) break;   // ya no estorba: la cadena termina aquí
                if (t.ClienteId != clienteId || !t.Movible) return Bloqueado(plan, t, ini, cursor);
                var dur = t.Fin - t.Ini;
                plan.Corridos.Add(new Corrido(t.Id, cursor, cursor + dur, t.Ini, t.Fin));
                cursor += dur;
            }

            plan.FueraDeHorario = plan.Corridos.FirstOrDefault(c => !cabe(c.Ini, c.Fin));
            return plan;
        }

        private static Plan Bloqueado(Plan plan, Turno t, DateTime ini, DateTime fin)
        {
            plan.Corridos.Clear();
            plan.Bloquea = t;
            plan.SoloMargen = !(t.Ini < fin && t.Fin > ini);
            return plan;
        }

        private static readonly CultureInfo Es = new("es-CO");
        public static string Hora(DateTime d) => d.ToString("h:mm tt", Es);

        /// <summary>«Primero ajusta el turno de Juan Pérez (Corte, 8:30 a. m. a 9:30 a. m. con Laura): quedaría encima.»</summary>
        public static string TextoBloqueo(string cliente, string servicio, DateTime ini, DateTime fin, string persona, bool soloMargen, int margenMin) =>
            $"Primero ajusta el turno de {cliente} ({servicio}, {Hora(ini)} a {Hora(fin)} con {persona}): " +
            (soloMargen ? $"la empresa deja {margenMin} min entre turnos." : "quedaría encima.");

        /// <summary>«Su turno de Corte quedaría hasta las 9:15 p. m. y Laura atiende hasta las 9:00 p. m.»</summary>
        public static string TextoCierre(string servicio, DateTime finNuevo, string persona, DateTime? cierre) =>
            $"Su turno de {servicio} quedaría hasta las {Hora(finNuevo)}" +
            (cierre is DateTime c ? $" y {persona} atiende hasta las {Hora(c)}." : $", fuera de la jornada de {persona}.");

        /// <summary>Hasta qué hora atiende la persona en el tramo donde empieza (para el texto del cierre).</summary>
        public static DateTime? Cierre(DateTime dia, IEnumerable<(TimeSpan Start, TimeSpan End)> jornada, DateTime desde)
        {
            var t = desde.TimeOfDay;
            var tramo = jornada.Where(j => t >= j.Start && t < j.End).Select(j => (TimeSpan?)j.End).FirstOrDefault();
            return tramo is TimeSpan fin ? dia.Date + fin : null;
        }

        /// <summary>¿[ini, fin] cabe en algún tramo de la jornada del día?</summary>
        /// <summary>Aún no empieza: se puede correr (pendiente, confirmado o fuera de horario por aprobar).</summary>
        public static bool Movible(string status) => IntercambioTurnos.Admite(status);

        public static bool Cabe(
            IEnumerable<(TimeSpan Start, TimeSpan End)> jornada, DateTime ini, DateTime fin)
        {
            if (fin.Date != ini.Date && fin.TimeOfDay != TimeSpan.Zero) return false;
            var f = fin.Date > ini.Date ? TimeSpan.FromHours(24) : fin.TimeOfDay;
            return jornada.Any(j => ini.TimeOfDay >= j.Start && f <= j.End);
        }
    }
}
