using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgendaApp.Migrations
{
    // Finanzas 2 T13 (REGLAS-CONTABLES §3.2, AZ-022, P-19): solo datos, sin cambio de esquema.
    // Congela el precio de los turnos que no lo tienen (Price nulo) si se puede reconstruir sin el catálogo actual:
    //   1. desde el precio de lista guardado (con el descuento de Horas Valle, redondeo lejos del cero, como Dinero.Redondear);
    //   2. desde la copia fija de un cierre que lo liquidó sobre lo atendido (el más reciente, vigente primero);
    //   3. turnos que aún no se atienden (pendiente, confirmado, fuera de horario por decidir, en atención): el precio de hoy
    //      es el que se cobrará, no es histórico.
    // Lo demás (finalizado sin fuente) queda nulo = "precio histórico no disponible" y lleva una nota en su historial.
    // Cada turno tocado deja su fila en AppointmentHistory (Action PriceFrozen / PriceUnavailable) con la fuente: es la
    // auditoría de la migración, y lo que usa Down para revertir. Huella antes y después con revisar-contabilidad.
    public partial class PreciosHistoricos : Migration
    {
        private const string Lista =
            "Price IS NULL AND ListPrice IS NOT NULL";

        private const string LineaCierre = @"(SELECT l.Price FROM PayClosureLines l
              JOIN PayClosureWorkers w ON w.ClosureWorkerId = l.ClosureWorkerId
              JOIN PayClosures c ON c.ClosureId = w.ClosureId
              WHERE l.AppointmentId = a.AppointmentId AND l.Base = 'Attended'
              ORDER BY (c.VoidedAt IS NULL) DESC, c.Number DESC LIMIT 1)";

        private const string Abiertos =
            "Price IS NULL AND Status IN ('Pending','Confirmed','PendingOutOfHours','InProgress')";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Precio de lista guardado
            migrationBuilder.Sql($@"
INSERT INTO AppointmentHistory (HistoryId, AppointmentId, Action, ByUserId, At, Note)
SELECT UUID(), AppointmentId, 'PriceFrozen', NULL, UTC_TIMESTAMP(),
       CONCAT('T13: precio congelado desde el precio de lista', IF(ValleyDiscountPct IS NULL, '', CONCAT(' con ', ValleyDiscountPct, ' % de Horas Valle')))
FROM Appointments WHERE {Lista};");
            migrationBuilder.Sql($@"
UPDATE Appointments
SET Price = IF(ValleyDiscountPct IS NULL, ListPrice, ROUND(ListPrice * (100 - ValleyDiscountPct) / 100, 0))
WHERE {Lista};");

            // 2. Copia fija de un cierre (base atendido)
            migrationBuilder.Sql($@"
INSERT INTO AppointmentHistory (HistoryId, AppointmentId, Action, ByUserId, At, Note)
SELECT UUID(), a.AppointmentId, 'PriceFrozen', NULL, UTC_TIMESTAMP(), 'T13: precio congelado desde la copia fija de un cierre'
FROM Appointments a WHERE a.Price IS NULL AND {LineaCierre} IS NOT NULL;");
            migrationBuilder.Sql($@"
UPDATE Appointments a SET a.Price = {LineaCierre}
WHERE a.Price IS NULL AND {LineaCierre} IS NOT NULL;");

            // 3. Turnos que aún no se atienden: el precio actual es el que se va a cobrar
            migrationBuilder.Sql($@"
INSERT INTO AppointmentHistory (HistoryId, AppointmentId, Action, ByUserId, At, Note)
SELECT UUID(), AppointmentId, 'PriceFrozen', NULL, UTC_TIMESTAMP(), 'T13: precio congelado con el del servicio (turno aún sin atender)'
FROM Appointments WHERE {Abiertos};");
            migrationBuilder.Sql($@"
UPDATE Appointments a JOIN Services s ON s.ServiceId = a.serviceId
SET a.Price = s.Price, a.ListPrice = COALESCE(a.ListPrice, s.Price)
WHERE a.Price IS NULL AND a.Status IN ('Pending','Confirmed','PendingOutOfHours','InProgress');");

            // 4. Finalizados sin fuente: quedan nulos ("precio histórico no disponible")
            migrationBuilder.Sql(@"
INSERT INTO AppointmentHistory (HistoryId, AppointmentId, Action, ByUserId, At, Note)
SELECT UUID(), AppointmentId, 'PriceUnavailable', NULL, UTC_TIMESTAMP(), 'T13: precio histórico no disponible (cuenta como 0; no se usa el precio del catálogo)'
FROM Appointments WHERE Price IS NULL AND Status = 'Completed';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Devuelve a nulo lo que congeló esta migración (ListPrice de los abiertos se deja: no cambia cifras)
            migrationBuilder.Sql(@"
UPDATE Appointments a SET a.Price = NULL
WHERE EXISTS (SELECT 1 FROM AppointmentHistory h WHERE h.AppointmentId = a.AppointmentId AND h.Action = 'PriceFrozen' AND h.Note LIKE 'T13:%');");
            migrationBuilder.Sql("DELETE FROM AppointmentHistory WHERE Action IN ('PriceFrozen','PriceUnavailable') AND Note LIKE 'T13:%';");
        }
    }
}
