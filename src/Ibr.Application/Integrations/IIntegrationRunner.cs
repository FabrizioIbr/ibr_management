namespace Ibr.Application.Integrations;

/// <summary>Resultado de ejecutar un endpoint, con el id de la fila escrita en <c>IntegrationRuns</c>.</summary>
public sealed record IntegrationRunSummary(
    int RunId,
    int EndpointId,
    string Status,
    DateTime StartedAt,
    DateTime? FinishedAt,
    IntegrationJobResult Counts,
    string? ErrorMessage);

/// <summary>
/// Ejecuta un endpoint y deja la bitácora en <c>IntegrationRuns</c>: abre la corrida en
/// <c>Running</c>, resuelve el job por proveedor + código y la cierra en <c>Success</c> o <c>Failed</c>.
/// </summary>
public interface IIntegrationRunner
{
    /// <param name="triggeredByUserId">Usuario que la dispara a mano; <c>null</c> si viene de la programación.</param>
    /// <param name="onRunCreated">
    /// Persiste el vínculo con la fila recién creada en <c>IntegrationRuns</c>. Recibe el token
    /// de la ejecución para que la asociación también respete el timeout del paso.
    /// </param>
    Task<IntegrationRunSummary> RunAsync(
        int endpointId,
        string triggerType,
        int? triggeredByUserId = null,
        IReadOnlyCollection<string>? documentNumbers = null,
        CancellationToken cancellationToken = default,
        Func<int, CancellationToken, Task>? onRunCreated = null,
        int? employeeId = null,
        IReadOnlyCollection<int>? employeeIds = null,
        int? flowRunId = null,
        IReadOnlyCollection<int>? notificationIds = null);
}
