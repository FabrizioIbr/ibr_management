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
        CancellationToken cancellationToken = default,
        IReadOnlyList<VacationRequest>? preloadedRequests = null)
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

        var periodsByEmployee = periods.ToLookup(period => period.EmployeeId);
        var linksByEmployee = new Dictionary<int, IReadOnlyList<VacationLaborLink>>();
        foreach (var employee in employees)
        {
            try
            {
                linksByEmployee[employee.EmployeeId] = VacationLaborLinkResolver.Resolve(
                    employee,
                    periodsByEmployee[employee.EmployeeId]);
            }
            catch
            {
                linksByEmployee[employee.EmployeeId] = [];
            }
        }

        var proposalMovements = await db.VacationMovements
            .AsNoTracking()
            .Where(movement => ids.Contains(movement.EmployeeId)
                               && movement.State == VacationMovementState.Vigente)
            .OrderBy(movement => movement.Date)
            .ThenBy(movement => movement.Id)
            .ToListAsync(cancellationToken);
        var goceRows = proposalMovements
            .Where(movement => movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId != null)
            .Select(movement => new { movement.Id, movement.ReferenceId, movement.Days, movement.ReversalOfMovementId })
            .ToList();

        var reversedIds = goceRows
            .Where(row => row.ReversalOfMovementId is not null)
            .Select(row => row.ReversalOfMovementId!.Value)
            .ToHashSet();
        var goceDaysByRequest = goceRows
            .Where(row => row.ReversalOfMovementId is null && !reversedIds.Contains(row.Id) && row.Days < 0m)
            .GroupBy(row => row.ReferenceId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(row => -row.Days));

        var requestRows = preloadedRequests ?? await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.EmployeeId) && request.RequiereAuditoria != true)
            .ToListAsync(cancellationToken);
        var requests = requestRows
            .Where(request => ids.Contains(request.EmployeeId)
                              && string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)
                              && request.RequiereAuditoria != true
                              && request.EndDate >= asOf
                              && (excludeVacationId == null || request.VacationId != excludeVacationId))
            .ToList();

        var proposalRequests = requestRows
            .Where(request => ids.Contains(request.EmployeeId)
                              && string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase)
                              && request.EstadoMapeo != VacationRequestMapeoEstado.Corte
                              && request.EstadoMapeo != VacationRequestMapeoEstado.MapeadaTemp
                              && request.RequiereAuditoria != true)
            .OrderBy(request => request.StartDate)
            .ThenBy(request => request.VacationId)
            .ToList();
        var reviewsByEmployee = await VacationOpeningReviewPolicy.GetPendingReviewScopesAsync(
            db, ids, cancellationToken);
        var expiredPolicy = await VacationFractionationConcurrencyLocks.GetExpiredPolicyAsync(
            db, asOf, cancellationToken);

        var employeesById = employees.ToDictionary(employee => employee.EmployeeId);
        var movementsByEmployee = proposalMovements.ToLookup(movement => movement.EmployeeId);
        var proposalRequestsByEmployee = proposalRequests.ToLookup(request => request.EmployeeId);

        // La reserva debe usar la misma decisión FIFO que el goce. Se reutiliza el núcleo del
        // motor de propuesta; no se crea un segundo FIFO de reservas.
        var effectiveGoce = await VacationEffectiveAssignments.LoadAsync(
            db, ids, cancellationToken, goceOnly: true);
        var goceByRequest = effectiveGoce
            .GroupBy(row => row.VacationId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => new ReservationSegment(
                    row.Bag, row.Period, row.Days, DateOnly.MinValue)).ToList());
        var proposalCache = new Dictionary<int, VacationFifoProposalDto?>();

        async Task<VacationFifoProposalDto?> GetProposalAsync(int employeeId)
        {
            if (proposalCache.TryGetValue(employeeId, out var cached)) return cached;
            if (!employeesById.TryGetValue(employeeId, out var employee)
                || employee.CompanyId != 2
                || !string.Equals(employee.Status, "activo", StringComparison.OrdinalIgnoreCase))
            {
                proposalCache[employeeId] = null;
                return null;
            }
            try
            {
                var proposal = await VacationFifoProposalService.ProposeCoreAsync(
                    db, employeeId, asOf, priorizarLegales: false, activadoEl: null,
                    cancellationToken,
                    preloaded: new VacationFifoProposalService.ProposalInputs(
                        employee,
                        periodsByEmployee[employeeId].ToList(),
                        movementsByEmployee[employeeId].ToList(),
                        proposalRequestsByEmployee[employeeId].ToList(),
                        reviewsByEmployee.GetValueOrDefault(employeeId) ?? [],
                        expiredPolicy,
                        effectiveGoce));
                proposalCache[employeeId] = proposal;
                return proposal;
            }
            catch
            {
                proposalCache[employeeId] = null;
                return null;
            }
        }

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

            var proposal = await GetProposalAsync(request.EmployeeId);
            var proposed = proposal?.Solicitudes
                .FirstOrDefault(item => item.VacationId == request.VacationId);
            var segments = proposed is null
                ? []
                : proposed.Assignments
                    .Select(item => new ReservationSegment(
                        item.Bag, item.Period, item.Days, item.From))
                    .ToList();

            // Se descuenta el goce efectivo ya contabilizado de las mismas bolsas/períodos para
            // reservar únicamente los días restantes. Nunca se reserva dos veces el mismo día.
            if (goceByRequest.TryGetValue(request.VacationId, out var consumed))
            {
                foreach (var goce in consumed)
                {
                    var remainingGoce = goce.Days;
                    for (var index = 0; index < segments.Count && remainingGoce > 0m; index++)
                    {
                        var segment = segments[index];
                        if (!SameBagPeriod(segment, goce)) continue;
                        var take = Math.Min(remainingGoce, segment.Days);
                        segments[index] = segment with { Days = segment.Days - take };
                        remainingGoce -= take;
                    }

                    // Si el goce fue reasignado manualmente a una bolsa/período que no está en la
                    // propuesta, se descuenta del final para no inventar una reserva ya consumida.
                    for (var index = segments.Count - 1; index >= 0 && remainingGoce > 0m; index--)
                    {
                        var segment = segments[index];
                        var take = Math.Min(remainingGoce, segment.Days);
                        segments[index] = segment with { Days = segment.Days - take };
                        remainingGoce -= take;
                    }
                }
            }

            segments = segments.Where(item => item.Days > 0m).ToList();
            var segmentTotal = segments.Sum(item => item.Days);
            if (segmentTotal > pending)
            {
                var excess = segmentTotal - pending;
                for (var index = segments.Count - 1; index >= 0 && excess > 0m; index--)
                {
                    var take = Math.Min(excess, segments[index].Days);
                    segments[index] = segments[index] with { Days = segments[index].Days - take };
                    excess -= take;
                }

                segments = segments.Where(item => item.Days > 0m).ToList();
            }
            else if (segmentTotal < pending)
            {
                segments.Add(new ReservationSegment(
                    Bag: null, Period: null, pending - segmentTotal,
                    request.StartDate > asOf ? request.StartDate : asOf.AddDays(1)));
            }

            var usedDates = new HashSet<DateOnly>();
            foreach (var segment in segments)
            {
                if (segment.Days <= 0m) continue;
                var date = segment.From > asOf ? segment.From : asOf.AddDays(1);
                while (usedDates.Contains(date)) date = date.AddDays(1);
                usedDates.Add(date);
                reservations.Add(new VacationReservationDay(
                    request.VacationId,
                    date,
                    segment.Days,
                    link.VinculoLaboralId,
                    segment.Period,
                    segment.Bag,
                    request.EmployeeId));
            }
        }

        return reservations;
    }

    private static bool SameBagPeriod(ReservationSegment left, ReservationSegment right) =>
        string.Equals(left.Bag ?? string.Empty, right.Bag ?? string.Empty, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Period ?? string.Empty, right.Period ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private sealed record ReservationSegment(
        string? Bag,
        string? Period,
        decimal Days,
        DateOnly From);
}
