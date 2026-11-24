namespace Ibr.Application.Vacations;

/// <summary>
/// Cola de conciliación por empleado: solicitudes aprobadas pendientes, sugerencia FIFO, saldo
/// calculado y comparación con el LedgerFinal solo como referencia.
/// </summary>
public interface IVacationQueueService
{
    Task<VacationQueueDto> GetQueueAsync(string? search, CancellationToken cancellationToken = default);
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
    public const string Cuadra = "Cuadra automáticamente";
    public const string Revision = "Requiere revisión";
    public const string SinSolicitudes = "Sin solicitudes";
}
