namespace Ibr.Web.Components.Portals.ControlVacaciones;

/// <summary>Reglas de presentación del selector y horizonte mensual del planificador.</summary>
public static class PlanningPeriodPresentation
{
    public static string Status(PeriodoVacacionalVm period, DateOnly today) =>
        period.Modo == "EnFormacion" || period.EsProporcional
            ? "En formación"
            : period.Limit < today ? "Vencido" : "Vigente";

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
        return loadedMonths
            .Where(month =>
            {
                var monthStart = new DateOnly(month.Year, month.Month, 1);
                return monthStart >= firstMonth;
            })
            .ToList();
    }

    public static bool IsExpirationMonth(PeriodoVacacionalVm period, MesPlanVm month) =>
        period.VenceEl is { } expiration && expiration.Year == month.Year && expiration.Month == month.Month;

    public static bool IsRegularizationMonth(PeriodoVacacionalVm period, MesPlanVm month)
    {
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        return period.Faltante > 0m
            && period.Fractionation is
            {
                ExpiredPolicy: Ibr.Application.Vacations.Fractionation.VacationExpiredPolicy.Carry,
                State: not (Ibr.Application.Vacations.Fractionation.VacationFractionationFunctionalState.ExpiredFreeze
                or Ibr.Application.Vacations.Fractionation.VacationFractionationFunctionalState.ReviewRequired
                or Ibr.Application.Vacations.Fractionation.VacationFractionationFunctionalState.IdentityAmbiguous)
            }
            && period.VenceEl is { } expiration
            && monthStart > new DateOnly(expiration.Year, expiration.Month, 1);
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
