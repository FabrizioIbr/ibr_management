namespace Ibr.Domain.Entities;

/// <summary>Estado de un paso dentro de una ejecución de flujo.</summary>
public static class IntegrationFlowStepRunStatus
{
    public const string Pending = "Pending";
    public const string Running = "Running";
    public const string Success = "Success";
    public const string PartialSuccess = "PartialSuccess";
    public const string Failed = "Failed";

    /// <summary>El intento superó su timeout y fue cancelado.</summary>
    public const string TimedOut = "TimedOut";

    /// <summary>No se ejecutó por dependencia fallida o por detención del flujo.</summary>
    public const string Skipped = "Skipped";

    /// <summary>Falló y espera el siguiente reintento.</summary>
    public const string Retrying = "Retrying";

    public static readonly string[] All =
        [Pending, Running, Success, PartialSuccess, Failed, TimedOut, Skipped, Retrying];
}

/// <summary>
/// Resultado de un paso dentro de un flujo y vínculo con la corrida individual del motor.
/// Guarda una fotografía del endpoint y del orden para preservar el historial ante cambios de
/// configuración posteriores.
/// </summary>
public class IntegrationFlowRunStep
{
    public int FlowRunStepId { get; set; }
    public int FlowRunId { get; set; }

    /// <summary>Paso configurado; puede quedar <c>null</c> si luego se elimina del flujo.</summary>
    public int? FlowStepId { get; set; }

    public int EndpointId { get; set; }

    /// <summary>Orden del paso al momento de la ejecución (histórico).</summary>
    public int StepOrder { get; set; }

    /// <summary>Código del endpoint al momento de la ejecución (histórico).</summary>
    public string EndpointCode { get; set; } = null!;

    /// <summary>Nombre visible del endpoint al momento de la ejecución (histórico).</summary>
    public string? EndpointDisplayName { get; set; }

    /// <summary>Número de intento, empezando en 1.</summary>
    public int Attempt { get; set; } = 1;

    /// <summary>Uno de <see cref="IntegrationFlowStepRunStatus"/>.</summary>
    public string Status { get; set; } = IntegrationFlowStepRunStatus.Pending;

    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    /// <summary>Corrida individual en <c>IntegrationRuns</c> para este intento.</summary>
    public int? IntegrationRunId { get; set; }

    public string? ErrorMessage { get; set; }

    public IntegrationFlowRun FlowRun { get; set; } = null!;
    public IntegrationFlowStep? FlowStep { get; set; }
    public IntegrationEndpoint Endpoint { get; set; } = null!;
    public IntegrationRun? IntegrationRun { get; set; }
}
