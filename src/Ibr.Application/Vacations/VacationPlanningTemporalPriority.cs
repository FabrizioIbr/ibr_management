using Ibr.Application.Vacations.Fractionation;

namespace Ibr.Application.Vacations;

/// <summary>
/// Regla de prioridad de planificación sobre los diagnósticos oficiales y sus compromisos
/// efectivos. No calcula saldos ni altera las políticas contables.
/// </summary>
public static class VacationPlanningTemporalPriority
{
    private const decimal Tolerance = 0.00005m;

    public static VacationPlanningTemporalAssessment Evaluate(
        DateOnly asOf,
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<VacationFractionationDiagnostic> periods,
        IReadOnlyList<VacationPlanningAllocationLeg>? allocation)
    {
        var legs = allocation ?? [];
        var consumedPeriods = legs
            .Select(leg => leg.Period)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var contexts = new List<string>();
        var projectedPeriods = periods
            .Where(period => period.IsInAccrual
                             && period.ProjectedAvailability > Tolerance
                             && period.PeriodEnd is { } periodEnd
                             && endDate >= periodEnd)
            .Select(period => period.Period)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (projectedPeriods.Count > 0)
            contexts.Add($"Posible disponibilidad proyectada en {string.Join(", ", projectedPeriods)}; sujeta a consolidación futura.");

        var eligiblePeriods = periods
            .Where(period => period.ExpirationDate is { } expiration
                             && expiration >= asOf
                             && period.IsAvailableForPlanning
                             && period.PlanifiableBalance > Tolerance)
            .GroupBy(period => (Link: Normalize(period.VinculoLaboralId), Earning: Normalize(period.EarningPeriodId)))
            .Select(group => group.OrderBy(period => period.ExpirationDate).First())
            .OrderBy(period => period.ExpirationDate)
            .ThenBy(period => period.PeriodStart)
            .ToList();

        foreach (var period in eligiblePeriods)
        {
            var expiration = period.ExpirationDate!.Value;
            var existing = EffectiveCommitments(period)
                .Where(row => row.EndDate >= asOf)
                .ToList();
            var coveredBeforeExpiry = Math.Min(period.PlanifiableBalance,
                existing.Sum(row => DaysCoveredThrough(row.StartDate, row.EndDate, row.Days, expiration)));
            var outstanding = Math.Max(0m, period.PlanifiableBalance - coveredBeforeExpiry);
            if (outstanding <= Tolerance) continue;

            var candidateLegs = legs.Where(leg =>
                string.Equals(leg.VinculoLaboralId, period.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(leg.EarningPeriodId, period.EarningPeriodId, StringComparison.OrdinalIgnoreCase));
            var candidateCoverage = candidateLegs.Sum(leg => DaysCoveredThrough(
                leg.StartDate, leg.EndDate, leg.Days, expiration));
            if (period.ExpiredPolicy == VacationExpiredPolicy.Carry
                && candidateLegs.Any(leg => leg.StartDate > expiration))
            {
                contexts.Add(
                    $"Est\u00E1s programando vacaciones para regularizar d\u00EDas pendientes del per\u00EDodo {period.Period}, cuyo vencimiento es el {expiration:dd/MM/yyyy}.");
                continue;
            }
            var outstandingAfterCandidate = Math.Max(0m, outstanding - candidateCoverage);
            if (endDate <= expiration || outstandingAfterCandidate <= Tolerance)
            {
                if (candidateCoverage > Tolerance)
                    contexts.Add($"Esta planificación cubrirá primero el período {period.Period}, que vence el {expiration:dd/MM/yyyy}.");
                continue;
            }

            var message = $"Primero debes planificar los {FormatDays(outstandingAfterCandidate)} días del período {period.Period} que vencen el {expiration:dd/MM/yyyy}.";
            var occupied = periods.SelectMany(OccupiedIntervals)
                .Where(range => range.End >= asOf && range.Start <= expiration)
                .Select(range => Clip(range.Start, range.End, asOf, expiration))
                .Where(range => range is not null)
                .Select(range => range!.Value)
                .Distinct()
                .ToList();
            if (Clip(startDate, endDate, asOf, expiration) is { } selectedRange)
                occupied.Add(selectedRange);
            var possibleCalendarDays = Math.Max(0, expiration.DayNumber - asOf.DayNumber + 1 - UnionDays(occupied));

            if (outstandingAfterCandidate > possibleCalendarDays + Tolerance)
            {
                return new VacationPlanningTemporalAssessment(
                    VacationPlanningTemporalState.ReviewRequired,
                    IsAllowed: false,
                    RequiresReview: true,
                    $"No quedan suficientes días calendario para cubrir el saldo del período {period.Period} antes del vencimiento. Requiere revisión de Remuneraciones.",
                    contexts,
                    consumedPeriods,
                    projectedPeriods);
            }

            return new VacationPlanningTemporalAssessment(
                VacationPlanningTemporalState.CoveragePriority,
                IsAllowed: false,
                RequiresReview: false,
                message,
                contexts,
                consumedPeriods,
                projectedPeriods);
        }

        if (periods.Any(period => period.FunctionalState == VacationFractionationFunctionalState.ExpiredCarry)
            && legs.Any(leg => periods.Any(period => Matches(period, leg)
                                                    && period.FunctionalState == VacationFractionationFunctionalState.ExpiredCarry)))
            contexts.Add("Esta planificación utilizará primero tu saldo vencido.");

        if (periods.Any(period => period.FunctionalState == VacationFractionationFunctionalState.ExpiredFreeze)
            && legs.Any(leg => periods.Any(period => Matches(period, leg)
                                                    && period.FunctionalState != VacationFractionationFunctionalState.ExpiredFreeze)))
            contexts.Add("Tienes saldo vencido protegido. Esta planificación utilizará otros derechos disponibles.");

        return new VacationPlanningTemporalAssessment(
            projectedPeriods.Count > 0 ? VacationPlanningTemporalState.Projected : VacationPlanningTemporalState.Available,
            IsAllowed: true,
            RequiresReview: false,
            Message: null,
            ContextMessages: contexts.Distinct(StringComparer.Ordinal).ToList(),
            ConsumedPeriods: consumedPeriods,
            ProjectedPeriods: projectedPeriods);
    }

    private static IReadOnlyList<Commitment> EffectiveCommitments(VacationFractionationDiagnostic period)
    {
        var planned = (period.Planned ?? [])
            .Where(IsEffective)
            .Select(row => new Commitment(row.VacationId, row.StartDate, row.EndDate, row.Days));
        var reserved = (period.Reservations ?? [])
            .Where(IsEffective)
            .Select(row => new Commitment(row.VacationId, row.StartDate, row.EndDate, row.Days));

        return planned.Concat(reserved)
            .GroupBy(row => (row.Id, row.Start, row.End))
            .Select(group => group.OrderByDescending(row => row.Days).First())
            .ToList();
    }

    private static IEnumerable<(DateOnly Start, DateOnly End)> OccupiedIntervals(
        VacationFractionationDiagnostic period)
    {
        foreach (var row in (period.Planned ?? []).Where(IsOccupied))
            yield return (row.StartDate, row.EndDate);
        foreach (var row in (period.Reservations ?? []).Where(IsOccupied))
            yield return (row.StartDate, row.EndDate);
    }

    private static bool IsEffective(VacationFractionationPlanned row) =>
        row.HasCompleteIdentity && row.IsContinuous && row.IsCompleteInPeriod
        && row.Block != VacationFractionationBlock.Unclassified && row.Days > 0m;

    private static bool IsEffective(VacationFractionationReservation row) =>
        row.HasCompleteIdentity && row.IsContinuous && row.IsCompleteInPeriod
        && row.Block != VacationFractionationBlock.Unclassified && row.Days > 0m;

    private static bool IsOccupied(VacationFractionationPlanned row) =>
        row.HasCompleteIdentity && row.IsContinuous && row.IsCompleteInPeriod && row.Days > 0m;

    private static bool IsOccupied(VacationFractionationReservation row) =>
        row.HasCompleteIdentity && row.IsContinuous && row.IsCompleteInPeriod && row.Days > 0m;

    private static int DaysThrough(DateOnly start, DateOnly end, DateOnly expiration)
    {
        if (start > expiration || end < start) return 0;
        var inclusiveEnd = end < expiration ? end : expiration;
        return inclusiveEnd.DayNumber - start.DayNumber + 1;
    }

    private static decimal DaysCoveredThrough(DateOnly start, DateOnly end, decimal attributedDays, DateOnly expiration)
    {
        if (end <= expiration) return attributedDays;
        return Math.Min(attributedDays, DaysThrough(start, end, expiration));
    }

    private static (DateOnly Start, DateOnly End)? Clip(
        DateOnly start,
        DateOnly end,
        DateOnly minimum,
        DateOnly maximum)
    {
        if (end < minimum || start > maximum || end < start) return null;
        return (start < minimum ? minimum : start, end > maximum ? maximum : end);
    }

    private static int UnionDays(IReadOnlyList<(DateOnly Start, DateOnly End)> ranges)
    {
        var ordered = ranges.OrderBy(range => range.Start).ThenBy(range => range.End).ToList();
        if (ordered.Count == 0) return 0;
        var total = 0;
        var start = ordered[0].Start;
        var end = ordered[0].End;
        foreach (var next in ordered.Skip(1))
        {
            if (next.Start <= end.AddDays(1))
            {
                if (next.End > end) end = next.End;
                continue;
            }
            total += end.DayNumber - start.DayNumber + 1;
            start = next.Start;
            end = next.End;
        }
        return total + end.DayNumber - start.DayNumber + 1;
    }

    private static bool Matches(VacationFractionationDiagnostic period, VacationPlanningAllocationLeg leg) =>
        string.Equals(period.VinculoLaboralId, leg.VinculoLaboralId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(period.EarningPeriodId, leg.EarningPeriodId, StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string value) => value.Trim().ToUpperInvariant();

    private static string FormatDays(decimal days) => days.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Commitment(int Id, DateOnly Start, DateOnly End, decimal Days)
    {
        public DateOnly StartDate => Start;
        public DateOnly EndDate => End;
    }
}
