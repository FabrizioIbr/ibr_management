using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;

namespace Ibr.Tests;

public sealed class VacationPlanningTemporalPriorityTests
{
    private static readonly DateOnly AsOf = new(2026, 12, 9);
    private static readonly DateOnly Expiration = new(2026, 12, 31);

    [Fact]
    public void Future_plan_is_restricted_when_uncovered_right_expires_soon()
    {
        var result = Evaluate(22m, [], Candidate(new DateOnly(2027, 1, 5), 5));

        Assert.False(result.IsAllowed);
        Assert.Equal(VacationPlanningTemporalState.CoveragePriority, result.State);
        Assert.Contains("22 días", result.Message);
        Assert.Contains("2025-2026", result.Message);
        Assert.Contains("31/12/2026", result.Message);
    }

    [Fact]
    public void Partial_valid_plan_reports_only_uncovered_days()
    {
        var existing = Plan(1, 10m, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 19));
        var result = Evaluate(22m, [existing], Candidate(new DateOnly(2027, 1, 5), 5));

        Assert.False(result.IsAllowed);
        Assert.Contains("12 días", result.Message);
    }

    [Fact]
    public void Partial_decimal_coverage_preserves_decimal_precision()
    {
        var existing = Plan(1, 10.5m, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 19));
        var result = Evaluate(22.75m, [existing], Candidate(new DateOnly(2027, 1, 5), 5));

        Assert.False(result.IsAllowed);
        Assert.Contains("12.25 días", result.Message);
    }

    [Fact]
    public void Full_valid_plan_coverage_allows_future_plan_and_deduplicates_conciliated_reservation()
    {
        var plan = Plan(7, 22m, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 31));
        var reservation = new VacationFractionationReservation(
            7, "link-1", "earning-1", "2025-2026", VacationFractionationBlock.Fixed8,
            22m, plan.StartDate, plan.EndDate,
            HasCompleteIdentity: true, IsContinuous: true, IsCompleteInPeriod: true);
        var result = Evaluate(22m, [plan], Candidate(new DateOnly(2027, 1, 5), 5), [reservation]);

        Assert.True(result.IsAllowed);
        Assert.Equal(VacationPlanningTemporalState.Available, result.State);
    }

    [Fact]
    public void Impossible_calendar_coverage_requires_review_instead_of_permanent_priority_block()
    {
        var result = Evaluate(30m, [], Candidate(new DateOnly(2027, 1, 5), 5));

        Assert.False(result.IsAllowed);
        Assert.True(result.RequiresReview);
        Assert.Equal(VacationPlanningTemporalState.ReviewRequired, result.State);
        Assert.Contains("Remuneraciones", result.Message);
    }

    [Fact]
    public void Request_reservation_before_expiration_counts_but_after_expiration_does_not()
    {
        var before = new VacationFractionationReservation(
            9, "link-1", "earning-1", "2025-2026", VacationFractionationBlock.Flexible,
            10m, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 19),
            HasCompleteIdentity: true, IsContinuous: true, IsCompleteInPeriod: true);
        var after = before with
        {
            VacationId = 10,
            StartDate = new DateOnly(2027, 1, 2),
            EndDate = new DateOnly(2027, 1, 11)
        };

        var beforeResult = Evaluate(22m, [], Candidate(new DateOnly(2027, 1, 15), 5), [before]);
        var afterResult = Evaluate(22m, [], Candidate(new DateOnly(2027, 1, 15), 5), [after]);

        Assert.Contains("12 días", beforeResult.Message);
        Assert.Contains("22 días", afterResult.Message);
    }

    [Fact]
    public void Expired_carry_and_freeze_are_contextual_only_and_do_not_reopen_expired_priority()
    {
        var carry = Period(22m, [], null) with
        {
            ExpirationDate = AsOf.AddDays(-1),
            FunctionalState = VacationFractionationFunctionalState.ExpiredCarry
        };
        var carryLeg = Candidate(new DateOnly(2027, 1, 5), 5)
            .Select(leg => leg with { Period = carry.Period, VinculoLaboralId = carry.VinculoLaboralId,
                EarningPeriodId = carry.EarningPeriodId })
            .ToList();
        var carryResult = VacationPlanningTemporalPriority.Evaluate(
            AsOf, carryLeg[0].StartDate, carryLeg[0].EndDate, [carry], carryLeg);

        Assert.True(carryResult.IsAllowed);
        Assert.Contains(carryResult.ContextMessages, message => message.Contains("saldo vencido"));

        var freeze = carry with { FunctionalState = VacationFractionationFunctionalState.ExpiredFreeze };
        var otherRight = Period(30m, [], null) with
        {
            EarningPeriodId = "earning-2", Period = "2026-2027", ExpirationDate = new DateOnly(2027, 12, 31)
        };
        var otherLeg = Candidate(new DateOnly(2027, 1, 5), 5)
            .Select(leg => leg with { Period = otherRight.Period, VinculoLaboralId = otherRight.VinculoLaboralId,
                EarningPeriodId = otherRight.EarningPeriodId })
            .ToList();
        var freezeResult = VacationPlanningTemporalPriority.Evaluate(
            AsOf, otherLeg[0].StartDate, otherLeg[0].EndDate, [freeze, otherRight], otherLeg);

        Assert.True(freezeResult.IsAllowed);
        Assert.Contains(freezeResult.ContextMessages, message => message.Contains("saldo vencido protegido"));
    }

    [Fact]
    public void In_accrual_projection_is_labeled_without_becoming_a_consumable_right()
    {
        var projected = Period(30m, [], null) with
        {
            Period = "2026-2027", EarningPeriodId = "earning-future",
            PeriodEnd = new DateOnly(2026, 12, 31), IsInAccrual = true,
            ProjectedAvailability = 30m, IsAvailableForPlanning = false
        };
        var candidate = Array.Empty<VacationPlanningAllocationLeg>();
        var result = VacationPlanningTemporalPriority.Evaluate(
            AsOf, new DateOnly(2027, 1, 5), new DateOnly(2027, 1, 9), [projected], candidate);

        Assert.True(result.IsAllowed);
        Assert.Empty(result.ConsumedPeriods);
        Assert.Contains("2026-2027", result.ProjectedPeriods);
        Assert.Contains(result.ContextMessages, message => message.Contains("sujeta a consolidación futura"));
    }

    private static VacationPlanningTemporalAssessment Evaluate(
        decimal balance,
        IReadOnlyList<VacationFractionationPlanned> planned,
        IReadOnlyList<VacationPlanningAllocationLeg> candidate,
        IReadOnlyList<VacationFractionationReservation>? reservations = null) =>
        VacationPlanningTemporalPriority.Evaluate(
            AsOf,
            candidate.Min(leg => leg.StartDate),
            candidate.Max(leg => leg.EndDate),
            [Period(balance, planned, reservations)],
            candidate);

    private static VacationFractionationDiagnostic Period(
        decimal balance,
        IReadOnlyList<VacationFractionationPlanned> planned,
        IReadOnlyList<VacationFractionationReservation>? reservations) => new(
            EmployeeId: 42,
            VinculoLaboralId: "link-1",
            EarningPeriodId: "earning-1",
            Period: "2025-2026",
            Policy: VacationFractionationPolicy.FixedFlexible7815,
            PolicyReason: "test",
            NominalEntitlement: balance,
            RecognizedEntitlement: balance,
            FlexibleCapacity: balance,
            DecimalResidue: 0m,
            Fixed7: new VacationFractionationBlockState(VacationFractionationBlock.Fixed7, 7m, 0m, 0m, 0m, 0m, 7m),
            Fixed8: new VacationFractionationBlockState(VacationFractionationBlock.Fixed8, 8m, 0m, 0m, 0m, 0m, 8m),
            Flexible: new VacationFractionationBlockState(VacationFractionationBlock.Flexible, balance - 15m, 0m, 0m, 0m, 0m, balance - 15m),
            AccountingPendingBalance: balance,
            PlanifiableBalance: balance,
            PurchasableFlexible: 0m,
            IsAvailableForPlanning: true,
            IsInAccrual: false,
            Issues: [],
            PeriodStart: new DateOnly(2025, 1, 1),
            PeriodEnd: Expiration,
            ExpirationDate: Expiration,
            Reservations: reservations,
            Planned: planned);

    private static VacationFractionationPlanned Plan(int id, decimal days, DateOnly start, DateOnly end) => new(
        id, "link-1", "earning-1", "2025-2026", VacationFractionationBlock.Flexible,
        days, start, end, HasCompleteIdentity: true, IsContinuous: true, IsCompleteInPeriod: true);

    private static IReadOnlyList<VacationPlanningAllocationLeg> Candidate(DateOnly start, int days) =>
    [new("2026-2027", "link-2", "earning-2", VacationFractionationPolicy.FixedFlexible7815,
        VacationFractionationBlock.Fixed7, days, start, start.AddDays(days - 1))];
}
