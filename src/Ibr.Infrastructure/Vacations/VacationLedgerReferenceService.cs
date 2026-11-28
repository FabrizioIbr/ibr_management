using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lee <c>Vacaciones_LedgerFinal</c> vigente para la pestaña “Situación Actual (Ledger)”.
/// No escribe ni alimenta el cálculo FIFO.
/// </summary>
public sealed class VacationLedgerReferenceService(
    IDbContextFactory<IbrDbContext> dbContextFactory) : IVacationLedgerReferenceService
{
    public async Task<VacationLedgerReferenceDto> GetAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var employee = await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId
                                         && item.CompanyId == 2
                                         && item.Status == "activo", cancellationToken)
            ?? throw new InvalidOperationException($"El empleado {employeeId} no existe o no está activo.");

        var rows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.IsCurrent)
            .OrderByDescending(row => row.Period)
            .ThenBy(row => row.BagType)
            .Select(row => new VacationLedgerReferenceRowDto(
                row.Period,
                row.BagType,
                row.EarnedDays,
                row.TakenDays,
                row.CompensatedDays,
                row.AdvancedDays,
                row.ExpiredDays,
                row.TruncatedDays,
                row.AccumulatedDays,
                row.PendingBalance))
            .ToListAsync(cancellationToken);

        return new VacationLedgerReferenceDto(employeeId, employee.FullName, rows);
    }
}
