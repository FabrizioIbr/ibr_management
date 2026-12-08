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

    [Theory]
    [InlineData(30, 28, 5, 25)]
    [InlineData(28, 28, 5, 23)]
    [InlineData(29.5833, 29.5833, 6, 23.5833)]
    public void Cierre_reclasifica_truncas_y_preserva_consumo(decimal target, decimal recognized,
        decimal consumed, decimal balance)
    {
        var plan = VacationEarningClosePlanner.Plan(Input(target, recognized, consumed) with
        {
            UnconsumedTruncas = Math.Max(0m, recognized - consumed),
            RecognizedTruncas = recognized,
        });

        Assert.False(plan.RequiresReview);
        Assert.Equal(target, plan.TotalRecognizedAfter);
        Assert.Equal(balance, plan.PendingAfter);
        Assert.Equal(consumed, plan.Input.ConsumedDays);
        Assert.Equal(Math.Min(target, recognized), plan.TruncasToLegales);
        Assert.DoesNotContain(plan.Legs, leg => leg.Type == VacationMovementType.Goce);
    }

    [Fact]
    public void Reduccion_de_derecho_retirar_truncas_no_consumidas_con_clave_trazable()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(30m, 35m, 4m) with
        {
            UnconsumedTruncas = 31m,
            RecognizedTruncas = 35m,
        });

        Assert.False(plan.RequiresReview);
        Assert.Equal(5m, plan.TruncasReduction);
        Assert.Equal(30m, plan.TotalRecognizedAfter);
        Assert.Contains(plan.Legs, leg => leg.Type == VacationMovementType.Truncas
                                          && leg.Days == -5m
                                          && leg.PostingKey!.EndsWith(":truncas-reduction", StringComparison.Ordinal));
        Assert.Equal(0m, plan.Legs.Where(leg => leg.Type == VacationMovementType.Goce).Sum(leg => leg.Days));
    }

    [Fact]
    public void Reduccion_que_alcanza_consumos_o_no_tiene_truncas_suficientes_requiere_revision()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(30m, 35m, 4m) with
        {
            UnconsumedTruncas = 4.99m,
            RecognizedTruncas = 35m,
        });

        Assert.True(plan.RequiresReview);
        Assert.Empty(plan.Legs);
    }

    [Fact]
    public void Reduccion_de_cuatro_decimales_reconoce_delta_0001_sin_redondearlo()
    {
        var plan = VacationEarningClosePlanner.Plan(Input(29.5833m, 29.5834m, 6m) with
        {
            UnconsumedTruncas = 0.0001m,
            RecognizedTruncas = 0.0001m,
        });

        Assert.False(plan.RequiresReview);
        Assert.Equal(0.0001m, plan.TruncasReduction);
        Assert.Contains(plan.Legs, leg => leg.Type == VacationMovementType.Truncas && leg.Days == -0.0001m);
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
