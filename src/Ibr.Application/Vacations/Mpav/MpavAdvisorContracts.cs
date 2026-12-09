using Ibr.Application.Vacations.Fractionation;

namespace Ibr.Application.Vacations.Mpav;

public sealed record MpavAdviceRequest(
    int BossEmployeeId,
    int EmployeeId,
    string EarningPeriodId,
    DateOnly AsOf,
    DateOnly? SelectedMonth = null,
    string? VinculoLaboralId = null,
    int? ExcludePlanId = null,
    bool Unrestricted = false);

public sealed record MpavPeriodDiagnosis(
    int EmployeeId, string VinculoLaboralId, string EarningPeriodId, string Period,
    DateOnly AsOf, DateOnly? ExpiryDate, int DaysToExpiry, int UsefulMonthsRemaining,
    decimal AccountingBalance, decimal PlanningAvailability, decimal DaysToCoverBeforeExpiry,
    decimal ExistingCommitments,
    VacationFractionationPolicy Policy, decimal Fixed7Remaining, decimal Fixed8Remaining,
    decimal FlexibleRemaining, bool IsEligible, string Proximity, string ProximityReason,
    decimal ReferencePace, string PressureCode, string PressureSummary,
    IReadOnlyList<MpavAdviceFactor> PressureFactors,
    IReadOnlyList<VacationFractionationIssue> Incidents);

public sealed record MpavAdviceFactor(string Code, decimal? Value, string Unit, string Explanation);

public sealed record MpavMonthlyAdvice(
    MpavPeriodDiagnosis Diagnosis, decimal ReferencePace, int SuggestedDays,
    IReadOnlyList<VacationFractionationDistribution> ValidDistributions,
    string Rationale, IReadOnlyList<string> Limitations,
    IReadOnlyList<MpavQuantityAlternative>? QuantityAlternatives = null,
    bool DatesValidated = false, bool IsPotentiallyCompatible = true,
    IReadOnlyList<MpavAdviceFactor>? RemainingCapacity = null);

public sealed record MpavQuantityAlternative(int Days, decimal DifferenceFromPace,
    IReadOnlyList<VacationFractionationDistribution> Distributions);

public sealed record MpavScenarioRequest(MpavAdviceRequest Context, int Days,
    DateOnly? StartDate = null, DateOnly? EndDate = null,
    VacationFractionationBlock? SelectedBlock = null,
    IReadOnlyList<VacationFractionationDistributionLeg>? SelectedAllocation = null);

public sealed record MpavScenarioResult(
    MpavPeriodDiagnosis Before, decimal DaysProposed, decimal DaysRemaining,
    decimal SubsequentReferencePace, int MonthsAfter, decimal? Fixed7Remaining,
    decimal? Fixed8Remaining, decimal? FlexibleRemaining, decimal UncoveredBeforeExpiry,
    bool DistributionValid, IReadOnlyList<VacationFractionationDistribution> Alternatives,
    string Consequence, IReadOnlyList<string> Warnings,
    bool DatesValidated = false, bool IsPotentiallyCompatible = true,
    IReadOnlyList<MpavDistributionConsequence>? CapacityByAlternative = null);

public sealed record MpavDistributionConsequence(
    VacationFractionationDistribution Distribution,
    decimal Fixed7Remaining, decimal Fixed8Remaining, decimal FlexibleRemaining);

public interface IMpavAdvisorService
{
    Task<MpavPeriodDiagnosis?> DiagnoseAsync(MpavAdviceRequest request, CancellationToken cancellationToken = default);
    Task<MpavMonthlyAdvice?> RecommendMonthlyAsync(MpavAdviceRequest request, CancellationToken cancellationToken = default);
    Task<MpavScenarioResult?> EvaluateAsync(MpavScenarioRequest request, CancellationToken cancellationToken = default);
}
