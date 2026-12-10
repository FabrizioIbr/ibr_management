namespace Ibr.Web.Components.Portals.ControlVacaciones;

/// <summary>Reglas de presentación del selector y horizonte mensual del planificador.</summary>
public static class PlanningPeriodPresentation
{
    public static string Badge(PeriodoVacacionalVm period) =>
        period.Modo == "EnFormacion" || period.EsProporcional
            ? "Truncos"
            : period.IsCurrent ? "Actual" : "Anterior";

    public static string? Risk(string? priority, decimal pendingDays) =>
        pendingDays <= 0m ? null : priority switch
        {
            "critico" or "alto" => "alto",
            "regularizacion" => "regularización",
            "normal" => "normal",
            _ => null
        };

    public static IReadOnlyList<MesPlanVm> Months(
        PeriodoVacacionalVm period,
        IReadOnlyList<MesPlanVm> loadedMonths,
        DateOnly today)
    {
        var firstMonth = new DateOnly(today.Year, today.Month, 1);
        var carryExpired = period.Fractionation?.State == Ibr.Application.Vacations.Fractionation.VacationFractionationFunctionalState.ExpiredCarry;
        if (!carryExpired && period.Limit < today) return [];

        return loadedMonths
            .Where(month =>
            {
                var monthStart = new DateOnly(month.Year, month.Month, 1);
                return monthStart >= firstMonth
                    && (carryExpired || monthStart <= new DateOnly(period.Limit.Year, period.Limit.Month, 1));
            })
            .ToList();
    }

    public static IReadOnlyList<MesPlanVm> Window(
        PeriodoVacacionalVm period,
        IReadOnlyList<MesPlanVm> loadedMonths,
        DateOnly today,
        int window)
    {
        var months = Months(period, loadedMonths, today);
        return Badge(period) == "Truncos"
            ? months.Skip(Math.Max(0, window) * 12).Take(12).ToArray()
            : months;
    }
}
