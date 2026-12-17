namespace Ibr.Application.Maestros;

public sealed record EmployeeDirectoryQuery(
    string? Search = null,
    int? CompanyId = null,
    string? EmploymentStatus = null,
    string? Department = null,
    string? Area = null,
    int? CargoId = null,
    int? BossEmployeeId = null,
    DateOnly? HireFrom = null,
    DateOnly? HireTo = null,
    int Page = 1,
    int PageSize = 25);

public sealed record EmployeeDirectoryOption(int? Id, string Label);

public sealed record EmployeeDirectoryFilters(
    IReadOnlyList<EmployeeDirectoryOption> Companies,
    IReadOnlyList<EmployeeDirectoryOption> Cargos,
    IReadOnlyList<EmployeeDirectoryOption> Bosses,
    IReadOnlyList<string> EmploymentStatuses,
    IReadOnlyList<string> Departments,
    IReadOnlyList<string> Areas);

public sealed record EmployeeDirectoryRow(
    int EmployeeId,
    string FullName,
    string Email,
    string? DocumentNumber,
    string? Cargo,
    string? Area,
    string? Department,
    string? BukDepartment,
    string? Company,
    string? Status,
    DateOnly? HireDate,
    string? BukBoss,
    string? InternalBoss);

public sealed record EmployeeDirectoryPage(
    IReadOnlyList<EmployeeDirectoryRow> Items,
    int Total,
    int TotalEmployees,
    int Page,
    int PageSize,
    EmployeeDirectoryFilters Filters);

public sealed record EmployeeProfile(
    int EmployeeId,
    string FullName,
    string Email,
    string? DocumentType,
    string? DocumentNumber,
    string? Company,
    int CompanyId,
    string? Status,
    DateOnly? HireDate,
    DateOnly? TerminationDate,
    string? TerminationReason,
    string? Cargo,
    string? Area,
    string? Department,
    string? BukDepartment,
    string? BukBoss,
    string? InternalBoss,
    string? ContractType,
    string? LaborRegime,
    int? WeeklyHours,
    int? WorkingDaysPerWeek,
    string? WorkingDaysDetail,
    decimal? AnnualVacationDays,
    decimal? StoredBukBalance,
    DateTime? BukBalanceSyncedAt);

public sealed record EmployeeVacationMovement(
    int MovementId,
    DateOnly Date,
    string Type,
    string? Bag,
    string? Period,
    decimal Days,
    string State,
    string? ReferenceType,
    int? ReferenceId,
    int? ReversalOfMovementId,
    string? EarningPeriodId);

public interface IEmployeeDirectoryQueryService
{
    Task<EmployeeDirectoryPage> SearchAsync(EmployeeDirectoryQuery query, CancellationToken cancellationToken = default);
    Task<EmployeeProfile?> GetProfileAsync(int employeeId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeVacationMovement>> GetVacationMovementsAsync(int employeeId, CancellationToken cancellationToken = default);
}
