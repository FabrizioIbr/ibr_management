namespace Ibr.Application.Vacations;

/// <summary>
/// Propuesta FIFO de solo lectura para una solicitud aprobada sin asignar. No escribe ni llama al
/// guard: solo lee movimientos, solicitudes y periodos laborales.
/// </summary>
public interface IVacationFifoProposalService
{
    Task<VacationFifoProposalDto> ProposeAsync(
        int employeeId,
        CancellationToken cancellationToken = default,
        int? excludeGoceForVacationId = null,
        IReadOnlyDictionary<int, IReadOnlyList<VacationFifoFixedAllocation>>? fixedAllocations = null);
}

public sealed record VacationFifoFixedAllocation(string Bag, string Period, decimal Days);

public sealed record VacationFifoProposalDto(
    int EmployeeId,
    DateOnly AsOf,
    string DefaultOrderMode,
    DateOnly? AperturaCutoff,
    IReadOnlyList<VacationProposalBagDto> Bolsas,
    IReadOnlyList<VacationProposalRequestDto> Solicitudes,
    IReadOnlyList<VacationProposalCaseDto> Casos);

public sealed record VacationProposalBagDto(
    string? Period,
    string Bag,
    decimal Days,
    DateOnly? ExpiresOn,
    bool EsAcumulada,
    string? VinculoLaboralId = null);

public sealed record VacationProposalRequestDto(
    int VacationId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days,
    string Status,
    string OrderMode,
    IReadOnlyList<VacationProposalAllocationDto> Assignments);

public sealed record VacationProposalAllocationDto(
    string Bag,
    string? Period,
    DateOnly From,
    DateOnly To,
    decimal Days,
    bool EsAdelantada);

public sealed record VacationProposalCaseDto(
    int? VacationId,
    string Kind,
    string Detail,
    decimal? Days);

public static class VacationProposalStatus
{
    public const string Completa = "Completa";
    public const string Parcial = "Parcial";
    public const string Revision = "Revision";
}

public static class VacationOrderMode
{
    public const string VencidasPrimero = "VencidasPrimero";
    public const string LegalesPrimero = "LegalesPrimero";
}

public static class VacationProposalCaseKind
{
    public const string Solapada = "Solapada";
    public const string DiasInconsistentes = "DiasInconsistentes";
    public const string CruzaCorteApertura = "CruzaCorteApertura";
    public const string SinSaldo = "SinSaldo";
    public const string AdelantoSugerido = "AdelantoSugerido";
    public const string SolicitudHistorica = "SolicitudHistorica";
    public const string Reasignada = "Reasignada";
    public const string ConfianzaBaja = "ConfianzaBaja";
}
