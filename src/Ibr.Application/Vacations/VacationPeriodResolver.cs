using Ibr.Domain.Entities;

namespace Ibr.Application.Vacations;

/// <summary>
/// Resuelve periodos laborales por aniversario de ingreso. El periodo N inicia en
/// <c>HireDate + (N-1) años</c> y termina en <c>HireDate + N años - 1 día</c>.
/// No usa el año calendario de la solicitud.
/// </summary>
public static class VacationPeriodResolver
{
    /// <summary>
    /// Inicio del vínculo laboral vigente: el <c>EmpleadoPeriodos</c> abierto (sin cese) con
    /// <c>HireDateAnterior</c>, o el <c>HireDate</c> del empleado.
    /// </summary>
    public static DateOnly? ResolveAnchor(DateOnly? hireDate, IEnumerable<EmployeePeriod>? periods)
    {
        var open = periods?
            .Where(period => period.TerminationDate is null && period.PreviousHireDate is not null)
            .OrderByDescending(period => period.PreviousHireDate)
            .FirstOrDefault();

        return open?.PreviousHireDate ?? hireDate;
    }

    /// <summary>Periodo que contiene <paramref name="date"/>; null si es anterior al ingreso.</summary>
    public static VacationLaborPeriod? Resolve(DateOnly date, DateOnly anchor)
    {
        if (date < anchor) return null;

        for (var index = 1; index <= 200; index++)
        {
            var start = anchor.AddYears(index - 1);
            var end = anchor.AddYears(index).AddDays(-1);

            if (date >= start && date <= end)
                return new VacationLaborPeriod(start, end, index, Label(start), index == 1);

            if (date < start) break;
        }

        return null;
    }

    /// <summary>
    /// Periodos desde el ingreso hasta el periodo actual y <paramref name="extraFuture"/> adicionales.
    /// </summary>
    public static IReadOnlyList<VacationLaborPeriod> Generate(
        DateOnly anchor,
        DateOnly today,
        int extraFuture = 1)
    {
        var current = Resolve(today, anchor);
        var maxIndex = Math.Max(1, (current?.Index ?? 1) + Math.Max(0, extraFuture));

        return Enumerable.Range(1, maxIndex)
            .Select(index =>
            {
                var start = anchor.AddYears(index - 1);
                var end = anchor.AddYears(index).AddDays(-1);
                return new VacationLaborPeriod(start, end, index, Label(start), index == 1);
            })
            .ToList();
    }

    /// <summary>
    /// Etiqueta del periodo. El maestro usa siempre <c>YYYY-(YYYY+1)</c>, incluso cuando el
    /// aniversario cae el 1 de enero y el fin real es diciembre del mismo año.
    /// </summary>
    private static string Label(DateOnly start) => $"{start.Year}-{start.Year + 1}";
}

/// <summary>Periodo laboral con etiqueta AAAA-AAAA e índice (1 = primer año).</summary>
public sealed record VacationLaborPeriod(
    DateOnly Start,
    DateOnly End,
    int Index,
    string Label,
    bool IsFirst);
