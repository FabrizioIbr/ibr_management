using Ibr.Application.Vacations.Planning.Contratos;

namespace Ibr.Application.Vacations.Planning;

public sealed record AvailabilityRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    DateOnly AsOf);

public sealed record AvailabilityResponse(
    bool Found,
    AvailabilityBucketsInput? Input,
    AvailabilityResult? Result,
    IReadOnlyList<string> Notes);

public sealed record RitmoPeriodInput(
    string Label,
    DateOnly Start,
    DateOnly Limit,
    decimal Saldo,
    decimal Faltante,
    bool EsTrunco);

public sealed record RitmoInput(
    DateOnly FechaReferencia,
    DateOnly FechaLimite,
    int SBrutoCents,
    int UsableNowCents,
    IReadOnlyList<ExistenteRitmo> Existentes,
    string Nivel = "operativo",
    int SeparacionMinimaDias = 1,
    int MaxDiasEleccion = 5);

public sealed record RitmoRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    int HorizonMonths = 12,
    DateOnly? AsOf = null,
    RitmoPeriodInput? Period = null);

public sealed record RitmoResponse(
    bool Found,
    ResultadoRitmo? Resultado,
    ImpactoPlan? ConExistentes,
    IReadOnlyList<ExistenteRitmo>? Existentes,
    int? SNetoCents,
    IReadOnlyList<string> Notes);
public sealed record RangoSimulacionRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    DateOnly Inicio,
    DateOnly Fin,
    int HorizonMonths = 12,
    DateOnly? AsOf = null,
    RitmoPeriodInput? Period = null,
    int? ExcludePlanId = null,
    DateOnly? Inicio2 = null,
    DateOnly? Fin2 = null);

/// <summary>
/// Traduce C4/Buk a las entradas puras del motor. Vive fuera del dominio para
/// que el motor siga sin depender de EF, SQL ni de la UI.
/// </summary>
public interface IVacationPlanningDataSource
{
    Task<AvailabilityBucketsInput?> GetAvailabilityAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        CancellationToken cancellationToken = default);

    Task<RitmoInput?> GetRitmoInputAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        int horizonMonths,
        RitmoPeriodInput? period = null,
        int? excludePlanId = null,
        CancellationToken cancellationToken = default);
}


