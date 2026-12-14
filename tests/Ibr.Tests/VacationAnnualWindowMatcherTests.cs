using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Vacations;

namespace Ibr.Tests;

/// <summary>
/// INC-05A: equivalencia de ventanas anuales. La regla conserva la coincidencia histórica de un
/// día y agrega únicamente el artefacto de febrero bisiesto; no es una tolerancia general.
/// </summary>
public sealed class VacationAnnualWindowMatcherTests
{
    private const string MilagrosLink = "BUK:12670:2022-03-01";
    private const string RaulLink = "BUK:13800:2023-03-01";

    [Fact]
    public void Milagros_2023_2024_resuelve_por_fin_bisiesto()
    {
        var link = Link(12670, MilagrosLink, new DateOnly(2022, 3, 1));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2023, 2, 28), new DateOnly(2024, 2, 27), [link]));

        Assert.Equal("2023-2024", match.Period.Label);
        Assert.Equal(new DateOnly(2023, 3, 1), match.Period.Start);
        Assert.Equal(new DateOnly(2024, 2, 29), match.Period.End);
    }

    [Fact]
    public void Milagros_2024_2025_resuelve_por_inicio_bisiesto()
    {
        var link = Link(12670, MilagrosLink, new DateOnly(2022, 3, 1));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2024, 2, 28), new DateOnly(2025, 2, 27), [link]));

        Assert.Equal("2024-2025", match.Period.Label);
        Assert.Equal(new DateOnly(2024, 3, 1), match.Period.Start);
        Assert.Equal(new DateOnly(2025, 2, 28), match.Period.End);
    }

    [Fact]
    public void Milagros_2025_2026_conserva_regla_de_un_dia()
    {
        var link = Link(12670, MilagrosLink, new DateOnly(2022, 3, 1));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2025, 2, 28), new DateOnly(2026, 2, 27), [link]));

        Assert.Equal("2025-2026", match.Period.Label);
    }

    [Fact]
    public void Raul_2023_2024_resuelve_por_fin_bisiesto()
    {
        var link = Link(13800, RaulLink, new DateOnly(2023, 3, 1));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2023, 2, 28), new DateOnly(2024, 2, 27), [link]));

        Assert.Equal("2023-2024", match.Period.Label);
    }

    [Fact]
    public void Raul_2024_2025_resuelve_por_inicio_bisiesto()
    {
        var link = Link(13800, RaulLink, new DateOnly(2023, 3, 1));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2024, 2, 28), new DateOnly(2025, 2, 27), [link]));

        Assert.Equal("2024-2025", match.Period.Label);
    }

    [Fact]
    public void Raul_2025_2026_conserva_regla_de_un_dia()
    {
        var link = Link(13800, RaulLink, new DateOnly(2023, 3, 1));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2025, 2, 28), new DateOnly(2026, 2, 27), [link]));

        Assert.Equal("2025-2026", match.Period.Label);
    }

    [Fact]
    public void Anio_bisiesto_con_ingreso_29_de_febrero_no_se_bloquea()
    {
        var link = Link(20, "BUK:20:2020-02-29", new DateOnly(2020, 2, 29));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2021, 2, 28), new DateOnly(2022, 2, 27), [link]));

        Assert.Equal("2021-2022", match.Period.Label);
    }

    [Fact]
    public void Ventana_anterior_al_ingreso_no_se_resuelve()
    {
        var link = Link(34, "BUK:34:2022-03-01", new DateOnly(2022, 3, 1));
        var matches = VacationBukPeriodResolver.FindMatches(
            new DateOnly(2021, 2, 28), new DateOnly(2022, 2, 27), [link]);

        Assert.Empty(matches);
    }
    [Fact]
    public void Ventana_anual_desplazada_se_resuelve_por_mayoria_unica()
    {
        var link = Link(35, "BUK:35:2019-09-10", new DateOnly(2019, 9, 10));
        var match = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2019, 10, 10), new DateOnly(2020, 10, 9), [link]));

        Assert.Equal("2019-2020", match.Period.Label);
    }

    [Fact]
    public void Fragmento_de_derecho_partido_se_resuelve_al_mismo_periodo_que_la_fila_principal()
    {
        var link = Link(36, "BUK:36:2016-09-01", new DateOnly(2016, 9, 1));
        var main = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2017, 9, 1), new DateOnly(2018, 8, 31), [link]));
        var fragment = Assert.Single(VacationBukPeriodResolver.FindMatches(
            new DateOnly(2017, 8, 1), new DateOnly(2018, 7, 31), [link]));

        Assert.Equal("2017-2018", main.Period.Label);
        Assert.Equal(main.Period.Label, fragment.Period.Label);
    }

    [Fact]
    public void Ventana_anual_anterior_al_ingreso_se_clasifica_como_vinculo_historico()
    {
        var link = Link(37, "BUK:37:2020-06-01", new DateOnly(2020, 6, 1));
        var start = new DateOnly(2019, 6, 1);
        var end = new DateOnly(2020, 5, 31);

        Assert.Empty(VacationBukPeriodResolver.FindMatches(start, end, [link]));
        Assert.True(VacationBukPeriodResolver.IsHistoricalPriorWindow(start, end, [link]));
    }

    [Fact]
    public void INC_05B_dos_dias_fuera_de_febrero_no_se_resuelven()
    {
        var link = Link(30, "BUK:30:2023-06-01", new DateOnly(2023, 6, 1));
        var matches = VacationBukPeriodResolver.FindMatches(
            new DateOnly(2023, 5, 30), new DateOnly(2024, 5, 29), [link]);

        Assert.Empty(matches);
    }

    [Fact]
    public void INC_05C_ventana_fraccionaria_o_irregular_no_se_resuelve()
    {
        var link = Link(31, "BUK:31:2022-03-01", new DateOnly(2022, 3, 1));
        var matches = VacationBukPeriodResolver.FindMatches(
            new DateOnly(2023, 3, 1), new DateOnly(2023, 8, 31), [link]);

        Assert.Empty(matches);

        var period = VacationPeriodResolver.Resolve(new DateOnly(2023, 3, 1), link.HireDate)!;
        Assert.False(VacationAnnualWindowMatcher.Matches(
            new DateOnly(2023, 3, 1), new DateOnly(2023, 8, 31), period));
    }

    [Fact]
    public void INC_05D_ventana_de_otro_vinculo_no_se_atribuye_al_vinculo_esperado()
    {
        var expected = Link(32, "BUK:32:2022-03-01", new DateOnly(2022, 3, 1));
        var other = Link(32, "BUK:32:2018-03-01", new DateOnly(2018, 3, 1));

        var matches = VacationBukPeriodResolver.FindMatches(
            new DateOnly(2019, 2, 28), new DateOnly(2020, 2, 27),
            [expected, other], expected.VinculoLaboralId);

        Assert.Empty(matches);
    }

    [Fact]
    public void INC_05D_dos_ventanas_compatibles_son_ambiguas()
    {
        var first = Link(33, "BUK:33:2022-03-01", new DateOnly(2022, 3, 1));
        var second = Link(33, "BUK:33:2021-02-28", new DateOnly(2021, 2, 28));

        var matches = VacationBukPeriodResolver.FindMatches(
            new DateOnly(2023, 2, 28), new DateOnly(2024, 2, 27), [first, second]);

        Assert.Equal(2, matches.Count);
        Assert.Equal(2, matches.Select(row => row.Link.VinculoLaboralId).Distinct().Count());
    }

    [Fact]
    public void Definicion_8_es_derecho_anual_y_definicion_16_no_se_suma()
    {
        var definitions = Definitions();

        Assert.True(VacationBukPeriodResolver.IsAnnualLegal(8, false, false, 29.9167m, definitions));
        Assert.False(VacationBukPeriodResolver.IsAnnualLegal(16, false, false, 29.9167m, definitions));
    }

    [Fact]
    public void Ventana_bisiesta_conserva_earned_days_exactos_y_evidencia_legal()
    {
        const int employeeId = 12670;
        var period = VacationPeriodResolver.Resolve(
            new DateOnly(2023, 3, 1), new DateOnly(2022, 3, 1))!;
        var ledger = new VacationLedgerFinal
        {
            EmployeeId = employeeId,
            Period = "2023-2024",
            EarningPeriodId = "2023-2024",
            PeriodStartDate = new DateOnly(2023, 2, 28),
            PeriodEndDate = new DateOnly(2024, 2, 27),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 29.9167m,
            IsCurrent = true,
            VinculoLaboralId = MilagrosLink,
        };

        Assert.True(VacationRightRecognition.MatchesPeriod(ledger, period));
        Assert.True(VacationRightRecognition.HasPeriodEvidence(
            period, MilagrosLink, [ledger], []));
        Assert.Equal(29.9167m, VacationRightRecognition.SumRecognizedEarned(
            period, MilagrosLink, [ledger], []));
    }

    [Fact]
    public void Cierre_de_periodo_usa_la_misma_identidad_y_no_duplica_definiciones()
    {
        var period = VacationPeriodResolver.Resolve(
            new DateOnly(2023, 3, 1), new DateOnly(2022, 3, 1))!;
        var definitions = Definitions();
        VacationApiBuk[] source =
        [
            Buk(8, new DateOnly(2023, 2, 28), new DateOnly(2024, 2, 27), 29.9167m),
            Buk(16, new DateOnly(2023, 2, 28), new DateOnly(2024, 2, 27), 29.9167m),
        ];

        var result = VacationPeriodCloseV2.EvaluateTargetRightEvidence(period, definitions, source);

        Assert.True(result.HasEvidence);
        Assert.Null(result.Conflict);
        Assert.Equal(29.9167m, result.Target);
    }

    [Fact]
    public void Cierre_no_resuelve_ventana_fraccionaria()
    {
        var period = VacationPeriodResolver.Resolve(
            new DateOnly(2023, 3, 1), new DateOnly(2022, 3, 1))!;
        var definitions = Definitions();
        var result = VacationPeriodCloseV2.EvaluateTargetRightEvidence(period, definitions,
            [Buk(8, new DateOnly(2023, 3, 1), new DateOnly(2023, 8, 31), 15m)]);

        Assert.False(result.HasEvidence);
        Assert.Equal(0m, result.Target);
    }

    private static VacationLaborLink Link(int employeeId, string vinculo, DateOnly hireDate) =>
        new(employeeId, vinculo, hireDate, TerminationDate: null, IsCurrent: true);

    private static Dictionary<int, VacationDefinition> Definitions() => new()
    {
        [8] = new VacationDefinition
        {
            DefinitionId = 8, Code = "general", Name = "General", VacationTypeCode = "legales",
        },
        [16] = new VacationDefinition
        {
            DefinitionId = 16, Code = "politica_legales_vencidas",
            Name = "Política Legales vencidas", VacationTypeCode = "legales_vencidas",
        },
    };

    private static VacationApiBuk Buk(
        int definitionId, DateOnly start, DateOnly end, decimal days) => new()
    {
        EmployeeId = 12670,
        VacationDefinitionId = definitionId,
        PeriodStartDate = start,
        PeriodEndDate = end,
        EarnedDays = days,
        IsProportional = false,
        Compensated = false,
        SyncedAt = DateTime.UtcNow,
    };
}
