using Ibr.Application.Vacations.Planning.Contratos;

namespace Ibr.Application.Vacations.Planning;

public sealed record EnvelopeRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    DateOnly AsOf,
    string? TeamId = null,
    VacationMode? CurrentMode = null,
    bool ProjectionExceedsCap = false,
    int DecimalCents = 0,
    bool DecimalConsumed = false);

public sealed record BlockDraft(DateOnly StartDate, DateOnly EndDate, int DaysCents);

public sealed record ValidationResultDto(
    bool IsValid,
    IReadOnlyList<string> Codes,
    string? Message);

public sealed record ProjectionRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    int HorizonMonths);

public sealed record BalanceProjectionDto(
    int PendingCents,
    int ProjectedCents,
    int CapCents,
    bool ExceedsCap,
    IReadOnlyList<string> Notes);

public sealed record SimulationRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    IReadOnlyList<BlockDraft> Changes);

public sealed record SimulationResultDto(
    bool Supported,
    PlanEnvelope? Envelope,
    IReadOnlyList<string> Notes);

public sealed record BatchRequest(
    int BossEmployeeId,
    IReadOnlyList<int> EmployeeIds,
    DateOnly AsOf,
    bool Unrestricted);

public sealed record BatchResultDto(
    bool Supported,
    IReadOnlyList<string> Notes);

public interface IVacationPlanningFacade
{
    Task<PlanEnvelope?> GetEnvelopeAsync(EnvelopeRequest request, CancellationToken cancellationToken = default);
    Task<ValidationResultDto> ValidateBlockAsync(int employeeId, BlockDraft draft, CancellationToken cancellationToken = default);
    Task<BalanceProjectionDto> ProjectBalanceAsync(ProjectionRequest request, CancellationToken cancellationToken = default);
    Task<SimulationResultDto> SimulateAsync(SimulationRequest request, CancellationToken cancellationToken = default);
    Task<BatchResultDto> ExecuteBatchAsync(BatchRequest request, CancellationToken cancellationToken = default);

    /// <summary>Disponibilidad real desde C4, clasificada por bolsa y con CARRY global.</summary>
    Task<AvailabilityResponse> GetAvailabilityAsync(AvailabilityRequest request, CancellationToken cancellationToken = default);

    /// <summary>Simulación real ahora vs postergar, con horizonte de meses.</summary>

    /// <summary>Ritmo puro (piso, elección y meses) para el Centro de Planificación.</summary>
    Task<RitmoResponse> GetRitmoAsync(RitmoRequest request, CancellationToken cancellationToken = default);

    Task<ImpactoPlan?> SimularRangoAsync(RangoSimulacionRequest request, CancellationToken cancellationToken = default);
    Task<ImpactoPlan?> SimularContextoAsync(RangoSimulacionRequest request, CancellationToken cancellationToken = default);
}


/// <summary>
/// H1: fachada que sigue delegando en el motor viejo. No cambia comportamiento:
/// devuelve un envelope marcado LEGACY y deja simulación/lote como no soportados.
/// </summary>
public sealed class LegacyVacationPlanningFacade(IVacationTeamService team) : IVacationPlanningFacade
{
    public async Task<PlanEnvelope?> GetEnvelopeAsync(EnvelopeRequest request, CancellationToken cancellationToken = default)
    {
        var context = await team.GetPlanContextAsync(request.BossEmployeeId, request.EmployeeId, request.Unrestricted, cancellationToken);
        if (context is null) return null;

        var asOf = request.AsOf;
        var maxGoce = context.CriticalDate ?? asOf.AddDays(90);
        var months = MonthsBetween(asOf, maxGoce);
        var meta = PlanningCents.FromDays(context.DaysInRisk);
        var gap = PlanningCents.FromDays(context.PendingToPlan);
        var tentative = PlanningCents.FromDays(context.DaysPlanned);
        var policy = new PlanningPolicy("legacy-default", PolicyScope.Global, null, asOf, null);
        var feasibility = FeasibilityCalculator.Calculate(
            asOf, maxGoce, policy.MargenBukDias, gap, policy.MaxConsecutivos, policy.SeparacionMinimaDias);

        return new PlanEnvelope(
            request.EmployeeId,
            $"Empleado {request.EmployeeId}",
            Mode: null,
            Urgency: months <= policy.MesesSalvacion ? "CRITICA" : months <= policy.MesesVencimiento ? "ALTA" : "DISPONIBLE",
            Base: "LEGACY",
            MetaCents: meta,
            FirmCents: 0,
            TentativeCents: tentative,
            RiskFirmCents: meta,
            GapCents: gap,
            Feasibility: feasibility,
            Blocks: [],
            ProfileViolations: [],
            Reasons: ["Delegado al motor actual: no hay recomendación MPAV todavía."],
            Source: "LEGACY");
    }

    public async Task<ValidationResultDto> ValidateBlockAsync(int employeeId, BlockDraft draft, CancellationToken cancellationToken = default)
    {
        if (draft.EndDate < draft.StartDate)
        {
            return new ValidationResultDto(false, ["FECHA_FIN_MENOR"], "La fecha fin no puede ser anterior al inicio.");
        }

        if (draft.DaysCents <= 0)
        {
            return new ValidationResultDto(false, ["DIAS_INVALIDOS"], "Los días deben ser mayores a cero.");
        }

        return await Task.FromResult(new ValidationResultDto(
            true,
            [PlanningErrors.LegacyValidationPending],
            "Validación básica del adaptador legacy; el motor MPAV aún no está conectado."));
    }

    public async Task<BalanceProjectionDto> ProjectBalanceAsync(ProjectionRequest request, CancellationToken cancellationToken = default)
    {
        var context = await team.GetPlanContextAsync(request.BossEmployeeId, request.EmployeeId, request.Unrestricted, cancellationToken);
        if (context is null)
        {
            return new BalanceProjectionDto(0, 0, 0, false, ["Sin contexto de planificación."]);
        }

        var pending = PlanningCents.FromDays(context.TotalBalance);
        var projected = PlanningCents.FromDays(Math.Max(0m, context.TotalBalance - context.PendingToPlan));
        return new BalanceProjectionDto(
            pending,
            projected,
            PlanningCents.FromDays(30m),
            projected > PlanningCents.FromDays(30m),
            ["Proyección delegada al motor actual; falta el modelo de devengo 2.5/mes."]);
    }

    public Task<SimulationResultDto> SimulateAsync(SimulationRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SimulationResultDto(false, null, [PlanningErrors.NotSupportedYet]));

    public Task<BatchResultDto> ExecuteBatchAsync(BatchRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new BatchResultDto(false, [PlanningErrors.NotSupportedYet]));

    public Task<AvailabilityResponse> GetAvailabilityAsync(AvailabilityRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AvailabilityResponse(false, null, null, [PlanningErrors.NotSupportedYet]));


    public Task<RitmoResponse> GetRitmoAsync(RitmoRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new RitmoResponse(false, null, null, null, null, [PlanningErrors.NotSupportedYet]));

    public Task<ImpactoPlan?> SimularRangoAsync(RangoSimulacionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<ImpactoPlan?>(null);

    public Task<ImpactoPlan?> SimularContextoAsync(RangoSimulacionRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<ImpactoPlan?>(null);

    private static int MonthsBetween(DateOnly from, DateOnly to)
    {
        var months = (to.Year - from.Year) * 12 + to.Month - from.Month;
        if (to.Day < from.Day) months--;
        return Math.Max(0, months);
    }
}

