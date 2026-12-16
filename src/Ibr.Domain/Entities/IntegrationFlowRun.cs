namespace Ibr.Domain.Entities;

/// <summary>Estado de una ejecución de flujo. Los valores se replican en el CHECK de la tabla.</summary>
public static class IntegrationFlowRunStatus
{
    public const string Running = "Running";
    public const string Success = "Success";
    public const string PartialSuccess = "PartialSuccess";
    public const string Failed = "Failed";

    /// <summary>Detenido por un reinicio/caída o por la política de fallo antes de completar.</summary>
    public const string Aborted = "Aborted";

    public static readonly string[] All = [Running, Success, PartialSuccess, Failed, Aborted];
}

/// <summary>
/// Ejecución completa de un flujo. Guarda una fotografía del nombre para conservar el historial
/// aunque luego se renombre o reconfigura el flujo.
/// </summary>
public class IntegrationFlowRun
{
    public int FlowRunId { get; set; }
    public int FlowId { get; set; }

    /// <summary>Nombre del flujo al momento de la ejecución (histórico).</summary>
    public string FlowName { get; set; } = null!;

    /// <summary>Uno de <see cref="IntegrationTrigger"/> (Cron o Manual).</summary>
    public string TriggerType { get; set; } = null!;

    public int? TriggeredByUserId { get; set; }

    /// <summary>Uno de <see cref="IntegrationFlowRunStatus"/>.</summary>
    public string Status { get; set; } = IntegrationFlowRunStatus.Running;

    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public int TotalSteps { get; set; }
    public int SucceededSteps { get; set; }
    public int PartialSuccessSteps { get; set; }
    public int FailedSteps { get; set; }
    public int SkippedSteps { get; set; }

    public string? ErrorMessage { get; set; }

    public IntegrationFlow Flow { get; set; } = null!;
    public AppUser? TriggeredByUser { get; set; }
    public ICollection<IntegrationFlowRunStep> Steps { get; set; } = new List<IntegrationFlowRunStep>();
}
