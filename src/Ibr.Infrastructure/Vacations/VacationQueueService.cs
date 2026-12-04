using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Cola de conciliación enfocada en el histórico: solo empleados con al menos una solicitud.
/// Un colaborador queda pendiente mientras su Histórico vigente no coincida con la proyección de
/// movimientos; cuando coinciden (y no quedan solicitudes sin Goce) pasa a Mapeado.
/// </summary>
public sealed class VacationQueueService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationFifoProposalService proposalService,
    TimeProvider clock) : IVacationQueueService
{
    public async Task<VacationQueueDto> GetQueueAsync(
        string? search,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var candidateIds = await db.VacationRequests
            .AsNoTracking()
            .Select(request => request.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (candidateIds.Count == 0) return new VacationQueueDto([]);

        var employeesQuery = db.Employees
            .AsNoTracking()
            .Where(employee => candidateIds.Contains(employee.EmployeeId)
                               && employee.CompanyId == 2
                               && employee.Status == "activo");

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            employeesQuery = employeesQuery.Where(employee =>
                employee.FullName.Contains(term)
                || (employee.DocumentNumber != null && employee.DocumentNumber.Contains(term)));
        }

        var employees = await employeesQuery
            .OrderBy(employee => employee.FullName)
            .Take(500)
            .Select(employee => new
            {
                employee.EmployeeId,
                employee.FullName,
                employee.DocumentNumber,
                employee.HireDate,
            })
            .ToListAsync(cancellationToken);

        if (employees.Count == 0) return new VacationQueueDto([]);

        var ids = employees.Select(employee => employee.EmployeeId).ToList();

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.EmployeeId))
            .Select(request => new
            {
                request.EmployeeId,
                request.VacationId,
                request.Status,
                request.EstadoMapeo,
                request.RequiereAuditoria,
            })
            .ToListAsync(cancellationToken);

        var goceRequests = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null)
            .Select(movement => movement.ReferenceId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);
        var goceSet = goceRequests.ToHashSet();

        var movements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .ToListAsync(cancellationToken);

        var allocations = await db.VacationRequestAssignments
            .AsNoTracking()
            .Where(assignment => ids.Contains(assignment.Movement.EmployeeId)
                                 && assignment.Movement.State == VacationMovementState.Vigente)
            .Select(assignment => new
            {
                assignment.Movement.EmployeeId,
                assignment.MovementId,
                assignment.Bag,
                assignment.Period,
                assignment.Days,
            })
            .ToListAsync(cancellationToken);

        var ledgerRows = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.IsCurrent && ids.Contains(row.EmployeeId))
            .ToListAsync(cancellationToken);

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);

        var movementsByEmployee = movements
            .GroupBy(movement => movement.EmployeeId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var allocationsByEmployee = allocations
            .GroupBy(allocation => allocation.EmployeeId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<VacationMovementAllocation>)group
                    .Select(allocation => new VacationMovementAllocation(
                        allocation.MovementId,
                        allocation.Bag,
                        allocation.Period,
                        allocation.Days))
                    .ToList());
        var ledgerByEmployee = ledgerRows
            .GroupBy(row => row.EmployeeId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var asOf = clock.PeruToday();
        var items = new List<VacationQueueItemDto>(employees.Count);

        foreach (var employee in employees)
        {
            var ownRequests = requests.Where(request => request.EmployeeId == employee.EmployeeId).ToList();
            var pending = ownRequests.Count(request =>
                request.Status == "approved"
                && request.EstadoMapeo != VacationRequestMapeoEstado.Corte
                && request.EstadoMapeo != VacationRequestMapeoEstado.MapeadaTemp
                && request.RequiereAuditoria != true
                && !goceSet.Contains(request.VacationId));

            var ownMovements = movementsByEmployee.GetValueOrDefault(employee.EmployeeId, []);
            var ownAllocations = allocationsByEmployee.GetValueOrDefault(employee.EmployeeId, []);
            var ownLedger = ledgerByEmployee.GetValueOrDefault(employee.EmployeeId, []);

            var enrichedEntries = VacationOpeningClassificationEvidence.EnrichEntries(ownMovements, ownLedger, asOf);
            var enrichedAllocations = VacationOpeningClassificationEvidence.EnrichAllocations(
                ownAllocations, ownMovements, ownLedger, asOf);
            var projection = VacationLedgerProjector.Build(enrichedEntries, enrichedAllocations);
            var calculated = VacationLedgerProjector.SumSaldo(projection)
                             + ownLedger.Where(row => row.BagType == VacationLedgerCategory.Legales).Sum(row => row.TruncatedDays);
            var history = ownLedger.Sum(row => row.PendingBalance);
            var isMapped = projection.Count > 0
                           && pending == 0
                           && VacationLedgerProjector.Matches(projection, ownLedger);

            var periods = employeePeriods.Where(period => period.EmployeeId == employee.EmployeeId).ToList();
            var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, periods);
            var currentPeriod = anchor is { } start
                ? VacationPeriodResolver.Resolve(asOf, start)?.Label
                : null;

            items.Add(new VacationQueueItemDto(
                employee.EmployeeId,
                employee.FullName,
                employee.DocumentNumber,
                employee.HireDate,
                currentPeriod,
                pending,
                calculated,
                history,
                calculated - history,
                isMapped ? VacationQueueState.Mapeado : VacationQueueState.PendienteMapeo,
                []));
        }

        return new VacationQueueDto(items);
    }

    public async Task<IReadOnlyList<VacationQueueRequestDto>> GetRequestsAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var active = await db.Employees
            .AsNoTracking()
            .AnyAsync(employee => employee.EmployeeId == employeeId
                                  && employee.CompanyId == 2
                                  && employee.Status == "activo",
                cancellationToken);

        if (!active) return [];

        var proposal = await proposalService.ProposeAsync(employeeId, cancellationToken);

        return proposal.Solicitudes
            .Select(request =>
            {
                var requiresReview = request.Status != VacationProposalStatus.Completa
                                     || proposal.Casos.Any(item => item.VacationId == request.VacationId);

                return new VacationQueueRequestDto(
                    request.VacationId,
                    request.StartDate,
                    request.EndDate,
                    request.Days,
                    BuildSuggestion(request),
                    request.Assignments
                        .Select(allocation => new VacationDraftSuggestionDto(
                            allocation.Bag,
                            allocation.Period,
                            allocation.Days,
                            allocation.EsAdelantada))
                        .ToList(),
                    requiresReview);
            })
            .ToList();
    }

    private static string BuildSuggestion(VacationProposalRequestDto request)
    {
        if (request.Assignments.Count == 0) return "Sin sugerencia";

        var parts = request.Assignments
            .Select(allocation =>
                $"{allocation.Days:0.##} días en {allocation.Period ?? "s/periodo"} ({allocation.Bag})");

        return "Sugerencia: " + string.Join(" + ", parts);
    }
}


