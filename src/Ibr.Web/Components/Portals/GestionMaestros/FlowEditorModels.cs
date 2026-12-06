using Ibr.Application.Integrations;

namespace Ibr.Web.Components.Portals.GestionMaestros;

/// <summary>Modelo editable de un paso dentro del diálogo de flujo.</summary>
public sealed class FlowStepModel
{
    public int? FlowStepId { get; set; }
    public int EndpointId { get; set; }
    public int StepOrder { get; set; }
    public int? DependsOnStepOrder { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string? ContinuationCondition { get; set; }
    public int? MaxRetries { get; set; }
    public int? RetryDelaySeconds { get; set; }
    public int? TimeoutSeconds { get; set; }

    /// <summary>Timeout expresado en minutos para la UI; se persiste en segundos.</summary>
    public int? TimeoutMinutes
    {
        get => TimeoutSeconds is int seconds ? (int)Math.Ceiling(seconds / 60d) : null;
        set => TimeoutSeconds = value is int minutes ? minutes * 60 : null;
    }

    public AutomationFlowStepInput ToInput() => new(
        FlowStepId,
        EndpointId,
        StepOrder,
        DependsOnStepOrder,
        IsEnabled,
        ContinuationCondition,
        MaxRetries,
        RetryDelaySeconds,
        TimeoutSeconds);
}
