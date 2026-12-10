namespace Ibr.Web.Components.Portals.ControlVacaciones;

public sealed record PlanningPeriodIndicators(
    decimal BalanceDays,
    decimal PlannedDays,
    decimal BukRequestedDays,
    decimal UncoveredDays,
    decimal CoveredDays,
    int CoveragePercent,
    bool IsInFormation,
    bool IsExpired,
    bool IsProtected)
{
    public static PlanningPeriodIndicators Create(PeriodoVacacionalVm? period, DateOnly today)
    {
        if (period is null) return new(0m, 0m, 0m, 0m, 0m, 0, false, false, false);

        var isInFormation = period.Modo == "EnFormacion";
        var protectedRights = period.Fractionation?.State == Ibr.Application.Vacations.Fractionation.VacationFractionationFunctionalState.ExpiredFreeze;
        var balance = Math.Max(0m, period.Days);
        var uncovered = Math.Max(0m, period.Faltante);
        var covered = isInFormation ? 0m : Math.Clamp(balance - uncovered, 0m, balance);
        var percent = balance <= 0m ? 0 : (int)Math.Round(Math.Clamp(covered / balance * 100m, 0m, 100m));
        return new(
            balance,
            period.PlanCovered,
            period.BukCovered,
            uncovered,
            covered,
            percent,
            isInFormation,
            period.Limit < today,
            protectedRights);
    }
}

public sealed record PlanMonthStatusSummary(
    IReadOnlyList<BloquePlanVm> Planned,
    IReadOnlyList<BloquePlanVm> BukPending,
    IReadOnlyList<BloquePlanVm> Approved,
    IReadOnlyList<BloquePlanVm> Taken)
{
    public static PlanMonthStatusSummary Create(IEnumerable<BloquePlanVm> blocks)
    {
        var all = blocks.ToArray();
        return new(
            all.Where(block => block.Kind == "plan").ToArray(),
            all.Where(block => block.Kind == "buk").ToArray(),
            all.Where(block => block.Kind == "confirmado").ToArray(),
            all.Where(block => block.Kind == "gozado").ToArray());
    }

    public static decimal Days(IEnumerable<BloquePlanVm> blocks) => blocks.Sum(block => block.Days);

    public static int UniqueCount(IEnumerable<BloquePlanVm> blocks, bool isRequest = false) => blocks
        .Select(block => isRequest ? block.SolicitudId ?? block.VacationId ?? block.Id : block.PlanId ?? block.VacationId ?? block.Id)
        .Distinct()
        .Count();
}
