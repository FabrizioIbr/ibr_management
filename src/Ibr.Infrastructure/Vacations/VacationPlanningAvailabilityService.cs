using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Infrastructure.Persistence;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Compone la disponibilidad C4 y las simulaciones 7-8-15 existentes. No persiste asignaciones.
/// </summary>
public sealed class VacationPlanningAvailabilityService(VacationFractionationService fractionation)
{
    public async Task<VacationPlanningAvailabilityDto> SimulateAsync(
        IbrDbContext db,
        int employeeId,
        DateOnly startDate,
        DateOnly endDate,
        DateOnly asOf,
        IReadOnlyCollection<int>? excludePlanIds = null,
        CancellationToken cancellationToken = default,
        int? excludeVacationId = null)
    {
        var requestedDays = endDate < startDate ? 0 : endDate.DayNumber - startDate.DayNumber + 1;
        var periods = await fractionation.BuildAsync(
            db, [employeeId], asOf, includePersistedMetadata: true,
            cancellationToken: cancellationToken, excludeVacationId: excludeVacationId,
            excludePlanIds: excludePlanIds);
        return SimulateCore(employeeId, startDate, endDate, asOf, requestedDays, periods);
    }

    public async Task<VacationPlanningAvailabilityDto> SimulateAsync(
        int employeeId,
        DateOnly startDate,
        DateOnly endDate,
        DateOnly asOf,
        IReadOnlyCollection<int>? excludePlanIds = null,
        CancellationToken cancellationToken = default,
        int? excludeVacationId = null)
    {
        var requestedDays = endDate < startDate ? 0 : endDate.DayNumber - startDate.DayNumber + 1;
        var periods = await fractionation.BuildAsync(
            [employeeId], asOf, cancellationToken: cancellationToken, excludeVacationId: excludeVacationId, excludePlanIds: excludePlanIds);
        return SimulateCore(employeeId, startDate, endDate, asOf, requestedDays, periods);
    }

    private static VacationPlanningAvailabilityDto SimulateCore(
        int employeeId,
        DateOnly startDate,
        DateOnly endDate,
        DateOnly asOf,
        int requestedDays,
        IReadOnlyList<VacationFractionationDiagnostic> periods)
    {
        var eligible = periods
            .Where(period => period.IsAvailableForPlanning && period.ExecutableDaysAvailable > 0)
            .OrderBy(period => period.ExpirationDate ?? DateOnly.MaxValue)
            .ThenBy(period => period.PeriodStart ?? DateOnly.MaxValue)
            .ThenBy(period => period.PeriodEnd ?? DateOnly.MaxValue)
            .ThenBy(period => period.EarningPeriodId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var availableDays = eligible.Sum(period => period.ExecutableDaysAvailable);
        var allocations = new List<(VacationFractionationDiagnostic Period, int Days,
            IReadOnlyList<VacationFractionationDistribution> Distributions)>();
        var remaining = requestedDays;

        foreach (var period in eligible)
        {
            if (remaining <= 0) break;
            var candidateDays = Math.Min(remaining, period.ExecutableDaysAvailable);
            VacationFractionationSimulationResult? simulation = null;
            while (candidateDays > 0)
            {
                simulation = VacationFractionationEngine.Simulate(period, candidateDays);
                if (simulation.HasValidDistribution) break;
                candidateDays--;
            }

            if (candidateDays <= 0 || simulation is null || !simulation.HasValidDistribution) continue;
            var distributions = simulation.ValidDistributions;
            if (candidateDays == 15
                && period.Policy == VacationFractionationPolicy.FixedFlexible7815
                && period.Fixed7.Pending == 7m
                && period.Fixed8.Pending == 8m
                && period.Flexible.Pending >= 15m)
            {
                distributions = distributions.Where(distribution =>
                    (distribution.Legs.Sum(leg => leg.Days) == 15
                     && distribution.Legs.All(leg => leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8))
                    || (distribution.Legs.Count == 1
                        && distribution.Legs[0].Block == VacationFractionationBlock.Flexible
                        && distribution.Legs[0].Days == 15)).ToList();
            }
            allocations.Add((period, candidateDays, distributions));
            remaining -= candidateDays;
        }

        var alternatives = new List<VacationPlanningAllocationAlternative>
        {
            new([], string.Empty, periods)
        };
        var dayOffset = 0;
        foreach (var allocation in allocations)
        {
            var next = new List<VacationPlanningAllocationAlternative>();
            foreach (var previous in alternatives)
            foreach (var distribution in allocation.Distributions)
            {
                var legs = distribution.Legs.Select(leg => new VacationPlanningAllocationLeg(
                    allocation.Period.Period,
                    allocation.Period.VinculoLaboralId,
                    allocation.Period.EarningPeriodId,
                    distribution.Policy,
                    leg.Block,
                    leg.Days,
                    startDate.AddDays(dayOffset + leg.FromDay - 1),
                    startDate.AddDays(dayOffset + leg.ToDay - 1))).ToList();
                var combined = previous.Legs.Concat(legs).ToList();
                var rationale = string.Join("; ", new[] { previous.Rationale, distribution.Rationale }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                next.Add(new VacationPlanningAllocationAlternative(
                    combined, rationale, ProjectAfter(periods, combined)));
            }
            alternatives = next;
            dayOffset += allocation.Days;
        }

        if (requestedDays == 0 || remaining > 0) alternatives = [];
        var temporalAlternatives = alternatives.Select(alternative => alternative with
        {
            TemporalAssessment = VacationPlanningTemporalPriority.Evaluate(
                asOf, startDate, endDate, periods, alternative.Legs)
        }).ToList();
        var blockedTemporal = temporalAlternatives.FirstOrDefault(alternative =>
            !alternative.TemporalAssessment!.IsAllowed)?.TemporalAssessment;
        alternatives = temporalAlternatives
            .Where(alternative => alternative.TemporalAssessment!.IsAllowed)
            .ToList();
        var rejection = requestedDays == 0
            ? "El rango de fechas solicitado no es válido."
            : remaining > 0
                ? $"El colaborador únicamente dispone de {requestedDays - remaining} días de vacaciones para planificar."
                : alternatives.Count == 0 ? blockedTemporal?.Message : null;
        var temporalAssessment = alternatives.FirstOrDefault()?.TemporalAssessment ?? blockedTemporal
            ?? VacationPlanningTemporalPriority.Evaluate(asOf, startDate, endDate, periods, null);
        var projectedNames = temporalAssessment.ProjectedPeriods;
        var projectedLimitation = projectedNames.Count > 0
            ? $" Hay derechos proyectados en {string.Join(", ", projectedNames)}; su disponibilidad no puede comprometerse antes de su consolidacion."
            : string.Empty;
        if (requestedDays > 0 && remaining > 0 && projectedNames.Count > 0 && temporalAssessment.Message is null)
            rejection += projectedLimitation;

        return new VacationPlanningAvailabilityDto(
            employeeId,
            asOf,
            startDate,
            endDate,
            requestedDays,
            availableDays,
            remaining == 0 && requestedDays > 0 && alternatives.Count > 0,
            rejection,
            periods,
            alternatives,
            TemporalAssessment: temporalAssessment);
    }
    private static IReadOnlyList<VacationFractionationDiagnostic> ProjectAfter(
        IReadOnlyList<VacationFractionationDiagnostic> periods,
        IReadOnlyList<VacationPlanningAllocationLeg> legs) => periods.Select(period =>
    {
        var periodLegs = legs.Where(leg =>
            string.Equals(leg.VinculoLaboralId, period.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(leg.EarningPeriodId, period.EarningPeriodId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (periodLegs.Count == 0) return period;

        var fixed7 = ProjectBlock(period.Fixed7, periodLegs, VacationFractionationBlock.Fixed7);
        var fixed8 = ProjectBlock(period.Fixed8, periodLegs, VacationFractionationBlock.Fixed8);
        var flexible = ProjectBlock(period.Flexible, periodLegs, VacationFractionationBlock.Flexible);
        var days = periodLegs.Sum(leg => leg.Days);
        var authorizedAfter = Math.Max(0m, period.AuthorizedAvailability - days);
        return period with
        {
            Fixed7 = fixed7,
            Fixed8 = fixed8,
            Flexible = flexible,
            PlanifiableBalance = Math.Max(0m, period.PlanifiableBalance - days),
            AuthorizedAvailability = authorizedAfter,
            ExecutableDaysAvailable = decimal.ToInt32(decimal.Truncate(authorizedAfter)),
            EffectiveCommitments = period.EffectiveCommitments + days,
        };
    }).ToList();

    private static VacationFractionationBlockState ProjectBlock(
        VacationFractionationBlockState state,
        IReadOnlyList<VacationPlanningAllocationLeg> legs,
        VacationFractionationBlock block)
    {
        var days = legs.Where(leg => leg.Block == block).Sum(leg => leg.Days);
        return state with
        {
            Planned = state.Planned + days,
            Pending = Math.Max(0m, state.Pending - days),
            InferredPlanned = state.InferredPlanned + days,
        };
    }
}
