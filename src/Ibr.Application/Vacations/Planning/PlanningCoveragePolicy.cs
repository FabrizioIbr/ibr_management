using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations.Planning;

/// <summary>
/// Perspectiva única de cobertura de planificación.
/// Un plan aprobador (o incorporado formalmente) es la fuente de verdad; una solicitud BUK
/// solo se reconoce como cumplimiento cuando está asociada válidamente al plan.
/// No usa fórmulas de Piso/N/K/Holgura: solo decide qué registros alimentan el motor.
/// </summary>
public static class PlanningCoverageKind
{
    public const string Local = "Local";
    public const string Conciliated = "Conciliado";
}

public sealed record PlanningCoveragePlanInput(
    int PlanId,
    int EmployeeId,
    string? ConnectId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Origin,
    string Status,
    int? RequestId,
    DateTime? UpdatedAt);

public sealed record PlanningCoverageRequestInput(
    int VacationId,
    int EmployeeId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Status,
    bool RequiresAudit);

public sealed record PlanningCoverageInput(
    int EmployeeId,
    DateOnly AsOf,
    decimal TargetDays,
    IReadOnlyList<PlanningCoveragePlanInput> Plans,
    IReadOnlyList<PlanningCoverageRequestInput> Requests,
    int? ExcludePlanId = null,
    decimal? OfficialAvailableDays = null,
    DateOnly? HistoricalRegularizationStart = null);

public sealed record PlanningCoverageItem(
    string Kind,
    int? PlanId,
    int? RequestId,
    string? ConnectId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string PlanStatus,
    string? RequestStatus);

public sealed record PlanningCoverageExcludedRequest(
    PlanningCoverageRequestInput Request,
    string Reason,
    bool RequiresReview,
    bool IsHistoricalRegularized = false);

public sealed record PlanningCoverageResult(
    IReadOnlyList<PlanningCoveragePlanInput> OriginalPlans,
    IReadOnlyList<PlanningCoveragePlanInput> FormallyIncorporatedPlans,
    IReadOnlyList<PlanningCoveragePlanInput> PlansWithoutConciliation,
    IReadOnlyList<PlanningCoveragePlanInput> ConciliatedPlans,
    IReadOnlyList<PlanningCoverageItem> CoverageItems,
    IReadOnlyList<PlanningCoverageRequestInput> OfficialRequests,
    IReadOnlyList<PlanningCoverageExcludedRequest> ExcludedRequests,
    IReadOnlySet<int> PendingPlanIds,
    IReadOnlySet<int> PendingRequestIds,
    decimal LocalUnconciliatedDays,
    decimal ConciliatedBukDays,
    decimal TotalPlanningCoverageDays,
    decimal PendingPlanningDays,
    int PendingConciliations,
    decimal? OfficialAvailableDays,
    IReadOnlyList<PlanningCoverageRequestInput>? HistoricalRegularizedRequests = null,
    IReadOnlySet<int>? HistoricalRegularizedRequestIds = null)
{
    public decimal PlanningTargetDays => TargetDays;

    public decimal TargetDays { get; init; }

    public IReadOnlyList<PlanningCoverageRequestInput> HistoricalRequests => HistoricalRegularizedRequests ?? [];

    public IReadOnlySet<int> HistoricalRequestIds => HistoricalRegularizedRequestIds ?? new HashSet<int>();
}

public static class PlanningCoverageBuilder
{
    private static readonly string[] ClosedStatuses = ["rejected", "cancelled", "canceled"];

    public static PlanningCoverageResult Build(PlanningCoverageInput input)
    {
        var plans = input.Plans
            .Where(plan => plan.EmployeeId == input.EmployeeId)
            .Where(plan => input.ExcludePlanId is null || plan.PlanId != input.ExcludePlanId)
            .ToList();
        var requests = input.Requests
            .Where(request => request.EmployeeId == input.EmployeeId)
            .ToList();
        var activeRequests = requests.Where(IsActive).ToList();
        var activeById = activeRequests
            .GroupBy(request => request.VacationId)
            .ToDictionary(group => group.Key, group => group.First());

        var allOriginalPlans = plans
            .Where(plan => !string.Equals(plan.Origin, VacationPlanOrigin.BukEspejo, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var originalPlans = allOriginalPlans
            .Where(plan => plan.EndDate >= input.AsOf)
            .ToList();

        var plansByExactDates = allOriginalPlans
            .GroupBy(plan => (plan.StartDate, plan.EndDate))
            .ToDictionary(group => group.Key, group => group.ToList());

        var validPlanIds = new HashSet<int>();
        var validRequestIds = new HashSet<int>();
        foreach (var request in activeRequests)
        {
            if (!plansByExactDates.TryGetValue((request.StartDate, request.EndDate), out var candidates)
                || candidates.Count != 1)
            {
                continue;
            }

            var plan = candidates[0];
            if (plan.RequestId == request.VacationId)
            {
                validPlanIds.Add(plan.PlanId);
                validRequestIds.Add(request.VacationId);
            }
        }

        var excludedRequests = new List<PlanningCoverageExcludedRequest>();
        var historicalRequests = new List<PlanningCoverageRequestInput>();
        var historicalRequestIds = new HashSet<int>();
        var pendingRequestIds = new HashSet<int>();
        foreach (var request in activeRequests)
        {
            if (validRequestIds.Contains(request.VacationId)) continue;

            var exact = plansByExactDates.GetValueOrDefault((request.StartDate, request.EndDate)) ?? [];
            var overlapping = allOriginalPlans
                .Where(plan => plan.StartDate <= request.EndDate && plan.EndDate >= request.StartDate)
                .ToList();

            // Las solicitudes aprobadas anteriores al inicio del control son regularizadas
            // históricas, pero solo si no existe un plan original que las cruce. Un plan real
            // con fechas distintas sigue siendo un descuadre que debe revisarse.
            var isHistorical = !request.RequiresAudit
                && string.Equals((request.Status ?? string.Empty).Trim(), "approved", StringComparison.OrdinalIgnoreCase)
                && input.HistoricalRegularizationStart is { } cutoff
                && request.EndDate < cutoff
                && exact.Count == 0
                && overlapping.Count == 0;

            if (isHistorical)
            {
                historicalRequests.Add(request);
                historicalRequestIds.Add(request.VacationId);
                excludedRequests.Add(new PlanningCoverageExcludedRequest(
                    request,
                    "Regularizada — Goce histórico.",
                    RequiresReview: false,
                    IsHistoricalRegularized: true));
                continue;
            }

            var reason = exact.Count > 1
                ? "Asociación ambigua: más de un plan coincide."
                : exact.Count == 1
                    ? "La coincidencia exacta no tiene asociación formal persistida."
                    : overlapping.Count > 0
                        ? "Descuadre: existe un plan con fechas diferentes."
                        : "Solicitud sin planificación local.";

            excludedRequests.Add(new PlanningCoverageExcludedRequest(request, reason, true));
            if (overlapping.Count == 0)
            {
                pendingRequestIds.Add(request.VacationId);
            }
        }

        var pendingPlanIds = new HashSet<int>();
        var coverageCandidates = new List<PlanningCoverageItem>();
        var plansWithout = new List<PlanningCoveragePlanInput>();
        var conciliated = new List<PlanningCoveragePlanInput>();

        foreach (var plan in allOriginalPlans)
        {
            var isConciliated = validPlanIds.Contains(plan.PlanId);
            var overlaps = activeRequests.Any(request =>
                request.EmployeeId == plan.EmployeeId
                && request.StartDate <= plan.EndDate
                && request.EndDate >= plan.StartDate);

            if (!isConciliated && overlaps)
            {
                pendingPlanIds.Add(plan.PlanId);
            }

            if (isConciliated) conciliated.Add(plan);
            else plansWithout.Add(plan);

            if (CountsAsCoverage(plan, isConciliated, input.AsOf, activeById))
            {
                coverageCandidates.Add(new PlanningCoverageItem(
                    isConciliated ? PlanningCoverageKind.Conciliated : PlanningCoverageKind.Local,
                    plan.PlanId,
                    isConciliated && plan.RequestId is { } requestId ? requestId : null,
                    plan.ConnectId,
                    plan.StartDate,
                    plan.EndDate,
                    plan.Days,
                    plan.Status,
                    isConciliated && plan.RequestId is { } linkedId && activeById.TryGetValue(linkedId, out var linked)
                        ? linked.Status
                        : null));
            }
        }

        // Dos registros locales idénticos no pueden duplicar la cobertura. Se conserva el
        // conciliado si existe; en caso contrario, el primero por Id.
        var coverageItems = coverageCandidates
            .GroupBy(item => (item.StartDate, item.EndDate))
            .Select(group => group
                .OrderByDescending(item => item.Kind == PlanningCoverageKind.Conciliated)
                .ThenBy(item => item.PlanId)
                .First())
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.EndDate)
            .ToList();

        var localDays = coverageItems
            .Where(item => item.Kind == PlanningCoverageKind.Local)
            .Sum(item => item.Days);
        var conciliatedDays = coverageItems
            .Where(item => item.Kind == PlanningCoverageKind.Conciliated)
            .Sum(item => item.Days);
        var total = localDays + conciliatedDays;
        var pendingKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plan in pendingPlanIds)
        {
            var planInput = allOriginalPlans.First(item => item.PlanId == plan);
            pendingKeys.Add($"plan:{planInput.StartDate:yyyyMMdd}:{planInput.EndDate:yyyyMMdd}");
        }
        foreach (var request in pendingRequestIds)
        {
            pendingKeys.Add($"request:{request}");
        }

        return new PlanningCoverageResult(
            OriginalPlans: originalPlans,
            FormallyIncorporatedPlans: allOriginalPlans
                .Where(plan => string.Equals(plan.Origin, VacationPlanOrigin.BukIncorporado, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            PlansWithoutConciliation: plansWithout,
            ConciliatedPlans: conciliated,
            CoverageItems: coverageItems,
            OfficialRequests: activeRequests,
            ExcludedRequests: excludedRequests,
            PendingPlanIds: pendingPlanIds,
            PendingRequestIds: pendingRequestIds,
            LocalUnconciliatedDays: localDays,
            ConciliatedBukDays: conciliatedDays,
            TotalPlanningCoverageDays: total,
            PendingPlanningDays: Math.Max(0m, input.TargetDays - total),
            PendingConciliations: pendingKeys.Count,
            OfficialAvailableDays: input.OfficialAvailableDays,
            HistoricalRegularizedRequests: historicalRequests,
            HistoricalRegularizedRequestIds: historicalRequestIds)
        {
            TargetDays = input.TargetDays
        };
    }

    /// <summary>
    /// Un plan cuenta como cobertura cuando termina hoy o en el futuro. Un plan ya finalizado solo
    /// sigue contando si está formalmente conciliado con una solicitud que aún no fue aprobada: las
    /// solicitudes aprobadas ya fueron publicadas al Ledger (goce o reserva) y volver a contarlas
    /// duplicaría el descuento. Una solicitud pendiente, en cambio, todavía no descuenta saldo, por
    /// lo que su plan debe contarse aunque su fecha haya pasado.
    /// </summary>
    private static bool CountsAsCoverage(
        PlanningCoveragePlanInput plan,
        bool isConciliated,
        DateOnly asOf,
        IReadOnlyDictionary<int, PlanningCoverageRequestInput> activeById) =>
        plan.EndDate >= asOf
        || (isConciliated
            && plan.RequestId is { } requestId
            && activeById.TryGetValue(requestId, out var request)
            && !IsApprovedStatus(request.Status));

    public static bool IsActive(PlanningCoverageRequestInput request) =>
        !request.RequiresAudit && !IsClosedStatus(request.Status);

    private static bool IsApprovedStatus(string? status) =>
        string.Equals((status ?? string.Empty).Trim(), "approved", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Estados de BUK que ya no representan cobertura vigente. Es la regla única que comparten
    /// la matriz/cobertura y el embudo de indicadores.
    /// </summary>
    public static bool IsClosedStatus(string? status) =>
        ClosedStatuses.Contains((status ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Configuración del inicio del control de planificación. Las solicitudes aprobadas que
/// terminaron antes de esta fecha se presentan como regularizadas históricas y no como deuda
/// de conciliación. La fecha es de negocio (America/Lima); no altera estados de BUK.
/// </summary>
public sealed class PlanificacionControlOptions
{
    public const string SectionName = "PlanificacionControl";
    public static readonly DateOnly DefaultStart = new(2026, 11, 30);

    public DateOnly FechaInicioControlPlanificacion { get; set; } = DefaultStart;
    public string TimeZoneId { get; set; } = "America/Lima";
    public bool MpavRecommendationsEnabled { get; set; }
    public bool MpavEnforceMinimum { get; set; }
    public bool JointPlanningEnabled { get; set; }

}
