namespace Ibr.Application.Vacations;

/// <summary>Comando de aplicación. DryRun es verdadero por defecto; persistir exige aprobar explícitamente la huella revisada.</summary>
public sealed record VacationLedgerRegularizationApplyCommand(
    int EmployeeId,
    IReadOnlyList<VacationRegularizationRightTarget> RightTargets,
    IReadOnlyList<VacationRegularizationRequestTarget> RequestTargets,
    IReadOnlyList<VacationRegularizationAggregateConsumptionTarget>? AggregateTargets = null,
    bool DryRun = true,
    bool CandidateApproved = false,
    string? ApprovedSimulationKey = null,
    string? Actor = null)
{
    public string? EvidenceReference { get; init; }
    public string? Justification { get; init; }
    public bool AuditRightAdjustment { get; init; }
}

public sealed record VacationLedgerRegularizationApplyResult(
    string Status,
    VacationLedgerRegularizationSimulationResult Simulation,
    int MovementsInserted,
    int AssignmentsInserted,
    int ClosuresUpdated);
