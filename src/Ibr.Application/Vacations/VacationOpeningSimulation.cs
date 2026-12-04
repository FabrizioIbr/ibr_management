namespace Ibr.Application.Vacations;

/// <summary>
/// Candidato de apertura histórica por empleado, vínculo, período y bolsa. Proviene de la
/// reconstrucción existente; no es una orden de contabilización automática.
/// </summary>
public sealed record VacationOpeningCandidate(
    int EmployeeId,
    string VinculoLaboralId,
    string Period,
    string Bag,
    decimal DerechosGenerados,
    decimal TruncasGeneradas,
    decimal GoceEfectivo,
    decimal Compensaciones,
    decimal ReservasAprobadas,
    string Confidence,
    string SourceRowKey,
    string? SourceFile = null,
    string? SourceHash = null,
    bool CompensationWithoutPeriod = false);

public static class VacationOpeningConfidence
{
    public const string Alta = "Alta";
    public const string Media = "Media";
    public const string Baja = "Baja";
}

public sealed record VacationOpeningSimulationRequest(
    int OpeningRunId,
    DateOnly CutoffDate,
    IReadOnlyList<VacationOpeningCandidate> Candidates,
    string? SourceRoot = null);

public sealed record VacationOpeningSimulationResult(
    bool Blocked,
    string? BlockReason,
    IReadOnlyList<string> MissingFiles,
    int TotalCandidates,
    int Accepted,
    int Review,
    int Suspense,
    int LowConfidence,
    IReadOnlyList<VacationOpeningCandidateResult> Items,
    IReadOnlyList<VacationOpeningTotal> Totals);

public sealed record VacationOpeningCandidateResult(
    int EmployeeId,
    string VinculoLaboralId,
    string Period,
    string Bag,
    string Confidence,
    string Status,
    string? Reason,
    decimal DerechosGenerados,
    decimal TruncasGeneradas,
    decimal GoceEfectivo,
    decimal Compensaciones,
    decimal ReservasAprobadas,
    decimal Neto,
    decimal Suspense,
    decimal? BukBalance,
    decimal? BukDifference,
    string PostingKey,
    string SourceHash,
    bool RequiresReview);

public sealed record VacationOpeningTotal(
    int EmployeeId,
    string VinculoLaboralId,
    string Period,
    string Bag,
    decimal DerechosGenerados,
    decimal TruncasGeneradas,
    decimal GoceEfectivo,
    decimal Compensaciones,
    decimal ReservasAprobadas,
    decimal Neto,
    decimal Suspense);

public interface IVacationOpeningSimulationService
{
    Task<VacationOpeningSimulationResult> SimulateAsync(
        VacationOpeningSimulationRequest request,
        CancellationToken cancellationToken = default);
}
