using Ibr.Application.Vacations;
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

    /// <summary>Ingresos activos evaluados con respuesta Buk completa y vacía en el corte actual.</summary>
    public IReadOnlySet<int> NoCurrentNeedEmployees { get; init; } = new HashSet<int>();

    /// <summary>Reservas/suspense que no pudieron imputarse a una fila C4 y restringen al vínculo.</summary>
    public IReadOnlyList<VacationVinculoHold> Holds { get; init; } = [];

    /// <summary>Resultado por período y bolsa de VacationLedgerAccounts, incluido para lecturas funcionales.</summary>
    public IReadOnlyList<VacationLedgerAccountRow> Accounts { get; init; } = [];

    /// <summary>Reservas efectivas por solicitud construidas por VacationReservationBuilder.</summary>
    public IReadOnlyList<VacationReservationDay> Reservations { get; init; } = [];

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

    Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        IReadOnlyList<VacationRequest> preloadedRequests,
        CancellationToken cancellationToken = default) =>
        LoadAsync(db, employeeIds, asOf, cancellationToken);
}
