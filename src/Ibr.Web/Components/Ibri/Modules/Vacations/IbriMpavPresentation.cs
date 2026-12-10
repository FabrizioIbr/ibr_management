using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Mpav;

namespace Ibr.Web.Components.Ibri.Modules.Vacations;

/// <summary>Preferencia de descanso del aprobador. Solo orienta la presentacion de alternativas validas.</summary>
public enum IbriMpavPreference
{
    Best = 0,
    CompleteRest = 1,
    Flexible = 2
}

/// <summary>Utilidades puras de presentacion del asesor MPAV. No calcula saldos contables.</summary>
public static class IbriMpavPresentation
{
    public static string Label(IbriMpavPreference preference) => preference switch
    {
        IbriMpavPreference.CompleteRest => "Priorizar un descanso completo",
        IbriMpavPreference.Flexible => "Priorizar días flexibles",
        _ => "Mejor alternativa disponible"
    };

    public static VacationFractionationDistribution? Select(
        MpavMonthlyAdvice? advice, IbriMpavPreference preference)
    {
        if (advice is null || advice.ValidDistributions.Count == 0) return null;

        if (preference == IbriMpavPreference.Best) return advice.ValidDistributions[0];

        return preference switch
        {
            IbriMpavPreference.CompleteRest => advice.ValidDistributions
                .OrderByDescending(distribution => distribution.Legs
                    .Where(leg => leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8)
                    .Sum(leg => leg.Days))
                .ThenByDescending(distribution => distribution.Legs.Count == 0 ? 0 : distribution.Legs.Max(leg => leg.Days))
                .ThenBy(distribution => distribution.Legs.Count)
                .First(),
            IbriMpavPreference.Flexible => advice.ValidDistributions
                .OrderByDescending(distribution => distribution.Legs
                    .Where(leg => leg.Block == VacationFractionationBlock.Flexible)
                    .Sum(leg => leg.Days))
                .ThenByDescending(distribution => distribution.TotalDays)
                .First(),
            _ => advice.ValidDistributions[0]
        };
    }

    public static IbriCapacityAfter CapacityAfter(
        MpavPeriodDiagnosis diagnosis, VacationFractionationDistribution distribution)
    {
        decimal Pending(VacationFractionationBlock block) => block switch
        {
            VacationFractionationBlock.Fixed7 => diagnosis.Fixed7Remaining,
            VacationFractionationBlock.Fixed8 => diagnosis.Fixed8Remaining,
            _ => diagnosis.FlexibleRemaining
        };

        decimal Remaining(VacationFractionationBlock block) =>
            Math.Max(0m, Pending(block) - distribution.Legs.Where(leg => leg.Block == block).Sum(leg => leg.Days));

        return new IbriCapacityAfter(
            Remaining(VacationFractionationBlock.Fixed7),
            Remaining(VacationFractionationBlock.Fixed8),
            Remaining(VacationFractionationBlock.Flexible));
    }

    public static string DistributionText(VacationFractionationDistribution distribution) =>
        distribution.Legs.Count == 0
            ? "Sin distribución"
            : string.Join(" + ", distribution.Legs.Select(leg => $"{leg.Days} {BlockLabel(leg.Block)}"));

    public static string BlockLabel(VacationFractionationBlock block) => block switch
    {
        VacationFractionationBlock.Fixed7 => "fijo 7",
        VacationFractionationBlock.Fixed8 => "fijo 8",
        VacationFractionationBlock.Flexible => "flexible",
        _ => "sin clasificar"
    };

    public static IReadOnlyList<DateOnly> Months(DateOnly from, int count) =>
        Enumerable.Range(0, Math.Max(1, count))
            .Select(index => new DateOnly(from.Year, from.Month, 1).AddMonths(index))
            .ToList();

    public static string PolicyLabel(VacationFractionationDiagnostic diagnostic) => diagnostic.Policy switch
    {
        VacationFractionationPolicy.FixedFlexible7815 => "7-8-15",
        VacationFractionationPolicy.LegacyFlexible => "Flexible heredado",
        VacationFractionationPolicy.CustomEntitlement => "Derecho personalizado",
        _ => "Revisión requerida"
    };

    public static string MonthLabel(DateOnly month, DateOnly today) =>
        month == new DateOnly(today.Year, today.Month, 1)
            ? "Mes actual · " + month.ToString("MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("es-PE"))
            : month.ToString("MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("es-PE"));
}

public sealed record IbriCapacityAfter(decimal Fixed7, decimal Fixed8, decimal Flexible);
