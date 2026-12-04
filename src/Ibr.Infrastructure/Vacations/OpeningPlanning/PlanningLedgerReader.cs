using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

public sealed record PlanningLedgerSnapshot(
    IReadOnlyList<VacationLedgerFinal> Rows,
    IReadOnlyDictionary<int, decimal> SuspenseByEmployee)
{
    /// <summary>Empleados con apertura pendiente de revisión: no son operables por FIFO/planificación.</summary>
    public IReadOnlySet<int> BlockedEmployees { get; init; } = new HashSet<int>();

    public static PlanningLedgerSnapshot Empty { get; } =
        new([], new Dictionary<int, decimal>());
}

/// <summary>
/// Fuente de Ledger que consume el planificador. En producción devuelve C4; en Fase 7 puede
/// devolver la proyección de solo lectura de las tablas Temp del OpeningRun cargado.
/// </summary>
public interface IPlanningLedgerReader
{
    Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default);
}

/// <summary>Fuente oficial C4. No modifica ninguna regla del planificador.</summary>
public sealed class OfficialPlanningLedgerReader : IPlanningLedgerReader
{
    public async Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return PlanningLedgerSnapshot.Empty;

        var rows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => employeeIds.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);
        var blocked = await VacationOpeningReviewPolicy.GetBlockedEmployeeIdsAsync(
            db, employeeIds, cancellationToken);

        return new PlanningLedgerSnapshot(rows, new Dictionary<int, decimal>())
        {
            BlockedEmployees = blocked,
        };
    }
}
