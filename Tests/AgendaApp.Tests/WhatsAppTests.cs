using System.Text.Json;
using AgendaApp.Context;
using AgendaApp.Services;
using AgendaApp.Services.WhatsApp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgendaApp.Tests;

// WhatsApp como canal de avisos: mapeo evento → plantilla, variables, teléfono E.164,
// destino (consentimiento, WHATSAPP_TEST_RECIPIENT) y modos del envío (DRY_RUN, deshabilitado, reintentos).
public class WhatsAppTests
{
    private static DatosCitaWhatsApp Datos(string? profesional = "Ana Gómez", string? valor = "$ 65.000", string? direccion = "Cra 7 # 12-30") => new()
    {
        Nombre = "Laura",
        Empresa = "Lúmina Spa",
        Fecha = "viernes 5 de diciembre",
        Hora = "3:00 p. m.",
        HoraInicio = "3:00 p. m.",
        Servicio = "Manicure",
        Profesional = profesional,
        Valor = valor,
        Direccion = direccion,
        Codigo = "A1B2C3D4",
        EnlaceGestion = "lumina/mis-turnos?t=abc&turno=1",
        EnlaceConfirmar = "confirmar?t=xyz"
    };

    // permitidos: WHATSAPP_ALLOWED_RECIPIENTS (vacío = producción); copia: WHATSAPP_COPY_TO
    private static OpcionesWhatsApp Op(bool enabled = true, bool dryRun = false, string? permitidos = null, string? copia = null,
        bool configurado = true, bool clientes = false) => new()
    {
        Enabled = enabled,
        DryRun = dryRun,
        Permitidos = OpcionesWhatsApp.Lista(permitidos),
        CopiaA = OpcionesWhatsApp.Numero(copia),
        ClientesEnabled = clientes,
        PhoneNumberId = configurado ? "123" : null,
        AccessToken = configurado ? "token-secreto" : null
    };

    // ---- Mapeo evento → plantilla ----

    [Theory]
    [InlineData(TipoCorreoCita.Confirmacion, false, EventoWhatsApp.Confirmacion, "cita_confirmada")]
    [InlineData(TipoCorreoCita.Confirmacion, true, EventoWhatsApp.PorAprobar, "cita_por_aprobar")]
    [InlineData(TipoCorreoCita.Reprogramacion, false, EventoWhatsApp.Reprogramacion, "cita_reprogramada")]
    [InlineData(TipoCorreoCita.Cancelacion, false, EventoWhatsApp.Cancelacion, "cita_cancelada")]
    [InlineData(TipoCorreoCita.Recordatorio, false, EventoWhatsApp.Recordatorio, "recordatorio_cita")]
    [InlineData(TipoCorreoCita.RecordatorioHoy, false, EventoWhatsApp.RecordatorioHoy, "recordatorio_hoy")]
    public void Cada_evento_va_a_su_plantilla(TipoCorreoCita tipo, bool porAprobar, EventoWhatsApp evento, string plantilla)
    {
        var e = PlantillasWhatsApp.Evento(tipo, porAprobar);
        Assert.Equal(evento, e);
        Assert.Equal(plantilla, PlantillasWhatsApp.Nombre(e));
        Assert.Equal(plantilla, PlantillasWhatsApp.Construir(e, Datos())!.Plantilla);
    }

    [Fact]
    public void Confirmada_lleva_nueve_variables_en_orden_y_el_boton_de_gestion()
    {
        var m = PlantillasWhatsApp.Construir(EventoWhatsApp.Confirmacion, Datos())!;
        Assert.Equal(new[] { "Laura", "Lúmina Spa", "viernes 5 de diciembre", "3:00 p. m.", "Manicure", "Ana Gómez", "$ 65.000", "Cra 7 # 12-30", "A1B2C3D4" }, m.Cuerpo);
        Assert.Equal(new[] { "lumina/mis-turnos?t=abc&turno=1" }, m.Botones);
    }

    [Fact]
    public void Recordatorio_lleva_direccion_y_dos_botones_confirmar_primero()
    {
        var m = PlantillasWhatsApp.Construir(EventoWhatsApp.Recordatorio, Datos())!;
        Assert.Equal(7, m.Cuerpo.Count);
        Assert.Equal("Cra 7 # 12-30", m.Cuerpo[6]);
        Assert.Equal(new[] { "confirmar?t=xyz", "lumina/mis-turnos?t=abc&turno=1" }, m.Botones);
    }

    [Fact]
    public void Recordatorio_hoy_y_cancelada_y_por_aprobar_tienen_sus_variables()
    {
        var hoy = PlantillasWhatsApp.Construir(EventoWhatsApp.RecordatorioHoy, Datos())!;
        Assert.Equal(new[] { "Laura", "3:00 p. m.", "Lúmina Spa", "Manicure", "Ana Gómez", "Cra 7 # 12-30" }, hoy.Cuerpo);
        var cancelada = PlantillasWhatsApp.Construir(EventoWhatsApp.Cancelacion, Datos())!;
        Assert.Equal(5, cancelada.Cuerpo.Count);
        Assert.Single(cancelada.Botones);
        var aprobar = PlantillasWhatsApp.Construir(EventoWhatsApp.PorAprobar, Datos() with { Hora = "3:00 p. m. a 5:00 p. m." })!;
        Assert.Equal("3:00 p. m.", aprobar.Cuerpo[3]); // solo la hora de inicio
        Assert.Equal(6, PlantillasWhatsApp.Construir(EventoWhatsApp.Reprogramacion, Datos())!.Cuerpo.Count);
    }

    [Fact]
    public void Ninguna_variable_va_vacia_textos_de_reserva()
    {
        var m = PlantillasWhatsApp.Construir(EventoWhatsApp.Confirmacion, Datos(profesional: null, valor: " ", direccion: null) with { Nombre = "" })!;
        Assert.Equal("cliente", m.Cuerpo[0]);
        Assert.Equal("por asignar", m.Cuerpo[5]);
        Assert.Equal("A cotizar", m.Cuerpo[6]);
        Assert.Equal("Lúmina Spa", m.Cuerpo[7]); // dirección → nombre de la empresa
        foreach (var e in Enum.GetValues<EventoWhatsApp>())
            Assert.All(PlantillasWhatsApp.Construir(e, new DatosCitaWhatsApp { EnlaceGestion = "x/mis-turnos?t=1", EnlaceConfirmar = "confirmar?t=1" })!.Cuerpo,
                v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    [Fact]
    public void Las_variables_se_limpian_sin_saltos_ni_espacios_repetidos_y_con_tope()
    {
        var m = PlantillasWhatsApp.Construir(EventoWhatsApp.Confirmacion, Datos() with { Servicio = "Corte\r\n  y\tbarba     completa\n" })!;
        Assert.Equal("Corte y barba completa", m.Cuerpo[4]);
        Assert.All(m.Cuerpo, v => Assert.DoesNotContain('\n', v));
        var largo = PlantillasWhatsApp.Limpiar(new string('a', 500), "x");
        Assert.Equal(PlantillasWhatsApp.MaxVariable, largo.Length);
        Assert.EndsWith("…", largo);
    }

    [Fact]
    public void Sin_enlace_no_hay_mensaje()
    {
        Assert.Null(PlantillasWhatsApp.Construir(EventoWhatsApp.Confirmacion, Datos() with { EnlaceGestion = null }));
        Assert.Null(PlantillasWhatsApp.Construir(EventoWhatsApp.Recordatorio, Datos() with { EnlaceConfirmar = null }));
    }

    [Theory]
    [InlineData("https://azuenda.com/lumina/mis-turnos?t=a%2Bb&turno=1", "lumina/mis-turnos?t=a%2Bb&turno=1")]
    [InlineData("http://localhost:4400/lumina/mis-turnos?t=abc", "lumina/mis-turnos?t=abc")]
    [InlineData("/confirmar?t=abc", "confirmar?t=abc")]
    public void El_boton_lleva_solo_el_sufijo_despues_del_dominio(string url, string sufijo) =>
        Assert.Equal(sufijo, PlantillasWhatsApp.SufijoDe(url));

    [Fact]
    public void Unir_nombres_en_una_linea() =>
        Assert.Equal("Corte, Barba y Cejas", PlantillasWhatsApp.Unir(new[] { "Corte", "Barba", null, "Cejas", "Barba" }));

    [Fact]
    public void Clave_de_idempotencia_por_turno_evento_y_marca()
    {
        var id = Guid.NewGuid();
        Assert.Equal(PlantillasWhatsApp.Clave(id, EventoWhatsApp.Recordatorio, "1"), PlantillasWhatsApp.Clave(id, EventoWhatsApp.Recordatorio, "1"));
        Assert.NotEqual(PlantillasWhatsApp.Clave(id, EventoWhatsApp.Recordatorio, "1"), PlantillasWhatsApp.Clave(id, EventoWhatsApp.Recordatorio, "2"));
        Assert.NotEqual(PlantillasWhatsApp.Clave(id, EventoWhatsApp.Recordatorio, "1"), PlantillasWhatsApp.Clave(id, EventoWhatsApp.RecordatorioHoy, "1"));
    }

    [Fact]
    public void El_json_de_parametros_ida_y_vuelta()
    {
        var m = PlantillasWhatsApp.Construir(EventoWhatsApp.Recordatorio, Datos())!;
        var otra = MensajeWhatsApp.DeJson(m.Plantilla, m.AJson())!;
        Assert.Equal(m.Cuerpo, otra.Cuerpo);
        Assert.Equal(m.Botones, otra.Botones);
    }

    [Fact]
    public void Cuerpo_de_la_peticion_a_meta()
    {
        var m = PlantillasWhatsApp.Construir(EventoWhatsApp.Recordatorio, Datos())!;
        var json = JsonSerializer.Serialize(ClienteWhatsAppCloud.Cuerpo("+573001234567", m));
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        Assert.Equal("573001234567", r.GetProperty("to").GetString());
        Assert.Equal("template", r.GetProperty("type").GetString());
        var t = r.GetProperty("template");
        Assert.Equal("recordatorio_cita", t.GetProperty("name").GetString());
        Assert.Equal("es", t.GetProperty("language").GetProperty("code").GetString());
        var comp = t.GetProperty("components");
        Assert.Equal(3, comp.GetArrayLength());
        Assert.Equal(7, comp[0].GetProperty("parameters").GetArrayLength());
        Assert.Equal("0", comp[1].GetProperty("index").GetString());
        Assert.Equal("confirmar?t=xyz", comp[1].GetProperty("parameters")[0].GetProperty("text").GetString());
        Assert.Equal("1", comp[2].GetProperty("index").GetString());
        Assert.DoesNotContain("token-secreto", json);
    }

    [Fact]
    public void Error_de_meta_legible_con_code_y_fbtrace()
    {
        var e = ErrorMeta.Leer("""{"error":{"message":"(#132001) Template name does not exist in the translation","type":"OAuthException","code":132001,"error_data":{"messaging_product":"whatsapp","details":"template name (cita_x) does not exist in es"},"fbtrace_id":"AbC123"}}""")!;
        Assert.Equal(132001, e.Code);
        Assert.Equal("AbC123", e.FbTraceId);
        Assert.Contains("fbtrace_id AbC123", e.Describir(404));
        Assert.Contains("does not exist in es", e.Describir(404));
        Assert.Null(ErrorMeta.Leer("<html>"));
    }

    // ---- Teléfono E.164 ----

    [Theory]
    [InlineData("3001234567", "+573001234567")]
    [InlineData("300 123 4567", "+573001234567")]
    [InlineData("573001234567", "+573001234567")]
    [InlineData("+57 300 123 4567", "+573001234567")]
    [InlineData("0057 3001234567", "+573001234567")]
    [InlineData("6012345678", null)]      // fijo de Bogotá
    [InlineData("601234567", null)]       // incompleto
    [InlineData("+1 305 555 1234", null)] // extranjero
    [InlineData("583001234567", null)]    // 12 dígitos que no son de Colombia
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Celular_colombiano_en_E164(string? entrada, string? esperado) =>
        Assert.Equal(esperado, TelefonoWhatsApp.E164(entrada));

    // ---- Destino ----

    [Fact]
    public void Motivos_de_omision_en_orden()
    {
        var hoy = DateTime.UtcNow;
        Assert.Equal(WhatsAppSkipReasons.Deshabilitado, DestinoWhatsApp.Resolver(Op(enabled: false), "3001234567", true, hoy, null).Motivo);
        Assert.Equal(WhatsAppSkipReasons.SinConsentimiento, DestinoWhatsApp.Resolver(Op(), "3001234567", false, null, null).Motivo);
        Assert.Equal(WhatsAppSkipReasons.SinTelefono, DestinoWhatsApp.Resolver(Op(), null, true, hoy, null).Motivo);
        var invalido = DestinoWhatsApp.Resolver(Op(), "6012345678", true, hoy, null);
        Assert.Equal(WhatsAppSkipReasons.TelefonoInvalido, invalido.Motivo);
        Assert.Equal("6012345678", invalido.Real);
        var ok = DestinoWhatsApp.Resolver(Op(), "3001234567", true, hoy, null);
        Assert.Null(ok.Motivo);
        Assert.Equal("+573001234567", ok.Real);
        Assert.Equal("+573001234567", ok.Efectivo);
    }

    [Fact]
    public void Una_baja_posterior_anula_el_consentimiento()
    {
        var antes = DateTime.UtcNow.AddDays(-2);
        var despues = DateTime.UtcNow;
        Assert.False(DestinoWhatsApp.TieneConsentimiento(true, antes, despues));
        Assert.True(DestinoWhatsApp.TieneConsentimiento(true, despues, antes));
        Assert.True(DestinoWhatsApp.TieneConsentimiento(true, despues, null));
        Assert.False(DestinoWhatsApp.TieneConsentimiento(false, despues, null));
    }

    [Fact]
    public void En_pruebas_solo_salen_los_numeros_de_la_lista()
    {
        var o = Op(permitidos: "3118893461, +57 300 123 4567");
        Assert.True(o.EnPruebas);
        var ok = DestinoWhatsApp.ResolverEquipo(o, "300 123 4567");
        Assert.Null(ok.Motivo);
        Assert.Equal("+573001234567", ok.Efectivo);
        var fuera = DestinoWhatsApp.ResolverEquipo(o, "3209998877");
        Assert.Equal(WhatsAppSkipReasons.FueraDeListaPruebas, fuera.Motivo);
        Assert.Equal("+573209998877", fuera.Real);
        Assert.Null(fuera.Efectivo);
        // También para clientes (si el canal se enciende en pruebas)
        Assert.Equal(WhatsAppSkipReasons.FueraDeListaPruebas, DestinoWhatsApp.Resolver(o, "3209998877", true, DateTime.UtcNow, null).Motivo);
    }

    [Fact]
    public void Sin_lista_es_produccion_y_sale_a_cualquiera()
    {
        var o = Op();
        Assert.False(o.EnPruebas);
        Assert.Equal("+573209998877", DestinoWhatsApp.ResolverEquipo(o, "3209998877").Efectivo);
    }

    [Fact]
    public void Equipo_motivos_sin_telefono_invalido_y_deshabilitado()
    {
        Assert.Equal(WhatsAppSkipReasons.SinTelefono, DestinoWhatsApp.ResolverEquipo(Op(), null).Motivo);
        Assert.Equal(WhatsAppSkipReasons.TelefonoInvalido, DestinoWhatsApp.ResolverEquipo(Op(), "6012345678").Motivo);
        Assert.Equal(WhatsAppSkipReasons.Deshabilitado, DestinoWhatsApp.ResolverEquipo(Op(enabled: false), "3001234567").Motivo);
    }

    [Fact]
    public void La_copia_va_a_mi_numero_y_no_se_duplica()
    {
        var o = Op(permitidos: "3118893461,3001234567", copia: "3118893461");
        var m = PlantillasEquipoWhatsApp.Construir(EventoEquipo.NuevaReserva, new DatosEquipoWhatsApp { EnlaceAgenda = "turnos?fecha=2026-12-05" });
        var destino = DestinoWhatsApp.ResolverEquipo(o, "3001234567");
        var filas = FilasWhatsApp.Crear(o, null, null, null, "Equipo.NuevaReserva", m.Plantilla, "equipo:1", destino, m, destino.Motivo, DateTime.UtcNow);
        Assert.Equal(2, filas.Count);
        Assert.Equal("+573001234567", filas[0].EffectiveRecipient);
        Assert.Equal("+573118893461", filas[1].EffectiveRecipient);
        Assert.Equal("equipo:1:copia", filas[1].IdempotencyKey);
        Assert.Equal(filas[0].ParametersJson, filas[1].ParametersJson);
        // Si el trabajador soy yo, no va copia
        var mio = DestinoWhatsApp.ResolverEquipo(o, "3118893461");
        Assert.Single(FilasWhatsApp.Crear(o, null, null, null, "E", m.Plantilla, "equipo:2", mio, m, mio.Motivo, DateTime.UtcNow));
        // Si no sale (fuera de la lista), tampoco va copia: una sola fila omitida con su motivo
        var fuera = DestinoWhatsApp.ResolverEquipo(o, "3209998877");
        var omitida = Assert.Single(FilasWhatsApp.Crear(o, null, null, null, "E", m.Plantilla, "equipo:3", fuera, m, fuera.Motivo, DateTime.UtcNow));
        Assert.Equal(WhatsAppOutboxStatus.Skipped, omitida.Status);
        Assert.Equal(WhatsAppSkipReasons.FueraDeListaPruebas, omitida.SkipReason);
        Assert.Null(omitida.ParametersJson);
    }

    [Fact]
    public void Las_opciones_salen_de_las_variables_y_no_muestran_el_token()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WHATSAPP_ENABLED"] = "true",
            ["WHATSAPP_DRY_RUN"] = "1",
            ["WHATSAPP_PHONE_NUMBER_ID"] = "999",
            ["WHATSAPP_ACCESS_TOKEN"] = "EAAG-secreto",
            ["WHATSAPP_ALLOWED_RECIPIENTS"] = "3118893461; +57 300 123 4567, basura",
            ["WHATSAPP_COPY_TO"] = "311 889 3461"
        }).Build();
        var o = OpcionesWhatsApp.Desde(config);
        Assert.True(o.Enabled);
        Assert.True(o.DryRun);
        Assert.Equal("v25.0", o.ApiVersion);
        Assert.Equal(new HashSet<string> { "+573118893461", "+573001234567" }, o.Permitidos);
        Assert.Equal("+573118893461", o.CopiaA);
        Assert.False(o.ClientesEnabled); // por defecto el canal de clientes está apagado
        Assert.DoesNotContain("EAAG-secreto", o.Describir());
        Assert.DoesNotContain("3118893461", o.Describir()); // los números salen enmascarados
        var vacio = OpcionesWhatsApp.Desde(new ConfigurationBuilder().Build());
        Assert.False(vacio.Enabled);
        Assert.False(vacio.EnPruebas);
    }

    // ---- Procesar la cola: DRY_RUN, lista de pruebas, deshabilitado y reintentos ----

    private sealed class MetaFalsa : IClienteWhatsApp
    {
        public readonly Queue<ResultadoEnvioWhatsApp> Respuestas = new();
        public readonly List<string> Destinos = new();

        public Task<ResultadoEnvioWhatsApp> EnviarPlantillaAsync(string destino, MensajeWhatsApp mensaje, CancellationToken ct = default)
        {
            Destinos.Add(destino);
            return Task.FromResult(Respuestas.Count > 0 ? Respuestas.Dequeue() : new ResultadoEnvioWhatsApp(true, "wamid.OK", false, null));
        }
    }

    private static WhatsAppOutbox Fila(string real = "+573001234567") => new()
    {
        WhatsAppOutboxId = Guid.NewGuid(),
        Event = nameof(EventoWhatsApp.Confirmacion),
        Template = PlantillasWhatsApp.CitaConfirmada,
        IdempotencyKey = "k",
        RealRecipient = real,
        EffectiveRecipient = real,
        ParametersJson = PlantillasWhatsApp.Construir(EventoWhatsApp.Confirmacion, Datos())!.AJson(),
        Status = WhatsAppOutboxStatus.Pending,
        NextAttemptAt = DateTime.UtcNow,
        CreatedAt = DateTime.UtcNow
    };

    private static Task Procesar(WhatsAppOutbox x, OpcionesWhatsApp o, MetaFalsa meta, DateTime? ahora = null) =>
        ProcesadorWhatsApp.ProcesarAsync(x, o, meta, ahora ?? DateTime.UtcNow, NullLogger.Instance);

    [Fact]
    public async Task Dry_run_registra_y_no_llama_a_meta()
    {
        var meta = new MetaFalsa();
        var x = Fila();
        await Procesar(x, Op(dryRun: true, permitidos: "3001234567"), meta);
        Assert.Empty(meta.Destinos);
        Assert.Equal(WhatsAppOutboxStatus.DryRun, x.Status);
        Assert.NotNull(x.ParametersJson); // se conserva para revisar qué habría salido
    }

    [Fact]
    public async Task Dry_run_tiene_prioridad_aunque_falte_la_configuracion()
    {
        var meta = new MetaFalsa();
        var x = Fila();
        await Procesar(x, Op(dryRun: true, configurado: false), meta);
        Assert.Empty(meta.Destinos);
        Assert.Equal(WhatsAppOutboxStatus.DryRun, x.Status);
    }

    [Fact]
    public async Task Envia_al_numero_de_la_fila_si_esta_en_la_lista()
    {
        var meta = new MetaFalsa();
        var x = Fila("+573001234567");
        await Procesar(x, Op(permitidos: "3001234567"), meta);
        Assert.Equal(new[] { "+573001234567" }, meta.Destinos);
        Assert.Equal(WhatsAppOutboxStatus.Sent, x.Status);
        Assert.Equal("wamid.OK", x.WaMessageId);
        Assert.Null(x.ParametersJson); // los enlaces firmados no se guardan tras enviar
    }

    [Fact]
    public async Task Fuera_de_la_lista_no_envia_aunque_la_fila_este_pendiente()
    {
        // Seguro por si la lista cambió con avisos ya en cola
        var meta = new MetaFalsa();
        var x = Fila("+573209998877");
        await Procesar(x, Op(permitidos: "3118893461"), meta);
        Assert.Empty(meta.Destinos);
        Assert.Equal(WhatsAppOutboxStatus.Failed, x.Status);
        Assert.Equal(WhatsAppSkipReasons.FueraDeListaPruebas, x.SkipReason);
    }

    [Fact]
    public async Task La_copia_sale_aunque_mi_numero_no_este_en_la_lista()
    {
        var meta = new MetaFalsa();
        var x = Fila("+573001234567");
        x.EffectiveRecipient = "+573118893461";
        await Procesar(x, Op(permitidos: "3001234567", copia: "3118893461"), meta);
        Assert.Equal(new[] { "+573118893461" }, meta.Destinos);
    }

    [Fact]
    public async Task Deshabilitado_omite_lo_que_quedo_en_cola()
    {
        var meta = new MetaFalsa();
        var x = Fila();
        await Procesar(x, Op(enabled: false), meta);
        Assert.Empty(meta.Destinos);
        Assert.Equal(WhatsAppOutboxStatus.Skipped, x.Status);
        Assert.Equal(WhatsAppSkipReasons.Deshabilitado, x.SkipReason);
    }

    [Fact]
    public async Task Sin_configuracion_falla_sin_llamar()
    {
        var meta = new MetaFalsa();
        var x = Fila();
        await Procesar(x, Op(configurado: false), meta);
        Assert.Empty(meta.Destinos);
        Assert.Equal(WhatsAppSkipReasons.FaltaConfiguracion, x.SkipReason);
    }

    [Fact]
    public async Task Error_5xx_o_429_reintenta_con_espera_creciente_y_luego_falla()
    {
        var meta = new MetaFalsa();
        for (var i = 0; i < 4; i++) meta.Respuestas.Enqueue(new(false, null, true, "HTTP 503"));
        var x = Fila();
        var ahora = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        await Procesar(x, Op(), meta, ahora);
        Assert.Equal(WhatsAppOutboxStatus.Pending, x.Status);
        Assert.Equal(ahora.AddMinutes(1), x.NextAttemptAt);
        await Procesar(x, Op(), meta, ahora);
        Assert.Equal(ahora.AddMinutes(5), x.NextAttemptAt);
        await Procesar(x, Op(), meta, ahora);
        Assert.Equal(ahora.AddMinutes(30), x.NextAttemptAt);
        await Procesar(x, Op(), meta, ahora);
        Assert.Equal(WhatsAppOutboxStatus.Failed, x.Status);
        Assert.Equal(WhatsAppSkipReasons.Reintentos, x.SkipReason);
        Assert.Equal(4, x.Attempts);
    }

    [Fact]
    public async Task Error_de_meta_4xx_falla_sin_reintento()
    {
        var meta = new MetaFalsa();
        meta.Respuestas.Enqueue(new(false, null, false, "HTTP 400 · code 132001 · fbtrace_id X"));
        var x = Fila();
        await Procesar(x, Op(), meta);
        Assert.Equal(WhatsAppOutboxStatus.Failed, x.Status);
        Assert.Equal(WhatsAppSkipReasons.ErrorMeta, x.SkipReason);
        Assert.Contains("132001", x.Error);
        Assert.Null(x.NextAttemptAt);
    }

    // ---- Equipo: tipo de campanita → plantilla ----

    [Theory]
    [InlineData(NotificationTypes.WebBooking, true, false, EventoEquipo.NuevaReserva, "por la web")]
    [InlineData(NotificationTypes.NewAppointment, true, false, EventoEquipo.NuevaReserva, "desde el panel")]
    [InlineData(NotificationTypes.WebBooking, true, true, EventoEquipo.NuevaReserva, "por aprobar: fuera del horario")]
    [InlineData(NotificationTypes.AppointmentCancelled, true, false, EventoEquipo.Cancelada, "la canceló el negocio")]
    [InlineData(NotificationTypes.ClientCancelled, true, false, EventoEquipo.Cancelada, "la canceló el cliente")]
    [InlineData(NotificationTypes.AppointmentMoved, true, false, EventoEquipo.Cambiada, "la cita cambió de hora")]
    [InlineData(NotificationTypes.AppointmentMoved, false, false, EventoEquipo.Cambiada, "esta cita pasó a otra persona")]
    [InlineData(NotificationTypes.ClientRescheduled, true, false, EventoEquipo.Cambiada, "el cliente la reprogramó")]
    [InlineData(NotificationTypes.Reassigned, true, false, EventoEquipo.Cambiada, "te asignaron esta cita")]
    [InlineData(NotificationTypes.ClientConfirmed, true, false, EventoEquipo.Confirmada, null)]
    public void Cada_aviso_de_la_campanita_va_a_su_plantilla(string tipo, bool esDelTurno, bool porAprobar, EventoEquipo evento, string? detalle)
    {
        var m = PlantillasEquipoWhatsApp.Mapear(tipo, esDelTurno, porAprobar);
        Assert.NotNull(m);
        Assert.Equal(evento, m!.Value.Evento);
        Assert.Equal(detalle, m.Value.Detalle);
    }

    [Theory]
    [InlineData(NotificationTypes.OutOfHours)]
    [InlineData(NotificationTypes.UpcomingAppointment)]
    [InlineData(NotificationTypes.Reminder)]
    [InlineData(NotificationTypes.TimeOffRequested)]
    [InlineData(NotificationTypes.NewReview)]
    public void Los_demas_avisos_no_van_por_whatsapp(string tipo) =>
        Assert.Null(PlantillasEquipoWhatsApp.Mapear(tipo, true, false));

    private static DatosEquipoWhatsApp DatosEquipo => new()
    {
        Nombre = "Ana",
        Empresa = "Lúmina Spa",
        Detalle = "por la web",
        Fecha = "viernes 5 de diciembre",
        Hora = "3:00 p. m.",
        Cliente = "Laura Pérez",
        Servicio = "Manicure",
        EnlaceAgenda = "turnos?fecha=2026-12-05"
    };

    [Fact]
    public void Plantillas_del_equipo_variables_en_orden_y_boton_a_la_agenda()
    {
        var nueva = PlantillasEquipoWhatsApp.Construir(EventoEquipo.NuevaReserva, DatosEquipo);
        Assert.Equal("equipo_nueva_reserva", nueva.Plantilla);
        Assert.Equal(new[] { "Ana", "Lúmina Spa", "por la web", "viernes 5 de diciembre", "3:00 p. m.", "Laura Pérez", "Manicure" }, nueva.Cuerpo);
        Assert.Equal(new[] { "turnos?fecha=2026-12-05" }, nueva.Botones);
        Assert.Equal("equipo_cita_cancelada", PlantillasEquipoWhatsApp.Construir(EventoEquipo.Cancelada, DatosEquipo).Plantilla);
        Assert.Equal("equipo_cita_cambiada", PlantillasEquipoWhatsApp.Construir(EventoEquipo.Cambiada, DatosEquipo).Plantilla);
        var confirmada = PlantillasEquipoWhatsApp.Construir(EventoEquipo.Confirmada, DatosEquipo);
        Assert.Equal("equipo_cita_confirmada", confirmada.Plantilla);
        Assert.Equal(new[] { "Ana", "Laura Pérez", "Lúmina Spa", "viernes 5 de diciembre", "3:00 p. m.", "Manicure" }, confirmada.Cuerpo);
    }

    [Fact]
    public void Plantillas_del_equipo_nunca_van_vacias()
    {
        foreach (var e in Enum.GetValues<EventoEquipo>())
        {
            var m = PlantillasEquipoWhatsApp.Construir(e, new DatosEquipoWhatsApp());
            Assert.All(m.Cuerpo, v => Assert.False(string.IsNullOrWhiteSpace(v)));
            Assert.Equal("turnos", m.Botones[0]);
        }
        Assert.Equal("equipo", PlantillasEquipoWhatsApp.Construir(EventoEquipo.NuevaReserva, new DatosEquipoWhatsApp()).Cuerpo[0]);
        Assert.Equal("un cliente", PlantillasEquipoWhatsApp.Construir(EventoEquipo.NuevaReserva, new DatosEquipoWhatsApp()).Cuerpo[5]);
    }

    // ---- Canal de clientes apagado ----

    private sealed class CorreoFalso : ICorreoCitasService
    {
        public int Llamadas;
        public Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null, string? marca = null) { Llamadas++; return Task.FromResult(true); }
        public Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null) { Llamadas++; return Task.FromResult(true); }
        public Task<bool> EnviarCodigoAccesoAsync(Business b, Client client, string codigo, int minutos) => Task.FromResult(true);
    }

    private sealed class WhatsAppClientesFalso : IWhatsAppCitasService
    {
        public int Llamadas;
        public Task<bool> EnviarAsync(Guid appointmentId, TipoCorreoCita tipo, string? detalle = null, string? marca = null) { Llamadas++; return Task.FromResult(true); }
        public Task<bool> EnviarVariosAsync(List<Guid> appointmentIds, string? detalle = null) { Llamadas++; return Task.FromResult(true); }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public async Task Con_clientes_apagado_solo_sale_el_correo(bool clientes, int llamadasWhatsApp)
    {
        var correo = new CorreoFalso();
        var wa = new WhatsAppClientesFalso();
        var n = new NotificadorCitas(correo, wa, Op(clientes: clientes), NullLogger<NotificadorCitas>.Instance);
        Assert.True(await n.EnviarAsync(Guid.NewGuid(), TipoCorreoCita.Confirmacion));
        Assert.True(await n.EnviarVariosAsync(new List<Guid> { Guid.NewGuid(), Guid.NewGuid() }));
        Assert.Equal(2, correo.Llamadas);
        Assert.Equal(llamadasWhatsApp, wa.Llamadas);
    }
}
