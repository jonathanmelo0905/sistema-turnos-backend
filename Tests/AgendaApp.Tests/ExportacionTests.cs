using AgendaApp.Services.Contabilidad;

namespace AgendaApp.Tests;

// Finanzas 2 T16 (REGLAS-CONTABLES §11): formato de cada celda de la exportación para el contador
public class ExportacionTests
{
    // P-21: un texto que Excel ejecutaría como fórmula sale neutralizado; los números no se tocan
    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+57 300", "'+57 300")]
    [InlineData("-descuento", "'-descuento")]
    [InlineData("@SUMA(A1)", "'@SUMA(A1)")]
    [InlineData("Arriendo", "Arriendo")]
    public void P21_textos_con_formula_se_neutralizan(string texto, string esperado) => Assert.Equal(esperado, ExportacionContable.Celda(texto));

    [Fact]
    public void Montos_sin_simbolo_ni_miles_y_negativos_intactos()
    {
        Assert.Equal("1500000", ExportacionContable.Celda(1_500_000m));
        Assert.Equal("-50000", ExportacionContable.Celda(-50_000m));
        Assert.Equal("28.1", ExportacionContable.Celda(28.1m));
        Assert.Equal("", ExportacionContable.Celda(null));
    }

    [Fact]
    public void Separador_y_comillas_van_entre_comillas()
    {
        Assert.Equal("\"Corte; barba\"", ExportacionContable.Celda("Corte; barba"));
        Assert.Equal("\"Dijo \"\"gracias\"\"\"", ExportacionContable.Celda("Dijo \"gracias\""));
        Assert.Equal("\"'=A1;B1\"", ExportacionContable.Celda("=A1;B1"));
    }
}
