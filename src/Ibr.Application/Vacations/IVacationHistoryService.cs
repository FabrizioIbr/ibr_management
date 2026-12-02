namespace Ibr.Application.Vacations;

/// <summary>
/// Superpone la realidad de <c>Vacaciones_Movimientos</c> sobre el Histórico
/// (<c>Vacaciones_LedgerFinal</c>). El Histórico solo se corrige por esta vía; no se edita a mano.
/// </summary>
public interface IVacationHistoryService
{
    Task<VacationHistorySuperpositionDto> SuperponerAsync(
        int employeeId,
        string actor,
        CancellationToken cancellationToken = default);
}

public sealed record VacationHistorySuperpositionDto(
    int EmployeeId,
    int RowsCreated,
    int RowsUpdated,
    int RowsRetired,
    decimal Saldo,
    string Message);
