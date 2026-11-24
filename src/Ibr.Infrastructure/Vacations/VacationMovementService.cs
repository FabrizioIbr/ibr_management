using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Calcula el saldo de vacaciones desde <c>Vacaciones_Movimientos</c>. No lee
/// <c>Vacaciones_LedgerFinal</c> ni <c>Vacaciones_ApiBuk</c>: el libro de movimientos es la
/// Ãºnica fuente de dÃ­as.
/// </summary>
public sealed class VacationMovementService(
    IDbContextFactory<IbrDbContext> dbContextFactory) : IVacationMovementService
{
    public async Task<VacationMovementBalanceDto> GetBalanceAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Period, movement.Bag, movement.Days })
            .ToListAsync(cancellationToken);

        var lines = rows
            .GroupBy(row => new { row.Period, row.Bag })
            .Select(group => new VacationMovementBalanceLineDto(
                group.Key.Period,
                group.Key.Bag,
                group.Sum(row => row.Days)))
            .OrderBy(line => line.Period)
            .ThenBy(line => line.Bag)
            .ToList();

        return new VacationMovementBalanceDto(employeeId, lines.Sum(line => line.Days), lines);
    }
}

