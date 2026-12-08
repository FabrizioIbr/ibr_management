using Ibr.Application.Vacations;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>Lee el snapshot y las asignaciones efectivas y delega la propuesta al simulador puro.</summary>
public sealed class VacationLedgerRegularizationSimulationService(
    IDbContextFactory<IbrDbContext> dbContextFactory)
{
    public async Task<VacationLedgerRegularizationSimulationResult> SimulateAsync(
        int employeeId,
        IReadOnlyList<VacationRegularizationRightTarget> rightTargets,
        IReadOnlyList<VacationRegularizationRequestTarget> requestTargets,
        IReadOnlyList<VacationRegularizationAggregateConsumptionTarget>? aggregateTargets = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await SimulateAsync(db, employeeId, rightTargets, requestTargets, aggregateTargets, cancellationToken);
    }

    internal async Task<VacationLedgerRegularizationSimulationResult> SimulateAsync(
        IbrDbContext db,
        int employeeId,
        IReadOnlyList<VacationRegularizationRightTarget> rightTargets,
        IReadOnlyList<VacationRegularizationRequestTarget> requestTargets,
        IReadOnlyList<VacationRegularizationAggregateConsumptionTarget>? aggregateTargets,
        CancellationToken cancellationToken = default)
    {
        var movementRows = await db.VacationMovements.AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId)
            .OrderBy(movement => movement.Id)
            .ToListAsync(cancellationToken);
        var movements = movementRows.Select(movement => VacationLedgerEntry.FromMovement(
            movement,
            movement.VinculoLaboralId,
            movement.EarningPeriodId,
            movement.ReversalOfMovementId,
            movement.PostingKey)).ToList();

        var effectiveRows = await VacationEffectiveAssignments.LoadAsync(
            db, [employeeId], cancellationToken);
        var byMovement = effectiveRows.GroupBy(row => row.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var vacationIds = requestTargets.Select(target => target.VacationId).Distinct().ToArray();
        var requests = await db.VacationRequests.AsNoTracking()
            .Where(request => request.EmployeeId == employeeId && vacationIds.Contains(request.VacationId))
            .ToDictionaryAsync(request => request.VacationId, cancellationToken);
        var verifiedRequests = requestTargets.Select(target =>
        {
            var rows = byMovement.GetValueOrDefault(target.MovementId, []);
            var requestMatches = requests.TryGetValue(target.VacationId, out var request)
                                 && Math.Abs(request.CalendarDays - target.CalendarDays) <= 0.00005m;
            var identityIsComplete = rows.Count > 0
                                     && rows.All(row => row.IdentidadCompleta
                                                        && string.Equals(row.VinculoLaboralId?.Trim(),
                                                            target.VinculoLaboralId.Trim(),
                                                            StringComparison.OrdinalIgnoreCase));
            return target with
            {
                HasDefinitiveEvidence = target.HasDefinitiveEvidence && requestMatches,
                IdentityUnambiguous = target.IdentityUnambiguous && identityIsComplete,
            };
        }).ToList();

        return VacationLedgerRegularizationSimulation.Simulate(
            employeeId,
            movements,
            effectiveRows.ToAllocations(),
            rightTargets,
            verifiedRequests,
            aggregateTargets);
    }
}
