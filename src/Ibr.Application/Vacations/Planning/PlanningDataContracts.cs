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

public sealed record PostponementRequest(
    int BossEmployeeId,
    int EmployeeId,
    bool Unrestricted,
    int HorizonMonths = 4,
    DateOnly? AsOf = null);

public sealed record PostponementResponse(
    bool Found,
    PostponementInput? Input,
    PostponementResult? Result,
    IReadOnlyList<string> Notes);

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

    Task<PostponementInput?> GetPostponementAsync(
        int bossEmployeeId,
        int employeeId,
        bool unrestricted,
        DateOnly asOf,
        int horizonMonths,
        CancellationToken cancellationToken = default);
}
