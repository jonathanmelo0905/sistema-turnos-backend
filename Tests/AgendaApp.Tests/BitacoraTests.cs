using AgendaApp.Context;
using AgendaApp.Services.Auditoria;

namespace AgendaApp.Tests;

// Finanzas 2 T14 (REGLAS-CONTABLES §10.5): hash versionado, anclas y datos personales
public class BitacoraTests
{
    private static readonly Guid Empresa = Guid.Parse("11111111-2222-3333-4444-555555555555");

    // Cadena como la sella AgendaProDbContext: filas v1 (antes de T14) y luego v2, sin reiniciar
    private static (List<AuditLog> Filas, AuditChainHead Cabeza) Cadena(int v1, int v2)
    {
        var filas = new List<AuditLog>();
        var anterior = AuditoriaHash.Genesis(Empresa);
        for (var i = 0; i < v1 + v2; i++)
        {
            var f = new AuditLog
            {
                AuditId = i + 1, BusinessId = Empresa, At = AuditoriaHash.Truncar(new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc).AddMinutes(i)),
                Entity = AuditEntities.Payment, EntityId = Guid.NewGuid(), Action = AuditActions.Create, Amount = 10000 + i,
                AfterJson = $"{{\"amount\":{10000 + i}}}", PrevHash = anterior, HashVersion = i < v1 ? 1 : 2
            };
            f.Hash = AuditoriaHash.Calcular(f);
            anterior = f.Hash;
            filas.Add(f);
        }
        return (filas, new AuditChainHead { BusinessId = Empresa, LastHash = anterior, Count = filas.Count });
    }

    private static AuditAnchor Ancla(List<AuditLog> filas, int n) =>
        new() { BusinessId = Empresa, Count = n, LastHash = filas[n - 1].Hash, SentAt = new DateTime(2026, 11, 2, 2, 0, 0, DateTimeKind.Utc) };

    [Fact]
    public void Cadena_mixta_v1_y_v2_verifica_sin_reiniciar()
    {
        var (filas, cabeza) = Cadena(5, 5);
        var r = Auditoria.Verificar(Empresa, filas, cabeza, new[] { Ancla(filas, 5), Ancla(filas, 10) });
        Assert.True(r.Integra, r.Problema);
        Assert.Equal(10, r.Filas);
    }

    [Fact]
    public void Las_versiones_dan_hash_distinto_y_cambiar_la_version_se_detecta()
    {
        var (filas, cabeza) = Cadena(0, 3);
        var f = filas[1];
        var v2 = f.Hash;
        f.HashVersion = 1;
        Assert.NotEqual(v2, AuditoriaHash.Calcular(f));
        Assert.False(Auditoria.Verificar(Empresa, filas, cabeza, Array.Empty<AuditAnchor>()).Integra);
    }

    [Fact]
    public void Una_fila_cambiada_se_detecta_en_v2()
    {
        var (filas, cabeza) = Cadena(2, 3);
        filas[3].Amount = 1;
        var r = Auditoria.Verificar(Empresa, filas, cabeza, Array.Empty<AuditAnchor>());
        Assert.False(r.Integra);
        Assert.Contains("fue modificado", r.Problema);
    }

    // P-39: borrar las últimas cinco filas y ajustar la cabeza en la base. Sin ancla pasa; con el ancla enviada, no.
    [Fact]
    public void P39_borrar_el_final_y_ajustar_la_cabeza_lo_detecta_el_ancla()
    {
        var (filas, _) = Cadena(3, 7);
        var ancla = Ancla(filas, 10);
        var recortada = filas.Take(5).ToList();
        var cabezaFalsa = new AuditChainHead { BusinessId = Empresa, LastHash = recortada[^1].Hash, Count = 5 };

        Assert.True(Auditoria.Verificar(Empresa, recortada, cabezaFalsa, Array.Empty<AuditAnchor>()).Integra);
        var r = Auditoria.Verificar(Empresa, recortada, cabezaFalsa, new[] { ancla });
        Assert.False(r.Integra);
        Assert.Contains("se borraron registros", r.Problema);
    }

    // Rehacer la cadena desde una fila (cambiar un monto y recalcular todos los hash siguientes) lo detecta el ancla
    [Fact]
    public void Rehacer_la_cadena_lo_detecta_el_ancla()
    {
        var (filas, _) = Cadena(0, 6);
        var ancla = Ancla(filas, 6);
        filas[2].Amount = 99;
        var anterior = filas[1].Hash;
        foreach (var f in filas.Skip(2)) { f.PrevHash = anterior; f.Hash = AuditoriaHash.Calcular(f); anterior = f.Hash; }
        var cabeza = new AuditChainHead { BusinessId = Empresa, LastHash = anterior, Count = 6 };

        Assert.True(Auditoria.Verificar(Empresa, filas, cabeza, Array.Empty<AuditAnchor>()).Integra);
        var r = Auditoria.Verificar(Empresa, filas, cabeza, new[] { ancla });
        Assert.False(r.Integra);
        Assert.Contains("la cadena se rehízo", r.Problema);
    }

    [Fact]
    public void Cifrado_ida_y_vuelta_y_texto_viejo_se_lee_tal_cual()
    {
        DatoPersonal.ConfigurarClave("clave-de-prueba-unitaria-con-largo-suficiente");
        var c1 = DatoPersonal.Cifrar("1.234.567.890");
        var c2 = DatoPersonal.Cifrar("1.234.567.890");
        Assert.StartsWith(DatoPersonal.Prefijo, c1);
        Assert.NotEqual(c1, c2);                                   // nonce aleatorio
        Assert.Equal("1.234.567.890", DatoPersonal.Descifrar(c1));
        Assert.Equal("Nequi 300 123 4567", DatoPersonal.Descifrar("Nequi 300 123 4567"));
        Assert.Equal(c1, DatoPersonal.Cifrar(c1));                 // no cifra dos veces
        Assert.Null(DatoPersonal.Cifrar(null));

        var alterado = c1![..^4] + (c1[^4] == 'A' ? "B" : "A") + c1[^3..];
        Assert.Equal(DatoPersonal.Ilegible, DatoPersonal.Descifrar(alterado));
    }

    [Theory]
    [InlineData("1.234.567.890", "••••7890")]
    [InlineData("Nequi 300 123 4567", "••••4567")]
    [InlineData("12345", "••••")]
    [InlineData("••••4567", "••••4567")]
    [InlineData("  ", null)]
    public void Enmascarar(string entrada, string? esperado) => Assert.Equal(esperado, DatoPersonal.Enmascarar(entrada));

    // P-40: lo que entra a la bitácora no trae el documento ni la cuenta completos, a cualquier profundidad
    [Fact]
    public void P40_json_de_la_bitacora_sale_enmascarado()
    {
        var json = "{\"baseMonthly\":1000000,\"documentNumber\":\"1.234.567.890\",\"despuesPerfil\":{\"paymentAccount\":\"Bancolombia 123-456789-01\"},\"list\":[{\"DocumentNumber\":\"98765432\"}]}";
        var r = DatoPersonal.EnmascararJson(json)!;
        Assert.DoesNotContain("1.234.567.890", r);
        Assert.DoesNotContain("123-456789-01", r);
        Assert.DoesNotContain("98765432", r);
        Assert.Contains("1000000", r);
        Assert.Equal("{\"amount\":5}", DatoPersonal.EnmascararJson("{\"amount\":5}"));
    }
}
