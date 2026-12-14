using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Adaptador de solo lectura entre el Ledger V2 y el motor 7-8-15. No escribe ni recalcula saldos:
/// construye la entrada del motor con el lector oficial, las asignaciones efectivas y las reservas.
/// </summary>
public sealed class VacationFractionationService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    TimeProvider clock,
    IExpiredDaysPolicyService? expiredDaysPolicy = null,
    VacationFractionationPolicyService? policyService = null,
    VacationFractionationAttributionReader? attributionReader = null)
{
    public static readonly DateOnly DefaultTransitionCutoff = new(2026, 12, 7);

    public async Task<IReadOnlyList<VacationFractionationDiagnostic>> BuildAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        DateOnly? transitionCutoff = null,
        int? excludePlanId = null,
        bool includePersistedMetadata = true,
        CancellationToken cancellationToken = default,
        int? excludeVacationId = null,
        int? excludePurchaseId = null,
        IReadOnlyCollection<int>? excludePlanIds = null)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await BuildAsync(
            db, ids, asOf, transitionCutoff, excludePlanId, includePersistedMetadata,
            cancellationToken, excludeVacationId, excludePurchaseId, excludePlanIds: excludePlanIds);
    }

    internal async Task<IReadOnlyList<VacationFractionationDiagnostic>> BuildAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> employeeIds,
        DateOnly asOf,
        DateOnly? transitionCutoff = null,
        int? excludePlanId = null,
        bool includePersistedMetadata = true,
        CancellationToken cancellationToken = default,
        int? excludeVacationId = null,
        int? excludePurchaseId = null,
        VacationExpiredPolicy? expiredPolicyOverride = null,
        IReadOnlyCollection<int>? excludePlanIds = null)
    {
        var ids = employeeIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return [];

        var cutoff = transitionCutoff ?? DefaultTransitionCutoff;
        var reader = new OfficialV2PlanningLedgerReader(clock);
        var snapshot = await reader.LoadAsync(db, ids, asOf, cancellationToken);
        // El adaptador operativo puede proyectar desde movimientos V2 y omitir períodos de
        // LedgerFinal históricos del mismo empleado. Se reincorporan aquí solo para diagnóstico;
        // no se altera el snapshot ni se ofrecen como disponibilidad de otros consumidores.
        var diagnosticRows = snapshot.Rows.ToList();
        var projectedKeys = diagnosticRows
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.Ordinal))
            .Select(row => Key(row.EmployeeId, row.VinculoLaboralId,
                string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId))
            .ToHashSet();
        var projectedExpiredKeys = diagnosticRows
            .Where(row => string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal))
            .Select(row => Key(row.EmployeeId, row.VinculoLaboralId,
                string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId))
            .ToHashSet();
        var ledgerEvidence = await db.LedgerFinales
            .AsNoTracking()
            .Where(row => ids.Contains(row.EmployeeId)
                          && row.IsCurrent
                          && (row.BagType == VacationLedgerCategory.Legales
                              || row.BagType == VacationLedgerCategory.LegalesVencidas)
                          && row.Period != "")
            .ToListAsync(cancellationToken);
        var missingLegalRows = ledgerEvidence.Where(row =>
        {
            if (row.BagType != VacationLedgerCategory.Legales) return false;
            var earning = string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId;
            return !string.IsNullOrWhiteSpace(earning)
                   && !projectedKeys.Contains(Key(row.EmployeeId, row.VinculoLaboralId, earning));
        }).ToList();
        diagnosticRows.AddRange(missingLegalRows);
        foreach (var row in missingLegalRows)
            projectedKeys.Add(Key(row.EmployeeId, row.VinculoLaboralId,
                string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId));
        diagnosticRows.AddRange(ledgerEvidence.Where(row =>
        {
            if (row.BagType != VacationLedgerCategory.LegalesVencidas) return false;
            var earning = string.IsNullOrWhiteSpace(row.EarningPeriodId) ? row.Period : row.EarningPeriodId;
            return !string.IsNullOrWhiteSpace(earning)
                   && !projectedKeys.Contains(Key(row.EmployeeId, row.VinculoLaboralId, earning))
                   && projectedExpiredKeys.Add(Key(row.EmployeeId, row.VinculoLaboralId, earning));
        }));

        var employees = await db.Employees
            .AsNoTracking()
            .Where(employee => ids.Contains(employee.EmployeeId))
            .Select(employee => new { employee.EmployeeId, employee.DiasVacacionesAnuales })
            .ToDictionaryAsync(employee => employee.EmployeeId, cancellationToken);

        var effective = await VacationEffectiveAssignments.LoadAsync(
            db, ids, cancellationToken, goceOnly: true);
        var allRequests = await db.VacationRequests
            .AsNoTracking()
            .Where(request => ids.Contains(request.EmployeeId))
            .ToListAsync(cancellationToken);
        var requestById = allRequests.ToDictionary(request => request.VacationId);

        var reservations = await VacationReservationBuilder.BuildAsync(
            db, ids, asOf, excludeVacationId: excludeVacationId, cancellationToken: cancellationToken);

        var approvedRequestKeys = allRequests
            .Where(IsApprovedRequest)
            .GroupBy(request => (request.EmployeeId, request.StartDate, request.EndDate))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

        var approvedRequestIds = allRequests
            .Where(IsApprovedRequest)
            .Select(request => request.VacationId)
            .ToHashSet();

        var plans = await db.VacationPlans
            .AsNoTracking()
            .Where(plan => ids.Contains(plan.EmployeeId)
                           && plan.DeletedAt == null
                           && (excludePlanId == null || plan.Id != excludePlanId.Value)
                           && (excludePlanIds == null || !excludePlanIds.Contains(plan.Id)))
            .ToListAsync(cancellationToken);

        // Una solicitud aprobada ya está representada por su reserva/consumo. Un plan vinculado a
        // una solicitud aún no aprobada sigue siendo planificación vigente. La coincidencia solo
        // se acepta si es única y también coinciden los días; las fechas por sí solas no bastan.
        plans = plans
            .Where(plan => plan.SolicitudId is not { } requestId
                           || !approvedRequestIds.Contains(requestId))
            .Where(plan => !approvedRequestKeys.TryGetValue(
                               (plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta),
                               out var matchedRequest)
                           || Math.Abs(plan.DiasPropuestos - matchedRequest.CalendarDays) > 0.01m)
            .ToList();

        var planById = plans.ToDictionary(plan => plan.Id);
        var purchases = await db.AcuerdosCompra
            .AsNoTracking()
            .Where(purchase => ids.Contains(purchase.EmployeeId))
            .ToListAsync(cancellationToken);
        var purchaseById = purchases.ToDictionary(purchase => purchase.Id);

        IReadOnlyList<VacationFractionationPersistedPolicy> persistedPolicies = [];
        IReadOnlyList<VacationFractionationPersistedAttribution> persistedAttributions = [];
        if (includePersistedMetadata || policyService is not null || attributionReader is not null
            || db.Database.CurrentTransaction is not null)
        {
            var policyRows = await db.VacationFractionationPolicies.AsNoTracking()
                .Where(row => ids.Contains(row.EmployeeId))
                .ToListAsync(cancellationToken);
            persistedPolicies = policyRows.Select(VacationFractionationPolicyService.Map).ToList();
            var attributionRows = await db.VacationFractionationAttributions.AsNoTracking()
                .Where(row => ids.Contains(row.EmployeeId))
                .ToListAsync(cancellationToken);
            persistedAttributions = attributionRows.Select(VacationFractionationAttributionReader.Map).ToList();
        }

        var policyByKey = persistedPolicies
            .GroupBy(policy => Key(policy.EmployeeId, policy.VinculoLaboralId, policy.EarningPeriodId))
            .ToDictionary(group => group.Key, group => group.OrderByDescending(policy => policy.AdoptedAt).First());
        var attributionByKey = persistedAttributions
            .GroupBy(attribution => Key(
                attribution.EmployeeId, attribution.VinculoLaboralId, attribution.EarningPeriodId))
            .ToDictionary(group => group.Key, group => (IReadOnlyList<VacationFractionationPersistedAttribution>)group.ToList());

        var expiredPolicy = expiredPolicyOverride
            ?? (expiredDaysPolicy?.GetForMonth(asOf) == ExpiredDaysPolicy.Freeze
                ? VacationExpiredPolicy.Freeze
                : VacationExpiredPolicy.Carry);

        var result = new List<VacationFractionationDiagnostic>();
        foreach (var row in diagnosticRows
                     .Where(row => row.IsCurrent
                                   && (string.Equals(row.BagType, VacationLedgerCategory.Legales, StringComparison.Ordinal)
                                       || string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal))
                                   && !string.IsNullOrWhiteSpace(row.Period))
                     .OrderBy(row => row.EmployeeId)
                     .ThenBy(row => row.VinculoLaboralId)
                     .ThenBy(row => row.Period))
        {
            var period = row.Period!;
            var vinculo = (row.VinculoLaboralId ?? string.Empty).Trim();
            var earningPeriodId = string.IsNullOrWhiteSpace(row.EarningPeriodId) ? period : row.EarningPeriodId!;
            var hasIdentity = !string.IsNullOrWhiteSpace(vinculo)
                              && !string.IsNullOrWhiteSpace(row.EarningPeriodId);
            var isConsolidated = row.PeriodEndDate is { } end && end < asOf;
            var isExpired = string.Equals(row.BagType, VacationLedgerCategory.LegalesVencidas, StringComparison.Ordinal)
                            || row.ExpiredDays > 0m
                            || row.MaxUseDate is { } maxUse && maxUse < asOf;
            var expiredBalance = row.ExpiredDays > 0m
                ? row.ExpiredDays
                : isExpired ? Math.Max(0m, row.PendingBalance) : 0m;

            var consumptions = effective
                .Where(item => item.EmployeeId == row.EmployeeId
                               && string.Equals((item.VinculoLaboralId ?? string.Empty).Trim(), vinculo, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(item.Period, period, StringComparison.OrdinalIgnoreCase))
                .GroupBy(item => item.VacationId)
                .Select(group =>
                {
                    var total = group.Sum(item => item.Days);
                    var request = requestById.GetValueOrDefault(group.Key);
                    var requestDays = request?.CalendarDays ?? total;
                    var complete = request is not null
                                   && group.All(item => string.Equals(item.Period, period, StringComparison.OrdinalIgnoreCase)
                                                        && string.Equals((item.VinculoLaboralId ?? string.Empty).Trim(), vinculo, StringComparison.OrdinalIgnoreCase))
                                   && Math.Abs(total - requestDays) <= 0.01m;
                    return new VacationFractionationConsumption(
                        group.Key,
                        vinculo,
                        earningPeriodId,
                        period,
                        total,
                        requestDays,
                        request?.StartDate ?? row.PeriodStartDate ?? asOf,
                        request?.EndDate ?? row.PeriodEndDate ?? asOf,
                        IsApproved: request is null || string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase),
                        IsExecuted: request is null || request.EndDate <= asOf,
                        IsReserved: false,
                        IsReversed: false,
                        IsCompleteInPeriod: complete);
                })
                .ToList();

            var periodReservations = BuildReservations(
                reservations.Where(reservation =>
                {
                    // En el último día solicitado la fuente de reservas aún incluye el día,
                    // aunque el goce efectivo ya está contabilizado en las asignaciones.
                    // Evita tratarlo simultáneamente como reserva y consumo ejecutado.
                    return !requestById.TryGetValue(reservation.VacationId, out var request)
                           || request.EndDate > asOf;
                }).ToList(), requestById, row.EmployeeId, vinculo, earningPeriodId, period,
                row.PeriodStartDate, row.PeriodEndDate, hasIdentity).ToList();

            var periodPlans = BuildPlans(
                plans, row.EmployeeId, vinculo, earningPeriodId, period,
                row.PeriodStartDate, row.PeriodEndDate, hasIdentity, requestById).ToList();

            policyByKey.TryGetValue(Key(row.EmployeeId, vinculo, earningPeriodId), out var persistedPolicy);

            if (attributionByKey.TryGetValue(Key(row.EmployeeId, vinculo, earningPeriodId), out var periodAttributions))
            {
                ApplyPersistedAttributions(
                    periodAttributions,
                    consumptions,
                    periodReservations,
                    periodPlans,
                    requestById,
                    planById,
                    purchaseById,
                    excludePlanId,
                    period);
            }

            var input = new VacationFractionationPeriodInput(
                row.EmployeeId,
                vinculo,
                earningPeriodId,
                period,
                row.PeriodStartDate ?? asOf,
                row.PeriodEndDate ?? asOf,
                asOf,
                cutoff,
                isConsolidated,
                !isConsolidated,
                IsExpired: isExpired,
                NominalEntitlement: employees.GetValueOrDefault(row.EmployeeId)?.DiasVacacionesAnuales ?? row.EarnedDays,
                RecognizedEntitlement: row.EarnedDays,
                AccountingTakenDays: row.TakenDays,
                CompensatedDays: Math.Max(0m, row.CompensatedDays - PurchaseDaysToExclude(
                    excludePurchaseId, purchaseById, row.EmployeeId, vinculo, earningPeriodId, period)),
                AdvancedDays: row.AdvancedDays,
                AccountingPendingBalance: row.PendingBalance,
                ExpiredBalance: expiredBalance,
                ExpiredPolicy: expiredPolicy,
                HasSufficientIdentity: hasIdentity,
                Consumptions: consumptions,
                Reservations: periodReservations,
                Planned: periodPlans,
                ExplicitPolicy: persistedPolicy?.Policy,
                ExplicitPolicyReason: persistedPolicy is null
                    ? null
                    : $"{persistedPolicy.Reason} (política {persistedPolicy.PolicyVersion}, adoptada {persistedPolicy.AdoptedAt:yyyy-MM-dd}).",
                CustomEntitlement: persistedPolicy?.SpecialEntitlement,
                PolicyAdoptedAt: persistedPolicy?.AdoptedAt);

            var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);
            diagnostic = diagnostic with
            {
                ExpirationDate = row.MaxUseDate,
                AdvancedDays = row.AdvancedDays,
                Reservations = periodReservations,
                Planned = periodPlans
            };
            result.Add(persistedPolicy is null
                ? diagnostic
                : diagnostic with { IsPolicyPersisted = true });
        }

        return VacationFractionationInventoryExport.ResolveDiagnosticIdentities(result)
            .Diagnostics.Values
            .OrderBy(row => row.EmployeeId)
            .ThenBy(row => row.VinculoLaboralId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.EarningPeriodId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<VacationFractionationDiagnostic?> FindAsync(
        int employeeId,
        string period,
        string? vinculoLaboralId,
        DateOnly asOf,
        DateOnly? transitionCutoff = null,
        int? excludePlanId = null,
        bool includePersistedMetadata = true,
        CancellationToken cancellationToken = default,
        int? excludeVacationId = null,
        int? excludePurchaseId = null)
    {
        var rows = await BuildAsync(
            [employeeId], asOf, transitionCutoff, excludePlanId, includePersistedMetadata,
            cancellationToken, excludeVacationId, excludePurchaseId);
        return rows.FirstOrDefault(row =>
            string.Equals(row.Period, period, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(vinculoLaboralId)
                || string.Equals(row.VinculoLaboralId, vinculoLaboralId.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<VacationFractionationSimulationResult?> SimulatePlanAsync(
        int employeeId,
        DateOnly startDate,
        DateOnly endDate,
        DateOnly asOf,
        int? excludePlanId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<int>? excludePlanIds = null)
    {
        if (employeeId <= 0 || endDate < startDate) return null;

        var diagnostics = await BuildAsync(
            [employeeId],
            asOf,
            transitionCutoff: null,
            excludePlanId: excludePlanId,
            includePersistedMetadata: true,
            cancellationToken: cancellationToken,
            excludePlanIds: excludePlanIds);

        var diagnostic = FindDiagnostic(diagnostics, startDate, endDate);

        if (diagnostic is null) return null;
        var days = endDate.DayNumber - startDate.DayNumber + 1;
        return VacationFractionationEngine.Simulate(diagnostic, days);
    }

    private static VacationFractionationDiagnostic? FindDiagnostic(
        IReadOnlyList<VacationFractionationDiagnostic> diagnostics,
        DateOnly startDate,
        DateOnly endDate) =>
        diagnostics.FirstOrDefault(row =>
            row.PeriodStart is { } periodStart
            && row.PeriodEnd is { } periodEnd
            && startDate >= periodStart
            && endDate <= periodEnd)
        ?? diagnostics.FirstOrDefault(row =>
            row.PeriodStart is { } periodStart
            && row.PeriodEnd is { } periodEnd
            && startDate >= periodStart
            && startDate <= periodEnd);

    public async Task<IReadOnlyList<VacationFractionationSimulationResult>> SimulatePlansAsync(
        int employeeId,
        IReadOnlyList<(DateOnly Start, DateOnly End)> ranges,
        DateOnly asOf,
        IReadOnlyCollection<int>? excludePlanIds = null,
        CancellationToken cancellationToken = default)
    {
        if (employeeId <= 0 || ranges.Count == 0 || ranges.Any(range => range.End < range.Start)) return [];
        var diagnostics = await BuildAsync(
            [employeeId], asOf, transitionCutoff: null,
            excludePlanId: excludePlanIds?.FirstOrDefault(), includePersistedMetadata: true,
            cancellationToken: cancellationToken, excludePlanIds: excludePlanIds);
        var perRange = new List<((DateOnly Start, DateOnly End) Range, VacationFractionationSimulationResult? Result)>(ranges.Count);
        foreach (var range in ranges)
        {
            var diagnostic = FindDiagnostic(diagnostics, range.Start, range.End);
            var days = range.End.DayNumber - range.Start.DayNumber + 1;
            var result = diagnostic is null
                ? null
                : VacationFractionationEngine.Simulate(diagnostic, days);
            perRange.Add((range, result));
        }
        var results = new List<VacationFractionationSimulationResult>();
        foreach (var group in perRange.Where(item => item.Result is not null)
                     .GroupBy(item => item.Result!.Diagnostic.Period))
        {
            var first = group.First();
            var days = group.Sum(item => item.Range.End.DayNumber - item.Range.Start.DayNumber + 1);
            results.Add(VacationFractionationEngine.Simulate(first.Result!.Diagnostic, days));
        }
        return results;
    }

    private static void ApplyPersistedAttributions(
        IReadOnlyList<VacationFractionationPersistedAttribution> rows,
        List<VacationFractionationConsumption> consumptions,
        List<VacationFractionationReservation> reservations,
        List<VacationFractionationPlanned> planned,
        IReadOnlyDictionary<int, VacationRequest> requests,
        IReadOnlyDictionary<int, VacationPlan> plans,
        IReadOnlyDictionary<int, AcuerdoCompra> purchases,
        int? excludePlanId,
        string period)
    {
        var valid = rows
            .Where(row => IsValidOrigin(row, requests, plans, purchases, excludePlanId, period))
            .ToList();

        foreach (var origin in valid.GroupBy(row => (row.OriginType, row.OriginId)))
        {
            var confirmed = origin.Where(row => row.Attribution == VacationFractionationAttribution.Confirmed).ToList();
            var inferred = origin.Where(row => row.Attribution == VacationFractionationAttribution.Inferred).ToList();
            var unresolved = origin.Where(row => row.Attribution == VacationFractionationAttribution.Unresolved).ToList();
            var effective = confirmed.Count > 0 ? confirmed : inferred.Count > 0 ? inferred : unresolved;
            var effectiveDays = effective.Sum(row => row.Days);

            if (effective.Count > 1
                && string.Equals(origin.Key.OriginType, VacationFractionationOriginType.Request, StringComparison.Ordinal))
            {
                var index = reservations.FindIndex(row => row.VacationId == origin.Key.OriginId);
                if (index >= 0 && Math.Abs(effectiveDays - reservations[index].Days) <= 0.01m)
                {
                    var raw = reservations[index];
                    reservations.RemoveAt(index);
                    for (var offset = 0; offset < effective.Count; offset++)
                    {
                        var attribution = effective[offset];
                        reservations.Insert(index + offset, raw with
                        {
                            Block = attribution.Block,
                            Days = attribution.Days,
                            Attribution = attribution.Attribution
                        });
                    }
                    continue;
                }
            }

            if (string.Equals(origin.Key.OriginType, VacationFractionationOriginType.Plan, StringComparison.Ordinal)
                && plans.ContainsKey(origin.Key.OriginId))
            {
                var matching = planned.Select((row, index) => (row, index))
                    .Where(item => item.row.VacationId == origin.Key.OriginId).ToList();
                var baselineDays = matching.Sum(item => item.row.Days);
                var attributedLegs = effective.SelectMany(row => MapPersistedPlanLegs(row, plans, period, requests)).ToList();
                if (Math.Abs(attributedLegs.Sum(row => row.Days) - effectiveDays) <= 0.01m
                    && (matching.Count == 0 || Math.Abs(effectiveDays - baselineDays) <= 0.01m))
                {
                    var insertionIndex = matching.Count > 0 ? matching[0].index : planned.Count;
                    foreach (var item in matching.OrderByDescending(item => item.index))
                        planned.RemoveAt(item.index);
                    planned.InsertRange(insertionIndex, attributedLegs);
                    continue;
                }
            }

            foreach (var attribution in effective)
            {
                if (string.Equals(attribution.OriginType, VacationFractionationOriginType.Request, StringComparison.Ordinal))
                {
                    var index = reservations.FindIndex(row => row.VacationId == attribution.OriginId);
                    if (index >= 0)
                    {
                        // Si la solicitud cambió de días, la atribución persistida deja de ser
                        // evidencia válida y no debe consumir el bloque anterior.
                        if (Math.Abs(effectiveDays - reservations[index].Days) > 0.01m) continue;
                        var raw = reservations[index];
                        var replacement = raw with
                        {
                            Block = attribution.Block,
                            Days = attribution.Days,
                            Attribution = attribution.Attribution
                        };
                        reservations[index] = replacement;
                    }
                    else
                    {
                        var consumptionIndex = consumptions.FindIndex(row => row.VacationId == attribution.OriginId);
                        if (consumptionIndex >= 0
                            && attribution.Attribution != VacationFractionationAttribution.Unresolved)
                        {
                            var raw = consumptions[consumptionIndex];
                            consumptions[consumptionIndex] = raw with
                            {
                                ConfirmedBlock = attribution.Block
                            };
                        }
                    }
                }
                else if (string.Equals(attribution.OriginType, VacationFractionationOriginType.Plan, StringComparison.Ordinal))
                {
                    var index = planned.FindIndex(row => row.VacationId == attribution.OriginId);
                    if (index >= 0)
                    {
                        if (Math.Abs(effectiveDays - planned[index].Days) > 0.01m) continue;
                        var raw = planned[index];
                        planned[index] = raw with
                        {
                            Block = attribution.Block,
                            Days = attribution.Days,
                            Attribution = attribution.Attribution
                        };
                    }
                }

                // Las compras ya están representadas por Compensadas del Ledger. La atribución
                // persistida es auditoría del bloque y no se suma como un segundo consumo.
            }
        }
    }

    private static IReadOnlyList<VacationFractionationPlanned> MapPersistedPlanLegs(
        VacationFractionationPersistedAttribution attribution,
        IReadOnlyDictionary<int, VacationPlan> plans,
        string period,
        IReadOnlyDictionary<int, VacationRequest> requests)
    {
        if (!plans.TryGetValue(attribution.OriginId, out var plan)) return [];
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(attribution.EvidenceJson ?? "[]");
            if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return [];
            var result = new List<VacationFractionationPlanned>();
            foreach (var leg in json.RootElement.EnumerateArray())
            {
                if (!leg.TryGetProperty("startDate", out var startValue)
                    || !leg.TryGetProperty("endDate", out var endValue)
                    || !leg.TryGetProperty("days", out var daysValue)
                    || !DateOnly.TryParse(startValue.GetString(), out var start)
                    || !DateOnly.TryParse(endValue.GetString(), out var end)
                    || !daysValue.TryGetDecimal(out var days)
                    || end < start || end.DayNumber - start.DayNumber + 1 != days)
                    continue;
                result.Add(new VacationFractionationPlanned(
                    plan.Id, attribution.VinculoLaboralId, attribution.EarningPeriodId, period,
                    attribution.Block, days, start, end, attribution.Attribution,
                    HasCompleteIdentity: true, IsContinuous: true, IsCompleteInPeriod: true,
                    LinkedRequestStatus: plan.SolicitudId is { } requestId
                        ? requests.GetValueOrDefault(requestId)?.Status
                        : null));
            }
            return result;
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static bool IsValidOrigin(
        VacationFractionationPersistedAttribution attribution,
        IReadOnlyDictionary<int, VacationRequest> requests,
        IReadOnlyDictionary<int, VacationPlan> plans,
        IReadOnlyDictionary<int, AcuerdoCompra> purchases,
        int? excludePlanId,
        string period)
    {
        if (string.Equals(attribution.OriginType, VacationFractionationOriginType.Request, StringComparison.Ordinal))
        {
            return requests.TryGetValue(attribution.OriginId, out var request)
                   && IsApprovedRequest(request);
        }

        if (string.Equals(attribution.OriginType, VacationFractionationOriginType.Plan, StringComparison.Ordinal))
        {
            if (!plans.TryGetValue(attribution.OriginId, out var plan)
                || plan.DeletedAt is not null
                || plan.Id == excludePlanId)
            {
                return false;
            }

            if (plan.SolicitudId is { } requestId
                && requests.TryGetValue(requestId, out var linkedRequest)
                && IsApprovedRequest(linkedRequest))
            {
                return false;
            }

            return true;
        }

        if (string.Equals(attribution.OriginType, VacationFractionationOriginType.Purchase, StringComparison.Ordinal))
        {
            return purchases.TryGetValue(attribution.OriginId, out var purchase)
                   && purchase.DocumentoFirmado
                   && !string.Equals(purchase.Estado, "Anulado", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(purchase.PeriodoComprado, period, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static (int EmployeeId, string Vinculo, string EarningPeriod) Key(
        int employeeId,
        string? vinculoLaboralId,
        string? earningPeriodId) =>
        (employeeId,
            (vinculoLaboralId ?? string.Empty).Trim().ToUpperInvariant(),
            (earningPeriodId ?? string.Empty).Trim().ToUpperInvariant());

    private static decimal PurchaseDaysToExclude(
        int? purchaseId,
        IReadOnlyDictionary<int, AcuerdoCompra> purchases,
        int employeeId,
        string vinculo,
        string earningPeriodId,
        string period)
    {
        if (purchaseId is not { } id || !purchases.TryGetValue(id, out var purchase)
            || purchase.EmployeeId != employeeId || !purchase.DocumentoFirmado
            || string.Equals(purchase.Estado, "Anulado", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(purchase.PeriodoComprado, period, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(purchase.VinculoLaboralId)
                && !string.Equals(purchase.VinculoLaboralId.Trim(), vinculo, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(purchase.EarningPeriodId)
                && !string.Equals(purchase.EarningPeriodId.Trim(), earningPeriodId, StringComparison.OrdinalIgnoreCase)))
            return 0m;
        return Math.Max(0m, purchase.DiasComprados);
    }

    private static IReadOnlyList<VacationFractionationReservation> BuildReservations(        IReadOnlyList<VacationReservationDay> reservations,
        IReadOnlyDictionary<int, VacationRequest> requests,
        int employeeId,
        string vinculo,
        string earningPeriodId,
        string period,
        DateOnly? periodStart,
        DateOnly? periodEnd,
        bool hasIdentity)
    {
        var result = new List<VacationFractionationReservation>();
        foreach (var group in reservations
                     .Where(row => row.EmployeeId == employeeId
                                   && string.Equals((row.VinculoLaboralId ?? string.Empty).Trim(), vinculo, StringComparison.OrdinalIgnoreCase)
                                   && IsWithinPeriod(row.Date, periodStart, periodEnd))
                     .GroupBy(row => row.VacationId))
        {
            var ordered = group.OrderBy(row => row.Date).ToList();
            var start = ordered[0].Date;
            var end = ordered[^1].Date;
            var days = ordered.Sum(row => row.Days);
            var request = requests.GetValueOrDefault(group.Key);
            var continuous = ordered.Count == end.DayNumber - start.DayNumber + 1;
            var completeInPeriod = hasIdentity
                                   && continuous
                                   && request is not null
                                   && Math.Abs(days - request.CalendarDays) <= 0.01m
                                   && request.StartDate >= (periodStart ?? DateOnly.MinValue)
                                   && request.EndDate <= (periodEnd ?? DateOnly.MaxValue);
            result.Add(new VacationFractionationReservation(
                group.Key,
                vinculo,
                earningPeriodId,
                period,
                InferBlock(days),
                days,
                start,
                end,
                VacationFractionationAttribution.Inferred,
                hasIdentity,
                continuous,
                completeInPeriod));
        }

        return result;
    }

    private static IReadOnlyList<VacationFractionationPlanned> BuildPlans(
        IReadOnlyList<VacationPlan> plans,
        int employeeId,
        string vinculo,
        string earningPeriodId,
        string period,
        DateOnly? periodStart,
        DateOnly? periodEnd,
        bool hasIdentity,
        IReadOnlyDictionary<int, VacationRequest> requests)
    {
        return plans
            .Where(plan => plan.EmployeeId == employeeId
                           && (periodStart is null || plan.FechaInicioPropuesta >= periodStart)
                           && (periodEnd is null || plan.FechaFinPropuesta <= periodEnd))
            .Select(plan =>
            {
                var days = plan.DiasPropuestos;
                var continuous = Math.Abs(days - (plan.FechaFinPropuesta.DayNumber
                                                  - plan.FechaInicioPropuesta.DayNumber + 1)) <= 0.01m;
                return new VacationFractionationPlanned(
                    plan.Id,
                    vinculo,
                    earningPeriodId,
                    period,
                    InferBlock(days),
                    days,
                    plan.FechaInicioPropuesta,
                    plan.FechaFinPropuesta,
                    VacationFractionationAttribution.Inferred,
                    hasIdentity,
                    continuous,
                    hasIdentity && continuous,
                    LinkedRequestStatus: plan.SolicitudId is { } requestId
                        ? requests.GetValueOrDefault(requestId)?.Status
                        : null);
            })
            .ToList();
    }

    private static VacationFractionationBlock InferBlock(decimal days) =>
        days == 7m
            ? VacationFractionationBlock.Fixed7
            : days == 8m
                ? VacationFractionationBlock.Fixed8
                : VacationFractionationBlock.Flexible;

    private static bool IsWithinPeriod(DateOnly date, DateOnly? start, DateOnly? end) =>
        (start is null || date >= start)
        && (end is null || date <= end);

    private static bool IsApprovedRequest(VacationRequest request) =>
        request.RequiereAuditoria != true
        && string.Equals(request.Status, "approved", StringComparison.OrdinalIgnoreCase);
}
