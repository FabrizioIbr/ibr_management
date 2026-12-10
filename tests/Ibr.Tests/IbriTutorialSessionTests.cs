using Ibr.Web.Components.Ibri.Mascot;
using Ibr.Web.Components.Ibri.Modules.Vacations;
using Ibr.Web.Components.Ibri.Tutorials;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Mpav;

namespace Ibr.Tests;

public sealed class IbriTutorialSessionTests
{
    private static IbriTutorialDefinition Definition() => new(
        "test",
        "Tutorial de prueba",
        "Prueba",
        "menu_book",
        [
            new("Uno", "Texto uno", "looks_one"),
            new("Dos", "Texto dos", "looks_two", IbriMascotState.Thinking)
        ]);

    [Fact]
    public void Avanza_y_retrocede_entre_pasos()
    {
        var session = new IbriTutorialSession(Definition());

        Assert.Equal(1, session.StepNumber);
        Assert.False(session.CanGoPrevious);

        session.Next();
        Assert.Equal(2, session.StepNumber);
        Assert.Equal(100, session.ProgressPercent);
        Assert.Equal(IbriMascotState.Thinking, session.MascotState);

        session.Previous();
        Assert.Equal(1, session.StepNumber);
    }

    [Fact]
    public void Finaliza_y_se_puede_reiniciar()
    {
        var session = new IbriTutorialSession(Definition());
        session.Next();
        session.Next();

        Assert.True(session.IsFinished);
        Assert.Equal(IbriMascotState.Success, session.MascotState);

        session.Previous();
        Assert.False(session.IsFinished);

        session.Finish();
        Assert.True(session.IsFinished);

        session.Restart();
        Assert.False(session.IsFinished);
        Assert.Equal(1, session.StepNumber);
    }

    [Fact]
    public void Los_definiciones_de_vacaciones_exponen_pasos_y_destinos_estables()
    {
        var planning = IbriVacationTutorials.Find(IbriVacationTutorials.Planning);

        Assert.NotNull(planning);
        Assert.True(planning!.SupportsContextual);
        Assert.Contains(planning.Steps, step => step.TargetElementId == "ibri-ps-period");
        Assert.All(planning.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step.Text)));
    }

    [Fact]
    public void La_preferencia_nunca_devuelve_una_distribucion_ajena_a_las_validas()
    {
        var diagnosis = Diagnosis();
        var fixedDistribution = Distribution(VacationFractionationBlock.Fixed7, 7);
        var flexibleDistribution = Distribution(VacationFractionationBlock.Flexible, 4);
        var advice = new MpavMonthlyAdvice(
            diagnosis, 2m, 4, [fixedDistribution, flexibleDistribution], "Motivo", []);

        Assert.Same(fixedDistribution, IbriMpavPresentation.Select(advice, IbriMpavPreference.CompleteRest));
        Assert.Same(flexibleDistribution, IbriMpavPresentation.Select(advice, IbriMpavPreference.Flexible));
        Assert.Same(fixedDistribution, IbriMpavPresentation.Select(advice, IbriMpavPreference.Best));
        Assert.Null(IbriMpavPresentation.Select(
            advice with { ValidDistributions = [] }, IbriMpavPreference.Flexible));
    }

    [Fact]
    public void La_capacidad_restante_se_descuenta_por_bloque()
    {
        var result = IbriMpavPresentation.CapacityAfter(Diagnosis(), Distribution(VacationFractionationBlock.Fixed7, 3));

        Assert.Equal(4m, result.Fixed7);
        Assert.Equal(8m, result.Fixed8);
        Assert.Equal(15m, result.Flexible);
    }

    private static VacationFractionationDistribution Distribution(VacationFractionationBlock block, int days) =>
        new(VacationFractionationPolicy.FixedFlexible7815,
            [new VacationFractionationDistributionLeg(block, days, 1, days)],
            "Prueba");

    private static MpavPeriodDiagnosis Diagnosis() => new(
        1, "v", "e", "2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31),
        300, 10, 10m, 10m, 4m, 2m,
        VacationFractionationPolicy.FixedFlexible7815, 7m, 8m, 15m,
        true, "CONVIENE_PLANIFICAR", "Motivo", 2m, "REQUIRED_PACE", "Resumen",
        [], []);
}
