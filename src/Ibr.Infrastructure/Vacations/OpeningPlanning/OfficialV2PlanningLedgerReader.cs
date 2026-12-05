using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Lector oficial V2. El libro de movimientos es la autoridad; las reservas se calculan con la
/// misma regla del motor y el Ledger Final solo aporta fechas/truncas de compatibilidad.
/// Reutiliza <see cref="VacationLedgerAccounts"/> y <see cref="VacationLedgerProjector"/>.
/// </summary>
public sealed class OfficialV2PlanningLedgerReader(TimeProvider clock) : IPlanningLedgerReader
{
    public async Task<PlanningLedgerSnapshot> LoadAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return PlanningLedgerSnapshot.Empty;

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);
        var movementIds = movements.Select(movement => movement.Id).ToArray();

        var assignments = movementIds.Length == 0
            ? []
            : await db.VacationRequestAssignments
                .AsNoTracking()
                .Where(assignment => movementIds.Contains(assignment.MovementId))
                .Select(assignment => new VacationMovementAllocation(
                    assignment.MovementId,
                    assignment.Bag,
                    assignment.Period,
                    assignment.Days))
                .ToListAsync(cancellationToken);

        // El Histórico completo es evidencia de apertura. Sus filas vigentes mandan en la
        // clasificación; las versiones anteriores solo se usan cuando un empleado todavía no
        // tiene movimientos V2 (compatibilidad de lectura sin inventar saldos Buk).
        var allLedger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);
        var ledger = allLedger.Where(row => row.IsCurrent).ToList();

        var enrichedEntries = VacationOpeningClassificationEvidence.EnrichEntries(movements, ledger, asOf);
        var enrichedAssignments = VacationOpeningClassificationEvidence.EnrichAllocations(
            assignments, movements, ledger, asOf);

        var reservations = await VacationReservationBuilder.BuildAsync(
            db, ids, asOf, cancellationToken: cancellationToken);
        var summary = VacationLedgerAccounts.Build(enrichedEntries, enrichedAssignments, reservations);
        var blockedEmployees = movements
            .Where(movement => movement.ReviewState == VacationOpeningReviewPolicy.ReviewState)
            .Select(movement => movement.EmployeeId)
            .Concat(ledger
                .Where(row => row.Confidence == VacationOpeningReviewPolicy.LowConfidence)
                .Select(row => row.EmployeeId))
            .ToHashSet();
        var ledgerByKey = ledger
            .GroupBy(row => (row.EmployeeId, row.Period, row.BagType))
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.CalculatedAt).First());
        var ledgerByPeriod = ledger
            .GroupBy(row => (row.EmployeeId, row.Period))
            .ToDictionary(group => group.Key, group => group.OrderByDescending(row => row.CalculatedAt).First());

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.HireDate })
            .ToDictionaryAsync(row => row.EmployeeId, row => row.HireDate, cancellationToken);

        var calculatedAt = clock.GetUtcNow().UtcDateTime;
        var rows = new List<VacationLedgerFinal>();
        var summaryLookup = summary.Rows
            .Where(row => !string.Equals(row.BagType, "Suspense", StringComparison.OrdinalIgnoreCase))
            .GroupBy(row => (row.EmployeeId, row.Period, row.BagType))
            .ToDictionary(group => group.Key, group => group.First());

        foreach (var employeeGroup in enrichedEntries.GroupBy(entry => entry.EmployeeId))
        {
            var projection = VacationLedgerProjector.Build(
                employeeGroup.Where(entry => !IsSuspenseCompensation(entry)), enrichedAssignments);
            foreach (var row in projection)
            {
                summaryLookup.TryGetValue((employeeGroup.Key, row.Period, row.BagType), out var summaryRow);
                if (!ledgerByKey.TryGetValue((employeeGroup.Key, row.Period, row.BagType), out var ledgerRow))
                    ledgerByPeriod.TryGetValue((employeeGroup.Key, row.Period), out ledgerRow);
                var laborPeriod = ResolvePeriod(employees.GetValueOrDefault(employeeGroup.Key), row.Period, asOf);
                var truncas = row.Truncas != 0m ? row.Truncas : ledgerRow?.TruncatedDays ?? 0m;
                var reservas = summaryRow?.ReservasAprobadas ?? 0m;
                var neto = summaryRow?.SaldoPendiente ?? row.Saldo;

                rows.Add(new VacationLedgerFinal
                {
                    Id = ledgerRow?.Id ?? 0,
                    EmployeeId = employeeGroup.Key,
                    Period = row.Period,
                    PeriodStartDate = ledgerRow?.PeriodStartDate ?? laborPeriod?.Start,
                    PeriodEndDate = ledgerRow?.PeriodEndDate ?? laborPeriod?.End,
                    MaxUseDate = ledgerRow?.MaxUseDate ?? laborPeriod?.End.AddYears(1),
                    BagType = row.BagType,
                    EarnedDays = row.Ganadas,
                    TakenDays = row.Tomadas,
                    CompensatedDays = row.Compensadas,
                    AdvancedDays = row.Adelantadas,
                    ExpiredDays = row.Vencidas,
                    TruncatedDays = truncas,
                    AccumulatedDays = row.Acumuladas,
                    PendingBalance = neto,
                    IsCurrent = true,
                    VinculoLaboralId = ledgerRow?.VinculoLaboralId,
                    EarningPeriodId = ledgerRow?.EarningPeriodId ?? row.Period,
                    ReservasAprobadas = reservas,
                    SuspenseDays = 0m,
                    Confidence = ledgerRow?.Confidence,
                    CalculatedAt = calculatedAt,
                });
            }
        }

        var suspenseByEmployee = new Dictionary<int, decimal>();
        foreach (var hold in summary.Holds.Where(hold => hold.Suspense > 0m))
        {
            suspenseByEmployee[hold.EmployeeId] = suspenseByEmployee.GetValueOrDefault(hold.EmployeeId) + hold.Suspense;
            rows.Add(new VacationLedgerFinal
            {
                Id = -hold.EmployeeId,
                EmployeeId = hold.EmployeeId,
                Period = string.Empty,
                BagType = VacationLedgerCategory.Legales,
                PendingBalance = -hold.Suspense,
                SuspenseDays = hold.Suspense,
                VinculoLaboralId = hold.VinculoLaboralId,
                IsCurrent = true,
                CalculatedAt = calculatedAt,
            });
        }
        // C4 sigue siendo evidencia oficial de la apertura. Un empleado sin movimientos V2 conserva
        // sus filas históricas (clasificación, fechas, acumuladas, truncas y confianza) en lugar de
        // convertirlas en saldo Buk. Solo se bloquea cuando no existe ninguna evidencia oficial V2 ni C4.
        var employeesWithMovements = enrichedEntries.Select(entry => entry.EmployeeId).ToHashSet();
        foreach (var employeeId in ids.Where(id => !employeesWithMovements.Contains(id)))
        {
            var evidence = allLedger
                .Where(row => row.EmployeeId == employeeId)
                .GroupBy(row => (row.Period, row.BagType))
                .Select(group => group
                    .OrderByDescending(row => row.IsCurrent)
                    .ThenByDescending(row => row.CalculatedAt)
                    .First())
                .ToList();

            if (evidence.Count == 0)
            {
                blockedEmployees.Add(employeeId);
                continue;
            }

            if (evidence.Any(row =>
                    string.Equals(row.Confidence, VacationOpeningReviewPolicy.LowConfidence, StringComparison.OrdinalIgnoreCase)))
            {
                blockedEmployees.Add(employeeId);
            }

            foreach (var row in evidence)
            {
                row.IsCurrent = true;
                rows.Add(row);
            }
        }

        return new PlanningLedgerSnapshot(rows, suspenseByEmployee)
        {
            BlockedEmployees = blockedEmployees,
        };
    }

    private static bool IsSuspenseCompensation(VacationLedgerEntry entry) =>
        (entry.Type == VacationMovementType.Compensacion || entry.Type == VacationMovementType.Compensadas)
        && string.IsNullOrWhiteSpace(entry.Period);

    private static VacationLaborPeriod? ResolvePeriod(DateOnly? hireDate, string period, DateOnly asOf)
    {
        if (hireDate is not { } hire || string.IsNullOrWhiteSpace(period)) return null;
        return VacationPeriodResolver
            .Generate(hire, asOf, extraFuture: 2)
            .FirstOrDefault(candidate => string.Equals(candidate.Label, period, StringComparison.OrdinalIgnoreCase));
    }
}
