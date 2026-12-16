namespace Ibr.Application.Remuneraciones;

public sealed record VacationManagementFindingDto(
    string Id,
    int EmployeeId,
    string EmployeeName,
    string? DocumentNumber,
    string? AreaName,
    string Type,
    string Severity,
    string Confidence,
    string Status,
    string Title,
    string Detail,
    string Recommendation,
    string? Period,
    decimal? Days,
    bool AffectsPlanning,
    int? MovementId = null)
{
    /// <summary>Movimientos que representan la misma operaci�n con la misma evidencia estable.</summary>
    public IReadOnlyList<int> RelatedMovementIds { get; init; } = [];
}

public sealed record VacationManagementDashboardQuery(
    string? Search = null,
    int? AreaId = null,
    string? Type = null,
    string? Severity = null,
    string? Status = null,
    int Page = 1,
    int PageSize = 50);

public sealed record VacationManagementDashboardDto(
    int EmployeesPending,
    int CriticalFindings,
    int PendingAttributions,
    int PendingPurchases,
    int ResolvedFindings,
    int PlanningImpacts,
    int Total,
    IReadOnlyList<VacationManagementFindingDto> Findings,
    IReadOnlyList<VacationManagementFindingDto> Resolved,
    IReadOnlyList<string> Areas)
{
    public int CasesToResolve { get; init; }
}

public sealed record VacationManagementEmployeeDto(
    int EmployeeId,
    string Name,
    string? DocumentNumber,
    string? AreaName,
    string? Department,
    string? Status,
    DateOnly? HireDate,
    decimal? BukBalance,
    decimal? BukLegalBalance,
    decimal? BukExpiredBalance,
    DateTime? BukObservedAt,
    decimal ConsolidatedBalance,
    IReadOnlyList<VacationManagementPeriodDto> Periods,
    IReadOnlyList<VacationManagementRequestDto> Requests,
    IReadOnlyList<VacationManagementAgreementDto> Purchases,
    IReadOnlyList<VacationManagementAgreementDto> Accumulations,
    IReadOnlyList<VacationManagementMovementDto> Movements,
    IReadOnlyList<VacationManagementFindingDto> Findings)
{
    public IReadOnlyList<VacationManagementLinkDto> Links { get; init; } = [];
    public IReadOnlyList<VacationManagementFunctionalPeriodDto> FunctionalPeriods { get; init; } = [];
    public decimal ReservedDays { get; init; }
    public decimal SuspenseBalance { get; init; }
    public decimal? AvailableAfterReservations { get; init; }
    public decimal? BukBalanceDifference { get; init; }
    public DateTime? LedgerCalculatedAt { get; init; }
}

public sealed record VacationManagementLinkDto(
    string VinculoLaboralId,
    DateOnly HireDate,
    DateOnly? TerminationDate,
    bool IsCurrent);

public sealed record VacationManagementEmployeeOptionDto(
    int EmployeeId,
    string Name,
    string? DocumentNumber,
    string? AreaName,
    string? Department,
    string? Status);

public sealed record VacationManagementPeriodDto(
    string Period,
    string Bag,
    DateOnly? Start,
    DateOnly? End,
    DateOnly? MaxUseDate,
    decimal Earned,
    decimal Taken,
    decimal Compensated,
    decimal Expired,
    decimal Truncated,
    decimal Accumulated,
    decimal Reserved,
    decimal Suspense,
    decimal Balance,
    string? Confidence)
{
    public decimal? BukEarnedDays { get; init; }
    public string? VinculoLaboralId { get; init; }
    public string? EarningPeriodId { get; init; }
}

/// <summary>
/// Presentación funcional construida desde las cuentas oficiales del Ledger. Los importes de saldo,
/// reservas y disponibilidad son los resultados de VacationLedgerAccounts; las bolsas quedan como evidencia.
/// </summary>
public sealed record VacationManagementFunctionalPeriodDto(
    string Period,
    string VinculoLaboralId,
    DateOnly? Start,
    DateOnly? End,
    DateOnly? MaxUseDate,
    decimal AcquiredDays,
    decimal GeneratedDays,
    decimal UsedDays,
    decimal PurchasedDays,
    decimal ProtectedAccumulationDays,
    decimal PendingDays,
    decimal ReservedDays,
    decimal? AvailableDays,
    string Status,
    IReadOnlyList<VacationManagementPeriodDto> Bags)
{
    public IReadOnlyList<VacationManagementRequestDto> Requests { get; init; } = [];
    public IReadOnlyList<VacationManagementAgreementDto> Purchases { get; init; } = [];
    public IReadOnlyList<VacationManagementAgreementDto> Accumulations { get; init; } = [];
    public IReadOnlyList<VacationManagementMovementDto> Operations { get; init; } = [];
}

public sealed record VacationManagementRequestDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    string Status,
    decimal CalendarDays,
    decimal WorkingDays,
    IReadOnlyList<VacationManagementAssignmentDto> Assignments)
{
    public string AccountingStatus { get; init; } = "Sin identificar";
    public bool HasEffectiveReservation { get; init; }
    public decimal? RecognizedDays { get; init; }
}

public sealed record VacationManagementAssignmentDto(
    int MovementId,
    string Bag,
    string? Period,
    string? EarningPeriodId,
    string? VinculoLaboralId,
    decimal Days,
    bool IsValid);

public sealed record VacationManagementAgreementDto(
    int Id,
    bool IsHistorical,
    string Period,
    decimal Days,
    string Status,
    string? AccountingStatus,
    int? MovementId,
    bool DocumentSigned,
    bool DocumentUploadedToBuk,
    DateOnly? DocumentDate,
    string? LegalDocumentNumber,
    string? SourceRecordKey);

public sealed record VacationManagementMovementDto(
    int Id,
    DateOnly Date,
    string Type,
    string? Bag,
    string? Period,
    string? EarningPeriodId,
    string? VinculoLaboralId,
    decimal Days,
    string? ReferenceType,
    int? ReferenceId,
    string? SourceSystem,
    string? SourceRecordKey,
    string? PostingKey,
    int? ReversalOfMovementId,
    string? Confidence,
    string? ReviewState,
    string? Reason);

public sealed record VacationCompensationAttributionInput(
    int EmployeeId,
    int MovementId,
    string Period,
    string VinculoLaboralId,
    string Justification,
    string EvidenceReference,
    string Actor,
    string SimulationKey)
{
    public int? PurchaseAgreementId { get; init; }
    public bool CreateHistoricalPurchaseAgreement { get; init; }
    public int? C4EvidenceMovementId { get; init; }
}

public sealed record VacationCompensationAttributionSimulationDto(
    bool CanApply,
    int EmployeeId,
    int MovementId,
    string? SourcePeriod,
    string TargetPeriod,
    string VinculoLaboralId,
    decimal Days,
    decimal GlobalBefore,
    decimal GlobalAfter,
    decimal PeriodBefore,
    decimal PeriodAfter,
    decimal SuspenseBefore,
    decimal SuspenseAfter,
    decimal PlanningCommitments,
    string Confidence,
    string Detail,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> PeriodOptions,
    string SimulationKey)
{
    public IReadOnlyList<VacationC4EvidenceOptionDto> C4EvidenceMovementOptions { get; init; } = [];
    public string RecommendationBasis { get; init; } = "";
}

public sealed record VacationC4EvidenceOptionDto(int MovementId, string Label);

public sealed record VacationRightAdjustmentInput(
    int EmployeeId,
    string Period,
    decimal TargetEarnedDays,
    string VinculoLaboralId,
    string EarningPeriodId,
    string EvidenceReference,
    string Justification,
    string Actor,
    string SimulationKey);

public sealed record VacationRightAdjustmentSimulationDto(
    bool CanApply,
    int EmployeeId,
    string Period,
    decimal CurrentEarnedDays,
    decimal TargetEarnedDays,
    decimal DeltaDays,
    decimal GlobalBefore,
    decimal GlobalAfter,
    decimal PeriodBalanceBefore,
    decimal PeriodBalanceAfter,
    string Confidence,
    string Detail,
    IReadOnlyList<string> Warnings,
    string SimulationKey)
{
    public IReadOnlyList<int> BukEvidenceIds { get; init; } = [];
    public string BukEvidenceKey { get; init; } = string.Empty;
    public DateOnly? PeriodStart { get; init; }
    public DateOnly? PeriodEnd { get; init; }
}

public sealed record VacationRightAdjustmentResultDto(
    bool Applied,
    bool AlreadyApplied,
    bool Verified,
    int MovementId,
    int AuditId,
    VacationRightAdjustmentSimulationDto Simulation,
    string Message);

public sealed record VacationCompensationAttributionResultDto(
    bool Applied,
    bool AlreadyApplied,
    bool CauseResolved,
    int ReversalMovementId,
    int AttributedMovementId,
    int AuditId,
    VacationCompensationAttributionSimulationDto Simulation,
    string Message)
{
    public bool ConsistencyPending { get; init; }
}

public interface IVacationManagementService
{
    Task<VacationManagementDashboardDto> GetDashboardAsync(
        VacationManagementDashboardQuery query,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VacationManagementEmployeeOptionDto>> SearchEmployeesAsync(
        string term,
        int limit = 20,
        CancellationToken cancellationToken = default);

    Task<VacationManagementEmployeeDto?> GetEmployeeCaseAsync(
        int employeeId,
        CancellationToken cancellationToken = default);

    Task<VacationCompensationAttributionSimulationDto> SimulateAttributionAsync(
        VacationCompensationAttributionInput input,
        CancellationToken cancellationToken = default);

    Task<VacationCompensationAttributionResultDto> ApplyAttributionAsync(
        VacationCompensationAttributionInput input,
        CancellationToken cancellationToken = default);

    Task<VacationRightAdjustmentSimulationDto> SimulateRightAdjustmentAsync(
        VacationRightAdjustmentInput input,
        CancellationToken cancellationToken = default);

    Task<VacationRightAdjustmentResultDto> ApplyRightAdjustmentAsync(
        VacationRightAdjustmentInput input,
        CancellationToken cancellationToken = default);

    Task<bool> RetryPendingConsistencyAsync(int auditId, CancellationToken cancellationToken = default);
}

