namespace Ibr.Application.Vacations;

/// <summary>
/// Consultas de administración de vacaciones: KPIs, solicitudes filtradas,
/// búsqueda de empleados y periodos con asignación FIFO de días gozados.
/// </summary>
public interface IVacationAdminService
{
    Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default);

    /// <param name="employeeIds">
    /// Ámbito autorizado. <c>null</c> = administrador/RRHH (toda la empresa); una colección vacía
    /// no devuelve filas y una colección con ids limita la consulta a esos empleados.
    /// </param>
    Task<VacationKpisDto> GetKpisAsync(IReadOnlyCollection<int>? employeeIds, CancellationToken cancellationToken = default) =>
        GetKpisAsync(cancellationToken);

    Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(
        VacationRequestFilterDto filter,
        IReadOnlyCollection<int>? employeeIds,
        CancellationToken cancellationToken = default) =>
        SearchRequestsAsync(filter, cancellationToken);

    Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(
        string term,
        IReadOnlyCollection<int>? employeeIds,
        CancellationToken cancellationToken = default) =>
        SearchEmployeesAsync(term, cancellationToken);

    Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default);

    /// <summary>Discrepancias Buk vs. Base Maestra registradas para el empleado.</summary>
    Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default);
}

/// <summary>Fila de <c>Auditoria_Discrepancias</c> para la vista de reconciliación.</summary>
public sealed record VacationAuditDto(
    int Id,
    string TipoError,
    string Detalle,
    DateTime Fecha);
