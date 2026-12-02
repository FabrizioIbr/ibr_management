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

    public int MaxIntentos { get; set; } = 3;

    /// <summary>No se despachan notificaciones programadas hace más de estos días.</summary>
    public int MaxAgeDias { get; set; } = 7;

    public int MaxPorCorrida { get; set; } = 100;
}
