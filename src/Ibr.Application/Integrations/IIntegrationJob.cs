namespace Ibr.Application.Integrations;

/// <summary>Lo que un job recibe al ejecutarse: la conexión y el endpoint que lo dispararon.</summary>
public sealed record IntegrationJobContext(
    int ConnectionId,
    int EndpointId,
    string Provider,
    string Code,
    string Path,
    int PageSize,
    string? SettingsJson,
    IReadOnlyCollection<string>? DocumentNumbers = null,
    int? IntegrationRunId = null,
    int? EmployeeId = null,
    IReadOnlyCollection<int>? EmployeeIds = null,
    string? TriggerType = null,
    int? FlowRunId = null,
    IReadOnlyCollection<int>? NotificationIds = null,
    int? TriggeredByUserId = null);

/// <summary>
/// Conteos de una ejecución, tal como se guardan en <c>IntegrationRuns</c>. <paramref name="Notes"/>
/// es información de una corrida que terminó OK pero con detalles (p. ej. empleados fallidos):
/// se escribe en <c>ErrorMessage</c> sin cambiar el estado.
/// </summary>
public sealed record IntegrationJobResult(
    int Fetched = 0,
    int Inserted = 0,
    int Updated = 0,
    int Unchanged = 0,
    int Missing = 0,
    int Failed = 0,
    string? Notes = null);

/// <summary>
/// Trabajo de sincronización de un endpoint. Se resuelve por <see cref="Provider"/> + <see cref="Code"/>,
/// que son los valores de la fila de <c>IntegrationEndpoints</c>: así un proveedor nuevo
/// (Drive, Gmail) se suma registrando su job, sin tocar el planificador ni el runner.
/// </summary>
public interface IIntegrationJob
{
    /// <summary>Debe coincidir con <c>IntegrationConnections.Provider</c>.</summary>
    string Provider { get; }

    /// <summary>Debe coincidir con <c>IntegrationEndpoints.Code</c>.</summary>
    string Code { get; }

    /// <summary>
    /// Capacidad técnica del job. Vive en código (no en la fila administrativa) para que una
    /// edición no pueda declarar que un proceso envía correos cuando no lo hace, ni al revés.
    /// </summary>
    bool SendsEmail => false;

    /// <summary>El job genera alertas internas como parte de su trabajo.</summary>
    bool GeneratesAlerts => false;

    Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken);
}
