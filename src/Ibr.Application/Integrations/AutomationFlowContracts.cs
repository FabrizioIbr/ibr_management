namespace Ibr.Application.Integrations;

/// <summary>Paso configurado de un flujo, con metadatos del endpoint para la administración.</summary>
public sealed record AutomationFlowStepDto(
    int FlowStepId,
    int EndpointId,
    string EndpointCode,
    string? EndpointDisplayName,
    string? Provider,
    string? ConnectionName,
    int StepOrder,
    int? DependsOnStepId,
    int? DependsOnStepOrder,
    bool IsEnabled,
    string? ContinuationCondition,
    int? MaxRetries,
    int? RetryDelaySeconds,
    int? TimeoutSeconds);

/// <summary>Resultado de un paso dentro de una corrida de flujo.</summary>
public sealed record AutomationFlowStepRunDto(
    int FlowRunStepId,
    int? FlowStepId,
    int EndpointId,
    int StepOrder,
    string EndpointCode,
    string? EndpointDisplayName,
    int Attempt,
    string Status,
    DateTime? StartedAt,
    DateTime? FinishedAt,
    long? DurationMs,
    int? IntegrationRunId,
    string? ErrorMessage);

/// <summary>Corrida de un flujo con su resumen y, opcionalmente, el detalle de sus pasos.</summary>
public sealed record AutomationFlowRunDto(
    int FlowRunId,
    int FlowId,
    string FlowName,
    string TriggerType,
    int? TriggeredByUserId,
    string Status,
    DateTime StartedAt,
    DateTime? FinishedAt,
    long? DurationMs,
    int TotalSteps,
    int SucceededSteps,
    int PartialSuccessSteps,
    int FailedSteps,
    int SkippedSteps,
    string? ErrorMessage,
    IReadOnlyList<AutomationFlowStepRunDto>? Steps = null);

/// <summary>Flujo con estado efectivo y última ejecución para la vista de administración.</summary>
public sealed record AutomationFlowDto(
    int FlowId,
    string Name,
    string? Description,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    string? CronExpression,
    string TimeZoneId,
    string RecoveryPolicy,
    string FailurePolicy,
    string DefaultContinuationCondition,
    int MaxRetries,
    int RetryDelaySeconds,
    int? TimeoutSeconds,
    DateTime? LastFiredAt,
    DateTime? NextRunAt,
    string EffectiveState,
    AutomationFlowRunDto? LastRun,
    IReadOnlyList<AutomationFlowStepDto> Steps);

public sealed record AutomationFlowOverviewDto(IReadOnlyList<AutomationFlowDto> Flows);

/// <summary>Endpoint disponible para asociar a un flujo y su uso actual.</summary>
public sealed record AutomationFlowEndpointDto(
    int EndpointId,
    string Code,
    string DisplayName,
    string Provider,
    string ConnectionName,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    bool UsedByActiveFlow,
    string? ActiveFlowName);

public sealed record AutomationFlowCatalogDto(IReadOnlyList<AutomationFlowEndpointDto> Endpoints);

/// <summary>Paso de entrada. Las dependencias se expresan por <see cref="DependsOnStepOrder"/>.</summary>
public sealed record AutomationFlowStepInput(
    int? FlowStepId,
    int EndpointId,
    int StepOrder,
    int? DependsOnStepOrder,
    bool IsEnabled,
    string? ContinuationCondition,
    int? MaxRetries,
    int? RetryDelaySeconds,
    int? TimeoutSeconds);

public sealed record CreateAutomationFlowRequest(
    string Name,
    string? Description,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    string? CronExpression,
    string TimeZoneId,
    string RecoveryPolicy,
    string FailurePolicy,
    string DefaultContinuationCondition,
    int MaxRetries,
    int RetryDelaySeconds,
    int? TimeoutSeconds,
    IReadOnlyList<AutomationFlowStepInput> Steps);

public sealed record UpdateAutomationFlowRequest(
    string Name,
    string? Description,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    string? CronExpression,
    string TimeZoneId,
    string RecoveryPolicy,
    string FailurePolicy,
    string DefaultContinuationCondition,
    int MaxRetries,
    int RetryDelaySeconds,
    int? TimeoutSeconds,
    IReadOnlyList<AutomationFlowStepInput> Steps);

public sealed record SaveAutomationFlowResult(bool Succeeded, string? Error = null, int? FlowId = null)
{
    public static SaveAutomationFlowResult Ok(int? flowId = null) => new(true, null, flowId);
    public static SaveAutomationFlowResult Fail(string error) => new(false, error);
}

/// <summary>
/// Administración de flujos de orquestación. No ejecuta lógica de negocio: configura el flujo,
/// valida su integridad y delega la ejecución en <see cref="IIntegrationFlowRunner"/>.
/// </summary>
public interface IFlowAutomationAdminService
{
    Task<AutomationFlowOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default);

    Task<AutomationFlowDto?> GetFlowAsync(int flowId, CancellationToken cancellationToken = default);

    Task<AutomationFlowCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default);

    Task<SaveAutomationFlowResult> CreateAsync(
        CreateAutomationFlowRequest request,
        CancellationToken cancellationToken = default);

    Task<SaveAutomationFlowResult> UpdateAsync(
        int flowId,
        UpdateAutomationFlowRequest request,
        CancellationToken cancellationToken = default);

    Task<SaveAutomationFlowResult> SetEnabledAsync(
        int flowId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<SaveAutomationFlowResult> SetAutoRunAsync(
        int flowId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<SaveAutomationFlowResult> RunManualAsync(
        int flowId,
        int? triggeredByUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AutomationFlowRunDto>> GetRunsAsync(
        int flowId,
        int take = 50,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default);

    Task<AutomationFlowRunDto?> GetRunAsync(int flowRunId, CancellationToken cancellationToken = default);

    /// <summary>Despierta al planificador para recargar la configuración de flujos.</summary>
    void RequestSchedulerReload();
}
