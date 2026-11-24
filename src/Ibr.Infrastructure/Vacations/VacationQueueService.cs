using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Cola de conciliación enfocada en el histórico: solo empleados con al menos una solicitud.
/// Las sugerencias FIFO se cargan al expandir un empleado; el LedgerFinal solo se compara.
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
            .Where(employee => candidateIds.Contains(employee.EmployeeId));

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
                request.RequiereAuditoria,
                request.Tipo,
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

        var adelantadaEmployees = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente
                               && movement.Bag == VacationMovementBag.Adelantada)
            .Select(movement => movement.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var adelantadaSet = adelantadaEmployees.ToHashSet();

        var movementTotals = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .GroupBy(movement => movement.EmployeeId)
            .Select(group => new
            {
                EmployeeId = group.Key,
                Total = group.Sum(movement => movement.Days),
            })
            .ToDictionaryAsync(item => item.EmployeeId, item => item.Total, cancellationToken);

        var ledger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.IsCurrent && ids.Contains(row.EmployeeId))
            .GroupBy(row => row.EmployeeId)
            .Select(group => new { EmployeeId = group.Key, Balance = group.Sum(row => row.PendingBalance) })
            .ToDictionaryAsync(item => item.EmployeeId, item => item.Balance, cancellationToken);

        var employeePeriods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);

        var asOf = clock.PeruToday();
        var items = new List<VacationQueueItemDto>(employees.Count);

        foreach (var employee in employees)
        {
            var ownRequests = requests.Where(request => request.EmployeeId == employee.EmployeeId).ToList();
            var pending = ownRequests.Count(request =>
                request.Status == "approved"
                && request.RequiereAuditoria != true
                && !goceSet.Contains(request.VacationId));

            var hasAdelantadas = adelantadaSet.Contains(employee.EmployeeId)
                || ownRequests.Any(request => SuggestsAdelanto(request.Tipo));

            var periods = employeePeriods.Where(period => period.EmployeeId == employee.EmployeeId).ToList();
            var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, periods);
            var currentPeriod = anchor is { } start
                ? VacationPeriodResolver.Resolve(asOf, start)?.Label
                : null;

            var state = pending > 0
                ? VacationQueueState.PendienteMapeo
                : hasAdelantadas
                    ? VacationQueueState.ConAdelantadas
                    : VacationQueueState.Mapeado;

            var calculated = movementTotals.GetValueOrDefault(employee.EmployeeId);
            var ledgerBalance = ledger.GetValueOrDefault(employee.EmployeeId);

            items.Add(new VacationQueueItemDto(
                employee.EmployeeId,
                employee.FullName,
                employee.DocumentNumber,
                employee.HireDate,
                currentPeriod,
                pending,
                calculated,
                ledgerBalance,
                calculated - ledgerBalance,
                state,
                hasAdelantadas,
                []));
        }

        return new VacationQueueDto(items);
    }

    public async Task<IReadOnlyList<VacationQueueRequestDto>> GetRequestsAsync(
        int employeeId,
        CancellationToken cancellationToken = default)
    {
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

    private static bool SuggestsAdelanto(string? tipo)
    {
        var text = tipo?.ToUpperInvariant() ?? string.Empty;
        return text.Contains("ADELANT", StringComparison.Ordinal)
               || text.Contains("TRUNCA", StringComparison.Ordinal)
               || text.Contains("PROPORCIONAL", StringComparison.Ordinal);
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
