namespace AgendaApp.Dtos
{
    // Franjas en las que un colaborador no recibe turnos un día, para sombrear la agenda del panel
    public static class AgendaBlockKinds
    {
        public const string Closed = "Closed";               // la empresa no abre (o festivo cerrado)
        public const string OutOfSchedule = "OutOfSchedule"; // fuera de su jornada o día libre
        public const string Break = "Break";                 // pausa / almuerzo
        public const string Exception = "Exception";         // bloqueo puntual de ese día
        public const string TimeOff = "TimeOff";             // ausencia aprobada (Permiso, Vacaciones…)
        public const string DayEnded = "DayEnded";           // la persona finalizó su día ("Finalizar mi día")
        public const string Extra = "Extra";                 // horas extra fuera del horario de la empresa (sí atiende)
    }

    public class AgendaBlockDto
    {
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public string Kind { get; set; } = AgendaBlockKinds.OutOfSchedule;
        // Para TimeOff: Descanso / Permiso / Vacaciones / Incapacidad
        public string? TimeOffType { get; set; }
        public string Label { get; set; } = "";
        // Motivo libre: solo para quien gestiona el equipo o el propio colaborador
        public string? Reason { get; set; }
        public bool FullDay { get; set; }
    }

    public class AgendaUserBlocksDto
    {
        public Guid UserId { get; set; }
        public List<AgendaBlockDto> Blocks { get; set; } = new();
    }
}
