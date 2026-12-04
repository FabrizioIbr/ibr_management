using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

public sealed class VacationEarningCloseTests
{
    private const string Vinculo = "BUK:42:2024-01-01";
    private const string EarningPeriod = "2025-2026";

    [Fact]
    public void P10_C4_T30_cierra_con_20_de_residual_y_6_de_truncas_a_legales()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(target: 30m, recognized: 10m, consumed: 4m));

        Assert.False(plan.RequiresReview);
        Assert.Equal(20m, plan.ResidualCredit);
        Assert.Equal(6m, plan.TruncasToLegales);
        Assert.Equal(0m, plan.AdvancedExcess);
        Assert.Equal(30m, plan.TotalRecognizedAfter);
        Assert.Equal(26m, plan.PendingAfter);

        var devengo = Assert.Single(plan.Legs, leg => leg.Type == VacationMovementType.Devengo);
        Assert.Equal(20m, devengo.Days);
        Assert.Equal(VacationMovementBag.Legales, devengo.Bag);

        var traspasos = plan.Legs.Where(leg => leg.Type == VacationMovementType.Traspaso).ToList();
        Assert.Equal(2, traspasos.Count);
        Assert.Equal(0m, traspasos.Sum(leg => leg.Days));
        Assert.Contains(traspasos, leg => leg.Bag == VacationMovementBag.Truncas && leg.Days == -6m);
        Assert.Contains(traspasos, leg => leg.Bag == VacationMovementBag.Legales && leg.Days == 6m);
    }

    [Fact]
    public void P10_C13_T30_marca_3_como_adelanto_y_no_duplica_el_goce()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(target: 30m, recognized: 10m, consumed: 13m));

        Assert.False(plan.RequiresReview);
        Assert.Equal(20m, plan.ResidualCredit);
        Assert.Equal(0m, plan.TruncasToLegales);
        Assert.Equal(3m, plan.AdvancedExcess);
        Assert.Equal(30m, plan.TotalRecognizedAfter);
        Assert.Equal(17m, plan.PendingAfter);
        Assert.DoesNotContain(plan.Legs, leg => leg.Type == VacationMovementType.Goce);
    }

    [Fact]
    public void P_mayor_que_T_bloquea_el_cierre_sin_borrar_el_exceso()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(target: 30m, recognized: 35m, consumed: 4m));

        Assert.True(plan.RequiresReview);
        Assert.Equal(0m, plan.ResidualCredit);
        Assert.Equal(0m, plan.TruncasToLegales);
        Assert.Empty(plan.Legs);
    }

    [Fact]
    public void Reejecutar_el_cierre_produce_los_mismos_asientos_y_claves()
    {
        var input = Input(target: 30m, recognized: 10m, consumed: 4m);

        var first = VacationEarningClosePlanner.Plan(input);
        var second = VacationEarningClosePlanner.Plan(input);

        Assert.Equal(first.ResidualCredit, second.ResidualCredit);
        Assert.Equal(first.TruncasToLegales, second.TruncasToLegales);
        Assert.Equal(
            first.Legs.Select(leg => leg.PostingKey),
            second.Legs.Select(leg => leg.PostingKey));
        Assert.Equal(
            first.Legs.Select(leg => (leg.Type, leg.Bag, leg.Period, leg.Days)),
            second.Legs.Select(leg => (leg.Type, leg.Bag, leg.Period, leg.Days)));
    }

    [Fact]
    public void El_residual_nunca_acredita_T_encima_de_P()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(target: 30m, recognized: 10m, consumed: 4m));

        Assert.Equal(plan.Input.TargetRight, plan.Input.RecognizedRights + plan.ResidualCredit);
        Assert.Equal(0m, plan.ResidualCredit - Math.Max(0m, plan.Input.TargetRight - plan.Input.RecognizedRights));
    }

    private static VacationEarningCloseInput Input(decimal target, decimal recognized, decimal consumed) =>
        new(
            Vinculo,
            EarningPeriod,
            "2025-2026",
            TargetRight: target,
            RecognizedRights: recognized,
            ConsumedDays: consumed,
            ClosureDate: new DateOnly(2026, 1, 1));
}
