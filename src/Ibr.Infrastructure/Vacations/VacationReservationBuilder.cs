using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Fuente única de reservas aprobadas para el motor V2. Reutiliza las mismas reglas que
/// <c>VacationMovementService</c>: solicitud aprobada, sin auditoría, vínculo resuelto y
/// días pendientes después del goce ya contabilizado. La reserva no crea asientos.
/// </summary>
public static class VacationReservationBuilder
{
    public static async Task<IReadOnlyList<VacationReservationDay>> BuildAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        string? vinculoLaboralId = null,
        int? excludeVacationId = null,
        CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return [];

        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .ToListAsync(cancellationToken);
        var periods = await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => ids.Contains(period.EmployeeId))
            .ToListAsync(cancellationToken);

        var linksByEmployee = new Dictionary<int, IReadOnlyList<VacationLaborLink>>();
        foreach (var employee in employees)
        {
            try
            {
                linksByEmployee[employee.EmployeeId] = VacationLaborLinkResolver.Resolve(
                    employee,
                    periods.Where(period => period.EmployeeId == employee.EmployeeId));
            }
            catch
            {
                linksByEmployee[employee.EmployeeId] = [];
            }
        }

        var goceRows = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null
                               && movement.State == VacationMovementState.Vigente)
            .Select(movement => new { movement.Id, movement.ReferenceId, movement.Days, movement.ReversalOfMovementId })
            .ToListAsync(cancellationToken);

        var reversedIds = goceRows
            .Where(row => row.ReversalOfMovementId is not null)
            .Select(row => row.ReversalOfMovementId!.Value)
            .ToHashSet();
        var goceDaysByRequest = goceRows
            .Where(row => row.ReversalOfMovementId is null && !reversedIds.Contains(row.Id) && row.Days < 0m)
            .GroupBy(row => row.ReferenceId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(row => -row.Days));

        var requests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.EmployeeId)
                              && request.Status == "approved"
                              && request.RequiereAuditoria != true
                              && request.EndDate >= asOf
                              && (excludeVacationId == null || request.VacationId != excludeVacationId))
            .ToListAsync(cancellationToken);

        var reservations = new List<VacationReservationDay>();
        foreach (var request in requests)
        {
            if (!linksByEmployee.TryGetValue(request.EmployeeId, out var links) || links.Count == 0)
                continue;

            VacationLaborLink? link;
            try
            {
                link = VacationLaborLinkResolver.ResolveForRequest(links, request);
            }
            catch
            {
                continue;
            }

            if (link is null) continue;
            if (!string.IsNullOrWhiteSpace(vinculoLaboralId)
                && !string.Equals(link.VinculoLaboralId, vinculoLaboralId, StringComparison.OrdinalIgnoreCase))
                continue;

            var goceDays = goceDaysByRequest.GetValueOrDefault(request.VacationId);
            var pending = Math.Max(0m, request.CalendarDays - goceDays);
            if (pending <= 0m) continue;

            var remaining = pending;
            for (var date = request.StartDate > asOf ? request.StartDate : asOf.AddDays(1);
                 date <= request.EndDate && remaining > 0m;
                 date = date.AddDays(1))
            {
                var take = Math.Min(1m, remaining);
                reservations.Add(new VacationReservationDay(
                    request.VacationId,
                    date,
                    take,
                    link.VinculoLaboralId,
                    Period: null,
                    Bag: null,
                    request.EmployeeId));
                remaining -= take;
            }
        }

        return reservations;
    }
}
