using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations;

namespace Ibr.Tests;

public sealed class VacationFractionationBlockCompositionTests
{
    [Fact]
    public void Pending_buk_request_moves_linked_plan_to_requested_without_double_counting()
    {
        var state = new VacationFractionationBlockState(
            VacationFractionationBlock.Flexible, 15m, 1m, 0m, 0m, 2m, 12m);
        var linkedPlan = new VacationFractionationPlanned(
            42, "link", "period", "2025-2026", VacationFractionationBlock.Flexible,
            2m, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 21),
            LinkedRequestStatus: "submitted");

        var composition = VacationFractionationBlockComposition.From(state, [linkedPlan]);

        Assert.Equal(1m, composition.Taken);
        Assert.Equal(2m, composition.RequestedInBuk);
        Assert.Equal(0m, composition.Planned);
        Assert.Equal(12m, composition.Available);
        Assert.Equal(3m, composition.Committed);
        Assert.Equal(15m, composition.Committed + composition.Available);
    }

    [Fact]
    public void Approved_request_is_confirmed_in_buk_and_not_goce_cumplido()
    {
        var state = new VacationFractionationBlockState(
            VacationFractionationBlock.Fixed8, 8m, 0m, 0m, 8m, 0m, 0m);

        var composition = VacationFractionationBlockComposition.From(state);

        Assert.Equal(8m, composition.ConfirmedInBuk);
        Assert.Equal(0m, composition.Taken);
        Assert.Equal(8m, composition.Committed);
    }

    [Fact]
    public void Request_transition_reclassifies_days_from_pending_to_confirmed_and_then_taken()
    {
        var pendingPlan = new VacationFractionationBlockState(
            VacationFractionationBlock.Flexible, 15m, 0m, 0m, 0m, 2m, 13m);
        var linkedPlan = new VacationFractionationPlanned(
            52, "link", "period", "2025-2026", VacationFractionationBlock.Flexible,
            2m, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 21),
            LinkedRequestStatus: "pre_approved");
        var requested = VacationFractionationBlockComposition.From(pendingPlan, [linkedPlan]);
        var approved = VacationFractionationBlockComposition.From(pendingPlan with
        {
            Reserved = 2m,
            Planned = 0m,
            Pending = 13m
        });
        var taken = VacationFractionationBlockComposition.From(pendingPlan with
        {
            Taken = 2m,
            Reserved = 0m,
            Planned = 0m,
            Pending = 13m
        });

        Assert.Equal(2m, requested.RequestedInBuk);
        Assert.Equal(0m, requested.Planned);
        Assert.Equal(2m, approved.ConfirmedInBuk);
        Assert.Equal(0m, approved.RequestedInBuk);
        Assert.Equal(2m, taken.Taken);
        Assert.Equal(0m, taken.ConfirmedInBuk);
        Assert.All(new[] { requested, approved, taken }, state => Assert.Equal(2m, state.Committed));
    }

    [Fact]
    public void Recommendation_prefers_the_alternative_that_saves_a_rest_block()
    {
        var period = "2025-2026";
        var link = "link";
        var policy = VacationFractionationPolicy.FixedFlexible7815;
        var split = new VacationPlanningAllocationAlternative(
            [
                Leg(VacationFractionationBlock.Fixed8, 8, 1, 8),
                Leg(VacationFractionationBlock.Flexible, 1, 9, 9)
            ], "8 + 1", []);
        var flexible = new VacationPlanningAllocationAlternative(
            [Leg(VacationFractionationBlock.Flexible, 9, 1, 9)], "9 flexibles", []);

        Assert.Equal(1, VacationPlanningAllocationPreference.RecommendedIndex([split, flexible]));

        VacationPlanningAllocationLeg Leg(VacationFractionationBlock block, int days, int from, int to) =>
            new(period, link, period, policy, block, days,
                new DateOnly(2026, 12, 1).AddDays(from - 1), new DateOnly(2026, 12, 1).AddDays(to - 1));
    }
}
