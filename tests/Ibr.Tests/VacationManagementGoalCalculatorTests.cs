using Ibr.Application.Vacations.ManagementGoals;

namespace Ibr.Tests;

public sealed class VacationManagementGoalCalculatorTests
{
    private readonly VacationManagementGoalCalculator _calculator = new();
    private static readonly DateOnly DecemberReport = new(2026, 12, 15);

    [Fact]
    public void ErickCase_UsesMovingAndPreventiveHorizons_AndNeverOffsetsPriorityWithOtherCoverage()
    {
        var input = ErickInput(0.65m);
        var result = _calculator.Calculate(input);

        Assert.Equal(new DateOnly(2026, 12, 1), result.PlanningStart);
        Assert.Equal(new DateOnly(2027, 2, 28), result.PlanningEnd);
        Assert.Equal(new DateOnly(2027, 4, 30), result.PreventiveEnd);
        Assert.Equal(15, result.EligibleEmployeeCount);
        Assert.Equal(37.5m, result.MonthlyAccrualDays);
        Assert.Equal(112.5m, result.WindowAccrualDays);
        Assert.Equal(73.125m, result.ConsumptionTargetDays);
        Assert.Equal(65m, result.PriorityGrossDays); // Marcia vence en mayo: seguimiento, no obligación de diciembre.
        Assert.Equal("marcia-2026-2027", Assert.Single(result.FollowUpNeeds).NeedKey);
        Assert.Equal(9m, result.PriorityCoveredDays);
        Assert.Equal(56m, result.PriorityGapDays);
        Assert.Equal(23m, result.TotalEligibleCoverageDays);
        Assert.Equal(1m, result.EnjoyedDaysInReportMonth);
        Assert.Equal(50.125m, result.GeneralGapDays);
        Assert.Equal(56m, result.PendingPlanningDays);
        Assert.Equal(0m, result.AdditionalNonPriorityDays);
    }

    [Theory]
    [InlineData(0.45, 50.625, 27.625)]
    [InlineData(0.55, 61.875, 38.875)]
    [InlineData(0.60, 67.5, 44.5)]
    [InlineData(0.65, 73.125, 50.125)]
    public void RollingQuarter_ScenariosDoNotChangePriorityObligation(double rate, double target, double generalGap)
    {
        var result = _calculator.Calculate(ErickInput((decimal)rate));

        Assert.Equal((decimal)target, result.ConsumptionTargetDays);
        Assert.Equal((decimal)generalGap, result.GeneralGapDays);
        Assert.Equal(56m, result.PendingPlanningDays);
        Assert.Equal(0m, result.AdditionalNonPriorityDays);
    }

    [Theory]
    [InlineData(0.45, 16.875)]
    [InlineData(0.55, 20.625)]
    [InlineData(0.60, 22.5)]
    [InlineData(0.65, 24.375)]
    public void MonthlyTarget_UsesOneMonthOfAccrual(double rate, double target)
    {
        var input = ErickInput((decimal)rate) with { TargetWindow = VacationManagementGoalWindow.Monthly };

        Assert.Equal((decimal)target, _calculator.Calculate(input).ConsumptionTargetDays);
    }

    [Fact]
    public void ThreeConsecutiveCycles_RecomputeNeedWithoutAddingPriorCycleDebtAgain()
    {
        var december = _calculator.Calculate(ErickInput(0.55m));
        var januaryInput = ErickInput(0.55m) with
        {
            ReportDate = new DateOnly(2027, 1, 15),
            Coverage = ErickInput(0.55m).Coverage
                .Select(item => item with { DaysWithinPlanningHorizon = 0m, IsValid = item.EmployeeId != 5 })
                .ToList()
        };
        var january = _calculator.Calculate(januaryInput);
        var february = _calculator.Calculate(januaryInput with { ReportDate = new DateOnly(2027, 2, 15) });

        Assert.Equal(65m, december.PriorityGrossDays);
        Assert.Equal(95m, january.PriorityGrossDays);
        Assert.Equal(95m, february.PriorityGrossDays);
        Assert.Equal(56m, december.PriorityGapDays);
        Assert.Equal(86m, january.PriorityGapDays);
        Assert.Equal(86m, february.PriorityGapDays);
        Assert.Equal(new DateOnly(2027, 5, 31), january.PreventiveEnd);
        Assert.Equal(new DateOnly(2027, 6, 30), february.PreventiveEnd);
    }

    [Fact]
    public void RejectsUnversionedRateAndConflictingDuplicateCoverage()
    {
        var input = ErickInput(0.55m);
        Assert.Throws<ArgumentException>(() => _calculator.Calculate(input with { RateVersion = new(" ", DecemberReport, 0.55m) }));
        Assert.Throws<ArgumentException>(() => _calculator.Calculate(input with
        {
            Coverage = [.. input.Coverage, input.Coverage[0] with { Days = input.Coverage[0].Days + 1m }]
        }));
    }

    [Fact]
    public void GeneralGapCanIncreaseTheTargetButCannotReducePriorityGap()
    {
        var input = ErickInput(0.60m) with
        {
            Employees = Enumerable.Range(1, 15).Select(id => new VacationManagementEligibleEmployee(id, 100m, true)).ToList(),
            Coverage = [],
            PriorityAllocations = []
        };
        var result = _calculator.Calculate(input);

        Assert.Equal(225m, result.ConsumptionTargetDays);
        Assert.Equal(65m, result.PriorityGapDays);
        Assert.Equal(225m, result.GeneralGapDays);
        Assert.Equal(225m, result.PendingPlanningDays);
        Assert.Equal(160m, result.AdditionalNonPriorityDays);
    }

    [Fact]
    public void NoRiskButEligibleBalance_UsesTheGeneralGoalAndCanRecommendAdditionalRights()
    {
        var input = ErickInput(0.55m) with
        {
            Employees = [new VacationManagementEligibleEmployee(1, 30m, true)],
            PriorityNeeds = [],
            Coverage = [],
            PriorityAllocations = [],
            AdditionalRights = [new("right-1", 1, "Persona elegible", "link-1", "2026-2027", new(2027, 12, 31), 30m, true)]
        };
        var result = _calculator.Calculate(input);

        Assert.Equal(4.125m, result.ConsumptionTargetDays);
        Assert.Equal(4.125m, result.PendingPlanningDays);
        Assert.Equal(4.125m, result.RecommendedAdditionalDays);
        Assert.Equal(0m, result.UnassignedAdditionalDays);
        Assert.Equal(1, Assert.Single(result.AdditionalRecommendations).EmployeeId);
    }

    [Fact]
    public void RightsBelowAndAboveTarget_AreLimitedToAdditionalNeedAndAvailableDays()
    {
        var baseInput = ErickInput(0.55m) with
        {
            Employees = [new VacationManagementEligibleEmployee(1, 120m, true)],
            PriorityNeeds = [new("priority", 1, "link-1", "2026-2027", new(2027, 1, 31), 10m)],
            Coverage = [],
            PriorityAllocations = [],
            AdditionalRights = [new("nonpriority", 1, "Persona elegible", "link-1", "2027-2028", new(2028, 12, 31), 30m, true)]
        };
        var belowTarget = _calculator.Calculate(baseInput);
        var aboveTarget = _calculator.Calculate(baseInput with
        {
            PriorityNeeds = [new("priority", 1, "link-1", "2026-2027", new(2027, 1, 31), 100m)]
        });

        Assert.Equal(16.5m, belowTarget.ConsumptionTargetDays);
        Assert.Equal(16.5m, belowTarget.PendingPlanningDays);
        Assert.Equal(6.5m, belowTarget.AdditionalNonPriorityDays);
        Assert.Equal(6.5m, belowTarget.RecommendedAdditionalDays);
        Assert.Equal(100m, aboveTarget.PriorityGapDays);
        Assert.Equal(100m, aboveTarget.PendingPlanningDays);
        Assert.Equal(0m, aboveTarget.AdditionalNonPriorityDays);
    }

    [Fact]
    public void NoAvailableEligibleBalance_ReportsUnassignableAdditionalDays()
    {
        var input = ErickInput(0.55m) with
        {
            Employees = [new VacationManagementEligibleEmployee(1, 30m, true)],
            PriorityNeeds = [], Coverage = [], PriorityAllocations = [],
            AdditionalRights = [new("empty-right", 1, "Persona", "link", "2026-2027", null, 0m, true)]
        };

        var result = _calculator.Calculate(input);

        Assert.True(result.AdditionalNonPriorityDays > 0m);
        Assert.Equal(0m, result.RecommendedAdditionalDays);
        Assert.Equal(result.AdditionalNonPriorityDays, result.UnassignedAdditionalDays);
    }

    [Fact]
    public void CancelledAndOutOfHorizonCoverage_DoNotReduceTheCurrentGoal()
    {
        var input = ErickInput(0.55m) with
        {
            PriorityNeeds = [], PriorityAllocations = [],
            Coverage =
            [
                new("cancelled", 1, new(2026, 12, 10), new(2026, 12, 14), 5m, 5m, VacationManagementCoverageStage.Planned, IsValid: false),
                new("outside", 1, new(2027, 3, 1), new(2027, 3, 10), 10m, 0m, VacationManagementCoverageStage.Approved)
            ]
        };

        var result = _calculator.Calculate(input);

        Assert.Equal(0m, result.TotalEligibleCoverageDays);
        Assert.Equal(result.ConsumptionTargetDays, result.GeneralGapDays);
    }

    [Fact]
    public void MonthlyGozeUsesOnlyTheReportMonth_AndRateChangesDoNotMutateEarlierResults()
    {
        var decInput = ErickInput(0.55m) with
        {
            Employees = [new VacationManagementEligibleEmployee(1, 30m, true)], PriorityNeeds = [],
            Coverage = [new("goce-dec", 1, new(2026, 12, 14), new(2026, 12, 14), 1m, 1m, VacationManagementCoverageStage.Enjoyed)],
            PriorityAllocations = []
        };
        var december = _calculator.Calculate(decInput);
        var january = _calculator.Calculate(decInput with
        {
            ReportDate = new(2027, 1, 15),
            RateVersion = new("scenario-60", new(2026, 12, 1), 0.60m),
            Coverage = [decInput.Coverage[0] with { DaysWithinPlanningHorizon = 0m }]
        });

        Assert.Equal(1m, december.EnjoyedDaysInReportMonth);
        Assert.Equal(0m, january.EnjoyedDaysInReportMonth);
        Assert.Equal("scenario-55-2026-12", december.RateVersion.Version);
        Assert.Equal("scenario-60", january.RateVersion.Version);
        Assert.NotEqual(december.ConsumptionTargetDays, january.ConsumptionTargetDays);
    }

    private static VacationManagementGoalInput ErickInput(decimal rate)
    {
        var employees = Enumerable.Range(1, 15)
            .Select(id => new VacationManagementEligibleEmployee(id, 30m, true))
            .ToList();
        var needs = new[]
        {
            new VacationManagementPriorityNeed("erick-2026-2027", 1, "link-1", "2026-2027", new(2026, 12, 31), 22m),
            new VacationManagementPriorityNeed("juan-2026-2027", 2, "link-2", "2026-2027", new(2027, 4, 13), 16m),
            new VacationManagementPriorityNeed("marcell-2026-2027", 3, "link-3", "2026-2027", new(2027, 4, 28), 27m),
            new VacationManagementPriorityNeed("marcia-2026-2027", 4, "link-4", "2026-2027", new(2027, 5, 1), 30m)
        };
        var coverage = new[]
        {
            new VacationManagementCoverage("erick-plan-1", 1, new(2026, 12, 2), new(2026, 12, 2), 1m, 1m, VacationManagementCoverageStage.BukPending),
            new VacationManagementCoverage("erick-plan-2", 1, new(2026, 12, 17), new(2026, 12, 17), 1m, 1m, VacationManagementCoverageStage.BukPending),
            new VacationManagementCoverage("juan-plan", 2, new(2026, 12, 16), new(2026, 12, 22), 7m, 7m, VacationManagementCoverageStage.BukPending),
            new VacationManagementCoverage("carlos-gozed", 5, new(2026, 12, 14), new(2026, 12, 14), 1m, 1m, VacationManagementCoverageStage.Enjoyed),
            new VacationManagementCoverage("carlos-reserved", 5, new(2026, 12, 15), new(2026, 12, 27), 13m, 13m, VacationManagementCoverageStage.Approved)
        };
        var allocations = new[]
        {
            new VacationManagementPriorityAllocation(needs[0].NeedKey, coverage[0].CoverageKey, 1m),
            new VacationManagementPriorityAllocation(needs[0].NeedKey, coverage[1].CoverageKey, 1m),
            new VacationManagementPriorityAllocation(needs[1].NeedKey, coverage[2].CoverageKey, 7m)
        };
        return new(DecemberReport, VacationManagementGoalWindow.RollingQuarter,
            new("scenario-55-2026-12", new(2026, 12, 1), rate), employees, needs, coverage, allocations);
    }
}
