namespace Ibr.Application.Vacations;

public interface IVacationC4RecoveryService
{
    Task<int> RunAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default);
}
