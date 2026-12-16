namespace Ibr.Domain.Entities;

/// <summary>Cómo se disparó una ejecución. Los valores están replicados en el CHECK de la tabla.</summary>
public static class IntegrationTrigger
{
    public const string Cron = "Cron";
    public const string Manual = "Manual";

    /// <summary>Ejecución interna disparada por un flujo de orquestación.</summary>
    public const string Flow = "Flow";

    public static readonly string[] All = [Cron, Manual, Flow];
}

/// <summary>Estado de una ejecución. Los valores están replicados en el CHECK de la tabla.</summary>
public static class IntegrationRunStatus
{
    public const string Running = "Running";
    public const string Success = "Success";

    /// <summary>Terminó, pero algunos registros fallaron y otros se aplicaron correctamente.</summary>
    public const string PartialSuccess = "PartialSuccess";

    public const string Failed = "Failed";

    public static readonly string[] All = [Running, Success, PartialSuccess, Failed];
}

/// <summary>
/// Historial de ejecuciones de un endpoint: quién la disparó, cómo terminó y el conteo de registros.
/// Es una bitácora: se inserta y se cierra, no se edita a mano. Las fechas van en UTC.
/// </summary>
public class IntegrationRun
{
    public int RunId { get; set; }
    public int EndpointId { get; set; }

    /// <summary>Uno de <see cref="IntegrationTrigger"/>.</summary>
    public string TriggerType { get; set; } = null!;

    /// <summary>Usuario que la disparó; <c>null</c> si la lanzó la programación.</summary>
    public int? TriggeredByUserId { get; set; }

    /// <summary>Uno de <see cref="IntegrationRunStatus"/>.</summary>
    public string Status { get; set; } = null!;

    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public int Fetched { get; set; }
    public int Inserted { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int Missing { get; set; }

    /// <summary>Registros que el job no pudo procesar. No se usa <see cref="Missing"/> para errores.</summary>
    public int Failed { get; set; }

    public string? ErrorMessage { get; set; }

    public IntegrationEndpoint Endpoint { get; set; } = null!;
    public AppUser? TriggeredByUser { get; set; }
}
