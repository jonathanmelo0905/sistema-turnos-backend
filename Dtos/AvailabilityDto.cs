namespace AgendaApp.Dtos
{
    public class AvailabilitySlotDto
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
    }

    public class AvailabilityDayDto
    {
        public DateTime Date { get; set; }
        public List<AvailabilitySlotDto> Slots { get; set; } = new();

        // Horas de inicio reservables (cada SlotStepMin) cuando se consulta con un servicio
        public List<DateTime> Starts { get; set; } = new();

        // Ausencia aprobada que afecta el día (para mostrarla en la agenda)
        public string? TimeOff { get; set; }

        // Horas Valle: inicios con descuento (solo con servicio y si la empresa las tiene activas)
        public List<ValleyQuoteDto> Valley { get; set; } = new();

        // Reprogramar en el panel (2026-11-28): horas que sirven corriendo sus otros turnos del mismo cliente y horas que
        // caben en la jornada pero no se pueden, con el porqué. Null fuera de ese caso.
        public List<HoraConCorrimientoDto>? ShiftStarts { get; set; }
        public List<HoraBloqueadaDto>? Blocked { get; set; }

        // Panel (2026-12-07): horas que solo impide el almuerzo de la persona (se agendan con advertencia) y ese almuerzo
        public List<DateTime>? BreakStarts { get; set; }
        public AlmuerzoCruzado? Break { get; set; }
    }

    public class StaffAvailabilityDto
    {
        public Guid UserId { get; set; }
        public string Name { get; set; } = null!;
        public List<DateTime> Starts { get; set; } = new();
        public string? TimeOff { get; set; }
        public List<ValleyQuoteDto> Valley { get; set; } = new();
        public List<HoraConCorrimientoDto>? ShiftStarts { get; set; }
        public List<HoraBloqueadaDto>? Blocked { get; set; }
        public List<DateTime>? BreakStarts { get; set; }
        public AlmuerzoCruzado? Break { get; set; }
    }

    /// <summary>
    /// Un turno del panel cae en el almuerzo de la persona: se agenda solo con confirmación (OverBreak). Viaja en la
    /// disponibilidad y en el 409 { code: "Almuerzo" }.
    /// </summary>
    public class AlmuerzoCruzado
    {
        public string Code { get; set; } = "Almuerzo";
        public string Message { get; set; } = "";
        public string UserName { get; set; } = "";
        public DateTime BreakStart { get; set; }
        public DateTime BreakEnd { get; set; }
        // Hoy y ya empezó: pedir que verifiquen que la persona siga en el local
        public bool InProgress { get; set; }

        public static AlmuerzoCruzado De(string persona, DateTime fecha, TimeSpan ini, TimeSpan fin, DateTime ahora)
        {
            var enCurso = fecha.Date == ahora.Date && ahora.TimeOfDay >= ini && ahora.TimeOfDay < fin;
            var rango = $"{Services.Almuerzo.Hora12(ini)} a {Services.Almuerzo.Hora12(fin)}";
            return new AlmuerzoCruzado
            {
                UserName = persona,
                BreakStart = fecha.Date + ini,
                BreakEnd = fecha.Date + fin,
                InProgress = enCurso,
                Message = enCurso
                    ? $"{persona} está en su almuerzo ahora ({rango}). Verifica que siga en el local antes de agendar."
                    : $"Es la hora de almuerzo de {persona} ({rango}). Confirma si puede mover su almuerzo."
            };
        }
    }

    public class AvailabilityResponseDto
    {
        public Guid UserId { get; set; }
        public Guid? ServiceId { get; set; }
        public int? DurationMin { get; set; }
        public List<AvailabilityDayDto> Days { get; set; } = new();
    }
}
