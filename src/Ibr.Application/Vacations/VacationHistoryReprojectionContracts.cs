namespace Ibr.Application.Vacations;

public sealed record VacationHistoryReprojectionRequest(IReadOnlyList<int> EmployeeIds);

public sealed record VacationHistoryReprojectionEmployeeResult(
    int EmployeeId,
    bool Succeeded,
    VacationHistorySuperpositionDto? Projection,
    string? Error);

public sealed record VacationHistoryReprojectionResult(
    string Actor,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset FinishedAtUtc,
    IReadOnlyList<VacationHistoryReprojectionEmployeeResult> Employees);

public interface IVacationHistoryReprojectionService
{
    Task<VacationHistoryReprojectionResult> ReprojectAsync(
        IReadOnlyList<int> employeeIds,
        string actor,
        CancellationToken cancellationToken = default);
}
