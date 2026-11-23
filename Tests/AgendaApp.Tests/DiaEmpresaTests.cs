using AgendaApp.Context;
using AgendaApp.Services;
using Xunit;

namespace AgendaApp.Tests
{
    // Cómo atiende la empresa una fecha y la jornada de cada persona (horario de la empresa y fechas especiales)
    public class DiaEmpresaTests
    {
        private static readonly DateTime Lunes = new(2026, 12, 7);
        private static readonly Guid Ana = Guid.NewGuid(), Beto = Guid.NewGuid();
        private static BusinessSchedule Semana(string? abre = "08:00", string? cierra = "18:00", bool abierto = true) =>
            new() { DayOfWeek = 1, IsOpen = abierto, OpenTime = abre, CloseTime = cierra };
        private static UserSchedule Jornada(string ini, string fin, string? p1 = null, string? p2 = null, bool trabaja = true) =>
            new() { DayOfWeek = 1, IsAvailable = trabaja, StartTime = ini, EndTime = fin, BreakStart = p1, BreakEnd = p2 };
        private static TimeSpan H(string h) => TimeSpan.Parse(h);

        [Fact]
        public void DiaNormal_UsaElHorarioSemanal()
        {
            var d = DiaEmpresa.Armar(Lunes, Semana(), null, null, false);
            Assert.True(d.Abre);
            Assert.Equal(H("08:00"), d.Apertura);
            Assert.True(d.Trabaja(Ana));
        }

        [Fact]
        public void FechaCerrada_NadieTrabajaYDiceElMotivo()
        {
            var d = DiaEmpresa.Armar(Lunes, Semana(), new BusinessDateOverride { Open = false, Reason = "Inventario" }, null, false);
            Assert.False(d.Abre);
            Assert.False(d.Trabaja(Ana));
            Assert.Equal("Cerrado: Inventario", d.Etiqueta);
        }

        [Fact]
        public void FestivoCerradoPorRegla_YAbiertoPorExcepcion()
        {
            Assert.False(DiaEmpresa.Armar(Lunes, Semana(), null, "Inmaculada", cierraFestivos: true).Abre);
            var abierto = DiaEmpresa.Armar(Lunes, Semana(), new BusinessDateOverride { Open = true }, "Inmaculada", cierraFestivos: true);
            Assert.True(abierto.Abre);
            Assert.Null(abierto.Solo);
        }

        [Fact]
        public void DiaQueNormalmenteCierra_AbreConSuHorarioYTodosTrabajan()
        {
            var d = DiaEmpresa.Armar(Lunes, Semana(abierto: false, abre: null, cierra: null),
                new BusinessDateOverride { Open = true, OpenTime = "09:00", CloseTime = "13:00" }, null, false);
            Assert.True(d.Abre);
            Assert.True(d.DiaNormalCerrado);
            // Horario propio sin jornada ese día: trabaja el horario de la fecha
            var j = d.Jornada(Beto, false, Jornada("08:00", "17:00", trabaja: false));
            Assert.Equal((H("09:00"), H("13:00")), (j!.Value.Inicio, j.Value.Fin));
        }

        [Fact]
        public void DiaQueNormalmenteCierra_SinHorario_NoAbre()
        {
            var d = DiaEmpresa.Armar(Lunes, Semana(abierto: false, abre: null, cierra: null), new BusinessDateOverride { Open = true }, null, false);
            Assert.False(d.Abre);
        }

        [Fact]
        public void SoloAlgunos_ElResto_NoTrabaja()
        {
            var o = new BusinessDateOverride { Open = true, AllStaff = false };
            o.Staff.Add(new BusinessDateOverrideStaff { UserId = Ana });
            var d = DiaEmpresa.Armar(Lunes, Semana(), o, null, false);
            Assert.True(d.Trabaja(Ana));
            Assert.False(d.Trabaja(Beto));
            Assert.Null(d.Jornada(Beto, true, null));
        }

        [Fact]
        public void Elegida_ConSuDiaLibre_TrabajaElHorarioCompleto()
        {
            var o = new BusinessDateOverride { Open = true, AllStaff = false };
            o.Staff.Add(new BusinessDateOverrideStaff { UserId = Ana });
            var d = DiaEmpresa.Armar(Lunes, Semana(), o, null, false);
            var j = d.Jornada(Ana, false, Jornada("08:00", "17:00", trabaja: false));
            Assert.Equal((H("08:00"), H("18:00")), (j!.Value.Inicio, j.Value.Fin));
        }

        [Fact]
        public void SigueLaEmpresa_HorarioCompletoConSuAlmuerzo()
        {
            var d = DiaEmpresa.Armar(Lunes, Semana(), null, null, false);
            var j = d.Jornada(Ana, true, Jornada("10:00", "12:00", "12:00", "13:00"));
            Assert.Equal((H("08:00"), H("18:00"), H("12:00"), H("13:00")), (j!.Value.Inicio, j.Value.Fin, j.Value.PausaInicio!.Value, j.Value.PausaFin!.Value));
        }

        [Fact]
        public void HorarioPropio_SeRecortaAlHorarioDeLaFecha()
        {
            var d = DiaEmpresa.Armar(Lunes, Semana(), new BusinessDateOverride { Open = true, OpenTime = "10:00", CloseTime = "14:00" }, null, false);
            var j = d.Jornada(Beto, false, Jornada("08:00", "12:00"));
            Assert.Equal((H("10:00"), H("12:00")), (j!.Value.Inicio, j.Value.Fin));
            // Día libre en un día normal (no elegida): no trabaja
            Assert.Null(DiaEmpresa.Armar(Lunes, Semana(), null, null, false).Jornada(Beto, false, Jornada("08:00", "12:00", trabaja: false)));
        }
    }
}
