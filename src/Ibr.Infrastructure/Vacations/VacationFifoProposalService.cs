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
        int? excludeGoceForVacationId = null)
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
            excludeGoceForVacationId);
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
        ProposalInputs? preloaded = null)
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

        // Las revisiones concretas se cargan una sola vez por empleado y se reutilizan para cada
        // solicitud. No se sustituye la validación por período por un bloqueo general: la
        // comprobación sigue siendo por período (y vínculo si se indicara).
        var pendingReviews = preloaded?.PendingReviews ?? (requests.Count == 0
            ? Array.Empty<VacationOpeningReviewPolicy.PendingReviewScope>()
            : await VacationOpeningReviewPolicy.GetPendingReviewScopesAsync(db, employeeId, cancellationToken));

        var expiredPolicy = preloaded?.ExpiredPolicy ?? await VacationFractionationConcurrencyLocks.GetExpiredPolicyAsync(
            db, asOf, cancellationToken);

        // Un reverso vigente neutraliza su original: ambos se excluyen del cálculo FIFO.
        var reversedIds = movements
            .Where(movement => movement.ReversalOfMovementId is not null)
            .Select(movement => movement.ReversalOfMovementId!.Value)
            .ToHashSet();
        var effectiveMovements = movements
            .Where(movement => movement.ReversalOfMovementId is null && !reversedIds.Contains(movement.Id))
            .Where(movement => excludeGoceForVacationId is null
                               || movement.Type != VacationMovementType.Goce
                               || movement.ReferenceType != VacationMovementReference.Solicitud
                               || movement.ReferenceId != excludeGoceForVacationId)
            .ToList();

        var cutoff = effectiveMovements
            .Where(IsOpening)
            .Select(movement => (DateOnly?)movement.Date)
            .Max();

        var lots = BuildLots(effectiveMovements);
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
            var requestPeriod = PeriodLabel(request.StartDate, anchor);
            if (requestPeriod is not null
                && VacationOpeningReviewPolicy.MatchesPendingReviewScope(
                    pendingReviews, vinculoLaboralId: null, earningPeriodId: requestPeriod))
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
            var mode = ModeFor(request, priorizarLegales, activadoEl);
            // Carry consume primero las vencidas elegibles. Freeze las preserva: no participan del
            // consumo ordinario y la intervención queda para una regularización autorizada.
            var order = expiredPolicy == VacationExpiredPolicy.Freeze
                ? FreezeOrder
                : mode == VacationOrderMode.LegalesPrimero ? LegalesFirst : VencidasFirst;

            var allocations = Allocate(request, order, lots, out var shortfall);
            var status = shortfall == 0m ? VacationProposalStatus.Completa : VacationProposalStatus.Parcial;

            if (shortfall > 0m)
            {
                var periodLabel = PeriodLabel(request.StartDate, anchor);
                // En Freeze las truncas actuales representan el devengo del período y no se
                // consumen como bolsa directa. Cuando la regla vigente lo permite, el faltante se
                // cubre con un adelanto contra ese devengo (bolsa Adelantada). El goce sigue siendo
                // uno solo: no se descuenta dos veces ni se envía automáticamente a Remuneraciones.
                var truncasDelDevengo = lots
                    .Where(lot => lot.Bag == VacationMovementBag.Truncas && lot.Remaining > 0m)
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
            .GroupBy(lot => new { lot.Bag, lot.Period })
            .Select(group => new VacationProposalBagDto(
                group.Key.Period,
                group.Key.Bag,
                group.Sum(lot => lot.Remaining),
                group.Min(lot => lot.ExpiresOn),
                group.Any(lot => lot.EsAcumulada)))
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
        VacationExpiredPolicy ExpiredPolicy);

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

    private static List<Lot> BuildLots(IReadOnlyList<VacationMovement> movements)
    {
        var lots = new List<Lot>();

        foreach (var movement in movements.Where(item => item.Days > 0m && item.Bag is not null))
        {
            lots.Add(new Lot(
                movement.Bag!,
                movement.Period,
                movement.Date,
                movement.Bag == VacationMovementBag.LegalesVencidas ? null : movement.Date.AddMonths(12),
                movement.Days,
                movement.EsAcumulada));
        }

        foreach (var movement in movements.Where(item => item.Days < 0m && item.Bag is not null))
        {
            var pending = -movement.Days;
            foreach (var lot in lots
                         .Where(lot => lot.Bag == movement.Bag)
                         .OrderBy(lot => lot.ExpiresOn ?? DateOnly.MaxValue)
                         .ThenBy(lot => lot.Date))
            {
                if (pending <= 0m) break;
                var take = Math.Min(pending, lot.Remaining);
                lot.Remaining -= take;
                pending -= take;
            }
        }

        return lots;
    }

    private static List<VacationProposalAllocationDto> Allocate(
        VacationRequest request,
        IReadOnlyList<string> order,
        List<Lot> lots,
        out decimal shortfall)
    {
        shortfall = 0m;
        var allocations = new List<VacationProposalAllocationDto>();
        var remaining = request.CalendarDays;
        var day = request.StartDate;

        while (remaining > 0m)
        {
            var dayCapacity = Math.Min(1m, remaining);
            var dayRemaining = dayCapacity;
            while (dayRemaining > 0m)
            {
                var lot = SelectLot(order, lots, day);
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

    private static Lot? SelectLot(IReadOnlyList<string> order, List<Lot> lots, DateOnly day)
    {
        foreach (var bag in order)
        {
            var lot = lots
                .Where(candidate => candidate.Bag == bag
                                    && candidate.Remaining > 0m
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
        DateOnly date,
        DateOnly? expiresOn,
        decimal remaining,
        bool esAcumulada)
    {
        public string Bag { get; } = bag;
        public string? Period { get; } = period;
        public DateOnly Date { get; } = date;
        public DateOnly? ExpiresOn { get; } = expiresOn;
        public bool EsAcumulada { get; } = esAcumulada;
        public decimal Remaining { get; set; } = remaining;
    }
}


