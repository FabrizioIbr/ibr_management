namespace Ibr.Application.Buk;

/// <summary>
/// Resultado de una sincronización de vacaciones. <see cref="Missing"/> cuenta las solicitudes
/// locales que ya no vienen de Buk (fueron eliminadas), no las rechazadas. <see cref="LedgerUpdated"/>
/// cuenta los colaboradores cuyo C4 (<c>Vacaciones_LedgerFinal</c>) se refrescó con las truncas
/// y compensaciones vigentes de la API (con el Saldo recalculado).
/// <see cref="BalancesOmittedByEligibility"/> cuenta los ingresos futuros (<c>HireDate</c>
/// posterior a hoy en Lima) excluidos de la sincronización de saldos; no son fallidos y entran
/// automáticamente cuando llega su fecha de ingreso. <see cref="OmittedByEligibility"/> cuenta los
/// ingresos futuros excluidos de toda la corrida (no solo de saldos).
/// </summary>
public sealed record VacationSyncResult(
    int Periods,
    int Requests,
    int Missing = 0,
    int LedgerUpdated = 0,
    int Failed = 0,
    string? FailedIds = null,
    int BalancesProcessed = 0,
    int BalancesUpdated = 0,
    int BalancesSkipped = 0,
    int BalancesFailed = 0,
    int BalancesOmittedByEligibility = 0,
    string? BalancesOmittedIds = null,
    int OmittedByEligibility = 0,
    string? OmittedIds = null,
    string? BalancesFailedIds = null,
    int AmbiguousEmployees = 0,
    string? AmbiguousEmployeeIds = null,
    int NewAmbiguousGroups = 0,
    int ChangedAmbiguousGroups = 0,
    int IndependentGroupsUpdated = 0,
    int EmptyValidFeeds = 0,
    int EmptyFeedsWithHistory = 0,
    string? EmptyFeedsWithHistoryIds = null,
    int AmbiguousGroupsPreserved = 0,
    int RequestSyncFailures = 0,
    int PlanReconciliationFailures = 0,
    int EmployeesProcessed = 0,
    int EmployeesFailed = 0,
    string? EmployeeFailedIds = null,
    int ProjectionBlocked = 0,
    string? ProjectionBlockedIds = null,
    int OnboardingGenerated = 0,
    int OnboardingAlreadyIncorporated = 0,
    int OnboardingWithoutValidEvidence = 0,
    int OnboardingPeriodMismatch = 0,
    int OnboardingRequiresReview = 0,
    int OnboardingNormalized = 0,
    string? OnboardingNormalizedIds = null,
    string? OnboardingPeriodMismatchIds = null,
    string? OnboardingRequiresReviewIds = null,
    string? OnboardingOutcome = null,
    string? OnboardingDetail = null);
