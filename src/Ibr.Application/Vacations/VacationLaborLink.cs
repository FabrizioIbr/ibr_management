using Ibr.Application.Ceses;
using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Identidad canónica de un vínculo laboral. La clave se reutiliza de <see cref="CesesClaves"/>
/// (<c>BUK:{EmployeeID}:{FechaIngreso}</c>) para no introducir un segundo identificador.
/// Un mismo <c>EmployeeID</c> puede tener varios vínculos por reingreso; nunca se unen por
/// igualdad de empleado.
/// </summary>
public sealed record VacationLaborLink(
    int EmployeeId,
    string VinculoLaboralId,
    DateOnly HireDate,
    DateOnly? TerminationDate,
    bool IsCurrent,
    int? EmployeePeriodId = null)
{
    /// <summary>True si <paramref name="date"/> cae dentro de la vigencia del vínculo.</summary>
    public bool Contains(DateOnly date) =>
        date >= HireDate && (TerminationDate is null || date <= TerminationDate);
}

/// <summary>
/// Resuelve los vínculos de un empleado reutilizando <see cref="EmployeePeriod"/> (historial de
/// reingresos) y el vínculo vigente de <see cref="Employee.HireDate"/>/<c>FechaCese</c>.
/// No infiere ausencia de reingreso porque <c>EmpleadoPeriodos</c> esté vacío.
/// </summary>
public static class VacationLaborLinkResolver
{
    public static IReadOnlyList<VacationLaborLink> Resolve(
        int employeeId,
        DateOnly? hireDate,
        DateOnly? terminationDate = null,
        IEnumerable<EmployeePeriod>? periods = null)
    {
        var links = new Dictionary<string, VacationLaborLink>(StringComparer.OrdinalIgnoreCase);

        foreach (var period in (periods ?? []).OrderBy(period => period.PreviousHireDate))
        {
            if (period.PreviousHireDate is not { } periodHireDate) continue;

            var key = string.IsNullOrWhiteSpace(period.VinculoLaboralId)
                ? CesesClaves.VinculoLaboralId(employeeId, periodHireDate)
                : period.VinculoLaboralId.Trim();

            links[key] = new VacationLaborLink(
                employeeId,
                key,
                periodHireDate,
                period.TerminationDate,
                IsCurrent: false,
                period.PeriodId);
        }

        if (hireDate is { } currentHireDate)
        {
            var key = CesesClaves.VinculoLaboralId(employeeId, currentHireDate);
            links[key] = new VacationLaborLink(
                employeeId,
                key,
                currentHireDate,
                terminationDate,
                IsCurrent: terminationDate is null);
        }

        return links.Values
            .OrderBy(link => link.HireDate)
            .ThenBy(link => link.IsCurrent)
            .ToList();
    }

    public static IReadOnlyList<VacationLaborLink> Resolve(
        Employee employee,
        IEnumerable<EmployeePeriod>? periods = null)
    {
        ArgumentNullException.ThrowIfNull(employee);
        return Resolve(employee.EmployeeId, employee.HireDate, employee.FechaCese, periods);
    }

    /// <summary>Vínculo vigente (cese nulo). Null si el empleado no tiene fecha de ingreso.</summary>
    public static VacationLaborLink? Current(IReadOnlyList<VacationLaborLink> links) =>
        links.Where(link => link.IsCurrent)
            .OrderByDescending(link => link.HireDate)
            .FirstOrDefault();

    /// <summary>Vínculo que contiene la fecha; null si es anterior al primer ingreso.</summary>
    public static VacationLaborLink? ResolveForDate(IReadOnlyList<VacationLaborLink> links, DateOnly date) =>
        links.Where(link => link.Contains(date))
            .OrderByDescending(link => link.HireDate)
            .FirstOrDefault();

    /// <summary>
    /// Vínculo al que pertenece una solicitud. Si la fecha no cae en ningún vínculo conocido,
    /// devuelve null y la solicitud queda bloqueada para publicación (no se imputa al vigente).
    /// </summary>
    public static VacationLaborLink? ResolveForRequest(
        IReadOnlyList<VacationLaborLink> links,
        VacationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ResolveForDate(links, request.StartDate);
    }
}
