namespace Ibr.Application.Vacations;

/// <summary>
/// Equivalencia entre una ventana anual de Buk y un período contractual de aniversario.
/// Conserva la regla histórica de ±1 día y admite únicamente el desplazamiento adicional que
/// produce febrero en un año bisiesto: inicio 28/02 contra 01/03, o fin 27/02 contra 29/02.
/// No es una tolerancia global: exige duración anual en ambas ventanas, mismas fronteras
/// calendáricas y una única coincidencia. Las ventanas fraccionarias o irregulares no coinciden.
/// </summary>
public static class VacationAnnualWindowMatcher
{
    public const int MinAnnualDays = 365;
    public const int MaxAnnualDays = 366;

    public static bool Matches(
        DateOnly bukStart,
        DateOnly? bukEnd,
        VacationLaborPeriod contractPeriod)
    {
        ArgumentNullException.ThrowIfNull(contractPeriod);

        var end = bukEnd ?? bukStart.AddYears(1).AddDays(-1);
        if (end < bukStart) return false;

        var bukLength = DaysInclusive(bukStart, end);
        var contractLength = DaysInclusive(contractPeriod.Start, contractPeriod.End);
        if (!IsAnnualLength(bukLength) || !IsAnnualLength(contractLength)) return false;

        var startDifference = Math.Abs(contractPeriod.Start.DayNumber - bukStart.DayNumber);
        var endDifference = Math.Abs(contractPeriod.End.DayNumber - end.DayNumber);

        if (startDifference <= 1 && endDifference <= 1) return true;

        return (startDifference == 2
                && endDifference <= 1
                && IsLeapFebruaryStart(contractPeriod.Start, bukStart))
               || (endDifference == 2
                   && startDifference <= 1
                   && IsLeapFebruaryEnd(contractPeriod.End, end));
    }

    public static bool IsAnnualLength(int days) =>
        days is MinAnnualDays or MaxAnnualDays;

    public static int DaysInclusive(DateOnly start, DateOnly end) =>
        end.DayNumber - start.DayNumber + 1;

    private static bool IsLeapFebruaryStart(DateOnly contractStart, DateOnly bukStart) =>
        contractStart.Year == bukStart.Year
        && contractStart.Month == 3
        && contractStart.Day == 1
        && bukStart.Month == 2
        && bukStart.Day == 28
        && DateTime.IsLeapYear(bukStart.Year);

    private static bool IsLeapFebruaryEnd(DateOnly contractEnd, DateOnly bukEnd) =>
        contractEnd.Year == bukEnd.Year
        && contractEnd.Month == 2
        && contractEnd.Day == 29
        && bukEnd.Month == 2
        && bukEnd.Day == 27;
}
