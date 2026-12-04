using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// La apertura se aprueba por lote, pero cada empleado conserva su certificación contable.
/// Una fila oficial con confianza Baja, o un asiento marcado para revisión, bloquea las
/// operaciones automáticas/FIFO de ese empleado sin bloquear la apertura de los demás.
/// </summary>
public static class VacationOpeningReviewPolicy
{
    public const string LowConfidence = "Baja";
    public const string ReviewState = "Revision";

    public static async Task<IReadOnlySet<int>> GetBlockedEmployeeIdsAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return new HashSet<int>();

        var byLedger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId)
                          && row.IsCurrent
                          && row.Confidence == LowConfidence)
            .Select(row => row.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var byMovement = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && movement.ReviewState == ReviewState)
            .Select(movement => movement.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return new HashSet<int>(byLedger.Concat(byMovement));
    }

    public static async Task<bool> IsBlockedAsync(
        IbrDbContext db,
        int employeeId,
        CancellationToken cancellationToken = default) =>
        (await GetBlockedEmployeeIdsAsync(db, [employeeId], cancellationToken)).Count > 0;
}
