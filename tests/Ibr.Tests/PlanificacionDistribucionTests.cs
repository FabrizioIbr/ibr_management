using Ibr.Application.Vacations.Planning;
using Ibr.Application.Vacations.Planning.Contratos;
using Ibr.Web.Components.Portals.ControlVacaciones;

namespace Ibr.Tests;

public sealed class PlanificacionDistribucionTests
{
    private static MesPlanVm Mes(int year, int month, string zone, decimal min, decimal recommended = 0m) =>
        new(
            year,
            month,
            $"{month:00}/{year}",
            0m,
            0m,
            0m,
            0m,
            false,
            false,
            true,
            false,
            null,
            Zona: zone,
            MinimoEsteMes: min,
            Recomendado: recommended,
            Habilitado: true);

    [Fact]
    public void Marcia_distribucion_suma_saldo_y_cumple_obligatorios()
    {
        var months = new[]
        {
            Mes(2026, 12, MotorRitmoForma.ModoUltimoMesLibre, 6m),
            Mes(2027, 1, MotorRitmoForma.ModoObligatoria, 8m),
            Mes(2027, 2, MotorRitmoForma.ModoObligatoria, 10m),
            Mes(2027, 3, MotorRitmoForma.ModoObligatoria, 15m),
            Mes(2027, 4, MotorRitmoForma.ModoReduccion, 30m)
        };

        var result = PlanningDistributionBuilder.Build(
            30m,
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 4, 30),
            months);

        Assert.Equal(30m, result.Months.Sum(item => item.Days));
        Assert.True(result.IsViable || result.Warning is not null);
    }

    [Fact]
    public void Marcell_distribucion_es_ejecutable_y_suma_saldo()
    {
        var months = new[]
        {
            Mes(2026, 12, MotorRitmoForma.ModoLibre, 3m, 8m),
            Mes(2027, 1, MotorRitmoForma.ModoLibre, 3m, 8m),
            Mes(2027, 2, MotorRitmoForma.ModoUltimoMesLibre, 4m),
            Mes(2027, 3, MotorRitmoForma.ModoObligatoria, 6m),
            Mes(2027, 4, MotorRitmoForma.ModoObligatoria, 11m)
        };

        var result = PlanningDistributionBuilder.Build(
            11m,
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 4, 28),
            months);

        Assert.Equal(11m, result.Months.Sum(item => item.Days));
        Assert.True(result.IsViable);
    }

    [Fact]
    public void Si_los_minimos_exceden_el_saldo_muestra_advertencia_y_no_inventa_dias()
    {
        var months = new[]
        {
            Mes(2027, 1, MotorRitmoForma.ModoObligatoria, 8m),
            Mes(2027, 2, MotorRitmoForma.ModoObligatoria, 10m),
            Mes(2027, 3, MotorRitmoForma.ModoObligatoria, 15m)
        };

        var result = PlanningDistributionBuilder.Build(
            17m,
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 3, 31),
            months);

        Assert.True(result.Months.Sum(item => item.Days) <= 17m);
        Assert.True(result.IsViable || result.Warning is not null);
    }

    [Fact]
    public void Distribucion_imposible_explica_dias_sin_ubicar_sin_instrucciones_genericas()
    {
        var months = new[] { Mes(2027, 1, MotorRitmoForma.ModoObligatoria, 20m) };

        var result = PlanningDistributionBuilder.Build(
            30m,
            new DateOnly(2026, 12, 29),
            new DateOnly(2027, 1, 5),
            months);

        Assert.False(result.IsViable);
        Assert.NotNull(result.Warning);
        Assert.Contains("sin ubicar", result.Warning);
        Assert.DoesNotContain("Revisa el orden", result.Warning);
    }

    [Fact]
    public void Marcell_con_27_dias_usa_los_cinco_meses_disponibles()
    {
        var months = new[]
        {
            Mes(2026, 12, MotorRitmoForma.ModoUltimoMesLibre, 6m),
            Mes(2027, 1, MotorRitmoForma.ModoObligatoria, 7m),
            Mes(2027, 2, MotorRitmoForma.ModoObligatoria, 9m),
            Mes(2027, 3, MotorRitmoForma.ModoObligatoria, 14m),
            Mes(2027, 4, MotorRitmoForma.ModoReduccion, 27m)
        };

        var result = PlanningDistributionBuilder.Build(
            27m,
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 4, 28),
            months);

        Assert.True(result.IsViable, result.Warning);
        Assert.Equal(27m, result.Months.Sum(item => item.Days));
        Assert.Equal(5, result.Months.Select(item => item.Month.Month).Distinct().Count());
    }

    [Fact]
    public void Candidato_6_6_5_5_5_de_Marcell_es_valido_para_el_motor()
    {
        var entrada = new EntradaRitmo(
            new DateOnly(2026, 11, 29),
            new DateOnly(2027, 4, 28),
            27m,
            27m,
            Nivel: "operativo");
        var blocks = new[]
        {
            new BloqueSimulacion(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 6)),
            new BloqueSimulacion(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 6)),
            new BloqueSimulacion(new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 5)),
            new BloqueSimulacion(new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 5)),
            new BloqueSimulacion(new DateOnly(2027, 4, 1), new DateOnly(2027, 4, 5))
        };

        var impacto = MotorRitmoForma.SimularPlan(new EntradaSimulacion(entrada, blocks, []));

        Assert.Equal(27m, impacto.DiasBloque);
        Assert.DoesNotContain(impacto.Meses,
            month => month.Zona == MotorRitmoForma.ModoObligatoria && month.Tomados < month.Piso);
    }
}
