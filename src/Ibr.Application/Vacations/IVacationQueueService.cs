namespace Ibr.Application.Vacations;

/// <summary>
/// Cola de conciliación por empleado: solo quienes tienen solicitudes. Las sugerencias FIFO se
/// cargan al expandir y el LedgerFinal se compara solo como referencia.
/// </summary>
public interface IVacationQueueService
{
    Task<VacationQueueDto> GetQueueAsync(string? search, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VacationQueueRequestDto>> GetRequestsAsync(
        int employeeId,
        CancellationToken cancellationToken = default);
}

public sealed record VacationQueueDto(IReadOnlyList<VacationQueueItemDto> Items);

public sealed record VacationQueueItemDto(
    int EmployeeId,
    string FullName,
    string? DocumentNumber,
    DateOnly? HireDate,
    string? CurrentPeriod,
    int PendingRequests,
    decimal CalculatedBalance,
    decimal LedgerBalance,
    decimal Difference,
    string State,
    bool HasAdelantadas,
    IReadOnlyList<VacationQueueRequestDto> Requests);

public sealed record VacationQueueRequestDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Suggestion,
    IReadOnlyList<VacationDraftSuggestionDto> Allocations,
    bool RequiresReview);

public static class VacationQueueState
{
    public const string PendienteMapeo = "Pendiente de mapeo";
    public const string ConAdelantadas = "Con adelantadas";
    public const string Mapeado = "Mapeado";
}
