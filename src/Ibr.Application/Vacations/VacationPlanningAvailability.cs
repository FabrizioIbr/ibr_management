using Ibr.Application.Vacations.Fractionation;

namespace Ibr.Application.Vacations;

public sealed record VacationPlanningAllocationLeg(
    string Period,
    string VinculoLaboralId,
    string EarningPeriodId,
    VacationFractionationPolicy Policy,
    VacationFractionationBlock Block,
    int Days,
    DateOnly StartDate,
    DateOnly EndDate);

public sealed record VacationPlanningAllocationAlternative(
    IReadOnlyList<VacationPlanningAllocationLeg> Legs,
    string Rationale,
    IReadOnlyList<VacationFractionationDiagnostic> PeriodsAfter);

/// <summary>Consulta y simulación sin escritura de disponibilidad y fraccionamiento operativo.</summary>
public sealed record VacationPlanningAvailabilityDto(
    int EmployeeId,
    DateOnly AsOf,
    DateOnly StartDate,
    DateOnly EndDate,
    int RequestedDays,
    int AvailableDays,
    bool IsCovered,
    string? RejectionReason,
    IReadOnlyList<VacationFractionationDiagnostic> Periods,
    IReadOnlyList<VacationPlanningAllocationAlternative> Alternatives,
    IReadOnlyList<VacationPlanningAllocationLeg>? ExistingAllocation = null);
