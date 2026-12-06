namespace Ibr.Application.Integrations;

/// <summary>Resultado de un paso dentro de una ejecución de flujo.</summary>
public sealed record IntegrationFlowStepRunSummary(
    int FlowRunStepId,
    int? FlowStepId,
    int EndpointId,
    int StepOrder,
    string EndpointCode,
    int Attempt,
    string Status,
    DateTime? StartedAt,
    DateTime? FinishedAt,
    int? IntegrationRunId,
    string? ErrorMessage);

/// <summary>Resultado completo de una ejecución de flujo.</summary>
public sealed record IntegrationFlowRunSummary(
    int FlowRunId,
    int FlowId,
    string FlowName,
    string TriggerType,
    string Status,
    DateTime StartedAt,
    DateTime? FinishedAt,
    int TotalSteps,
    int SucceededSteps,
    int PartialSuccessSteps,
    int FailedSteps,
    int SkippedSteps,
    string? ErrorMessage,
    IReadOnlyList<IntegrationFlowStepRunSummary> Steps);

/// <summary>
/// Ejecuta un flujo configurado sobre el motor de integraciones existente. Respeta dependencias,
/// condiciones de continuación, reintentos, timeout y la política de fallo del flujo.
/// </summary>
public interface IIntegrationFlowRunner
{
    /// <param name="flowId">Flujo configurado a ejecutar.</param>
    /// <param name="triggerType">
    /// <see cref="Ibr.Domain.Entities.IntegrationTrigger.Cron"/> o
    /// <see cref="Ibr.Domain.Entities.IntegrationTrigger.Manual"/>. Las corridas individuales de los
    /// pasos usan <c>Flow</c> para diferenciarse de una ejecución manual directa.
    /// </param>
    /// <param name="triggeredByUserId">Usuario que disparó el flujo a mano; <c>null</c> si fue el cron.</param>
    Task<IntegrationFlowRunSummary> RunAsync(
        int flowId,
        string triggerType,
        int? triggeredByUserId = null,
        CancellationToken cancellationToken = default);
}
