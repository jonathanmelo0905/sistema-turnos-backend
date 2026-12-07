namespace AgendaApp.Dtos
{
    public enum AvailabilityReason
    {
        Available,
        ServiceNotFound,
        ServiceNotProvided,
        UserNotFound,
        OutOfSchedule,        // único motivo elegible para la vía de flexibilidad (CU-05)
        OverlapsAppointment,  // rechazo duro siempre, sin excepción
        InPast,               // el horario ya pasó
        TimeOff,              // el colaborador tiene una ausencia aprobada
        OutOfServiceShift,    // web: el servicio no se reserva en línea en esa jornada (JornadasServicio)
        OverlapsBreak         // panel: solo lo impide el almuerzo de la persona (se agenda con OverBreak; Data = AlmuerzoCruzado)
    }
}
