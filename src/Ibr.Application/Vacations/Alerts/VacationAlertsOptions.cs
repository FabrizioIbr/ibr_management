namespace Ibr.Application.Vacations.Alerts;

/// <summary>
/// Interruptores de las comunicaciones de vacaciones. Por defecto el envío real está apagado:
/// se habilita solo después de validar destinatarios y reglas de negocio.
/// </summary>
public sealed class VacationAlertsOptions
{
    public const string SectionName = "VacationAlerts";

    /// <summary>Si es <c>false</c>, el despachador puede previsualizar pero no enviar correos.</summary>
    public bool EnvioHabilitado { get; set; }

    /// <summary>
    /// Habilita únicamente el envío de prueba del simulador. No enciende el despacho automático:
    /// <see cref="EnvioHabilitado"/> sigue siendo el interruptor de los correos reales.
    /// </summary>
    public bool PermitirEnvioPrueba { get; set; } = true;

    /// <summary>Dominios autorizados para el destinatario de prueba.</summary>
    public IReadOnlyList<string> DominiosAutorizados { get; set; } = ["ibr.com.pe"];

    public int MaxIntentos { get; set; } = 3;

    /// <summary>No se despachan notificaciones programadas hace más de estos días.</summary>
    public int MaxAgeDias { get; set; } = 7;

    public int MaxPorCorrida { get; set; } = 100;
}
