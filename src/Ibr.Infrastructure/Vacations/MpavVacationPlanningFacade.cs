using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;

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


    public async Task<RitmoResponse> GetRitmoAsync(
        RitmoRequest request,
        CancellationToken cancellationToken = default)
    {
        var asOf = request.AsOf ?? clock.PeruToday();
        var input = await dataSource.GetRitmoInputAsync(
            request.BossEmployeeId,
            request.EmployeeId,
            request.Unrestricted,
            asOf,
            request.HorizonMonths,
            request.Period,
            excludePlanId: null,
            cancellationToken);
        if (input is null)
        {
            return new RitmoResponse(false, null, null, null, null, ["Sin datos de matriz/C4 para el colaborador."]);
        }

        var entrada = new EntradaRitmo(
            input.FechaReferencia,
            input.FechaLimite,
            PlanningCents.ToDays(input.SBrutoCents),
            PlanningCents.ToDays(input.UsableNowCents),
            Nivel: input.Nivel,
            SeparacionMinimaDias: input.SeparacionMinimaDias,
            MaxDiasEleccion: input.MaxDiasEleccion);
        var existentes = input.Existentes;
        var existenteCents = existentes.Sum(item =>
            PlanningCents.FromDays(item.Fin.DayNumber - item.Inicio.DayNumber + 1));
        var sNeto = Math.Max(0, input.SBrutoCents - existenteCents);
        // La curva visible debe partir del S neto: los planes/solicitudes
        // existentes ya descuentan riesgo (Marcell: 27 bruto - 16 = 11).
        var resultado = MotorRitmoForma.Calcular(entrada with { DiasEnRiesgo = PlanningCents.ToDays(sNeto) });
        var conExistentes = MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            entrada,
            [],
            existentes.Select(item => new BloqueSimulacion(item.Inicio, item.Fin, item.Id)).ToList()));
        return new RitmoResponse(
            true,
            resultado,
            conExistentes,
            existentes,
            sNeto,
            [resultado.MensajePrincipal.Texto]);
    }

    public async Task<ImpactoPlan?> SimularContextoAsync(
        RangoSimulacionRequest request,
        CancellationToken cancellationToken = default)
    {
        var asOf = request.AsOf ?? clock.PeruToday();
        var input = await dataSource.GetRitmoInputAsync(
            request.BossEmployeeId,
            request.EmployeeId,
            request.Unrestricted,
            asOf,
            request.HorizonMonths,
            request.Period,
            request.ExcludePlanId,
            cancellationToken);
        if (input is null) return null;

        var entrada = new EntradaRitmo(
            input.FechaReferencia,
            input.FechaLimite,
            PlanningCents.ToDays(input.SBrutoCents),
            PlanningCents.ToDays(input.UsableNowCents),
            Nivel: input.Nivel,
            SeparacionMinimaDias: input.SeparacionMinimaDias,
            MaxDiasEleccion: input.MaxDiasEleccion);

        return MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            entrada,
            [],
            input.Existentes
                .Select(item => new BloqueSimulacion(item.Inicio, item.Fin, item.Id))
                .ToList()));
    }
    public async Task<ImpactoPlan?> SimularRangoAsync(
        RangoSimulacionRequest request,
        CancellationToken cancellationToken = default)
    {
        var asOf = request.AsOf ?? clock.PeruToday();
        var input = await dataSource.GetRitmoInputAsync(
            request.BossEmployeeId,
            request.EmployeeId,
            request.Unrestricted,
            asOf,
            request.HorizonMonths,
            request.Period,
            request.ExcludePlanId,
            cancellationToken);
        if (input is null) return null;

        var entrada = new EntradaRitmo(
            input.FechaReferencia,
            input.FechaLimite,
            PlanningCents.ToDays(input.SBrutoCents),
            PlanningCents.ToDays(input.UsableNowCents),
            Nivel: input.Nivel,
            SeparacionMinimaDias: input.SeparacionMinimaDias,
            MaxDiasEleccion: input.MaxDiasEleccion);

        var bloques = new List<BloqueSimulacion>
        {
            new(request.Inicio, request.Fin)
        };
        if (request.Inicio2 is { } inicio2 && request.Fin2 is { } fin2)
        {
            bloques.Add(new BloqueSimulacion(inicio2, fin2));
        }

        return MotorRitmoForma.SimularPlan(new EntradaSimulacion(
            entrada,
            bloques,
            input.Existentes
                .Select(item => new BloqueSimulacion(item.Inicio, item.Fin, item.Id))
                .ToList()));
    }
}

