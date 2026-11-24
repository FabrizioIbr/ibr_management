using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Construye la cola de conciliación con las solicitudes aprobadas sin Goce. El LedgerFinal se lee
/// solo para comparar; no alimenta el FIFO ni el saldo calculado.
/// </summary>
public sealed class VacationQueueService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationFifoProposalService proposalService,
    IVacationMatrixService matrixService) : IVacationQueueService
{
    public async Task<VacationQueueDto> GetQueueAsync(
        string? search,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var pendingEmployeeIds = await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.Status == "approved" && request.RequiereAuditoria != true)
            .Where(request => !db.VacationMovements.Any(movement =>
                movement.Type == VacationMovementType.Goce
                && movement.ReferenceType == VacationMovementReference.Solicitud
                && movement.ReferenceId == request.VacationId
                && movement.State == VacationMovementState.Vigente))
            .Select(request => request.EmployeeId)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (pendingEmployeeIds.Count == 0) return new VacationQueueDto([]);

        var employeesQuery = db.Employees
            .AsNoTracking()
            .Where(employee => pendingEmployeeIds.Contains(employee.EmployeeId));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            employeesQuery = employeesQuery.Where(employee =>
                employee.FullName.Contains(term)
                || (employee.DocumentNumber != null && employee.DocumentNumber.Contains(term)));
        }

        var employees = await employeesQuery
            .OrderBy(employee => employee.FullName)
            .Take(150)
            .Select(employee => new
            {
                employee.EmployeeId,
                employee.FullName,
                employee.DocumentNumber,
                employee.HireDate,
            })
            .ToListAsync(cancellationToken);

        var ledger = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => row.IsCurrent && employees.Select(employee => employee.EmployeeId).Contains(row.EmployeeId))
            .GroupBy(row => row.EmployeeId)
            .Select(group => new { EmployeeId = group.Key, Balance = group.Sum(row => row.PendingBalance) })
            .ToDictionaryAsync(item => item.EmployeeId, item => item.Balance, cancellationToken);

        var items = new List<VacationQueueItemDto>(employees.Count);

        foreach (var employee in employees)
        {
            var proposal = await proposalService.ProposeAsync(employee.EmployeeId, cancellationToken);
            var matrix = await matrixService.GetMatrixAsync(employee.EmployeeId, cancellationToken);

            var requests = proposal.Solicitudes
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

            var state = requests.Count == 0
                ? VacationQueueState.SinSolicitudes
                : requests.Any(request => request.RequiresReview)
                    ? VacationQueueState.Revision
                    : VacationQueueState.Cuadra;

            var ledgerBalance = ledger.GetValueOrDefault(employee.EmployeeId);
            var currentPeriod = matrix.Periods.Count >= 2
                ? matrix.Periods[^2]
                : matrix.Periods.LastOrDefault();

            items.Add(new VacationQueueItemDto(
                employee.EmployeeId,
                employee.FullName,
                employee.DocumentNumber,
                employee.HireDate,
                currentPeriod,
                requests.Count,
                matrix.TotalSaldo,
                ledgerBalance,
                matrix.TotalSaldo - ledgerBalance,
                state,
                requests));
        }

        return new VacationQueueDto(items);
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
