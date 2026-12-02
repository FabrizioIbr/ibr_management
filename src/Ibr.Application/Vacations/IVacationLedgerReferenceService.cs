namespace Ibr.Application.Vacations;

/// <summary>
/// Lectura de referencia del <c>Vacaciones_LedgerFinal</c> para comparar la situación actual
/// (legado/Excel) contra los cambios propuestos. Solo lectura.
/// </summary>
public interface IVacationLedgerReferenceService
{
    Task<VacationLedgerReferenceDto> GetAsync(int employeeId, CancellationToken cancellationToken = default);
}

public sealed record VacationLedgerReferenceDto(
    int EmployeeId,
    string FullName,
    IReadOnlyList<VacationLedgerReferenceRowDto> Rows);

public sealed record VacationLedgerReferenceRowDto(
    string Period,
    string Bag,
    decimal Ganadas,
    decimal Tomadas,
    decimal Compensadas,
    decimal Adelantadas,
    decimal Vencidas,
    decimal Truncas,
    decimal Acumuladas,
    decimal SaldoPendiente);
