namespace Ibr.Domain.Entities;

/// <summary>Cómo recupera el planificador las ocurrencias de cron que se perdió mientras no corría.</summary>
/// <summary>Categoría administrativa persistida de un proceso.</summary>
public static class IntegrationEndpointCategory
{
    public const string ExternalIntegration = "ExternalIntegration";
    public const string InternalProcess = "InternalProcess";
    public const string AutomaticCommunication = "AutomaticCommunication";

    public static readonly string[] All = [ExternalIntegration, InternalProcess, AutomaticCommunication];

    public static string Normalize(string? value) =>
        All.FirstOrDefault(category => string.Equals(category, value?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? ExternalIntegration;
}

public static class IntegrationRecoveryPolicy
{
    /// <summary>No recupera: si la ocurrencia quedó atrás, se descarta y se espera la siguiente.</summary>
    public const string None = "None";

    /// <summary>Recupera como máximo una ocurrencia (la pendiente más reciente) por endpoint y arranque.</summary>
    public const string Latest = "Latest";

    public static readonly string[] All = [None, Latest];
}

/// <summary>
/// Recurso concreto de una conexión y su programación. <see cref="Code"/> es lo que enlaza
/// la fila con el job en C# (ej. "employees", "vacations").
/// </summary>
public class IntegrationEndpoint
{
    public int EndpointId { get; set; }
    public int ConnectionId { get; set; }

    /// <summary>Código que identifica el job en código. Único dentro de la conexión.</summary>
    public string Code { get; set; } = null!;

    /// <summary>Ruta relativa a <see cref="IntegrationConnection.BaseUrl"/>.</summary>
    public string Path { get; set; } = null!;

    /// <summary>Expresión cron de la programación. <c>null</c> = solo se ejecuta a mano.</summary>
    public string? CronExpression { get; set; }

    /// <summary>Zona horaria con la que se interpreta <see cref="CronExpression"/>.</summary>
    public string TimeZoneId { get; set; } = "America/Lima";

    /// <summary>Proceso habilitado. Si es <c>false</c>, ni el cron ni la ejecución manual lo corren.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Ejecución automática habilitada. Pausar este flag conserva <see cref="CronExpression"/> y permite
    /// seguir ejecutando a mano cuando <see cref="AllowManualRun"/> lo autoriza.
    /// </summary>
    public bool AutoRunEnabled { get; set; } = true;

    public bool AllowManualRun { get; set; } = true;

    /// <summary>
    /// Política de recuperación al arrancar: <see cref="IntegrationRecoveryPolicy.Latest"/> recupera como
    /// máximo la última ocurrencia perdida; <see cref="IntegrationRecoveryPolicy.None"/> no recupera
    /// (adecuado para envíos de correo).
    /// </summary>
    public string RecoveryPolicy { get; set; } = IntegrationRecoveryPolicy.Latest;

    /// <summary>
    /// Última ocurrencia de cron ya reclamada por el planificador (UTC). Es la referencia persistente
    /// para detectar ocurrencias perdidas y para que varias instancias no ejecuten la misma.
    /// </summary>
    public DateTime? LastFiredAt { get; set; }

    public int PageSize { get; set; } = 100;

    /// <summary>Uno de <see cref="IntegrationEndpointCategory"/>. Se usa para agrupar y filtrar en la UI.</summary>
    public string Category { get; set; } = IntegrationEndpointCategory.ExternalIntegration;

    /// <summary>Orden de presentación dentro de la categoría (menor primero).</summary>
    public int DisplayOrder { get; set; } = 100;

    /// <summary>Nombre funcional editable por el administrador.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Descripción empresarial editable por el administrador.</summary>
    public string? Description { get; set; }

    /// <summary>Opciones propias del endpoint, en JSON.</summary>
    public string? SettingsJson { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public IntegrationConnection Connection { get; set; } = null!;
    public ICollection<IntegrationRun> Runs { get; set; } = new List<IntegrationRun>();
}
