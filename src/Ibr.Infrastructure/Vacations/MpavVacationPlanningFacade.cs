using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;

namespace Ibr.Infrastructure.Vacations;

/// <summary>
/// Fachada H5: mantiene el comportamiento legacy para los métodos aún no migrados,
/// pero expone disponibilidad y postergación calculadas con datos reales de C4.
/// </summary>
public sealed class MpavVacationPlanningFacade(
    IVacationTeamService team,
    IVacationPlanningDataSource dataSource,
    TimeProvider clock) : IVacationPlanningFacade
{
    private readonly LegacyVacationPlanningFacade _legacy = new(team);

    public Task<PlanEnvelope?> GetEnvelopeAsync(EnvelopeRequest request, CancellationToken cancellationToken = default) =>
        _legacy.GetEnvelopeAsync(request, cancellationToken);

    public Task<ValidationResultDto> ValidateBlockAsync(int employeeId, BlockDraft draft, CancellationToken cancellationToken = default) =>
        _legacy.ValidateBlockAsync(employeeId, draft, cancellationToken);

    public Task<BalanceProjectionDto> ProjectBalanceAsync(ProjectionRequest request, CancellationToken cancellationToken = default) =>
        _legacy.ProjectBalanceAsync(request, cancellationToken);

    public Task<SimulationResultDto> SimulateAsync(SimulationRequest request, CancellationToken cancellationToken = default) =>
        _legacy.SimulateAsync(request, cancellationToken);

    public Task<BatchResultDto> ExecuteBatchAsync(BatchRequest request, CancellationToken cancellationToken = default) =>
        _legacy.ExecuteBatchAsync(request, cancellationToken);

    public async Task<AvailabilityResponse> GetAvailabilityAsync(
        AvailabilityRequest request,
        CancellationToken cancellationToken = default)
    {
        var input = await dataSource.GetAvailabilityAsync(
            request.BossEmployeeId,
            request.EmployeeId,
            request.Unrestricted,
            request.AsOf,
            cancellationToken);
        if (input is null)
        {
            return new AvailabilityResponse(false, null, null, ["Sin saldo C4 para el colaborador."]);
        }

        var result = AvailabilityCalculator.Calculate(input);
        return new AvailabilityResponse(
            true,
            input,
            result,
            [
                $"Política {input.Policy}: total {PlanningCents.ToDays(result.UsableCents)} días.",
                $"Vencidas excluidas: {PlanningCents.ToDays(result.ExcludedVencidasCents)} días."
            ]);
    }

    public async Task<PostponementResponse> GetPostponementAsync(
        PostponementRequest request,
        CancellationToken cancellationToken = default)
    {
        var asOf = request.AsOf ?? clock.PeruToday();
        var input = await dataSource.GetPostponementAsync(
            request.BossEmployeeId,
            request.EmployeeId,
            request.Unrestricted,
            asOf,
            request.HorizonMonths,
            cancellationToken);
        if (input is null)
        {
            return new PostponementResponse(false, null, null, ["Sin datos de matriz/C4 para el colaborador."]);
        }

        var result = PostponementCalculator.Calculate(input);
        var notes = new List<string> { result.Recommendation };
        if (result.Warning is not null) notes.Add(result.Warning);
        return new PostponementResponse(true, input, result, notes);
    }
}
