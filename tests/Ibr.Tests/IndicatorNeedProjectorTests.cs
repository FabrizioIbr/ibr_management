using Ibr.Application.Vacations.Indicators;

namespace Ibr.Tests;

public sealed class IndicatorNeedProjectorTests
{
    [Fact]
    public void NeedKey_es_determinista_e_independiente_del_ledger_resuelto()
    {
        var first = IndicatorNeedProjector.BuildKey(
            10, "BUK:10:2020-01-01", "2026-2027", "2026-2027",
            "Legales", new DateOnly(2027, 12, 31), ledgerId: 100);
        var second = IndicatorNeedProjector.BuildKey(
            10, " BUK:10:2020-01-01 ", "2026-2027", "2026-2027",
            "Legales", new DateOnly(2027, 12, 31), ledgerId: 999);

        Assert.Equal(first, second);
        Assert.Equal(64, first.Length);
        Assert.NotEqual(first, IndicatorNeedProjector.BuildKey(
            10, "BUK:10:2020-01-01", "2026-2027", "2026-2027",
            "Legales_Vencidas", new DateOnly(2027, 12, 31)));
    }

    [Fact]
    public void NeedKey_conserva_el_ledger_cuando_la_identidad_laboral_es_incompleta()
    {
        var first = IndicatorNeedProjector.BuildKey(
            10, null, null, "2026-2027", "Legales", new DateOnly(2027, 12, 31), ledgerId: 100);
        var second = IndicatorNeedProjector.BuildKey(
            10, null, null, "2026-2027", "Legales", new DateOnly(2027, 12, 31), ledgerId: 101);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Project_agrupa_por_clave_y_suma_dias()
    {
        var needs = new[]
        {
            new IndicatorNeedBreakdown(1, "2026-2027", "Legales",
                "BUK:10:2020-01-01", "2026-2027", new DateOnly(2027, 12, 31), 3m, 0m, 0m),
            new IndicatorNeedBreakdown(1, "2026-2027", "Legales",
                "BUK:10:2020-01-01", "2026-2027", new DateOnly(2027, 12, 31), 2m, 1m, 0m)
        };

        var projected = IndicatorNeedProjector.Project(10, needs);

        Assert.Single(projected);
        Assert.Equal(6m, projected[0].Days);
        Assert.Equal("Resuelta", projected[0].IdentityState);
    }
}
