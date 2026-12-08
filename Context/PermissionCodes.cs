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

        // Promociones (P2): crear y administrar promociones y códigos promocionales
        public const string PromotionsManage = "promotions.manage";

        // Tarjetas de regalo (P5): crear, entregar y anular del inventario. Vender exige además cash.operate o
        // accounting.manage; devolver, anular una venta y decidir un vencimiento, accounting.manage.
        public const string GiftCardsManage = "giftcards.manage";

        // Gastos (2026-11-20): registrar gastos (de la caja o pagados por la empresa) sin el resto de la contabilidad.
        // Solo con fecha de hoy; editar o anular, solo los que registró él mismo y de hoy. Las categorías y lo demás
        // siguen en accounting.manage.
        public const string ExpensesRegister = "expenses.register";

        // Ajustar la duración de un turno abierto (2026-11-23): la profesional valora a la clienta y sabe que termina antes;
        // el tiempo que sobra queda libre de una vez. A diferencia de los otros de turnos, gestionar el equipo no lo
        // reemplaza: el dueño siempre; el resto necesita el permiso. El Encargado lo trae por defecto; al Colaborador se le da.
        public const string AppointmentsAdjustDuration = "appointments.adjustduration";

        // Corregir el servicio de un turno ya finalizado (2026-11-24): se equivocaron o el cliente cambió en el local y no
        // se reportó. Cambia el precio, la producción y el cobro, así que es del dueño y de quien él lo dé: no viene por
        // defecto con ningún rol y gestionar el equipo no lo reemplaza. Desde el 2026-11-26 también se le puede dar a un
        // Colaborador (solo sobre sus turnos; los de otros exigen además gestionar el equipo).
        public const string AppointmentsCorrectService = "appointments.correctservice";

        // Intercambiar dos turnos que se cruzan entre dos personas (2026-11-28): cada turno conserva su hora y su servicio
        // y solo cambia quién atiende. Toca el turno de otra persona, así que no se ofrece al Colaborador; el dueño siempre
        // y el Encargado por defecto (se le puede quitar). Gestionar el equipo no lo reemplaza.
        public const string AppointmentsSwap = "appointments.swap";

        // Corregir un turno ya atendido (2026-12-04, REGLAS §5.6): quién lo atendió, el día y la hora en que se atendió, o
        // si se atendió (Finalizado ↔ No asistió, Finalizado → Cancelado). Cambia comisiones y producción, así que es del
        // dueño y de quien él lo dé: no viene por defecto con el Encargado, no se le da a un Colaborador y gestionar el
        // equipo no lo reemplaza.
        public const string AppointmentsCorrectPast = "appointments.correctpast";

        // Turno exprés: registrar en la agenda de hoy a un cliente que llegó sin reserva (2026-12-04, separado de
        // appointments.book por decisión del usuario). Mismas reglas que agendar: el dueño, el Encargado y quien gestiona
        // el equipo no lo necesitan; el Colaborador sí, y solo en su agenda.
        public const string AppointmentsExpress = "appointments.express";

        // Fotos de trabajo (2026-12-08, docs/GALERIAS.md): subir, ordenar, ocultar y borrar las fotos de «Su trabajo» de
        // cualquier persona del equipo y aprobar las que esperan revisión. Cada persona maneja las suyas según
        // Businesses.TeamWorkPhotos sin este permiso. El Encargado lo trae por defecto; no se le da a un Colaborador.
        public const string WorkPhotosManage = "workphotos.manage";

        // Permisos que recibe por defecto quien queda como Encargado (el dueño puede quitarle alguno en Equipo › Permisos).
        // Todo menos gestionar la contabilidad, registrar gastos y corregir el servicio de un finalizado, que el dueño da aparte
        // (decisiones del usuario, 2026-11-17, 2026-11-20 y 2026-11-24). Lo exclusivo del dueño (Permisos, anular cierres, contingencia de caja) no es un permiso: sigue siendo
        // solo del Owner.
        public static IReadOnlyCollection<string> PorDefectoEncargado =>
            Catalog.Keys.Where(k => k != AccountingManage && k != ExpensesRegister && k != AppointmentsCorrectService && k != AppointmentsCorrectPast).ToList();

        // Permisos de gestión que se quitan al pasar de Encargado a Colaborador (se conservan los de sus turnos,
        // clientes y estadísticas, que para un colaborador solo muestran lo suyo)
        public static readonly IReadOnlyCollection<string> GestionEncargado = new[]
        {
            CollaboratorsManage, BusinessEdit, ServicesManage, AccountingView, CashOperate, FlexibilityApprove,
            ValleyManage, PromotionsManage, GiftCardsManage, ExpensesRegister, WorkPhotosManage
        };

        // Lo único que se le puede dar a un Colaborador: acciones sobre sus turnos, y Clientes y Estadísticas (para él solo
        // muestran lo suyo). El resto (empresa, equipo, contabilidad, promociones…) es de Encargado: se cambia el rol.
        public static readonly IReadOnlyCollection<string> ParaColaborador = new[]
        {
            AppointmentsCancel, AppointmentsNoShow, AppointmentsReschedule, AppointmentsTransfer, AppointmentsChangeService,
            AppointmentsBook, ClientsContactsView, StatsView, AppointmentsAdjustDuration, AppointmentsCorrectService, AppointmentsExpress
        };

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
            [CashOperate] = "Operar la caja (abrir, relevar, cerrar y movimientos de efectivo)",
            [PromotionsManage] = "Gestionar promociones y códigos promocionales",
            [GiftCardsManage] = "Gestionar tarjetas de regalo (crear, entregar y anular)",
            [ExpensesRegister] = "Registrar gastos (pagos de la caja o de la empresa, con fecha de hoy)",
            [AppointmentsAdjustDuration] = "Ajustar la duración de sus turnos (liberar el tiempo que sobra)",
            [AppointmentsCorrectService] = "Corregir el servicio de un turno finalizado (cambia el precio y el cobro)",
            [AppointmentsSwap] = "Intercambiar turnos que se cruzan entre dos personas (antes de empezar)",
            [AppointmentsCorrectPast] = "Corregir un turno atendido (quién lo atendió, el día y la hora, o si se atendió)",
            [AppointmentsExpress] = "Registrar turnos exprés en su agenda (clientes que llegan sin reserva)",
            [WorkPhotosManage] = "Gestionar las fotos de trabajo del equipo y aprobarlas"
        };
    }
}
