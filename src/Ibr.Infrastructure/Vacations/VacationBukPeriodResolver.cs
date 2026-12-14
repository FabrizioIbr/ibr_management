using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Resuelve filas anuales de Buk al período contractual usando la regla de apertura/cierre V2:
/// inicio dentro de ±1 día del aniversario y, cuando Buk informa fin, fin dentro de ±1 día del
/// cierre contractual. Si esa identidad exacta no aplica, acepta una ventana anual cuya mayoría
/// (>50 % de sus días) cae en un único período contractual: cubre fechas desplazadas y tramos
/// divididos sin ampliar tolerancias de fechas. Las ventanas anuales anteriores al primer vínculo
/// se identifican como evidencia histórica de un vínculo previo, no como derecho del vínculo actual.
/// </summary>
public static class VacationBukPeriodResolver
{
    public static bool IsAnnualLegal(
        int? definitionId,
        bool isProportional,
        bool compensated,
        decimal earnedDays,
        IReadOnlyDictionary<int, VacationDefinition> definitions)
    {
        if (earnedDays <= 0m || isProportional || compensated) return false;

        var definition = definitionId is { } id ? definitions.GetValueOrDefault(id) : null;
        var bag = BukDefinitionBag.Of(definitionId, isProportional, definition);
        if (!string.Equals(bag, BukDefinitionBag.Legales, StringComparison.Ordinal)) return false;

        // Las filas legacy sin definición siguen siendo evidencia legal (comportamiento previo).
        if (definitionId is null) return true;

        var policy = VacationPolicyResolver.ResolveDefinition(definition, definitionId);
        return policy.IsAnnualOrdinary
               && policy.Status is not (VacationPolicyStatus.NotAnnual
                                        or VacationPolicyStatus.Administrative
                                        or VacationPolicyStatus.Unknown);
    }

    public static IReadOnlyList<VacationBukPeriodMatch> FindMatches(
        DateOnly bukStart,
        DateOnly? bukEnd,
        IReadOnlyList<VacationLaborLink> links,
        string? expectedVinculoLaboralId = null,
        string? expectedEarningPeriodId = null)
    {
        ArgumentNullException.ThrowIfNull(links);
        var matches = new List<VacationBukPeriodMatch>();
        foreach (var link in links)
        {
            if (!string.IsNullOrWhiteSpace(expectedVinculoLaboralId)
                && !Same(link.VinculoLaboralId, expectedVinculoLaboralId))
                continue;

            var generated = VacationPeriodResolver.Generate(link.HireDate,
                bukEnd is { } end && end > bukStart ? end : bukStart, extraFuture: 1);
            foreach (var period in generated)
            {
                if (!string.IsNullOrWhiteSpace(expectedEarningPeriodId)
                    && !Same(period.Label, expectedEarningPeriodId))
                    continue;
                if (period.End < link.HireDate
                    || (link.TerminationDate is { } termination && period.Start > termination))
                    continue;
                if (!VacationAnnualWindowMatcher.Matches(bukStart, bukEnd, period))
                    continue;

                matches.Add(new VacationBukPeriodMatch(link, period));
            }
        }

        var strict = matches
            .DistinctBy(match => (match.Link.VinculoLaboralId.ToUpperInvariant(), match.Period.Label))
            .ToList();
        if (strict.Count > 0) return strict;

        return FindMajorityOverlapMatches(bukStart, bukEnd, links,
                expectedVinculoLaboralId, expectedEarningPeriodId)
            .DistinctBy(match => (match.Link.VinculoLaboralId.ToUpperInvariant(), match.Period.Label))
            .ToList();
    }

    /// <summary>
    /// Ventana anual de Buk que termina antes del primer vínculo conocido: es evidencia de un
    /// vínculo histórico anterior, no un derecho del vínculo actual. No se amplía a períodos
    /// actuales ni se usa para crear saldos.
    /// </summary>
    public static bool IsHistoricalPriorWindow(
        DateOnly bukStart,
        DateOnly? bukEnd,
        IReadOnlyList<VacationLaborLink> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        if (links.Count == 0) return false;
        var end = bukEnd ?? bukStart.AddYears(1).AddDays(-1);
        if (end < bukStart) return false;
        var bukLength = VacationAnnualWindowMatcher.DaysInclusive(bukStart, end);
        if (!VacationAnnualWindowMatcher.IsAnnualLength(bukLength)) return false;
        return links.All(link => end < link.HireDate);
    }

    private static IReadOnlyList<VacationBukPeriodMatch> FindMajorityOverlapMatches(
        DateOnly bukStart,
        DateOnly? bukEnd,
        IReadOnlyList<VacationLaborLink> links,
        string? expectedVinculoLaboralId,
        string? expectedEarningPeriodId)
    {
        var end = bukEnd ?? bukStart.AddYears(1).AddDays(-1);
        if (end < bukStart) return [];
        var bukLength = VacationAnnualWindowMatcher.DaysInclusive(bukStart, end);
        if (!VacationAnnualWindowMatcher.IsAnnualLength(bukLength)) return [];

        var matches = new List<VacationBukPeriodMatch>();
        foreach (var link in links)
        {
            if (!string.IsNullOrWhiteSpace(expectedVinculoLaboralId)
                && !Same(link.VinculoLaboralId, expectedVinculoLaboralId))
                continue;

            var generated = VacationPeriodResolver.Generate(link.HireDate, end, extraFuture: 1);
            foreach (var period in generated)
            {
                if (!string.IsNullOrWhiteSpace(expectedEarningPeriodId)
                    && !Same(period.Label, expectedEarningPeriodId))
                    continue;
                if (period.End < link.HireDate
                    || (link.TerminationDate is { } termination && period.Start > termination))
                    continue;
                var overlapStart = period.Start > bukStart ? period.Start : bukStart;
                var overlapEnd = period.End < end ? period.End : end;
                if (overlapEnd < overlapStart) continue;
                var startDifference = Math.Abs(period.Start.DayNumber - bukStart.DayNumber);
                var endDifference = Math.Abs(period.End.DayNumber - end.DayNumber);
                // Un desfase de hasta 2 días en alguno de los bordes es una ventana de
                // aniversario mal fechada, no un período desplazado: no se tolera.
                if (startDifference <= 2 || endDifference <= 2) continue;
                var overlap = VacationAnnualWindowMatcher.DaysInclusive(overlapStart, overlapEnd);
                if (overlap * 2L <= bukLength) continue;

                matches.Add(new VacationBukPeriodMatch(link, period));
            }
        }

        return matches;
    }

    public static VacationLaborPeriod? ResolveContractPeriod(VacationLaborLink link, string earningPeriodId)
    {
        ArgumentNullException.ThrowIfNull(link);
        var parts = earningPeriodId.Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var startYear)
            || !int.TryParse(parts[1], out var endYear) || endYear != startYear + 1)
            return null;

        var anniversary = link.HireDate.AddYears(startYear - link.HireDate.Year);
        return VacationPeriodResolver.Resolve(anniversary, link.HireDate) is { } period
               && Same(period.Label, earningPeriodId)
            ? period
            : null;
    }

    private static bool Same(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
}

public sealed record VacationBukPeriodMatch(VacationLaborLink Link, VacationLaborPeriod Period);
