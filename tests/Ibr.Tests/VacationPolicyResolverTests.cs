using Ibr.Application.Vacations;
using Ibr.Domain.Entities;

namespace Ibr.Tests;

/// <summary>
/// Resolución centralizada de la política vacacional desde evidencia Buk. El derecho anual nominal
/// se separa del derecho consolidado y nunca se infiere desde el contrato ni cae a General.
/// </summary>
public sealed class VacationPolicyResolverTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);
    private static readonly IReadOnlyDictionary<int, VacationDefinition> Definitions =
        new Dictionary<int, VacationDefinition>
        {
            [8] = Definition(8, "general", "General", "legales", "Legales"),
            [9] = Definition(9, "mype_practica", "MYPE práctica", "legales", "Legales"),
            [10] = Definition(10, "tiempo_parcial", "Tiempo parcial", "legales", "Legales"),
            [11] = Definition(11, "dias_administrativos", "Días administrativos", "dias_administrativos", "Días administrativos"),
            [12] = Definition(12, "tiempo_parcial_ibr_peru_s_a", "Tiempo parcial IBR Perú", "legales", "Legales"),
            [13] = Definition(13, "tiempo_parcial_way_peru_s_a_c", "Tiempo parcial Way", "legales", "Legales"),
            [16] = Definition(16, "politica_legales_vencidas", "Política legales vencidas", "legales_vencidas", "Legales vencidas"),
        };

    [Fact]
    public void Definition_8_resuelve_30_dias_nominales_confirmados()
    {
        var resolution = VacationPolicyResolver.ResolveDefinition(Definitions[8], 8);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(30m, resolution.NominalAnnualDays);
        Assert.True(resolution.IsAnnualOrdinary);
        Assert.False(resolution.RequiresReview);
    }

    [Fact]
    public void Definition_12_resuelve_6_dias_nominales_confirmados()
    {
        var resolution = VacationPolicyResolver.ResolveDefinition(Definitions[12], 12);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(6m, resolution.NominalAnnualDays);
        Assert.True(resolution.IsAnnualOrdinary);
    }

    [Fact]
    public void Un_registro_proporcional_de_cero_dias_permite_resolver_la_politica()
    {
        VacationApiBuk[] evidence =
        [
            Api(703, 12, new DateOnly(2026, 1, 1), 0m, proportional: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(12, resolution.DefinitionId);
        Assert.Equal(6m, resolution.NominalAnnualDays);
        Assert.Equal(0m, evidence[0].EarnedDays);
    }

    [Fact]
    public void Un_nuevo_periodo_de_un_parcial_mantiene_la_politica_de_6_dias()
    {
        VacationApiBuk[] evidence =
        [
            Api(704, 12, new DateOnly(2025, 1, 1), 6m),
            Api(704, 12, new DateOnly(2026, 1, 1), 0m, proportional: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(12, resolution.DefinitionId);
        Assert.Equal(6m, resolution.NominalAnnualDays);
    }

    [Fact]
    public void Un_cambio_de_politica_6_a_30_actualiza_el_nominal_vigente_sin_tocar_el_historico()
    {
        VacationApiBuk[] evidence =
        [
            Api(705, 12, new DateOnly(2025, 1, 1), 6m),
            Api(705, 8, new DateOnly(2026, 1, 1), 30m),
        ];

        var historical = VacationPolicyResolver.ResolveForPeriod(
            evidence, Definitions, new DateOnly(2025, 1, 1));
        var current = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(6m, historical.NominalAnnualDays);
        Assert.Equal(12, historical.DefinitionId);
        Assert.Equal(30m, current.NominalAnnualDays);
        Assert.Equal(8, current.DefinitionId);
    }

    [Fact]
    public void Una_compensacion_negativa_no_se_interpreta_como_derecho_anual()
    {
        VacationApiBuk[] evidence =
        [
            Api(706, 8, new DateOnly(2024, 1, 1), 30m),
            Api(706, 8, new DateOnly(2025, 1, 1), -5m, compensated: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(8, resolution.DefinitionId);
        Assert.Equal(30m, resolution.NominalAnnualDays);
        Assert.Equal(-5m, evidence[1].EarnedDays);
    }

    [Fact]
    public void Un_unico_registro_proporcional_definition_12_resuelve_6_dias_nominales()
    {
        VacationApiBuk[] evidence =
        [
            Api(20801, 12, new DateOnly(2026, 1, 1), 2.82m, proportional: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(12, resolution.DefinitionId);
        Assert.Equal(6m, resolution.NominalAnnualDays);
    }

    [Fact]
    public void Un_unico_registro_proporcional_definition_8_resuelve_30_dias_nominales()
    {
        VacationApiBuk[] evidence =
        [
            Api(700, 8, new DateOnly(2026, 1, 1), 12.5m, proportional: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Confirmed, resolution.Status);
        Assert.Equal(8, resolution.DefinitionId);
        Assert.Equal(30m, resolution.NominalAnnualDays);
    }

    [Fact]
    public void Una_politica_proporcional_pendiente_permanece_pending_review()
    {
        VacationApiBuk[] evidence =
        [
            Api(701, 9, new DateOnly(2026, 1, 1), 7.5m, proportional: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.PendingReview, resolution.Status);
        Assert.Null(resolution.NominalAnnualDays);
        Assert.Equal(15m, resolution.ProposedAnnualDays);
    }

    [Fact]
    public void El_derecho_proporcional_de_2_82_no_se_interpreta_como_derecho_anual()
    {
        VacationApiBuk[] evidence =
        [
            Api(20801, 12, new DateOnly(2026, 1, 1), 2.82m, proportional: true),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(6m, resolution.NominalAnnualDays);
        Assert.NotEqual(2.82m, resolution.NominalAnnualDays);
        Assert.Equal(2.82m, evidence[0].EarnedDays);
    }

    [Fact]
    public void Dos_politicas_ordinarias_incompatibles_en_el_mismo_periodo_generan_ambiguous()
    {
        VacationApiBuk[] evidence =
        [
            Api(702, 8, new DateOnly(2026, 1, 1), 30m),
            Api(702, 12, new DateOnly(2026, 1, 1), 6m),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Ambiguous, resolution.Status);
        Assert.Null(resolution.NominalAnnualDays);
        Assert.True(resolution.RequiresReview);
    }

    [Fact]
    public void Sin_evidencia_un_valor_heredado_de_30_no_es_politica_confirmada_ni_general()
    {
        var resolution = VacationPolicyResolver.ResolveCurrent(
            [], Definitions, Today, storedAnnualDays: 30m);

        Assert.Equal(VacationPolicyStatus.Unverified, resolution.Status);
        Assert.Null(resolution.NominalAnnualDays);
        Assert.Equal(30m, resolution.InheritedAnnualDays);
        Assert.False(resolution.IsConfirmed);
        Assert.True(resolution.RequiresReview);
    }

    [Fact]
    public void Employee_20801_resuelve_desde_Buk_aunque_la_jornada_semanal_sea_48_horas()
    {
        var employee = new Employee
        {
            EmployeeId = 20801,
            FullName = "Priscilla",
            Email = "priscilla@example.test",
            TipoContrato = "Tiempo Parcial",
            JornadaHorasSemana = 48,
            DiasVacacionesAnuales = 30m,
        };
        VacationApiBuk[] evidence =
        [
            Api(20801, 12, new DateOnly(2025, 1, 1), 6m),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(12, resolution.DefinitionId);
        Assert.Equal(6m, resolution.NominalAnnualDays);
        Assert.NotEqual(30m, resolution.NominalAnnualDays);
        Assert.Equal(48, employee.JornadaHorasSemana);
    }

    [Fact]
    public void Derecho_consolidado_29_9167_no_se_convierte_en_el_nominal_de_la_politica()
    {
        VacationApiBuk[] evidence =
        [
            Api(6749, 8, new DateOnly(2025, 8, 1), 29.9167m),
        ];

        var resolution = VacationPolicyResolver.ResolveForPeriod(
            evidence, Definitions, new DateOnly(2025, 8, 1));

        Assert.Equal(30m, resolution.NominalAnnualDays);
        Assert.Equal(29.9167m, evidence[0].EarnedDays);
        Assert.NotEqual(evidence[0].EarnedDays, resolution.NominalAnnualDays);
    }

    [Fact]
    public void Definition_16_no_sustituye_la_politica_ordinaria()
    {
        VacationApiBuk[] evidence =
        [
            Api(100, 16, new DateOnly(2026, 1, 1), 10m),
            Api(100, 8, new DateOnly(2026, 1, 1), 30m),
        ];

        var current = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);
        var onlyExpired = VacationPolicyResolver.ResolveForPeriod(
            [evidence[0]], Definitions, new DateOnly(2026, 1, 1));

        Assert.Equal(8, current.DefinitionId);
        Assert.Equal(30m, current.NominalAnnualDays);
        Assert.Equal(VacationPolicyStatus.NotAnnual, onlyExpired.Status);
        Assert.Null(onlyExpired.NominalAnnualDays);
        Assert.False(onlyExpired.IsAnnualOrdinary);
    }

    [Fact]
    public void Una_politica_desconocida_no_se_interpreta_como_general()
    {
        VacationApiBuk[] evidence =
        [
            Api(300, 99, new DateOnly(2026, 1, 1), 12m),
        ];

        var resolution = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(VacationPolicyStatus.Unknown, resolution.Status);
        Assert.Null(resolution.NominalAnnualDays);
        Assert.NotEqual(30m, resolution.NominalAnnualDays);
        Assert.True(resolution.RequiresReview);
    }

    [Fact]
    public void Un_cambio_contractual_no_altera_derechos_historicos()
    {
        VacationApiBuk[] evidence =
        [
            Api(400, 8, new DateOnly(2024, 5, 1), 30m),
            Api(400, 12, new DateOnly(2026, 5, 1), 6m),
        ];

        var historical = VacationPolicyResolver.ResolveForPeriod(
            evidence, Definitions, new DateOnly(2024, 5, 1));
        var current = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(8, historical.DefinitionId);
        Assert.Equal(30m, historical.NominalAnnualDays);
        Assert.Equal(12, current.DefinitionId);
        Assert.Equal(6m, current.NominalAnnualDays);
    }

    [Fact]
    public void Un_reingreso_no_mezcla_la_politica_del_vinculo_anterior()
    {
        VacationApiBuk[] evidence =
        [
            Api(600, 8, new DateOnly(2023, 3, 1), 30m),
        ];

        var previousLink = VacationPolicyResolver.ResolveForPeriod(
            evidence, Definitions, new DateOnly(2023, 3, 1));
        var currentLink = VacationPolicyResolver.ResolveCurrent(
            evidence, Definitions, Today, vinculoStart: new DateOnly(2026, 3, 1));

        Assert.Equal(8, previousLink.DefinitionId);
        Assert.Equal(30m, previousLink.NominalAnnualDays);
        Assert.Equal(VacationPolicyStatus.Unknown, currentLink.Status);
        Assert.Null(currentLink.NominalAnnualDays);
    }

    [Fact]
    public void Una_ejecucion_repetida_produce_el_mismo_resultado()
    {
        VacationApiBuk[] evidence =
        [
            Api(500, 8, new DateOnly(2025, 1, 1), 30m),
            Api(500, 12, new DateOnly(2026, 1, 1), 6m),
        ];

        var first = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);
        var second = VacationPolicyResolver.ResolveCurrent(evidence, Definitions, Today);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Politicas_pendientes_quedan_diferenciadas_y_no_aportan_nominal()
    {
        var pending = VacationPolicyResolver.ResolveDefinition(Definitions[9], 9);

        Assert.Equal(VacationPolicyStatus.PendingReview, pending.Status);
        Assert.Null(pending.NominalAnnualDays);
        Assert.Equal(15m, pending.ProposedAnnualDays);
        Assert.True(pending.RequiresReview);
        Assert.False(pending.IsConfirmed);
    }

    private static VacationDefinition Definition(
        int id,
        string code,
        string name,
        string typeCode,
        string typeName) => new()
    {
        DefinitionId = id,
        Code = code,
        Name = name,
        VacationTypeCode = typeCode,
        VacationTypeName = typeName,
    };

    private static VacationApiBuk Api(
        int employeeId,
        int definitionId,
        DateOnly start,
        decimal earnedDays,
        bool proportional = false,
        bool compensated = false) => new()
    {
        EmployeeId = employeeId,
        VacationDefinitionId = definitionId,
        PeriodStartDate = start,
        EarnedDays = earnedDays,
        IsProportional = proportional,
        Compensated = compensated,
    };
}
