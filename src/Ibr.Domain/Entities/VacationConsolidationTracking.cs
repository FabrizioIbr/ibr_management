namespace Ibr.Domain.Entities;

public static class VacationConsolidationTrackingStatus
{
    public const string PendingEvidence = "PendingEvidence";
    public const string PendingConvalidation = "PendingConvalidation";
    public const string Validated = "Validated";
    public const string EvidenceConflict = "EvidenceConflict";
    public const string ReviewRequired = "ReviewRequired";

    public static readonly string[] All =
    [PendingEvidence, PendingConvalidation, Validated, EvidenceConflict, ReviewRequired];
}

/// <summary>Seguimiento por vínculo y período; solo se crea para períodos que requieren acción.</summary>
public sealed class VacationConsolidationTracking
{
    public long Id { get; set; }
    public int EmployeeId { get; set; }
    public string VinculoLaboralId { get; set; } = null!;
    public string EarningPeriodId { get; set; } = null!;
    public DateOnly AnniversaryDate { get; set; }
    public string Status { get; set; } = VacationConsolidationTrackingStatus.PendingEvidence;
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? NextCheckAt { get; set; }
    public int AttemptCount { get; set; }
    public int? ClosureId { get; set; }
    public DateOnly? ConsolidatedAt { get; set; }
    public DateOnly? ConvalidationDueDate { get; set; }
    public DateOnly? ValidatedAt { get; set; }
    public long? AcceptedEvidenceId { get; set; }
    public long? LastEvaluatedEvidenceId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public byte[]? RowVersion { get; set; }
}

public static class VacationConsolidationEvidenceResult
{
    public const string CompleteValid = "CompleteValid";
    public const string CompleteNotApplicable = "CompleteNotApplicable";
    public const string Empty = "Empty";
    public const string Incomplete = "Incomplete";
    public const string Ambiguous = "Ambiguous";
    public const string QueryError = "QueryError";

    public static readonly string[] All =
    [CompleteValid, CompleteNotApplicable, Empty, Incomplete, Ambiguous, QueryError];
}

public static class VacationConsolidationEvidenceEvaluation
{
    public const string Accepted = "Accepted";
    public const string NoEvidence = "NoEvidence";
    public const string Conflict = "Conflict";
    public const string Changed = "Changed";
    public const string Error = "Error";

    public static readonly string[] All = [Accepted, NoEvidence, Conflict, Changed, Error];
}

/// <summary>Historial mínimo e inmutable de las consultas que evaluaron un período.</summary>
public sealed class VacationConsolidationEvidence
{
    public long Id { get; set; }
    public int EmployeeId { get; set; }
    public string VinculoLaboralId { get; set; } = null!;
    public string EarningPeriodId { get; set; } = null!;
    public int? IntegrationRunId { get; set; }
    public DateTime QueriedAt { get; set; }
    public string QueryResult { get; set; } = null!;
    public bool IsComplete { get; set; }
    /// <summary>JSON normalizado de las filas Buk relevantes, sin datos personales ajenos al proceso.</summary>
    public string? NormalizedEvidenceJson { get; set; }
    public decimal? EffectiveDaysObserved { get; set; }
    public string? Fingerprint { get; set; }
    public string Evaluation { get; set; } = null!;
    public string? Detail { get; set; }
    public long? TrackingId { get; set; }
}
