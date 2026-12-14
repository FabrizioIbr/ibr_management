namespace Ibr.Application.Vacations.Indicators;

/// <summary>
/// Interruptores de transición. Por defecto se preservan las escrituras históricas;
/// la eliminación de V1 se activa solo después de comparar consumidores y equivalencia.
/// </summary>
public sealed class IndicatorCaptureOptions
{
    public bool WriteLegacyOperationalSnapshots { get; set; } = true;
}
