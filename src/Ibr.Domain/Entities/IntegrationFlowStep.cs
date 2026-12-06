namespace Ibr.Domain.Entities;

/// <summary>
/// Paso de un flujo: enlaza un endpoint del motor de integraciones con su orden y dependencia.
/// Los overrides en <c>null</c> heredan la configuración del flujo.
/// </summary>
public class IntegrationFlowStep
{
    public int FlowStepId { get; set; }
    public int FlowId { get; set; }
    public int EndpointId { get; set; }

    /// <summary>Orden de presentación y ejecución dentro del flujo.</summary>
    public int StepOrder { get; set; }

    /// <summary>
    /// Paso del que depende. Debe pertenecer al mismo flujo y tener un orden menor.
    /// <c>null</c> = primer paso (sin dependencia).
    /// </summary>
    public int? DependsOnStepId { get; set; }

    /// <summary>
    /// Ancla del flujo de la dependencia. Debe coincidir con <see cref="FlowId"/> cuando
    /// <see cref="DependsOnStepId"/> tiene valor; la FK compuesta garantiza el mismo flujo.
    /// </summary>
    public int? DependsOnFlowId { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Uno de <see cref="IntegrationFlowContinuationCondition"/>. <c>null</c> hereda
    /// <see cref="IntegrationFlow.DefaultContinuationCondition"/>.
    /// </summary>
    public string? ContinuationCondition { get; set; }

    /// <summary>Reintentos del paso; <c>null</c> hereda el valor del flujo.</summary>
    public int? MaxRetries { get; set; }

    /// <summary>Espera entre reintentos; <c>null</c> hereda el valor del flujo.</summary>
    public int? RetryDelaySeconds { get; set; }

    /// <summary>Timeout por intento; <c>null</c> hereda el valor del flujo.</summary>
    public int? TimeoutSeconds { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public IntegrationFlow Flow { get; set; } = null!;
    public IntegrationEndpoint Endpoint { get; set; } = null!;
    public IntegrationFlowStep? DependsOnStep { get; set; }
    public ICollection<IntegrationFlowStep> DependentSteps { get; set; } = new List<IntegrationFlowStep>();
    public ICollection<IntegrationFlowRunStep> RunSteps { get; set; } = new List<IntegrationFlowRunStep>();
}
