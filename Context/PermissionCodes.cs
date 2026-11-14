namespace AgendaApp.Context
{
    public static class PermissionCodes
    {
        public const string BusinessEdit = "business.edit";
        public const string CollaboratorsManage = "collaborators.manage";
        public const string ServicesManage = "services.manage";
        public const string AccountingView = "accounting.view";
        public const string StatsView = "stats.view";
        public const string ClientsContactsView = "clients.contacts.view";
        public const string FlexibilityApprove = "flexibility.approve";
        public const string ValleyManage = "valley.manage";

        // Acciones sobre los turnos propios (quien no gestiona el equipo). Sin ellos, el colaborador solo
        // confirma, inicia y finaliza sus turnos. Quien tiene collaborators.manage (y el Owner) ya puede todo.
        public const string AppointmentsCancel = "appointments.cancel";
        public const string AppointmentsNoShow = "appointments.noshow";
        public const string AppointmentsReschedule = "appointments.reschedule";
        public const string AppointmentsTransfer = "appointments.transfer";
        public const string AppointmentsChangeService = "appointments.changeservice";
        public const string AppointmentsBook = "appointments.book";

        // Contabilidad: gastos, caja, pagos al equipo y cierres (accounting.view solo deja ver)
        public const string AccountingManage = "accounting.manage";

        // Caja (F3): abrir, relevar, cerrar y registrar movimientos de efectivo, sin el resto de la contabilidad
        public const string CashOperate = "cash.operate";

        public static readonly IReadOnlyDictionary<string, string> Catalog = new Dictionary<string, string>
        {
            [BusinessEdit] = "Editar datos de la empresa",
            [CollaboratorsManage] = "Gestionar colaboradores (crear/editar perfiles)",
            [ServicesManage] = "Gestionar servicios (crear/editar catálogo)",
            [AccountingView] = "Ver contabilidad",
            [StatsView] = "Ver estadísticas de flujo de clientes",
            [ClientsContactsView] = "Ver contactos de clientes",
            [FlexibilityApprove] = "Aprobar ausencias y turnos fuera de horario",
            [ValleyManage] = "Configurar Horas Valle (descuentos en horas flojas)",
            // Orden fijo: el PermissionId sale de la posición (HasData en AgendaProDbContext); agregar siempre al final
            [AppointmentsCancel] = "Cancelar sus turnos",
            [AppointmentsNoShow] = "Marcar \"No asistió\" en sus turnos",
            [AppointmentsReschedule] = "Reprogramar sus turnos (otra fecha u hora)",
            [AppointmentsTransfer] = "Ceder sus turnos a un compañero",
            [AppointmentsChangeService] = "Cambiar el servicio de sus turnos",
            [AppointmentsBook] = "Agendar turnos en su agenda desde el panel",
            [AccountingManage] = "Gestionar contabilidad (gastos, caja, pagos al equipo y cierres)",
            [CashOperate] = "Operar la caja (abrir, relevar, cerrar y movimientos de efectivo)"
        };
    }
}
