namespace Ibr.Application.Ceses;

public sealed class CesesConfiguracionDto
{
    public CesesSyncConfigDto Sync { get; init; } = new();
    public IReadOnlyList<CesesNotificationConfigDto> Notifications { get; init; } = [];
    public CesesExternalConfigDto External { get; init; } = new();
    public IReadOnlyList<CesesPublicMessageDto> Messages { get; init; } = [];
}

public sealed class CesesSyncConfigDto
{
    public bool ZohoConfigurado { get; init; }
    public bool TareaHabilitada { get; init; }
    public string Cron { get; init; } = string.Empty;
    public string TimeZoneId { get; init; } = string.Empty;
    public int BatchSize { get; init; }
    public int MaxParallelism { get; init; }
    public DateTime? UltimaEjecucion { get; init; }
    public string? UltimoResultado { get; init; }
    public int ProcesadosUltimaCorrida { get; init; }
    public int ExitososUltimaCorrida { get; init; }
    public int FallidosUltimaCorrida { get; init; }
    public bool NotificacionesAutomaticasHabilitadas { get; init; }
}

public sealed class CesesNotificationConfigDto
{
    public string Evento { get; init; } = string.Empty;
    public bool Habilitado { get; init; }
    public string Plantilla { get; init; } = string.Empty;
}

public sealed class CesesExternalConfigDto
{
    public int VigenciaEnlaceDias { get; init; }
    public int VigenciaOtpMinutos { get; init; }
    public int MaxIntentosOtp { get; init; }
    public int ReenvioOtpSegundos { get; init; }
    public int DuracionSesionMinutos { get; init; }
    public string PublicBaseUrl { get; init; } = string.Empty;
    public bool ServicioPublicoConfigurado { get; init; }
}

public sealed class CesesPublicMessageDto
{
    public string Estado { get; init; } = string.Empty;
    public string Mensaje { get; init; } = string.Empty;
}

public interface ICesesConfiguracionService
{
    Task<CesesConfiguracionDto> GetAsync(CancellationToken cancellationToken = default);
}
