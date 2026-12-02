namespace Ibr.Application.Ceses;

/// <summary>Configuración de la sincronización automática de Zoho para ceses.</summary>
public sealed class CesesAutoSyncOptions
{
    public const string SectionName = "CesesAutoSync";

    public bool Enabled { get; set; }
    public string Cron { get; set; } = "0 * * * *";
    public string TimeZoneId { get; set; } = "America/Lima";
    public int BatchSize { get; set; } = 25;
    public int MaxParallelism { get; set; } = 2;
}

public sealed class CesesNotificacionesOptions
{
    public const string SectionName = "CesesNotificaciones";

    public bool EnvioAutomaticoHabilitado { get; set; }
    public bool NotificarTraslado { get; set; } = true;
    public bool NotificarRecepcion { get; set; } = true;
    public bool NotificarLiberacion { get; set; } = true;
    public bool NotificarPago { get; set; } = true;
}

public sealed class CesesAutoSyncResultDto
{
    public int Elegibles { get; init; }
    public int Procesados { get; init; }
    public int Exitosos { get; init; }
    public int Fallidos { get; init; }
    public string? Detalle { get; init; }
}

public interface ICesesAutoSyncService
{
    Task<IReadOnlyList<int>> SelectEligibleAsync(int take, CancellationToken cancellationToken = default);
    Task<CesesAutoSyncResultDto> RunAsync(CancellationToken cancellationToken = default);
}
