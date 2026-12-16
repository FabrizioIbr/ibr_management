using Ibr.Application.Vacations.Fractionation;
using Ibr.Web.Components.Portals.ControlVacaciones;

namespace Ibr.Tests;

public sealed class PlanningPeriodIndicatorsTests
{
    [Fact]
    public void Earned_period_uses_distinct_period_coverage_without_double_counting()
    {
        var period = Period("2025-2026", 30m, plan: 10m, buk: 0m, uncovered: 20m);

        var indicators = PlanningPeriodIndicators.Create(period, new DateOnly(2026, 12, 10));

        Assert.Equal(30m, indicators.BalanceDays);
        Assert.Equal(10m, indicators.PlannedDays);
        Assert.Equal(0m, indicators.BukRequestedDays);
        Assert.Equal(20m, indicators.UncoveredDays);
        Assert.Equal(10m, indicators.CoveredDays);
        Assert.Equal(33, indicators.CoveragePercent);
        Assert.False(indicators.IsInFormation);
    }

    [Fact]
    public void Formation_period_has_no_uncovered_obligation_or_coverage_progress()
    {
        var period = Period("Trunca", .10m, plan: 0m, buk: 0m, uncovered: 0m, mode: "EnFormacion", proportional: true);

        var indicators = PlanningPeriodIndicators.Create(period, new DateOnly(2026, 12, 10));

        Assert.True(indicators.IsInFormation);
        Assert.Equal(.10m, indicators.BalanceDays);
        Assert.Equal(0m, indicators.UncoveredDays);
        Assert.Equal(0, indicators.CoveragePercent);
    }

    [Fact]
    public void Expired_freeze_is_marked_protected_without_changing_period_values()
    {
        var block = new VacationFractionationBlockState(VacationFractionationBlock.Fixed7, 7m, 0m, 0m, 0m, 0m, 7m);
        var fractionation = new FraccionamientoPeriodoVm(
            "2024-2025", new DateOnly(2026, 4, 28), VacationFractionationPolicy.FixedFlexible7815,
            VacationFractionationFunctionalState.ExpiredFreeze, false, block, block, block);
        var period = Period("2024-2025", 10m, plan: 0m, buk: 0m, uncovered: 10m) with
        {
            VenceEl = new DateOnly(2026, 4, 28),
            Limit = new DateOnly(2026, 4, 28),
            Fractionation = fractionation
        };

        var indicators = PlanningPeriodIndicators.Create(period, new DateOnly(2026, 12, 10));

        Assert.True(indicators.IsExpired);
        Assert.True(indicators.IsProtected);
        Assert.Equal(10m, indicators.UncoveredDays);
    }

    [Fact]
    public void Month_summary_groups_statuses_but_preserves_individual_plan_and_request_identity()
    {
        var start = new DateOnly(2026, 12, 1);
        var blocks = new[]
        {
            Block(1, "plan", 3m, start, planId: 100),
            Block(2, "plan", 5m, start.AddDays(10), planId: 101),
            Block(3, "buk", 1m, start.AddDays(20), requestId: 900),
            Block(4, "buk", 1m, start.AddDays(22), requestId: 900),
            Block(5, "confirmado", 2m, start.AddDays(24), vacationId: 901),
            Block(6, "gozado", 4m, start.AddDays(26), vacationId: 902)
        };

        var summary = PlanMonthStatusSummary.Create(blocks);

        Assert.Equal(8m, PlanMonthStatusSummary.Days(summary.Planned));
        Assert.Equal(2, PlanMonthStatusSummary.UniqueCount(summary.Planned));
        Assert.Equal(2m, PlanMonthStatusSummary.Days(summary.BukPending));
        Assert.Equal(1, PlanMonthStatusSummary.UniqueCount(summary.BukPending, isRequest: true));
        Assert.Single(summary.Approved);
        Assert.Single(summary.Taken);
        Assert.Equal(6, blocks.Length);
    }

    [Fact]
    public void Period_selector_uses_positional_badges_and_risk_preserves_high_priority()
    {
        Assert.Equal("Anterior", PlanningPeriodPresentation.Badge(Period("2024-2025", 5m, 0m, 0m, 5m)));
        Assert.Equal("Actual", PlanningPeriodPresentation.Badge(Period("2025-2026", 5m, 0m, 0m, 5m) with { IsCurrent = true }));
        Assert.Equal("Truncos", PlanningPeriodPresentation.Badge(Period("Trunca", .5m, 0m, 0m, 0m, mode: "EnFormacion", proportional: true)));
        Assert.Equal("alto", PlanningPeriodPresentation.Risk("alto", 27m));
        Assert.Equal("alto", PlanningPeriodPresentation.Risk("critico", 2m));
        Assert.Null(PlanningPeriodPresentation.Risk("normal", 0m));
    }

    [Fact]
    public void Period_selector_status_distinguishes_expired_current_and_forming_periods()
    {
        var today = new DateOnly(2026, 12, 15);

        Assert.Equal("Vencido", PlanningPeriodPresentation.Status(
            Period("2024-2025", 5m, 0m, 0m, 5m) with { Limit = new DateOnly(2026, 12, 14) }, today));
        Assert.Equal("Vigente", PlanningPeriodPresentation.Status(
            Period("2025-2026", 5m, 0m, 0m, 5m), today));
        Assert.Equal("En formación", PlanningPeriodPresentation.Status(
            Period("Trunca", .5m, 0m, 0m, 0m, mode: "EnFormacion", proportional: true), today));
    }

    [Fact]
    public void Calendar_horizon_includes_exact_expiration_month_and_respects_freeze_or_carry()
    {
        var today = new DateOnly(2026, 12, 10);
        var months = new[] { Month(2026, 12), Month(2027, 1), Month(2027, 2), Month(2027, 3), Month(2027, 4), Month(2027, 5) };
        var current = Period("2025-2026", 27m, 0m, 0m, 27m) with { Limit = new DateOnly(2027, 4, 28) };
        Assert.Equal(new[] { 12, 1, 2, 3, 4, 5 }, PlanningPeriodPresentation.Months(current, months, today).Select(month => month.Month));

        var truncos = current with { EsProporcional = true, Limit = new DateOnly(2028, 1, 31) };
        var extendedMonths = Enumerable.Range(0, 14).Select(offset =>
        {
            var date = new DateOnly(2026, 12, 1).AddMonths(offset);
            return Month(date.Year, date.Month);
        }).ToArray();
        Assert.Equal(12, PlanningPeriodPresentation.Window(truncos, extendedMonths, today, 0).Count);
        Assert.Equal(new[] { 12, 1 }, PlanningPeriodPresentation.Window(truncos, extendedMonths, today, 1).Select(month => month.Month));

        var freeze = current with { Limit = new DateOnly(2026, 4, 28), Fractionation = Fractionation(VacationFractionationFunctionalState.ExpiredFreeze) };
        Assert.Equal(6, PlanningPeriodPresentation.Months(freeze, months, today).Count);
        var carry = freeze with { Fractionation = Fractionation(VacationFractionationFunctionalState.ExpiredCarry) };
        Assert.Equal(6, PlanningPeriodPresentation.Months(carry, months, today).Count);
    }

    [Fact]
    public void Calendar_marks_expiration_and_only_labels_regularization_when_carry_is_current_policy()
    {
        var period = Period("2025-2026", 22m, 0m, 0m, 20m) with
        {
            VenceEl = new DateOnly(2026, 12, 31),
            Fractionation = Fractionation(VacationFractionationFunctionalState.Consolidated)
        };
        var december = Month(2026, 12);
        var january = Month(2027, 1);

        Assert.True(PlanningPeriodPresentation.IsExpirationMonth(period, december));
        Assert.False(PlanningPeriodPresentation.IsRegularizationMonth(period, december));
        Assert.True(PlanningPeriodPresentation.IsRegularizationMonth(period, january));
        var frozen = period with
        {
            Fractionation = Fractionation(VacationFractionationFunctionalState.Consolidated) with
            {
                ExpiredPolicy = VacationExpiredPolicy.Freeze
            }
        };
        Assert.False(PlanningPeriodPresentation.IsRegularizationMonth(frozen, january));
    }

    private static PeriodoVacacionalVm Period(
        string label,
        decimal days,
        decimal plan,
        decimal buk,
        decimal uncovered,
        string mode = "Vigente",
        bool proportional = false) => new(
            label, days, new DateOnly(2027, 4, 28), proportional, new DateOnly(2026, 4, 29),
            new DateOnly(2027, 4, 28), "Con saldo", false, mode, uncovered, plan, buk, 0m);

    private static BloquePlanVm Block(
        int id,
        string kind,
        decimal days,
        DateOnly date,
        int? planId = null,
        int? vacationId = null,
        int? requestId = null) => new(
            id, planId, vacationId, kind, kind, date, date.AddDays((int)days - 1), days, [], false, null,
            SolicitudId: requestId);

    private static MesPlanVm Month(int year, int month) => new(
        year, month, $"{year}-{month:00}", 0m, 0m, 0m, 0m, false, false, true,
        year == 2026 && month == 12, null);

    private static FraccionamientoPeriodoVm Fractionation(VacationFractionationFunctionalState state)
    {
        var fixed7 = new VacationFractionationBlockState(VacationFractionationBlock.Fixed7, 7m, 0m, 0m, 0m, 0m, 7m);
        return new("2024-2025", new DateOnly(2026, 4, 28), VacationFractionationPolicy.FixedFlexible7815,
            state, false, fixed7, fixed7, fixed7);
    }
}
