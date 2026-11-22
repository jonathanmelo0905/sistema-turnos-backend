using AgendaApp.Context;
using AgendaApp.Dtos;
using AgendaApp.Services;
using T = AgendaApp.Services.EstadisticasEquipo.Turno;

namespace AgendaApp.Tests
{
    // Estadísticas › detalle por profesional: indicadores y servicios con duración real
    public class EstadisticasEquipoTests
    {
        private static readonly Guid Yo = Guid.NewGuid();
        private static readonly Guid Corte = Guid.NewGuid();
        private static readonly Guid Barba = Guid.NewGuid();
        private static readonly DateTime Dia = new(2026, 11, 20, 9, 0, 0);

        private static T Turno(Guid servicio, int min, string estado, decimal precio, Guid? cliente = null,
            int? realMin = null, string origen = "Panel", int hora = 0) =>
            new(Yo, cliente ?? Guid.NewGuid(), servicio, servicio == Corte ? "Corte" : "Barba",
                Dia.AddHours(hora), Dia.AddHours(hora).AddMinutes(min), estado, precio, origen,
                realMin.HasValue ? Dia.AddHours(hora) : null, realMin.HasValue ? Dia.AddHours(hora).AddMinutes(realMin.Value) : null);

        private static StatsStaffDto Calcular(IReadOnlyCollection<T> turnos, ISet<Guid>? historia = null, double disponibles = 0)
        {
            var dto = new StatsStaffDto
            {
                UserId = Yo, Name = "Laura",
                NoShow = turnos.Count(t => t.Status == AppointmentStatus.NoShow)
            };
            EstadisticasEquipo.Completar(dto, turnos, historia ?? new HashSet<Guid>(), disponibles);
            return dto;
        }

        [Fact]
        public void DuracionRealIgnoraTurnosSinMarcasYValoresAbsurdos()
        {
            var servicios = EstadisticasEquipo.Servicios(new[]
            {
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, realMin: 40),
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, realMin: 50),
                Turno(Corte, 30, AppointmentStatus.Completed, 20000),               // sin marcas
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, realMin: 300), // se olvidó finalizar
                Turno(Corte, 30, AppointmentStatus.Confirmed, 20000, realMin: 10)   // no atendido aún
            });
            var c = Assert.Single(servicios);
            Assert.Equal(45, c.ActualMin);
            Assert.Equal(2, c.ActualSamples);
            Assert.Equal(30, c.ScheduledMin);
            Assert.Equal(5, c.Count);
            Assert.Equal(4, c.Completed);
            Assert.Equal(80000, c.Revenue);
        }

        [Fact]
        public void ServiciosOrdenadosPorVeces()
        {
            var servicios = EstadisticasEquipo.Servicios(new[]
            {
                Turno(Barba, 20, AppointmentStatus.Completed, 15000),
                Turno(Corte, 30, AppointmentStatus.Completed, 20000),
                Turno(Corte, 30, AppointmentStatus.Pending, 20000)
            });
            Assert.Equal(new[] { "Corte", "Barba" }, servicios.Select(s => s.Name));
            Assert.Null(servicios[1].ActualMin);
        }

        [Fact]
        public void ClientesQueRepiten()
        {
            var ana = Guid.NewGuid(); var beto = Guid.NewGuid(); var caro = Guid.NewGuid(); var dani = Guid.NewGuid();
            var dto = Calcular(new[]
            {
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, ana, hora: 0),
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, ana, hora: 1),   // dos veces en el rango
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, beto),           // ya venía antes
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, caro),           // primera vez
                Turno(Corte, 30, AppointmentStatus.Cancelled, 20000, dani)            // cancelado: no cuenta
            }, new HashSet<Guid> { beto });
            Assert.Equal(3, dto.Clients);
            Assert.Equal(66.7, dto.ReturningPct);
            Assert.Equal(1, dto.Cancelled);
            Assert.Equal(20, dto.CancelRate);
        }

        [Fact]
        public void IngresoPorHoraTicketYEnLinea()
        {
            var dto = Calcular(new[]
            {
                Turno(Corte, 30, AppointmentStatus.Completed, 20000, origen: "Web"),
                Turno(Corte, 30, AppointmentStatus.Completed, 40000),
                Turno(Barba, 60, AppointmentStatus.NoShow, 15000, hora: 2),
                Turno(Barba, 60, AppointmentStatus.Confirmed, 15000, hora: 4, origen: "Web")
            }, disponibles: 480);
            Assert.Equal(60000, dto.RevenuePerHour);   // $60.000 en 1 h atendida
            Assert.Equal(30000, dto.AvgTicket);
            Assert.Equal(180, dto.BookedMinutes);
            Assert.Equal(480, dto.AvailableMinutes);
            Assert.Equal(50, dto.WebShare);
            Assert.Equal(33.3, dto.NoShowRate);
        }

        [Fact]
        public void SinTurnosNoDivideEntreCero()
        {
            var dto = Calcular(Array.Empty<T>());
            Assert.Equal(0, dto.RevenuePerHour);
            Assert.Equal(0, dto.ReturningPct);
            Assert.Equal(0, dto.CancelRate);
            Assert.Empty(dto.Services);
        }
    }
}
