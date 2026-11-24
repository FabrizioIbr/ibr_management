namespace Ibr.Application.Vacations;

/// <summary>
/// Libro de movimientos de vacaciones. El saldo no se persiste: se calcula sumando
/// <c>Dias</c> de los movimientos vigentes por empleado, periodo y bolsa.
/// ConvenciÃ³n de signos en <c>docs/decisiones/006-signos-movimientos.md</c>.
/// </summary>
public interface IVacationMovementService
{
    /// <summary>Saldo calculado del empleado, desglosado por periodo y bolsa.</summary>
    Task<VacationMovementBalanceDto> GetBalanceAsync(int employeeId, CancellationToken cancellationToken = default);
}

/// <summary>Saldo total y su desglose. <c>Total</c> = suma de todas las lÃ­neas vigentes.</summary>
public sealed record VacationMovementBalanceDto(
    int EmployeeId,
    decimal Total,
    IReadOnlyList<VacationMovementBalanceLineDto> Lines);

/// <summary>Una bolsa dentro de un periodo. <c>Days</c> ya viene con signo aplicado.</summary>
public sealed record VacationMovementBalanceLineDto(
    string? Period,
    string? Bag,
    decimal Days);

