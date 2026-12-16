namespace Ibr.Application.Vacations.Alerts;

/// <summary>
/// Interruptores de las comunicaciones de vacaciones. Por defecto el envío real está apagado:
/// se habilita solo después de validar destinatarios y reglas de negocio.
/// </summary>
public sealed class VacationAlertsOptions
{
    public const string SectionName = "VacationAlerts";
    public static readonly DateOnly DefaultAdaptationPeriodStart = new(2026, 12, 1);
    public static readonly DateOnly DefaultAdaptationPeriodEnd = new(2027, 2, 28);

    /// <summary>Si es <c>false</c>, el despachador puede previsualizar pero no enviar correos.</summary>
    public bool EnvioHabilitado { get; set; }

    /// <summary>
    /// Habilita únicamente el envío de prueba del simulador. No enciende el despacho automático:
    /// <see cref="EnvioHabilitado"/> sigue siendo el interruptor de los correos reales.
    /// </summary>
    public bool PermitirEnvioPrueba { get; set; } = true;

    /// <summary>Dominios autorizados para el destinatario de prueba.</summary>
    public IReadOnlyList<string> DominiosAutorizados { get; set; } = ["ibr.com.pe"];

    /// <summary>URL pública del portal; permite enlazar Control de Vacaciones desde correos.</summary>
    public string PortalUrl { get; set; } = "https://ibr.pe";

    /// <summary>Porcentaje explícito para el objetivo gerencial; null significa que no hay tasa oficial configurada.</summary>
    public decimal? ManagementGoalPercentage { get; set; }

    /// <summary>Vigencia de la flexibilidad temporal comunicada durante la adaptación al portal.</summary>
    public DateOnly AdaptationPeriodStart { get; set; } = DefaultAdaptationPeriodStart;
    public DateOnly AdaptationPeriodEnd { get; set; } = DefaultAdaptationPeriodEnd;

    public int MaxIntentos { get; set; } = 3;

    /// <summary>No se despachan notificaciones programadas hace más de estos días.</summary>
    public int MaxAgeDias { get; set; } = 7;

    public int MaxPorCorrida { get; set; } = 100;
}
