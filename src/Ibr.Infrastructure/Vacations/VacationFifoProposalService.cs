using System.Globalization;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Construye la propuesta FIFO de una solicitud aprobada sin asignar. Es de SOLO LECTURA: no llama al
/// guard ni escribe. El saldo sale de <c>Vacaciones_Movimientos</c>; el orden entre bolsas depende de
/// <c>Vacaciones:PriorizarLegales</c> y su fecha de activación (aplica solo a solicitudes posteriores).
/// </summary>
public sealed class VacationFifoProposalService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IConfiguration configuration,
    TimeProvider clock) : IVacationFifoProposalService
{
    private static readonly string[] VencidasFirst =
        [VacationMovementBag.LegalesVencidas, VacationMovementBag.Legales, VacationMovementBag.Truncas];

    private static readonly string[] LegalesFirst =
        [VacationMovementBag.Legales, VacationMovementBag.LegalesVencidas, VacationMovementBag.Truncas];

    // Freeze: las vencidas/acumuladas congeladas no participan del consumo ordinario y las truncas
    // actuales se tratan como devengo (base de adelanto), no como bolsa directa.
    private static readonly string[] FreezeOrder =
        [VacationMovementBag.Legales];

    public async Task<VacationFifoProposalDto> ProposeAsync(
        int employeeId,
        CancellationToken cancellationToken = default,
        int? excludeGoceForVacationId = null,
        IReadOnlyDictionary<int, IReadOnlyList<VacationFifoFixedAllocation>>? fixedAllocations = null)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var (priorizarLegales, activadoEl) = ReadOrderSwitch();
        return await ProposeCoreAsync(
            db,
            employeeId,
            clock.PeruToday(),
            priorizarLegales,
            activadoEl,
            cancellationToken,
            excludeGoceForVacationId,
            fixedAllocations: fixedAllocations);
    }

    /// <summary>
    /// Núcleo de propuesta FIFO reutilizable sobre un DbContext existente. Es la única resolución de
    /// bolsa/período de derechos; las reservas y los goces deben consumir esta misma decisión.
    /// </summary>
    internal static async Task<VacationFifoProposalDto> ProposeCoreAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly asOf,
        bool priorizarLegales,
        DateOnly? activadoEl,
        CancellationToken cancellationToken,
        int? excludeGoceForVacationId = null,
        ProposalInputs? preloaded = null,
        IReadOnlyDictionary<int, IReadOnlyList<VacationFifoFixedAllocation>>? fixedAllocations = null)
    {
        var employee = preloaded?.Employee ?? await db.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.EmployeeId == employeeId
                                         && item.CompanyId == 2
                                         && item.Status == "activo", cancellationToken)
            ?? throw new InvalidOperationException($"El empleado {employeeId} no existe o no está activo.");

        var employeePeriods = preloaded?.EmployeePeriods.ToList() ?? await db.EmployeePeriods
            .AsNoTracking()
            .Where(period => period.EmployeeId == employeeId)
            .ToListAsync(cancellationToken);

        var anchor = VacationPeriodResolver.ResolveAnchor(employee.HireDate, employeePeriods);
        var laborLinks = VacationLaborLinkResolver.Resolve(employee, employeePeriods);

        var movements = preloaded?.Movements.ToList() ?? await db.VacationMovements
            .AsNoTracking()
            .Where(movement => movement.EmployeeId == employeeId
                               && movement.State == VacationMovementState.Vigente)
            .OrderBy(movement => movement.Date)
            .ThenBy(movement => movement.Id)
            .ToListAsync(cancellationToken);

        var requests = preloaded?.Requests.ToList() ?? await db.VacationRequests
            .AsNoTracking()
            .Where(request => request.EmployeeId == employeeId
                              && request.Status == "approved"
                              && request.EstadoMapeo != VacationRequestMapeoEstado.Corte
                              && request.EstadoMapeo != VacationRequestMapeoEstado.MapeadaTemp
                              && request.RequiereAuditoria != true)
            .OrderBy(request => request.StartDate)
            .ThenBy(request => request.VacationId)
            .ToListAsync(cancellationToken);

        var linksByRequest = new Dictionary<int, VacationLaborLink?>();
        foreach (var request in requests)
        {
            try
            {
                linksByRequest[request.VacationId] = VacationLaborLinkResolver.ResolveForRequest(laborLinks, request);
            }
            catch (InvalidOperationException)
            {
                linksByRequest[request.VacationId] = null;
            }
        }

        // Las revisiones concretas se cargan una sola vez por empleado y se reutilizan para cada
        // solicitud. No se sustituye la validación por período por un bloqueo general: la
        // comprobación sigue siendo por período (y vínculo si se indicara).
        var pendingReviews = preloaded?.PendingReviews ?? (requests.Count == 0
            ? Array.Empty<VacationOpeningReviewPolicy.PendingReviewScope>()
            : await VacationOpeningReviewPolicy.GetPendingReviewScopesAsync(db, employeeId, cancellationToken));

        var expiredPolicy = preloaded?.ExpiredPolicy ?? await VacationFractionationConcurrencyLocks.GetExpiredPolicyAsync(
            db, asOf, cancellationToken);

        // Un reverso vigente neutraliza su original: ambos se excluyen del cálculo FIFO.
        var reversedDaysByMovement = movements
            .Where(movement => movement.ReversalOfMovementId is not null)
            .GroupBy(movement => movement.ReversalOfMovementId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(item => Math.Abs(item.Days)));
        var effectiveMovements = movements
            .Where(movement => movement.ReversalOfMovementId is null
                               && Math.Abs(movement.Days) - reversedDaysByMovement.GetValueOrDefault(movement.Id) > 0.00005m)
            .Where(movement => excludeGoceForVacationId is null
                               || movement.Type != VacationMovementType.Goce
                               || movement.ReferenceType != VacationMovementReference.Solicitud
                               || movement.ReferenceId != excludeGoceForVacationId)
            .ToList();

        var effectiveAssignments = preloaded?.EffectiveAssignments
            ?? await VacationEffectiveAssignments.LoadAsync(db, [employeeId], cancellationToken);

        var cutoff = effectiveMovements
            .Where(IsOpening)
            .Select(movement => (DateOnly?)movement.Date)
            .Max();

        var lots = BuildLots(effectiveMovements, effectiveAssignments, linksByRequest, laborLinks,
            reversedDaysByMovement);
        var goceByRequest = effectiveMovements
            .Where(movement => movement.Type == VacationMovementType.Goce
                               && movement.ReferenceType == VacationMovementReference.Solicitud
                               && movement.ReferenceId is not null)
            .GroupBy(movement => movement.ReferenceId!.Value)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.Id).First());

        var cases = new List<VacationProposalCaseDto>();
        var eligible = new List<VacationRequest>();

        foreach (var request in requests)
        {
            var requestLink = linksByRequest.GetValueOrDefault(request.VacationId);

            if (requestLink is null)
            {
                cases.Add(Case(request.VacationId, VacationProposalCaseKind.ConfianzaBaja,
                    "No se pudo resolver el vínculo laboral de la solicitud.", request.CalendarDays));
                continue;
            }

            var requestPeriod = PeriodLabel(request.StartDate, anchor);
            if (requestPeriod is not null
                && VacationOpeningReviewPolicy.MatchesPendingReviewScope(
                    pendingReviews, requestLink.VinculoLaboralId, earningPeriodId: requestPeriod))
            {
                cases.Add(Case(request.VacationId, VacationProposalCaseKind.ConfianzaBaja,
                    $"El período {requestPeriod} tiene un asiento pendiente de revisión; la incidencia se acota a ese período.",
                    request.CalendarDays));
                continue;
            }

            if (IsHistorical(employee, employeePeriods, request))
            {
                cases.Add(Case(request.VacationId, VacationProposalCaseKind.SolicitudHistorica,
                    "La solicitud cae antes del ingreso o dentro de un periodo laboral cerrado.", request.CalendarDays));
                continue;
            }

            if (goceByRequest.TryGetValue(request.VacationId, out var goce))
            {
                if (goce.PreviousMovementId is not null)
                {
                    cases.Add(Case(request.VacationId, VacationProposalCaseKind.Reasignada,
                        "La solicitud ya tiene un Goce reasignado; no se reprocesa.", request.CalendarDays));
                }

                continue;
            }

            if (cutoff is { } corte)
            {
                if (request.EndDate <= corte) continue;
                if (request.StartDate <= corte)
                {
                    cases.Add(Case(request.VacationId, VacationProposalCaseKind.CruzaCorteApertura,
                        $"La solicitud cruza el corte de apertura {corte:yyyy-MM-dd}; requiere revisión.", request.CalendarDays));
                    continue;
                }
            }

            var span = request.EndDate.DayNumber - request.StartDate.DayNumber + 1;
            if (request.CalendarDays != span)
            {
                cases.Add(Case(request.VacationId, VacationProposalCaseKind.DiasInconsistentes,
                    $"CalendarDays={request.CalendarDays:0.##} no coincide con el rango ({span}).", request.CalendarDays));
                continue;
            }

            eligible.Add(request);
        }

        var overlapping = FindOverlaps(eligible);
        foreach (var request in eligible.Where(request => overlapping.Contains(request.VacationId)))
        {
            cases.Add(Case(request.VacationId, VacationProposalCaseKind.Solapada,
                "Se solapa con otra solicitud aprobada sin asignar; requiere revisión.", request.CalendarDays));
        }

        var proposals = new List<VacationProposalRequestDto>();
        foreach (var request in eligible.Where(request => !overlapping.Contains(request.VacationId)))
        {
            var requestLink = linksByRequest[request.VacationId]
                ?? throw new InvalidOperationException($"No se resolvió el vínculo de la solicitud {request.VacationId}.");
            var mode = ModeFor(request, priorizarLegales, activadoEl);
            // Carry consume primero las vencidas elegibles. Freeze las preserva: no participan del
            // consumo ordinario y la intervención queda para una regularización autorizada.
            var order = expiredPolicy == VacationExpiredPolicy.Freeze
                ? FreezeOrder
                : mode == VacationOrderMode.LegalesPrimero ? LegalesFirst : VencidasFirst;

            var fixedForRequest = fixedAllocations?.GetValueOrDefault(request.VacationId) ?? [];
            var allocations = Allocate(request, order, lots, requestLink.VinculoLaboralId,
                fixedForRequest, out var shortfall);
            var status = shortfall == 0m ? VacationProposalStatus.Completa : VacationProposalStatus.Parcial;

            if (shortfall > 0m)
            {
                var periodLabel = PeriodLabel(request.StartDate, anchor);
                // En Freeze las truncas actuales representan el devengo del período y no se
                // consumen como bolsa directa. Cuando la regla vigente lo permite, el faltante se
                // cubre con un adelanto contra ese devengo (bolsa Adelantada). El goce sigue siendo
                // uno solo: no se descuenta dos veces ni se envía automáticamente a Remuneraciones.
                var truncasDelDevengo = lots
                    .Where(lot => lot.Bag == VacationMovementBag.Truncas
                                  && SameKey(lot.VinculoLaboralId, requestLink.VinculoLaboralId)
                                  && SameKey(lot.Period, periodLabel)
                                  && lot.Remaining > 0m)
                    .Sum(lot => lot.Remaining);
                var puedeAdelantar = expiredPolicy == VacationExpiredPolicy.Freeze
                                     && IsFirstPeriod(request.StartDate, anchor)
                                     && periodLabel is not null
                                     && truncasDelDevengo + 0.00005m >= shortfall;
                if (puedeAdelantar)
                {
                    allocations.Add(new VacationProposalAllocationDto(
                        VacationMovementBag.Adelantada,
                        periodLabel,
                        request.StartDate,
                        request.EndDate,
                        shortfall,
                        EsAdelantada: true));
                    cases.Add(Case(request.VacationId, VacationProposalCaseKind.AdelantoSugerido,
                        $"Adelanto de {shortfall:0.##} días contra el devengo del período {periodLabel}; " +
                        $"la disponibilidad neta del devengo queda en {truncasDelDevengo - shortfall:0.####} días.",
                        shortfall));
                    shortfall = 0m;
                    status = VacationProposalStatus.Completa;
                }
                else
                {
                    status = VacationProposalStatus.Revision;
                    cases.Add(Case(request.VacationId, VacationProposalCaseKind.SinSaldo,
                        $"Faltan {shortfall:0.##} días sin bolsa disponible.", shortfall));
                }
            }

            proposals.Add(new VacationProposalRequestDto(
                request.VacationId,
                request.StartDate,
                request.EndDate,
                request.CalendarDays,
                status,
                mode,
                allocations));
        }

        var bags = lots
            .GroupBy(lot => new { lot.Bag, lot.Period, lot.VinculoLaboralId })
            .Select(group => new VacationProposalBagDto(
                group.Key.Period,
                group.Key.Bag,
                group.Sum(lot => lot.Remaining),
                group.Min(lot => lot.ExpiresOn),
                group.Any(lot => lot.EsAcumulada),
                group.Key.VinculoLaboralId))
            .Where(bag => bag.Days != 0m)
            .OrderBy(bag => bag.Bag)
            .ThenBy(bag => bag.Period)
            .ToList();

        return new VacationFifoProposalDto(
            employeeId,
            asOf,
            priorizarLegales ? VacationOrderMode.LegalesPrimero : VacationOrderMode.VencidasPrimero,
            cutoff,
            bags,
            proposals,
            cases);
    }

    internal sealed record ProposalInputs(
        Employee Employee,
        IReadOnlyList<EmployeePeriod> EmployeePeriods,
        IReadOnlyList<VacationMovement> Movements,
        IReadOnlyList<VacationRequest> Requests,
        IReadOnlyList<VacationOpeningReviewPolicy.PendingReviewScope> PendingReviews,
        VacationExpiredPolicy ExpiredPolicy,
        IReadOnlyList<VacationEffectiveAssignmentRow>? EffectiveAssignments = null);

    private (bool Priorizar, DateOnly? ActivadoEl) ReadOrderSwitch()
    {
        var raw = configuration["Vacaciones:PriorizarLegales"];
        var priorizar = raw is not null
            && (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1");

        var rawDate = configuration["Vacaciones:PriorizarLegalesActivadoEl"];
        DateOnly? activado = DateOnly.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

        return (priorizar, activado);
    }

    private static string ModeFor(VacationRequest request, bool priorizar, DateOnly? activadoEl) =>
        priorizar && activadoEl is { } activation && request.StartDate >= activation
            ? VacationOrderMode.LegalesPrimero
            : VacationOrderMode.VencidasPrimero;

    private static List<Lot> BuildLots(
        IReadOnlyList<VacationMovement> movements,
        IReadOnlyList<VacationEffectiveAssignmentRow> effectiveAssignments,
        IReadOnlyDictionary<int, VacationLaborLink?> linksByRequest,
        IReadOnlyList<VacationLaborLink> laborLinks,
        IReadOnlyDictionary<int, decimal> reversedDaysByMovement)
    {
        var lots = new List<Lot>();

        foreach (var movement in movements.Where(item => item.Days > 0m && item.Bag is not null))
        {
            var netDays = Math.Max(0m,
                movement.Days - reversedDaysByMovement.GetValueOrDefault(movement.Id));
            if (netDays <= 0.00005m) continue;
            lots.Add(new Lot(
                movement.Bag!,
                movement.Period,
                movement.VinculoLaboralId,
                movement.Date,
                movement.Bag == VacationMovementBag.LegalesVencidas ? null : movement.Date.AddMonths(12),
                netDays,
                movement.EsAcumulada));
        }

        var assignmentsByMovement = effectiveAssignments
            .Where(item => item.Days > 0m && item.Bag is not null)
            .GroupBy(item => item.MovementId)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var movement in movements.Where(item => item.Days < 0m))
        {
            if (assignmentsByMovement.TryGetValue(movement.Id, out var assignments))
            {
                foreach (var assignment in assignments)
                {
                    var assignmentLink = ResolveMovementLink(assignment.VinculoLaboralId, movement,
                        assignment.VacationId, linksByRequest, laborLinks);
                    if (assignmentLink is null || string.IsNullOrWhiteSpace(assignment.Period))
                        throw new InvalidOperationException(
                            $"El movimiento {movement.Id} tiene una asignación sin vínculo o período verificable.");
                    Consume(
                        lots,
                        assignment.Bag,
                        assignment.Period,
                        assignmentLink,
                        assignment.Days,
                        matchBagCategory: true);
                }

                continue;
            }

            var netDays = Math.Max(0m,
                Math.Abs(movement.Days) - reversedDaysByMovement.GetValueOrDefault(movement.Id));
            if (netDays <= 0.00005m) continue;
            var movementLink = ResolveMovementLink(
                null, movement, movement.ReferenceId ?? 0, linksByRequest, laborLinks);
            if (movementLink is null || movement.Bag is null || string.IsNullOrWhiteSpace(movement.Period))
                throw new InvalidOperationException(
                    $"El movimiento negativo {movement.Id} carece de bolsa, período o vínculo verificable.");
            Consume(
                lots,
                movement.Bag,
                movement.Period,
                movementLink,
                netDays);
        }

        return lots;
    }

    private static string? ResolveMovementLink(
        string? assignmentLink,
        VacationMovement movement,
        int vacationId,
        IReadOnlyDictionary<int, VacationLaborLink?> linksByRequest,
        IReadOnlyList<VacationLaborLink> laborLinks)
    {
        if (!string.IsNullOrWhiteSpace(assignmentLink)) return assignmentLink;
        if (!string.IsNullOrWhiteSpace(movement.VinculoLaboralId)) return movement.VinculoLaboralId;
        if (linksByRequest.TryGetValue(vacationId, out var link)) return link?.VinculoLaboralId;
        return laborLinks.Count == 1 ? laborLinks[0].VinculoLaboralId : null;
    }

    private static void Consume(
        List<Lot> lots,
        string bag,
        string? period,
        string? vinculoLaboralId,
        decimal days,
        bool matchBagCategory = false)
    {
        var pending = days;
        foreach (var lot in lots
                     .Where(lot => (matchBagCategory
                                        ? SameKey(BagCategory(lot.Bag), BagCategory(bag))
                                        : SameKey(lot.Bag, bag))
                                   && SameKey(lot.Period, period)
                                   && SameKey(lot.VinculoLaboralId, vinculoLaboralId))
                     .OrderBy(lot => lot.ExpiresOn ?? DateOnly.MaxValue)
                     .ThenBy(lot => lot.Date))
        {
            if (pending <= 0m) break;
            var take = Math.Min(pending, lot.Remaining);
            lot.Remaining -= take;
            pending -= take;
        }
    }

    private static string BagCategory(string bag) => bag switch
    {
        VacationMovementBag.Truncas => VacationMovementBag.Legales,
        VacationMovementBag.Adelantada => VacationMovementBag.Legales,
        VacationMovementBag.Adelantadas => VacationMovementBag.Legales,
        VacationMovementBag.LegalesVencidasAcumuladas => VacationMovementBag.LegalesVencidas,
        _ => bag,
    };

    private static bool SameKey(string? left, string? right) =>
        string.Equals(
            string.IsNullOrWhiteSpace(left) ? null : left.Trim(),
            string.IsNullOrWhiteSpace(right) ? null : right.Trim(),
            StringComparison.OrdinalIgnoreCase);

    private static List<VacationProposalAllocationDto> Allocate(
        VacationRequest request,
        IReadOnlyList<string> order,
        List<Lot> lots,
        string vinculoLaboralId,
        IReadOnlyList<VacationFifoFixedAllocation> fixedAllocations,
        out decimal shortfall)
    {
        shortfall = 0m;
        var allocations = new List<VacationProposalAllocationDto>();
        var fixedDays = fixedAllocations.Sum(item => item.Days);
        if (fixedDays - request.CalendarDays > 0.00005m)
            throw new InvalidOperationException($"La atribución fija excede los días de la solicitud {request.VacationId}.");

        foreach (var fixedAllocation in fixedAllocations)
        {
            if (fixedAllocation.Days <= 0m || string.IsNullOrWhiteSpace(fixedAllocation.Period))
                throw new InvalidOperationException($"Atribución fija inválida para la solicitud {request.VacationId}.");
            var matchingLots = lots.Where(lot =>
                    SameKey(BagCategory(lot.Bag), BagCategory(fixedAllocation.Bag))
                    && SameKey(lot.Period, fixedAllocation.Period)
                    && SameKey(lot.VinculoLaboralId, vinculoLaboralId)
                    && lot.Remaining > 0m)
                .OrderBy(lot => lot.ExpiresOn ?? DateOnly.MaxValue)
                .ThenBy(lot => lot.Date)
                .ToList();
            var available = matchingLots.Sum(lot => lot.Remaining);
            if (available + 0.00005m < fixedAllocation.Days)
                throw new InvalidOperationException(
                    $"La atribución vigente de la solicitud {request.VacationId} ya no tiene cobertura en " +
                    $"{fixedAllocation.Period}/{fixedAllocation.Bag}.");
            var consume = fixedAllocation.Days;
            foreach (var lot in matchingLots)
            {
                if (consume <= 0m) break;
                var take = Math.Min(consume, lot.Remaining);
                lot.Remaining -= take;
                consume -= take;
            }
            allocations.Add(new VacationProposalAllocationDto(
                fixedAllocation.Bag, fixedAllocation.Period,
                request.StartDate, request.StartDate, fixedAllocation.Days,
                EsAdelantada: SameKey(fixedAllocation.Bag, VacationMovementBag.Adelantada)
                              || SameKey(fixedAllocation.Bag, VacationMovementBag.Adelantadas)));
        }

        var remaining = request.CalendarDays - fixedDays;
        var day = request.StartDate;

        while (remaining > 0m)
        {
            var dayCapacity = Math.Min(1m, remaining);
            var dayRemaining = dayCapacity;
            while (dayRemaining > 0m)
            {
                var lot = SelectLot(order, lots, day, vinculoLaboralId);
                if (lot is null)
                {
                    shortfall += dayRemaining;
                    dayRemaining = 0m;
                    continue;
                }

                var take = Math.Min(dayRemaining, lot.Remaining);
                lot.Remaining -= take;
                Append(allocations, lot, day, take);
                dayRemaining -= take;
            }

            remaining -= dayCapacity;
            day = day.AddDays(1);
        }

        return allocations;
    }

    private static Lot? SelectLot(
        IReadOnlyList<string> order,
        List<Lot> lots,
        DateOnly day,
        string vinculoLaboralId)
    {
        foreach (var bag in order)
        {
            var lot = lots
                .Where(candidate => candidate.Bag == bag
                                    && candidate.Remaining > 0m
                                    && SameKey(candidate.VinculoLaboralId, vinculoLaboralId)
                                    && (candidate.ExpiresOn is null || day <= candidate.ExpiresOn))
                .OrderBy(candidate => candidate.ExpiresOn ?? DateOnly.MaxValue)
                .ThenBy(candidate => candidate.Date)
                .FirstOrDefault();

            if (lot is not null) return lot;
        }

        return null;
    }

    private static void Append(
        List<VacationProposalAllocationDto> allocations,
        Lot lot,
        DateOnly day,
        decimal take)
    {
        if (allocations.Count > 0)
        {
            var last = allocations[^1];
            if (last.Bag == lot.Bag && last.Period == lot.Period && last.To.AddDays(1) == day)
            {
                allocations[^1] = last with { To = day, Days = last.Days + take };
                return;
            }
        }

        allocations.Add(new VacationProposalAllocationDto(
            lot.Bag,
            lot.Period,
            day,
            day,
            take,
            EsAdelantada: false));
    }

    private static HashSet<int> FindOverlaps(IReadOnlyList<VacationRequest> requests)
    {
        var overlapping = new HashSet<int>();

        for (var i = 0; i < requests.Count; i++)
        {
            for (var j = i + 1; j < requests.Count; j++)
            {
                if (requests[i].StartDate <= requests[j].EndDate
                    && requests[j].StartDate <= requests[i].EndDate)
                {
                    overlapping.Add(requests[i].VacationId);
                    overlapping.Add(requests[j].VacationId);
                }
            }
        }

        return overlapping;
    }

    private static bool IsHistorical(
        Employee employee,
        IReadOnlyList<EmployeePeriod> periods,
        VacationRequest request)
    {
        if (employee.HireDate is { } hireDate && request.StartDate < hireDate) return true;

        foreach (var period in periods.Where(period => period.TerminationDate is not null))
        {
            var start = period.PreviousHireDate ?? employee.HireDate ?? request.StartDate;
            if (request.StartDate >= start && request.StartDate <= period.TerminationDate!.Value)
                return true;
        }

        return false;
    }

    private static bool IsFirstPeriod(DateOnly date, DateOnly? anchor) =>
        anchor is { } start && VacationPeriodResolver.Resolve(date, start)?.IsFirst == true;

    private static string? PeriodLabel(DateOnly date, DateOnly? anchor) =>
        anchor is { } start ? VacationPeriodResolver.Resolve(date, start)?.Label : null;

    private static bool IsOpening(VacationMovement movement) =>
        string.Equals(movement.ReferenceType, "Apertura", StringComparison.OrdinalIgnoreCase);

    private static VacationProposalCaseDto Case(int? vacationId, string kind, string detail, decimal? days) =>
        new(vacationId, kind, detail, days);

    private sealed class Lot(
        string bag,
        string? period,
        string? vinculoLaboralId,
        DateOnly date,
        DateOnly? expiresOn,
        decimal remaining,
        bool esAcumulada)
    {
        public string Bag { get; } = bag;
        public string? Period { get; } = period;
        public string? VinculoLaboralId { get; } = vinculoLaboralId;
        public DateOnly Date { get; } = date;
        public DateOnly? ExpiresOn { get; } = expiresOn;
        public bool EsAcumulada { get; } = esAcumulada;
        public decimal Remaining { get; set; } = remaining;
    }
}


