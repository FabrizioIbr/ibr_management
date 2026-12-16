namespace Ibr.Application.Vacations.ManagementGoals;

/// <summary>
/// Stateless calculation for the management vacation objective. Inputs must already have been
/// resolved against the authorized hierarchy, official ledger, PlanningCoverageBuilder and FIFO.
/// This service deliberately does not reproduce those policies.
/// </summary>
public interface IVacationManagementGoalCalculator
{
    VacationManagementGoalResult Calculate(VacationManagementGoalInput input);
}

public sealed class VacationManagementGoalCalculator : IVacationManagementGoalCalculator
{
    public VacationManagementGoalResult Calculate(VacationManagementGoalInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Employees is null || input.PriorityNeeds is null || input.Coverage is null
            || input.PriorityAllocations is null || input.RateVersion is null)
            throw new ArgumentException("The objective input is incomplete.", nameof(input));
        if (input.RateVersion.Percentage is < 0m or > 1m)
            throw new ArgumentOutOfRangeException(nameof(input), "The rate must be between 0 and 1.");
        if (string.IsNullOrWhiteSpace(input.RateVersion.Version))
            throw new ArgumentException("A versioned rate is required.", nameof(input));
        if (input.ReportDate < input.RateVersion.EffectiveFrom)
            throw new InvalidOperationException("The selected rate version is not effective for this report date.");

        var monthStart = new DateOnly(input.ReportDate.Year, input.ReportDate.Month, 1);
        var planningEnd = monthStart.AddMonths(3).AddDays(-1);
        var preventiveEnd = monthStart.AddMonths(5).AddDays(-1);
        var eligibleEmployees = input.Employees.Where(employee => employee.IsEligible && employee.IsActive).ToList();
        if (eligibleEmployees.Select(employee => employee.EmployeeId).Distinct().Count() != eligibleEmployees.Count)
            throw new ArgumentException("Eligible employees must be unique.", nameof(input));
        if (eligibleEmployees.Any(employee => employee.AnnualEntitlementDays < 0m))
            throw new ArgumentOutOfRangeException(nameof(input), "Annual entitlement cannot be negative.");

        var annualEntitlement = eligibleEmployees.Sum(employee => employee.AnnualEntitlementDays);
        var eligibleIds = eligibleEmployees.Select(employee => employee.EmployeeId).ToHashSet();
        if (input.PriorityNeeds.Any(need => need.Days < 0m || !eligibleIds.Contains(need.EmployeeId)))
            throw new ArgumentException("Priority needs must be nonnegative and inside the eligible scope.", nameof(input));
        if (input.Coverage.Any(item => item.Days < 0m
            || item.DaysWithinPlanningHorizon < 0m
            || item.DaysWithinPlanningHorizon > item.Days
            || item.EndDate < item.StartDate
            || !eligibleIds.Contains(item.EmployeeId)))
            throw new ArgumentException("Coverage must be nonnegative and inside the eligible scope.", nameof(input));
        var devengoMonthly = annualEntitlement / 12m;
        var horizonMonths = input.TargetWindow == VacationManagementGoalWindow.Monthly ? 1 : 3;
        var devengo = devengoMonthly * horizonMonths;
        var target = devengo * input.RateVersion.Percentage;

        EnsureUnique(input.PriorityNeeds.Select(need => need.NeedKey), "Priority need keys must be unique.");
        var needs = input.PriorityNeeds
            .Where(need => need.Days > 0m && (need.AlwaysPriority || need.DueDate <= preventiveEnd))
            .ToList();
        var followUpNeeds = input.PriorityNeeds
            .Where(need => need.Days > 0m && !need.AlwaysPriority && need.DueDate > preventiveEnd)
            .Select(need => new VacationManagementPriorityNeedResult(
                need.NeedKey, need.EmployeeId, need.EmploymentLinkKey, need.EarningPeriod, need.DueDate,
                need.Days, 0m, need.Days, VacationManagementPriorityStatus.FollowUp, need.EmployeeName, need.Period, need.BagType))
            .OrderBy(need => need.DueDate)
            .ToList();
        var needByKey = needs.ToDictionary(need => need.NeedKey, StringComparer.Ordinal);

        var coverage = input.Coverage
            .Where(item => item.IsValid && item.Days > 0m)
            .GroupBy(item => item.CoverageKey, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.First();
                if (group.Any(item => item != first))
                    throw new ArgumentException($"Coverage key '{group.Key}' has conflicting values.", nameof(input));
                return first;
            })
            .ToDictionary(item => item.CoverageKey, StringComparer.Ordinal);

        var allocatedByNeed = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var allocatedByCoverage = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var allocation in input.PriorityAllocations)
        {
            if (allocation.Days <= 0m) continue;
            if (!needByKey.ContainsKey(allocation.NeedKey) || !coverage.ContainsKey(allocation.CoverageKey))
                throw new ArgumentException("Priority allocations must reference eligible needs and valid coverage.", nameof(input));
            allocatedByNeed[allocation.NeedKey] = allocatedByNeed.GetValueOrDefault(allocation.NeedKey) + allocation.Days;
            allocatedByCoverage[allocation.CoverageKey] = allocatedByCoverage.GetValueOrDefault(allocation.CoverageKey) + allocation.Days;
        }
        foreach (var need in needs)
            if (allocatedByNeed.GetValueOrDefault(need.NeedKey) > need.Days)
                throw new ArgumentException($"Priority coverage exceeds need '{need.NeedKey}'.", nameof(input));
        foreach (var (coverageKey, days) in allocatedByCoverage)
            if (days > coverage[coverageKey].Days)
                throw new ArgumentException($"Priority allocations exceed coverage '{coverageKey}'.", nameof(input));

        var priorityGross = needs.Sum(need => need.Days);
        var priorityCoverage = allocatedByNeed.Values.Sum();
        var priorityGap = Math.Max(0m, priorityGross - priorityCoverage);
        // General coverage is unique, eligible, and limited to the moving planning horizon.
        // It never offsets the independently calculated priority gap.
        var totalCoverage = coverage.Values.Sum(item => item.DaysWithinPlanningHorizon);
        var generalGap = Math.Max(0m, target - totalCoverage);
        var pending = Math.Max(priorityGap, generalGap);
        var additionalNonPriority = Math.Max(0m, pending - priorityGap);
        var additionalRecommendations = AllocateAdditionalRights(input.AdditionalRights ?? [], eligibleIds, additionalNonPriority);
        var recommendedAdditional = additionalRecommendations.Sum(item => item.Days);
        var unassignedAdditional = Math.Max(0m, additionalNonPriority - recommendedAdditional);
        var reportMonthEnd = monthStart.AddMonths(1).AddDays(-1);
        var enjoyedThisMonth = coverage.Values
            .Where(item => item.Stage == VacationManagementCoverageStage.Enjoyed)
            .Sum(item => OverlapDays(item, monthStart, reportMonthEnd));

        var priorityDetails = needs
            .Select(need => new VacationManagementPriorityNeedResult(
                need.NeedKey,
                need.EmployeeId,
                need.EmploymentLinkKey,
                need.EarningPeriod,
                need.DueDate,
                need.Days,
                allocatedByNeed.GetValueOrDefault(need.NeedKey),
                Math.Max(0m, need.Days - allocatedByNeed.GetValueOrDefault(need.NeedKey)),
                need.AlwaysPriority || need.DueDate < input.ReportDate ? VacationManagementPriorityStatus.Overdue
                    : need.DueDate <= planningEnd ? VacationManagementPriorityStatus.InPlanningHorizon
                    : VacationManagementPriorityStatus.Preventive,
                need.EmployeeName, need.Period, need.BagType))
            .OrderBy(item => item.DueDate)
            .ThenBy(item => item.EmployeeId)
            .ThenBy(item => item.EarningPeriod, StringComparer.Ordinal)
            .ToList();

        return new VacationManagementGoalResult(
            input.ReportDate,
            monthStart,
            planningEnd,
            preventiveEnd,
            input.TargetWindow,
            input.RateVersion,
            eligibleEmployees.Count,
            annualEntitlement,
            devengoMonthly,
            devengo,
            target,
            priorityGross,
            priorityCoverage,
            priorityGap,
            totalCoverage,
            generalGap,
            pending,
            additionalNonPriority,
            recommendedAdditional,
            unassignedAdditional,
            priorityDetails,
            followUpNeeds,
            additionalRecommendations,
            coverage.Values.OrderBy(item => item.StartDate).ThenBy(item => item.EmployeeId).ToList(),
            enjoyedThisMonth)
        {
            Population = eligibleEmployees
        };
    }

    private static IReadOnlyList<VacationManagementAdditionalRecommendation> AllocateAdditionalRights(
        IReadOnlyList<VacationManagementAdditionalRight> rights,
        IReadOnlySet<int> eligibleEmployeeIds,
        decimal requiredDays)
    {
        if (rights.Any(right => right.AvailableDays < 0m || !eligibleEmployeeIds.Contains(right.EmployeeId)))
            throw new ArgumentException("Additional rights must belong to eligible employees and be nonnegative.");
        EnsureUnique(rights.Select(right => right.RightKey), "Additional right keys must be unique.");
        var remaining = requiredDays;
        var result = new List<VacationManagementAdditionalRecommendation>();
        foreach (var right in rights.Where(right => right.AvailableDays > 0m && right.FractionationEligible)
                     .OrderBy(right => right.DueDate ?? DateOnly.MaxValue)
                     .ThenBy(right => right.EmployeeId)
                     .ThenBy(right => right.RightKey, StringComparer.Ordinal))
        {
            if (remaining <= 0m) break;
            var days = Math.Min(remaining, right.AvailableDays);
            result.Add(new(right.RightKey, right.EmployeeId, right.EmployeeName,
                right.EmploymentLinkKey, right.EarningPeriod, right.DueDate, days));
            remaining -= days;
        }
        return result;
    }

    private static decimal OverlapDays(VacationManagementCoverage item, DateOnly start, DateOnly end)
    {
        var overlapStart = item.StartDate > start ? item.StartDate : start;
        var overlapEnd = item.EndDate < end ? item.EndDate : end;
        if (overlapEnd < overlapStart) return 0m;
        var span = item.EndDate.DayNumber - item.StartDate.DayNumber + 1m;
        var overlap = overlapEnd.DayNumber - overlapStart.DayNumber + 1m;
        return span <= 0m ? 0m : Math.Min(item.Days, item.Days * overlap / span);
    }

    private static void EnsureUnique(IEnumerable<string> keys, string message)
    {
        if (keys.Any(string.IsNullOrWhiteSpace) || keys.Distinct(StringComparer.Ordinal).Count() != keys.Count())
            throw new ArgumentException(message);
    }
}

public enum VacationManagementGoalWindow { Monthly, RollingQuarter }
public enum VacationManagementPriorityStatus { Overdue, InPlanningHorizon, Preventive, FollowUp }
public enum VacationManagementCoverageStage { Planned, BukPending, Approved, Enjoyed }

/// <param name="Percentage">Fraction in [0,1], e.g. 0.55 means 55%; no default is selected.</param>
public sealed record VacationManagementGoalRateVersion(string Version, DateOnly EffectiveFrom, decimal Percentage);
public sealed record VacationManagementEligibleEmployee(int EmployeeId, decimal AnnualEntitlementDays, bool IsActive, bool IsEligible = true, string? EmploymentLinkKey = null);
public sealed record VacationManagementPriorityNeed(string NeedKey, int EmployeeId, string EmploymentLinkKey, string EarningPeriod, DateOnly DueDate, decimal Days, bool AlwaysPriority = false, string? EmployeeName = null, string? Period = null, string? BagType = null);
/// <param name="DaysWithinPlanningHorizon">Precomputed by the authoritative planning resolver; never recomputed here.</param>
public sealed record VacationManagementCoverage(string CoverageKey, int EmployeeId, DateOnly StartDate, DateOnly EndDate, decimal Days, decimal DaysWithinPlanningHorizon, VacationManagementCoverageStage Stage, bool IsValid = true);
public sealed record VacationManagementPriorityAllocation(string NeedKey, string CoverageKey, decimal Days);
public sealed record VacationManagementAdditionalRight(string RightKey, int EmployeeId, string? EmployeeName, string? EmploymentLinkKey, string EarningPeriod, DateOnly? DueDate, decimal AvailableDays, bool FractionationEligible);
public sealed record VacationManagementAdditionalRecommendation(string RightKey, int EmployeeId, string? EmployeeName, string? EmploymentLinkKey, string EarningPeriod, DateOnly? DueDate, decimal Days);
public sealed record VacationManagementGoalInput(DateOnly ReportDate, VacationManagementGoalWindow TargetWindow, VacationManagementGoalRateVersion RateVersion, IReadOnlyList<VacationManagementEligibleEmployee> Employees, IReadOnlyList<VacationManagementPriorityNeed> PriorityNeeds, IReadOnlyList<VacationManagementCoverage> Coverage, IReadOnlyList<VacationManagementPriorityAllocation> PriorityAllocations, IReadOnlyList<VacationManagementAdditionalRight>? AdditionalRights = null);
public sealed record VacationManagementPriorityNeedResult(string NeedKey, int EmployeeId, string EmploymentLinkKey, string EarningPeriod, DateOnly DueDate, decimal GrossDays, decimal CoveredDays, decimal PendingDays, VacationManagementPriorityStatus Status, string? EmployeeName = null, string? Period = null, string? BagType = null);
public sealed record VacationManagementGoalResult(DateOnly ReportDate, DateOnly PlanningStart, DateOnly PlanningEnd, DateOnly PreventiveEnd, VacationManagementGoalWindow TargetWindow, VacationManagementGoalRateVersion RateVersion, int EligibleEmployeeCount, decimal AnnualEntitlementDays, decimal MonthlyAccrualDays, decimal WindowAccrualDays, decimal ConsumptionTargetDays, decimal PriorityGrossDays, decimal PriorityCoveredDays, decimal PriorityGapDays, decimal TotalEligibleCoverageDays, decimal GeneralGapDays, decimal PendingPlanningDays, decimal AdditionalNonPriorityDays, decimal RecommendedAdditionalDays, decimal UnassignedAdditionalDays, IReadOnlyList<VacationManagementPriorityNeedResult> PriorityNeeds, IReadOnlyList<VacationManagementPriorityNeedResult> FollowUpNeeds, IReadOnlyList<VacationManagementAdditionalRecommendation> AdditionalRecommendations, IReadOnlyList<VacationManagementCoverage> Coverage, decimal EnjoyedDaysInReportMonth)
{
    public IReadOnlyList<VacationManagementEligibleEmployee> Population { get; init; } = [];
}
