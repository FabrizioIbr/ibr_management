using Ibr.Domain.Entities;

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
    bool CompensationWithoutPeriod = false,
    decimal GoceMacro = 0m,
    decimal GoceSolicitudes = 0m);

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
    string? SourceRoot = null,
    bool SourceIntegrityOk = true);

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
    IReadOnlyList<VacationOpeningTotal> Totals,
    IReadOnlyList<VacationOpeningBukComparison> BukComparisons,
    bool PromotionAllowed);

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
    bool RequiresReview,
    bool IsSuspense = false,
    decimal GoceMacro = 0m,
    decimal GoceSolicitudes = 0m,
    decimal Acumuladas = 0m,
    string LedgerType = VacationLedgerCategory.Legales);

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

public sealed record VacationOpeningBukComparison(
    int EmployeeId,
    int Candidates,
    decimal SaldoCandidato,
    decimal? SaldoBuk,
    decimal? Diferencia);

public interface IVacationOpeningSimulationService
{
    Task<VacationOpeningSimulationResult> SimulateAsync(
        VacationOpeningSimulationRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record VacationOpeningEmployeeSource(
    int EmployeeId,
    DateOnly HireDate,
    decimal? BukBalance,
    string Confidence);

public sealed record VacationOpeningRequestEvidence(
    int EmployeeId,
    int VacationId,
    DateOnly Start,
    DateOnly End,
    decimal DaysSource,
    decimal DaysGoce,
    decimal DaysMacroOverlap,
    string Source);

public sealed record VacationOpeningScenarioBData(
    string SourceRoot,
    IReadOnlyList<VacationOpeningCandidate> Candidates,
    IReadOnlyList<VacationOpeningEmployeeSource> Employees,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<string> MissingFiles,
    IReadOnlyList<string> HashMismatches,
    IReadOnlyList<string> AssignmentMismatches,
    IReadOnlySet<(int EmployeeId, string Period)> AcVnProtectedPeriods,
    IReadOnlyList<VacationOpeningRequestEvidence> Requests,
    IReadOnlyList<VacationOpeningStageAssignment> Assignments,
    int ReservationRequests,
    decimal ReservationDays);

public interface IVacationOpeningScenarioBImporter
{
    Task<VacationOpeningScenarioBData> LoadAsync(
        string sourceRoot,
        CancellationToken cancellationToken = default);
}

public sealed record VacationOpeningStageAssignment(
    int EmployeeId,
    int VacationId,
    string VinculoLaboralId,
    string Period,
    string Bag,
    decimal Days);

public sealed record VacationOpeningStageConvention(
    int EmployeeId,
    string VinculoLaboralId,
    string Period,
    decimal Days,
    string? DocumentNumber,
    DateOnly DocumentDate);

public sealed record VacationOpeningStagingRequest(
    int OpeningRunId,
    DateOnly CutoffDate,
    IReadOnlyList<VacationOpeningCandidateResult> Items,
    IReadOnlyList<VacationOpeningStageAssignment>? Assignments = null,
    IReadOnlyList<VacationOpeningStageConvention>? Conventions = null,
    string Actor = "OpeningStaging",
    bool SourceIntegrityOk = true,
    int? SupersedeOpeningRunId = null);

public sealed record VacationOpeningStagingResult(
    int Lotes,
    int Movimientos,
    int LedgerRows,
    int Assignments,
    int Conventions,
    bool Committed);

public interface IVacationOpeningStagingWriter
{
    Task<VacationOpeningStagingResult> StageAsync(
        VacationOpeningStagingRequest request,
        CancellationToken cancellationToken = default);
}
