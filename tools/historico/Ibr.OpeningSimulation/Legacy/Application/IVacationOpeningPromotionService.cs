namespace Ibr.Application.Vacations;

public sealed record VacationOpeningPromotionResult(
    bool Succeeded,
    string? Error,
    int Employees,
    int MovementsInserted,
    int LedgerInserted,
    int AssignmentsInserted,
    int LegacyMovementsAnnulled,
    int LegacyLedgerClosed);

public interface IVacationOpeningPromotionService
{
    Task<VacationOpeningPromotionResult> PromoteAsync(
        int openingRunId,
        DateOnly cutoffDate,
        string actor,
        CancellationToken cancellationToken = default);

    Task<VacationOpeningPromotionResult> RollbackAsync(
        int openingRunId,
        string actor,
        CancellationToken cancellationToken = default);
}
