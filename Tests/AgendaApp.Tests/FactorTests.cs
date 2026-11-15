using static AgendaApp.Services.Contabilidad.CalculoPago;
using static AgendaApp.Tests.Ayuda;

namespace AgendaApp.Tests
{
    // Prorrateo de la base: días reales de cada mes (REGLAS-CONTABLES §8.1)
    public class FactorTests
    {
        [Fact] public void Mes_completo_es_uno() => Assert.Equal(1m, Factor(Dia(1), Dia(30)));
        [Fact] public void Febrero_completo_es_uno() => Assert.Equal(1m, Factor(Dia(1, 2), Dia(28, 2)));
        [Fact] public void Medio_mes_de_30_dias() => Assert.Equal(0.5m, Factor(Dia(1), Dia(15)));
        [Fact] public void Dos_meses_completos() => Assert.Equal(2m, Factor(Dia(1), Dia(31, 12)));
        [Fact] public void Fecha_final_antes_de_la_inicial_es_cero() => Assert.Equal(0m, Factor(Dia(10), Dia(9)));

        // 17 de 30 días = 0,5666…: con 10 decimales
        [Fact] public void Diecisiete_de_treinta_dias() => Assert.Equal(0.5666666667m, Factor(Dia(1), Dia(17)));

        // Cruza dos meses: 15/30 de noviembre + 15/31 de diciembre
        [Fact] public void Periodo_que_cruza_meses_suma_cada_mes() =>
            Assert.Equal(0.9838709677m, Factor(Dia(16), Dia(15, 12)));
    }
}
