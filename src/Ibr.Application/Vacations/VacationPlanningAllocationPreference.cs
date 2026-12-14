namespace Ibr.Application.Vacations;

/// <summary>Preferencia de presentación para las alternativas ya validadas por el motor.</summary>
public static class VacationPlanningAllocationPreference
{
    public static int? RecommendedIndex(IReadOnlyList<VacationPlanningAllocationAlternative> alternatives)
    {
        if (alternatives.Count == 0) return null;
        return alternatives
            .Select((alternative, index) => (index, rests: CountRestBlocks(alternative.Legs)))
            .OrderBy(candidate => candidate.rests)
            .ThenBy(candidate => candidate.index)
            .Select(candidate => (int?)candidate.index)
            .First();
    }

    public static int CountRestBlocks(IReadOnlyList<VacationPlanningAllocationLeg> legs)
    {
        var rests = 0;
        DateOnly? flexibleEnd = null;
        foreach (var leg in legs.OrderBy(item => item.StartDate).ThenBy(item => item.EndDate))
        {
            if (leg.Block == Ibr.Application.Vacations.Fractionation.VacationFractionationBlock.Flexible)
            {
                if (flexibleEnd is null || flexibleEnd.Value.AddDays(1) != leg.StartDate) rests++;
                flexibleEnd = leg.EndDate;
                continue;
            }

            flexibleEnd = null;
            rests++;
        }
        return rests;
    }
}
