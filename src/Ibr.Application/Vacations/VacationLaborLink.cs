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
/// Rechaza solapamientos y claves inconsistentes en lugar de elegir silenciosamente un vínculo.
/// </summary>
public static class VacationLaborLinkResolver
{
    public static IReadOnlyList<VacationLaborLink> Resolve(
        int employeeId,
        DateOnly? hireDate,
        DateOnly? terminationDate = null,
        IEnumerable<EmployeePeriod>? periods = null)
    {
        var links = new List<VacationLaborLink>();

        foreach (var period in (periods ?? []).OrderBy(period => period.PreviousHireDate))
        {
            if (period.PreviousHireDate is not { } periodHireDate) continue;

            var expectedKey = CesesClaves.VinculoLaboralId(employeeId, periodHireDate);
            var key = string.IsNullOrWhiteSpace(period.VinculoLaboralId)
                ? expectedKey
                : period.VinculoLaboralId.Trim();

            if (!string.Equals(key, expectedKey, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Clave de vínculo inconsistente para el empleado {employeeId}: " +
                    $"'{key}' no coincide con '{expectedKey}' (periodo {period.PeriodId}).");
            }

            Restore(links, new VacationLaborLink(
                employeeId,
                key,
                periodHireDate,
                period.TerminationDate,
                IsCurrent: false,
                period.PeriodId));
        }

        if (hireDate is { } currentHireDate)
        {
            var key = CesesClaves.VinculoLaboralId(employeeId, currentHireDate);
            Restore(links, new VacationLaborLink(
                employeeId,
                key,
                currentHireDate,
                terminationDate,
                IsCurrent: terminationDate is null));
        }

        EnsureNoOverlap(links);

        return links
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

    /// <summary>
    /// Vínculo que contiene la fecha. Si la fecha cae en más de uno (solapamiento no detectado al
    /// construir), se rechaza en lugar de elegir el ingreso más reciente.
    /// </summary>
    public static VacationLaborLink? ResolveForDate(IReadOnlyList<VacationLaborLink> links, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(links);

        var matches = links.Where(link => link.Contains(date)).ToList();
        if (matches.Count > 1)
        {
            throw new InvalidOperationException(
                $"La fecha {date:yyyy-MM-dd} cae en más de un vínculo del empleado " +
                $"{matches[0].EmployeeId}: {string.Join(", ", matches.Select(link => link.VinculoLaboralId))}.");
        }

        return matches.Count == 0 ? null : matches[0];
    }

    /// <summary>
    /// Vínculo al que pertenece una solicitud. Exige que inicio y fin caigan en el mismo vínculo;
    /// si el rango cruza vínculos o sale de todo vínculo conocido, la solicitud no se publica.
    /// </summary>
    public static VacationLaborLink? ResolveForRequest(
        IReadOnlyList<VacationLaborLink> links,
        VacationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var start = ResolveForDate(links, request.StartDate);
        var end = ResolveForDate(links, request.EndDate);

        if (start is null || end is null)
            return null;

        if (!string.Equals(start.VinculoLaboralId, end.VinculoLaboralId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"La solicitud {request.VacationId} cruza vínculos: inicia en " +
                $"'{start.VinculoLaboralId}' y termina en '{end.VinculoLaboralId}'.");
        }

        return start;
    }

    private static void Restore(List<VacationLaborLink> links, VacationLaborLink link)
    {
        var duplicate = links.FirstOrDefault(existing =>
            string.Equals(existing.VinculoLaboralId, link.VinculoLaboralId, StringComparison.OrdinalIgnoreCase));

        if (duplicate is not null)
        {
            if (duplicate.HireDate != link.HireDate || duplicate.TerminationDate != link.TerminationDate)
            {
                throw new InvalidOperationException(
                    $"Clave de vínculo duplicada con datos inconsistentes: '{link.VinculoLaboralId}'.");
            }

            return;
        }

        links.Add(link);
    }

    private static void EnsureNoOverlap(IReadOnlyList<VacationLaborLink> links)
    {
        for (var left = 0; left < links.Count; left++)
        {
            for (var right = left + 1; right < links.Count; right++)
            {
                var first = links[left];
                var second = links[right];
                var firstEnd = first.TerminationDate ?? DateOnly.MaxValue;
                var secondEnd = second.TerminationDate ?? DateOnly.MaxValue;

                if (first.HireDate <= secondEnd && second.HireDate <= firstEnd)
                {
                    throw new InvalidOperationException(
                        $"Vínculos solapados para el empleado {first.EmployeeId}: " +
                        $"'{first.VinculoLaboralId}' y '{second.VinculoLaboralId}'.");
                }
            }
        }
    }
}
