namespace Ibr.Domain.Entities;

/// <summary>Política del flujo cuando un paso no termina correctamente.</summary>
public static class IntegrationFlowFailurePolicy
{
    /// <summary>Detiene el flujo y marca los pasos restantes como omitidos.</summary>
    public const string Stop = "Stop";

    /// <summary>Continúa con los pasos independientes; los dependientes quedan omitidos.</summary>
    public const string Continue = "Continue";

    public static readonly string[] All = [Stop, Continue];

    public static string Normalize(string? value) =>
        All.FirstOrDefault(policy => string.Equals(policy, value?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? Stop;
}

/// <summary>Resultado mínimo que permite continuar al siguiente paso del flujo.</summary>
public static class IntegrationFlowContinuationCondition
{
    /// <summary>Solo continúa si el paso terminó en <c>Success</c>.</summary>
    public const string SuccessOnly = "SuccessOnly";

    /// <summary>Continúa con <c>Success</c> o <c>PartialSuccess</c>.</summary>
    public const string SuccessOrPartialSuccess = "SuccessOrPartialSuccess";

    /// <summary>Continúa sin importar el resultado del paso.</summary>
    public const string Always = "Always";

    public static readonly string[] All = [SuccessOnly, SuccessOrPartialSuccess, Always];

    public static string Normalize(string? value) =>
        All.FirstOrDefault(condition => string.Equals(condition, value?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? SuccessOnly;
}

/// <summary>
/// Flujo configurable de procesos. Orquesta endpoints existentes en secuencia; no contiene lógica
/// de negocio propia ni reemplaza al motor de integraciones.
/// </summary>
public class IntegrationFlow
{
    public int FlowId { get; set; }

    /// <summary>Nombre visible y único, ej. "Employees → Vacations".</summary>
    public string Name { get; set; } = null!;

    public string? Description { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>Ejecución automática por cron. Se conserva el cron cuando está en pausa.</summary>
    public bool AutoRunEnabled { get; set; }

    public bool AllowManualRun { get; set; } = true;

    /// <summary>Expresión cron del flujo. <c>null</c> = solo ejecución manual.</summary>
    public string? CronExpression { get; set; }

    public string TimeZoneId { get; set; } = "America/Lima";

    /// <summary>Uno de <see cref="IntegrationRecoveryPolicy"/>.</summary>
    public string RecoveryPolicy { get; set; } = IntegrationRecoveryPolicy.Latest;

    /// <summary>Uno de <see cref="IntegrationFlowFailurePolicy"/>.</summary>
    public string FailurePolicy { get; set; } = IntegrationFlowFailurePolicy.Stop;

    /// <summary>Condición de continuación por defecto de los pasos.</summary>
    public string DefaultContinuationCondition { get; set; } = IntegrationFlowContinuationCondition.SuccessOnly;

    public int MaxRetries { get; set; }

    public int RetryDelaySeconds { get; set; }

    /// <summary>Timeout por defecto de cada paso; <c>null</c> = sin timeout.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Última ocurrencia de cron reclamada por el planificador (UTC).</summary>
    public DateTime? LastFiredAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    public ICollection<IntegrationFlowStep> Steps { get; set; } = new List<IntegrationFlowStep>();
    public ICollection<IntegrationFlowRun> Runs { get; set; } = new List<IntegrationFlowRun>();
}
