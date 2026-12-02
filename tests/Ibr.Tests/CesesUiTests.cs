using Ibr.Application.Ceses;
using Ibr.Domain.Entities;
using Ibr.Web.Components.Portals.CesesLiquidaciones;

namespace Ibr.Tests;

public sealed class CesesUiTests
{
    [Fact]
    public void Liquidacion_null_es_pendiente_y_no_se_presenta_como_no()
    {
        Assert.Equal("Pendiente de evaluación", CesesUi.Liquidacion(null).Label);
        Assert.Equal("No", CesesUi.Liquidacion(false).Label);
        Assert.Equal("Sí", CesesUi.Liquidacion(true).Label);
    }

    [Fact]
    public void Situacion_laboral_se_presenta_en_espanol()
    {
        Assert.Equal("Activo", CesesUi.SituationLabel("active"));
        Assert.Equal("Inactivo", CesesUi.SituationLabel("INACTIVO"));
        Assert.Equal("Pendiente", CesesUi.SituationLabel("pending"));
        Assert.Equal("No informada", CesesUi.SituationLabel(null));
        Assert.Equal("Licencia", CesesUi.SituationLabel("Licencia"));
    }

    [Fact]
    public void Administracion_distingue_historica_de_confirmada_y_pendiente()
    {
        var historica = CesesUi.Administracion(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar,
            FechaLiberacionAdmin = new DateOnly(2026, 10, 14),
            AdministracionPunto = "Liberado"
        });
        var confirmada = CesesUi.Administracion(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionActivos = CesadoProcesoEstado.Liberado,
            FechaLiberacionAdmin = new DateOnly(2026, 10, 14)
        });
        var historicaSinFecha = CesesUi.Administracion(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar,
            AdministracionPunto = "Liberado"
        });
        var pendiente = CesesUi.Administracion(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar
        });

        Assert.Equal("Liberación histórica declarada", historica.Label);
        Assert.Equal("info", historica.Tone);
        Assert.Equal("Liberación administrativa registrada", confirmada.Label);
        Assert.Equal("success", confirmada.Tone);
        Assert.Equal("Liberación histórica declarada", historicaSinFecha.Label);
        Assert.Equal("Pendiente", pendiente.Label);
    }

    [Fact]
    public void Activos_no_confunde_declarado_con_verificado()
    {
        var declarado = CesesUi.Activos(new CesadoExpedienteResumenDto
        {
            TieneActivoEmpresa = true,
            EstadoVerificacionActivos = CesadoProcesoEstado.SinVerificar
        });
        var sinEvidencia = CesesUi.Activos(new CesadoExpedienteResumenDto
        {
            TieneActivoEmpresa = true,
            EstadoVerificacionActivos = CesadoProcesoEstado.SinEvidencia
        });
        var pendiente = CesesUi.Activos(new CesadoExpedienteResumenDto
        {
            TieneActivoEmpresa = true,
            TieneActivoVerificado = true,
            EstadoVerificacionActivos = CesadoProcesoEstado.ConActivos,
            ActivosPendientes = 2
        });

        Assert.Equal("Pendiente de verificación", declarado.Label);
        Assert.Contains("Declarado con activos", declarado.Hint);
        Assert.Equal("Requiere revisión", sinEvidencia.Label);
        Assert.Equal("Activos pendientes", pendiente.Label);
        Assert.Contains("2 pendiente", pendiente.Hint);
    }

    [Fact]
    public void Buk_se_presenta_como_fuente_oficial_sin_pendientes_artificiales()
    {
        var confirmado = CesesUi.BukStatus(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionBUK = CesadoProcesoEstado.SinVerificar,
            EmpleadoStatusActual = "inactivo"
        });
        var activo = CesesUi.BukStatus(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionBUK = CesadoProcesoEstado.Confirmado,
            EmpleadoStatusActual = "activo"
        });
        var discrepancia = CesesUi.BukStatus(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionBUK = CesadoProcesoEstado.Discrepancia,
            EmpleadoStatusActual = "inactivo"
        });

        Assert.Equal("Información laboral confirmada en BUK", confirmado.Label);
        Assert.Equal("success", confirmado.Tone);
        Assert.Equal("Colaborador activo en BUK", activo.Label);
        Assert.Equal("Revisar vínculo en BUK", discrepancia.Label);
    }

    [Fact]
    public void Sin_activos_no_requiere_liberacion_por_activos()
    {
        var sinActivos = CesesUi.Administracion(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionActivos = CesadoProcesoEstado.SinActivosConfirmados,
            ActivosTotal = 0
        });
        var devueltos = CesesUi.Administracion(new CesadoExpedienteResumenDto
        {
            EstadoVerificacionActivos = CesadoProcesoEstado.SinActivosConfirmados,
            ActivosTotal = 1
        });

        Assert.Equal("No requiere liberación por activos", sinActivos.Label);
        Assert.Equal("success", sinActivos.Tone);
        Assert.Equal("Liberación propuesta", devueltos.Label);
    }

    [Fact]
    public void Documentos_validan_formato_sin_perder_ceros()
    {
        Assert.True(CesesUi.IsValidDocumentNumber("dni", "01234567"));
        Assert.False(CesesUi.IsValidDocumentNumber("dni", "1234567"));
        Assert.True(CesesUi.IsValidDocumentNumber("carnet_ext", "001234567"));
        Assert.True(CesesUi.IsValidDocumentNumber("pasaporte", "AB123456"));
        Assert.False(CesesUi.IsValidDocumentNumber("ruc", "123"));
    }

    [Fact]
    public void Periodo_usa_mmaaaa_con_etiqueta_mes_anio()
    {
        Assert.Equal("092026", CesesUi.FormatPeriod(new DateOnly(2026, 9, 15)));
        Assert.Equal("102026", CesesUi.CurrentPeriod(new DateOnly(2026, 10, 31)));
        Assert.Equal("Octubre 2026", CesesUi.PeriodLabel("102026"));
        Assert.Equal("Octubre (sin año)", CesesUi.PeriodLabel("OCTUBRE"));
        Assert.Equal("—", CesesUi.PeriodLabel(null));
        Assert.True(CesesUi.IsValidPeriod("012027"));
        Assert.False(CesesUi.IsValidPeriod("132027"));
        Assert.False(CesesUi.IsValidPeriod("OCTUBRE"));
    }

    [Fact]
    public void Periodos_se_generan_dinamicamente_hasta_enero_2026()
    {
        var november = CesesUi.PeriodOptions(new DateOnly(2026, 11, 30), includeAll: false);
        Assert.Equal("112026", november[0].Value);
        Assert.Equal("Noviembre 2026", november[0].Text);
        Assert.Equal("012026", november[^1].Value);
        Assert.DoesNotContain(november, item => item.Value == "122026");

        var january = CesesUi.PeriodOptions(new DateOnly(2027, 1, 1), includeAll: false);
        Assert.Equal("012027", january[0].Value);
        Assert.Equal("122026", january[1].Value);
        Assert.Equal("012026", january[^1].Value);

        var withAll = CesesUi.PeriodOptions(new DateOnly(2026, 11, 30), includeAll: true);
        Assert.Equal(string.Empty, withAll[0].Value);
        Assert.Equal("Todos los periodos", withAll[0].Text);
    }

    [Fact]
    public void Estados_de_equipo_y_solicitud_conservan_representacion_neutra()
    {
        Assert.Equal("danger", CesesUi.EquipoEstado("ASIGNADO").Tone);
        Assert.Equal("success", CesesUi.EquipoEstado("DESASIGNADO").Tone);
        Assert.Equal("warning", CesesUi.EquipoEstado("DESASIGNADO TEMPORAL").Tone);
        Assert.Equal("neutral", CesesUi.EquipoEstado("OTRO").Tone);
        Assert.Equal("CARGO REGISTRADO", CesesUi.SolicitudEstado("CARGO REGISTRADO").Label);
        Assert.Equal("neutral", CesesUi.SolicitudEstado("ESTADO NUEVO").Tone);
    }

    [Fact]
    public void Pago_sin_fecha_es_sin_pago_registrado()
    {
        Assert.Equal("Sin pago registrado", CesesUi.Pago((DateOnly?)null).Label);
        Assert.Equal("Pago registrado", CesesUi.Pago(new DateOnly(2026, 11, 11)).Label);
    }
}
