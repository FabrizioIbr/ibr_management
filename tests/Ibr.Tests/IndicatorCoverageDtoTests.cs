using Ibr.Application.Vacations.Indicators;
using Ibr.Infrastructure.Vacations.Indicators;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// La cobertura de los DTOs se deriva de la cobertura única del snapshot
/// (<c>Necesario − Remanente</c>), no de sumar ni de tomar el máximo de planificado/registrado.
/// </summary>
public sealed class IndicatorCoverageDtoTests
{
    [Fact]
    public void Necesidad_30_plan_10_y_registrado_15_sin_solape_cubren_25()
    {
        var row = Row(necesario: 30m, planificado: 10m, registrado: 15m, cobertura: 25m);

        Assert.Equal(5m, row.Remanente);
        Assert.Equal(83.3m, row.PorcentajeCobertura);
        Assert.Equal("cubierto", row.Estado);
    }

    [Fact]
    public void Necesidad_30_plan_10_y_registrado_10_con_solape_completo_cubren_10()
    {
        var row = Row(necesario: 30m, planificado: 10m, registrado: 10m, cobertura: 10m);

        Assert.Equal(20m, row.Remanente);
        Assert.Equal(33.3m, row.PorcentajeCobertura);
        Assert.Equal("riesgo", row.Estado);
    }

    [Fact]
    public void Solape_parcial_usa_la_union_exacta()
    {
        var row = Row(necesario: 30m, planificado: 10m, registrado: 15m, cobertura: 20m);

        Assert.Equal(10m, row.Remanente);
        Assert.Equal(66.7m, row.PorcentajeCobertura);
        Assert.Equal("parcial", row.Estado);
    }

    [Fact]
    public void Totales_y_proyeccion_son_consistentes_con_la_cobertura_unica()
    {
        var totals = new IndicatorTotalsDto(
            Necesario: 30m,
            Planificado: 10m,
            Registrado: 15m,
            Ejecutado: 0m,
            PlanificadoTotal: 10m,
            RegistradoTotal: 15m,
            EjecutadoTotal: 0m,
            CortadoPorVencimiento: 0m,
            RegistradoSinPlan: 0m,
            Colaboradores: 1,
            CoberturaRiesgo: 25m);

        var cell = new IndicatorProjectionCellDto(
            2026, 11,
            Necesario: 30m,
            PlanificadoRiesgo: 10m,
            RegistradoRiesgo: 15m,
            PlanificadoTotal: 10m,
            RegistradoTotal: 15m,
            EjecutadoTotal: 0m,
            CoberturaRiesgo: 25m);

        var month = new IndicatorProjectionMonthDto(
            2026, 11, "Noviembre 2026",
            Necesario: 30m,
            PlanificadoRiesgo: 10m,
            RegistradoRiesgo: 15m,
            PlanificadoTotal: 10m,
            RegistradoTotal: 15m,
            EjecutadoTotal: 0m,
            CoberturaRiesgo: 25m);

        Assert.Equal(5m, totals.Remanente);
        Assert.Equal(83.3m, totals.PorcentajeCobertura);
        Assert.Equal(5m, cell.Pendiente);
        Assert.Equal(5m, month.Pendiente);
    }

    [Fact]
    public void Resolver_cobertura_usa_remanente_y_protege_snapshots_antiguos()
    {
        // Snapshot nuevo: SaldoDisponible = 5 => cobertura exacta 25.
        Assert.Equal(25m, IndicatorSnapshotService.ResolveCoverageRiesgo(30m, 5m, 10m, 15m));

        // Snapshot antiguo (remanente calculado solo con plan): se usa el piso conocido,
        // nunca una cobertura menor que la mayor etapa ya informada.
        Assert.Equal(15m, IndicatorSnapshotService.ResolveCoverageRiesgo(30m, 20m, 10m, 15m));

        // Nunca supera la necesidad ni baja de cero.
        Assert.Equal(30m, IndicatorSnapshotService.ResolveCoverageRiesgo(30m, 0m, 10m, 15m));
        Assert.Equal(0m, IndicatorSnapshotService.ResolveCoverageRiesgo(0m, 0m, 0m, 0m));
    }

    private static IndicatorEmployeeRowDto Row(
        decimal necesario,
        decimal planificado,
        decimal registrado,
        decimal cobertura) =>
        new(
            1,
            "Colaborador",
            "colaborador@example.test",
            null,
            null,
            Necesario: necesario,
            Planificado: planificado,
            Registrado: registrado,
            Ejecutado: 0m,
            PlanificadoTotal: planificado,
            RegistradoTotal: registrado,
            EjecutadoTotal: 0m,
            CortadoPorVencimiento: 0m,
            RegistradoSinPlan: 0m,
            EsGoceNormal: false,
            CoberturaRiesgo: cobertura);
}
