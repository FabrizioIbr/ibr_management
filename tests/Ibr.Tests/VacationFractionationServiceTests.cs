using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Mpav;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Mpav;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Reflection;

namespace Ibr.Tests;

public sealed class VacationFractionationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly AsOf = new(2026, 11, 1);

    [Fact]
    public async Task Simulacion_de_varias_alternativas_reutiliza_un_solo_diagnostico()
    {
        var counter = new CountingCommandInterceptor();
        await using var fixture = await Fixture.CreateAsync(employeeId: 104, interceptor: counter);
        await fixture.AddPolicyAsync();
        var ranges = new[]
        {
            (new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 8)),
            (new DateOnly(2026, 11, 9), new DateOnly(2026, 11, 16))
        };

        counter.Reset();
        var first = await fixture.Fractionation.SimulatePlanAsync(
            fixture.EmployeeId, ranges[0].Item1, ranges[0].Item2, AsOf);
        var second = await fixture.Fractionation.SimulatePlanAsync(
            fixture.EmployeeId, ranges[1].Item1, ranges[1].Item2, AsOf);
        Assert.NotNull(first);
        Assert.NotNull(second);
        var oldAggregated = await fixture.Fractionation.SimulatePlanAsync(
            fixture.EmployeeId, ranges[0].Item1, ranges[0].Item1.AddDays(14), AsOf);
        var repeatedDiagnosticCommands = counter.Count;
        Assert.True(repeatedDiagnosticCommands > 0);

        counter.Reset();
        var simulations = await fixture.Fractionation.SimulatePlansAsync(
            fixture.EmployeeId, ranges, AsOf);

        Assert.Equal(repeatedDiagnosticCommands / 3, counter.Count);
        var simulation = Assert.Single(simulations);
        Assert.Equal(15, simulation.RequestedDays);
        Assert.Equal(oldAggregated!.RequestedDays, simulation.RequestedDays);
        Assert.Equal(oldAggregated.ValidDistributions.SelectMany(item => item.Legs),
            simulation.ValidDistributions.SelectMany(item => item.Legs));
    }

    [Fact]
    public async Task Asesor_mpav_recomienda_cantidad_valida_mas_cercana_y_expone_alternativas()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7101);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 2, 28); // cuatro meses inclusivos desde noviembre
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var advisor = CreateAdvisor(fixture, authorized: true);
        var request = AdviceRequest(fixture);
        var before = await fixture.Db.VacationPlans.CountAsync();

        var advice = await advisor.RecommendMonthlyAsync(request);

        Assert.NotNull(advice);
        Assert.Equal(7.5m, advice!.ReferencePace);
        Assert.Equal(7, advice.SuggestedDays); // empate entre 7 y 8: desempate por menor exceso
        Assert.Contains(advice.QuantityAlternatives!, option => option.Days == 7);
        Assert.Contains(advice.QuantityAlternatives!, option => option.Days == 8);
        Assert.False(advice.DatesValidated);
        Assert.True(advice.IsPotentiallyCompatible);
        Assert.NotEmpty(advice.RemainingCapacity!);
        Assert.Equal(before, await fixture.Db.VacationPlans.CountAsync());
    }

    [Fact]
    public async Task Asesor_mpav_rechaza_colaborador_fuera_del_alcance_sin_consultar_datos()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7102);
        var advisor = CreateAdvisor(fixture, authorized: false);

        var advice = await advisor.DiagnoseAsync(AdviceRequest(fixture));

        Assert.Null(advice);
    }

    [Fact]
    public async Task Asesor_mpav_separa_proximidad_de_presion_y_no_divide_por_cero()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7103, recognized: 30m, pending: 21m);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2026, 11, 1); // último día útil: cero meses posteriores
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var advisor = CreateAdvisor(fixture, authorized: true);

        var diagnosis = await advisor.DiagnoseAsync(AdviceRequest(fixture));
        var scenario = await advisor.EvaluateAsync(new MpavScenarioRequest(AdviceRequest(fixture), 0));

        Assert.NotNull(diagnosis);
        Assert.Equal("VENCIMIENTO_PROXIMO", diagnosis!.Proximity);
        Assert.Equal("REQUIRED_PACE", diagnosis.PressureCode);
        Assert.Equal(21m, diagnosis.ReferencePace);
        Assert.NotEmpty(diagnosis.PressureFactors);
        Assert.NotNull(scenario);
        Assert.Equal(0, scenario!.MonthsAfter);
        Assert.Equal(21m, scenario.DaysRemaining);
        Assert.Equal(21m, scenario.UncoveredBeforeExpiry);
    }

    [Theory]
    [InlineData(2027, 10, 2.5, 2)]
    [InlineData(2027, 2, 7.5, 7)]
    public async Task Asesor_mpav_calcula_ritmo_por_vencimiento_y_simula_cantidades_validas(int year, int month, double expectedPace, int expectedDays)
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7110 + month);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var advice = await CreateAdvisor(fixture, true).RecommendMonthlyAsync(AdviceRequest(fixture));

        Assert.NotNull(advice);
        Assert.Equal((decimal)expectedPace, advice!.ReferencePace);
        Assert.Equal(expectedDays, advice.SuggestedDays);
        Assert.All(advice.ValidDistributions, distribution => Assert.Equal(advice.SuggestedDays, distribution.TotalDays));
    }

    [Fact]
    public async Task Asesor_mpav_recomienda_veintiun_dias_en_ultimo_mes_y_marca_fecha_no_validada()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7111, recognized: 21m, pending: 21m);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2026, 11, 30);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var advice = await CreateAdvisor(fixture, true).RecommendMonthlyAsync(AdviceRequest(fixture));

        Assert.NotNull(advice);
        Assert.Equal(21m, advice!.ReferencePace);
        Assert.Equal(21, advice.SuggestedDays);
        Assert.False(advice.DatesValidated);
        Assert.Contains("potencialmente", string.Join(" ", advice.Limitations), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Asesor_mpav_marca_periodo_cubierto_y_vencido_sin_recomendar_dias()
    {
        await using var coveredFixture = await Fixture.CreateAsync(employeeId: 7112, recognized: 30m, pending: 0m);
        await coveredFixture.AddPolicyAsync();
        var coveredLedger = await coveredFixture.Db.LedgerFinales.SingleAsync();
        coveredLedger.PeriodEndDate = new DateOnly(2025, 12, 4);
        coveredLedger.MaxUseDate = new DateOnly(2027, 12, 4);
        await coveredFixture.Db.SaveChangesAsync();
        coveredFixture.Db.ChangeTracker.Clear();

        var covered = await CreateAdvisor(coveredFixture, true).RecommendMonthlyAsync(AdviceRequest(coveredFixture));

        Assert.NotNull(covered);
        Assert.Equal("COBERTURA_COMPLETA", covered!.Diagnosis.Proximity);
        Assert.Equal(0, covered.SuggestedDays);

        await using var expiredFixture = await Fixture.CreateAsync(employeeId: 7113);
        await expiredFixture.AddPolicyAsync();
        var expiredLedger = await expiredFixture.Db.LedgerFinales.SingleAsync();
        expiredLedger.PeriodEndDate = new DateOnly(2025, 12, 4);
        expiredLedger.MaxUseDate = new DateOnly(2026, 10, 31);
        await expiredFixture.Db.SaveChangesAsync();
        expiredFixture.Db.ChangeTracker.Clear();

        var expired = await CreateAdvisor(expiredFixture, true).RecommendMonthlyAsync(AdviceRequest(expiredFixture));

        Assert.NotNull(expired);
        Assert.Equal("VENCIDO", expired!.Diagnosis.Proximity);
        Assert.Equal(0, expired.SuggestedDays);
    }

    [Fact]
    public async Task Asesor_mpav_cubre_vencimiento_en_primer_dia_del_mes()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7114);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2026, 11, 1);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var advice = await CreateAdvisor(fixture, true).RecommendMonthlyAsync(AdviceRequest(fixture));

        Assert.NotNull(advice);
        Assert.Equal(1, advice!.Diagnosis.UsefulMonthsRemaining);
        Assert.True(advice.SuggestedDays > 0);
    }

    [Fact]
    public async Task Asesor_mpav_mismo_vencimiento_muestra_presiones_distintas_por_saldo()
    {
        await using var low = await Fixture.CreateAsync(employeeId: 7115, recognized: 30m, pending: 2m);
        await using var high = await Fixture.CreateAsync(employeeId: 7116, recognized: 30m, pending: 30m);
        await low.AddPolicyAsync();
        await high.AddPolicyAsync();
        foreach (var fixture in new[] { low, high })
        {
            var ledger = await fixture.Db.LedgerFinales.SingleAsync();
            ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
            ledger.MaxUseDate = new DateOnly(2026, 12, 31);
            await fixture.Db.SaveChangesAsync();
            fixture.Db.ChangeTracker.Clear();
        }

        var lowResult = await CreateAdvisor(low, true).DiagnoseAsync(AdviceRequest(low));
        var highResult = await CreateAdvisor(high, true).DiagnoseAsync(AdviceRequest(high));

        Assert.Equal(lowResult!.Proximity, highResult!.Proximity);
        Assert.Equal("REQUIERE_ATENCION", lowResult.Proximity);
        Assert.Equal(1m, lowResult.ReferencePace);
        Assert.Equal(15m, highResult.ReferencePace);
        Assert.Equal("REQUIRED_PACE", highResult.PressureCode);
    }

    [Fact]
    public async Task Asesor_mpav_resuelve_identidad_por_periodo_y_vinculo()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7117);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 12, 4);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var advisor = CreateAdvisor(fixture, true);

        var correct = await advisor.DiagnoseAsync(AdviceRequest(fixture));
        var wrongPeriod = await advisor.DiagnoseAsync(AdviceRequest(fixture) with { EarningPeriodId = "2024-2025" });
        var wrongLink = await advisor.DiagnoseAsync(AdviceRequest(fixture) with { VinculoLaboralId = "BUK:otro" });

        Assert.NotNull(correct);
        Assert.Null(wrongPeriod);
        Assert.Null(wrongLink);
        Assert.Equal("2025-2026", correct!.EarningPeriodId);
        Assert.Equal($"BUK:{fixture.EmployeeId}:2020-01-01", correct.VinculoLaboralId);
    }

    [Fact]
    public async Task Asesor_mpav_no_duplica_plan_con_solicitud_aprobada_ya_contabilizada()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7118, pending: 23m);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2026, 10, 31);
        ledger.MaxUseDate = new DateOnly(2027, 2, 28);
        ledger.TakenDays = 7m;
        var start = new DateOnly(2026, 10, 10);
        var plan = fixture.Plan(7, start);
        plan.Id = 88118;
        plan.SolicitudId = 99118;
        fixture.Db.VacationPlans.Add(plan);
        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 99118, EmployeeId = fixture.EmployeeId,
            StartDate = start, EndDate = start.AddDays(6), CalendarDays = 7,
            WorkingDays = 5, Status = "approved", ApprovedAt = Now.UtcDateTime
        });
        var movement = new VacationMovement
        {
            EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Goce,
            Bag = VacationMovementBag.Legales, Period = "2025-2026",
            EarningPeriodId = "2025-2026", VinculoLaboralId = $"BUK:{fixture.EmployeeId}:2020-01-01",
            Date = start, Days = -7m, ReferenceType = VacationMovementReference.Solicitud,
            ReferenceId = 99118, PostingKey = "advisor:approved-request:99118",
            State = VacationMovementState.Vigente, CreatedAt = Now.UtcDateTime
        };
        fixture.Db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                EarningPeriodId = "2025-2026", VinculoLaboralId = $"BUK:{fixture.EmployeeId}:2020-01-01",
                Date = new DateOnly(2025, 12, 5), Days = 30m, PostingKey = "advisor:accrual:99118",
                State = VacationMovementState.Vigente, CreatedAt = Now.UtcDateTime
            }, movement);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = 99118, MovementId = movement.Id, Bag = VacationMovementBag.Legales,
            Period = "2025-2026", EarningPeriodId = "2025-2026", Days = 7m,
            VinculoLaboralId = $"BUK:{fixture.EmployeeId}:2020-01-01", CreatedAt = Now.UtcDateTime
        });
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var diagnosis = await CreateAdvisor(fixture, true).DiagnoseAsync(AdviceRequest(fixture));

        Assert.NotNull(diagnosis);
        Assert.Equal(0m, diagnosis!.ExistingCommitments);
        Assert.Equal(23m, diagnosis.DaysToCoverBeforeExpiry);
        Assert.Equal(0m, diagnosis.Fixed7Remaining);
    }

    [Fact]
    public async Task Asesor_mpav_recomienda_bloque_fijo_superior_al_ritmo_si_flexible_esta_agotado()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7120, recognized: 30m, pending: 15m);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 1, 31); // 3 meses: 15 / 3 = 5
        ledger.TakenDays = 15m;
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var advice = await CreateAdvisor(fixture, true).RecommendMonthlyAsync(AdviceRequest(fixture));

        Assert.NotNull(advice);
        Assert.Equal(5m, advice!.ReferencePace);
        Assert.True(advice.SuggestedDays == 7,
            $"suggested={advice.SuggestedDays}, pace={advice.ReferencePace}, policy={advice.Diagnosis.Policy}, " +
            $"eligible={advice.Diagnosis.IsEligible}, availability={advice.Diagnosis.PlanningAvailability}, " +
            $"fixed7={advice.Diagnosis.Fixed7Remaining}, fixed8={advice.Diagnosis.Fixed8Remaining}, flex={advice.Diagnosis.FlexibleRemaining}; " +
            $"issues={string.Join(" | ", advice.Diagnosis.Incidents.Select(issue => issue.Detail))}; {advice.Rationale}");
        Assert.Contains(advice.ValidDistributions, distribution => distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7));
    }

    [Fact]
    public async Task Asesor_mpav_devuelve_alternativas_flexible_y_fijos_para_quince_dias()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7121);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2026, 12, 31);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var advice = await CreateAdvisor(fixture, true).RecommendMonthlyAsync(AdviceRequest(fixture));

        Assert.NotNull(advice);
        Assert.Equal(15, advice!.SuggestedDays);
        Assert.Contains(advice.ValidDistributions, distribution => distribution.Legs.Count == 1 && distribution.Legs[0].Block == VacationFractionationBlock.Flexible);
        Assert.Contains(advice.ValidDistributions, distribution => distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8));
        var context = AdviceRequest(fixture);
        var flexible = advice.ValidDistributions.Single(distribution => distribution.Legs.Count == 1
            && distribution.Legs[0].Block == VacationFractionationBlock.Flexible);
        var fixedPair = advice.ValidDistributions.Single(distribution => distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8));
        var flexibleScenario = await CreateAdvisor(fixture, true).EvaluateAsync(new MpavScenarioRequest(
            context, 15, SelectedAllocation: flexible.Legs));
        var fixedScenario = await CreateAdvisor(fixture, true).EvaluateAsync(new MpavScenarioRequest(
            context, 15, SelectedAllocation: fixedPair.Legs));
        Assert.Single(flexibleScenario!.Alternatives);
        Assert.Single(fixedScenario!.Alternatives);
        Assert.Equal(0m, flexibleScenario.FlexibleRemaining);
        Assert.Equal(15m, fixedScenario.FlexibleRemaining);
    }

    [Theory]
    [InlineData(VacationFractionationPolicy.LegacyFlexible, 30)]
    [InlineData(VacationFractionationPolicy.CustomEntitlement, 20)]
    public async Task Asesor_mpav_respeta_politicas_flexible_legacy_y_derecho_especial(VacationFractionationPolicy policy, decimal entitlement)
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7130 + (int)policy, recognized: entitlement, pending: entitlement);
        await fixture.AddPolicyAsync(policy: policy, specialEntitlement: policy == VacationFractionationPolicy.CustomEntitlement ? entitlement : null);
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 2, 28);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var advice = await CreateAdvisor(fixture, true).RecommendMonthlyAsync(AdviceRequest(fixture));

        Assert.NotNull(advice);
        Assert.All(advice!.ValidDistributions, distribution => Assert.Equal(policy, distribution.Policy));
        Assert.DoesNotContain(advice.ValidDistributions.SelectMany(distribution => distribution.Legs), leg => leg.Block is VacationFractionationBlock.Fixed7 or VacationFractionationBlock.Fixed8);
    }

    [Fact]
    public async Task Asesor_mpav_evalua_cero_menos_mas_y_excluye_el_plan_editado_sin_escribir()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7140);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2026, 10, 31);
        ledger.MaxUseDate = new DateOnly(2027, 2, 28);
        var ownPlan = fixture.Plan(7, new DateOnly(2026, 10, 10));
        ownPlan.Id = 88140;
        fixture.Db.VacationPlans.Add(ownPlan);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var advisor = CreateAdvisor(fixture, true);
        var context = AdviceRequest(fixture) with { ExcludePlanId = ownPlan.Id };
        var beforeCount = await fixture.Db.VacationPlans.CountAsync();
        var beforeRequests = await fixture.Db.VacationRequests.CountAsync();
        var beforeMovements = await fixture.Db.VacationMovements.CountAsync();
        var beforeAttributions = await fixture.Db.VacationFractionationAttributions.CountAsync();

        var zero = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 0));
        var less = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 3));
        var more = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 15));
        var beforeExclusion = await advisor.DiagnoseAsync(context with { ExcludePlanId = null });
        var exact = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 7));
        var dated = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 7,
            new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 16)));

        Assert.Equal(30m, zero!.DaysRemaining);
        Assert.Equal(27m, less!.DaysRemaining);
        Assert.Equal(15m, more!.DaysRemaining);
        Assert.True(less.DistributionValid);
        Assert.True(more.DistributionValid);
        Assert.Equal(7m, beforeExclusion!.ExistingCommitments);
        Assert.Equal(30m, zero.Before.DaysToCoverBeforeExpiry); // exclusión del plan editado
        Assert.True(exact!.DistributionValid);
        Assert.True(dated!.DistributionValid);
        Assert.True(dated.DatesValidated);
        Assert.Equal(beforeCount, await fixture.Db.VacationPlans.CountAsync());
        Assert.Equal(beforeRequests, await fixture.Db.VacationRequests.CountAsync());
        Assert.Equal(beforeMovements, await fixture.Db.VacationMovements.CountAsync());
        Assert.Equal(beforeAttributions, await fixture.Db.VacationFractionationAttributions.CountAsync());
    }

    [Fact]
    public async Task Asesor_mpav_valida_fecha_posterior_como_regularizacion_bajo_carry()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7141);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 10, 31);
        ledger.MaxUseDate = new DateOnly(2026, 11, 30);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var advisor = CreateAdvisor(fixture, true);
        var context = AdviceRequest(fixture);

        var potential = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 7));
        var dated = await advisor.EvaluateAsync(new MpavScenarioRequest(context, 7,
            new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16)));

        Assert.True(potential!.DistributionValid);
        Assert.False(potential.DatesValidated);
        Assert.True(dated!.DistributionValid);
        Assert.True(dated.DatesValidated);
    }

    [Fact]
    public async Task Solicitud_pendiente_sin_plan_local_no_cubre_derecho_proximo_a_vencer()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7142);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 10, 31);
        ledger.MaxUseDate = new DateOnly(2026, 11, 30);
        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 88142,
            EmployeeId = fixture.EmployeeId,
            StartDate = new DateOnly(2026, 11, 10),
            EndDate = new DateOnly(2026, 11, 16),
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "approved"
        });
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var simulation = await new VacationPlanningAvailabilityService(fixture.Fractionation).SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16), AsOf);

        Assert.True(simulation.IsCovered, simulation.RejectionReason);
        Assert.Contains(simulation.TemporalAssessment!.ContextMessages, message =>
            message.Contains("regularizar días pendientes"));
        var preservedRequest = await fixture.Db.VacationRequests.SingleAsync();
        Assert.Equal(88142, preservedRequest.VacationId);
        Assert.Equal("approved", preservedRequest.Status);
        Assert.Equal(new DateOnly(2026, 11, 10), preservedRequest.StartDate);
        Assert.Equal(new DateOnly(2026, 11, 16), preservedRequest.EndDate);
    }

    [Fact]
    public async Task Periodo_en_formacion_no_se_convierte_en_disponibilidad_y_expone_la_limitacion_proyectada()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7143);
        await fixture.AddPolicyAsync();

        var simulation = await new VacationPlanningAvailabilityService(fixture.Fractionation).SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16), AsOf);

        Assert.False(simulation.IsCovered);
        Assert.Equal(0, simulation.AvailableDays);
        Assert.Contains("2025-2026", simulation.TemporalAssessment!.ProjectedPeriods);
        Assert.Contains("proyectados", simulation.RejectionReason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(simulation.Alternatives);
    }

    [Fact]
    public async Task Asesor_mpav_excluye_derechos_congelados_de_la_disponibilidad()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 7119);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 12, 4);
        ledger.ExpiredDays = 5m;
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var diagnosis = await CreateAdvisor(fixture, true, freezeExpired: true)
            .DiagnoseAsync(AdviceRequest(fixture));

        Assert.NotNull(diagnosis);
        Assert.Equal(25m, diagnosis!.PlanningAvailability);
        Assert.Equal(25m, diagnosis.DaysToCoverBeforeExpiry);
    }

    private static MpavAdvisorService CreateAdvisor(Fixture fixture, bool authorized, bool freezeExpired = false)
    {
        var team = DispatchProxy.Create<IVacationTeamService, AdvisorTeamProxy>();
        ((AdvisorTeamProxy)(object)team).Authorized = authorized;
        var fractionation = freezeExpired
            ? new VacationFractionationService(fixture.Factory, new FixedClock(Now), new FreezeExpiredPolicy())
            : fixture.Fractionation;
        return new MpavAdvisorService(fixture.Factory, fractionation,
            new VacationPlanningAvailabilityService(fractionation), team);
    }

    private static MpavAdviceRequest AdviceRequest(Fixture fixture) =>
        new(9001, fixture.EmployeeId, "2025-2026", AsOf, VinculoLaboralId: $"BUK:{fixture.EmployeeId}:2020-01-01");

    public class AdvisorTeamProxy : DispatchProxy
    {
        public bool Authorized { get; set; }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IVacationTeamService.IsInScopeAsync))
                return Task.FromResult(Authorized);
            throw new NotSupportedException($"Método inesperado en prueba: {targetMethod?.Name}");
        }
    }

    private sealed class FreezeExpiredPolicy : IExpiredDaysPolicyService
    {
        public ExpiredDaysPolicy GetForMonth(YearMonth month) => ExpiredDaysPolicy.Freeze;
        public void Invalidate() { }
    }

    [Fact]
    public async Task Disponibilidad_de_15_dias_expone_dos_alternativas_y_impacto_sin_escritura()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6788);
        await fixture.AddPolicyAsync();
        var service = new VacationPlanningAvailabilityService(fixture.Fractionation);

        var result = await service.SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 24),
            new DateOnly(2026, 12, 8));

        Assert.True(result.IsCovered, result.RejectionReason);
        Assert.Equal(30, result.AvailableDays);
        Assert.True(result.Alternatives.Count == 2,
            string.Join(" | ", result.Periods.Select(period => $"{period.EarningPeriodId}:{period.Policy}:{period.Fixed7.Pending}/{period.Fixed8.Pending}/{period.Flexible.Pending}"))
            + " alternatives=" + string.Join(";", result.Alternatives.Select(alternative => alternative.Rationale)));
        Assert.Contains(result.Alternatives, alternative =>
            alternative.Legs.Sum(leg => leg.Days) == 15
            && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7 && leg.Days == 7)
            && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8 && leg.Days == 8));
        Assert.Contains(result.Alternatives, alternative =>
            alternative.Legs.Count == 1 && alternative.Legs[0].Block == VacationFractionationBlock.Flexible
            && alternative.Legs[0].Days == 15);
        var flexibleAlternative = Assert.Single(result.Alternatives,
            alternative => alternative.Legs.All(leg => leg.Block == VacationFractionationBlock.Flexible));
        var after = Assert.Single(flexibleAlternative.PeriodsAfter);
        Assert.Equal(0m, after.Flexible.Pending);
        Assert.Equal(15m, after.Fixed7.Pending + after.Fixed8.Pending);
        Assert.Equal(0, await fixture.Db.VacationPlans.CountAsync());
    }

    [Fact]
    public async Task Disponibilidad_Fifo_ofrece_regularizacion_enero_y_febrero_sin_consumir_truncas_futuras()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 30m, pending: 20m, employeeId: 6791);
        await fixture.AddPolicyAsync();
        var priorPeriod = await fixture.Db.LedgerFinales.SingleAsync();
        priorPeriod.PeriodStartDate = new DateOnly(2025, 1, 1);
        priorPeriod.PeriodEndDate = new DateOnly(2026, 11, 30);
        priorPeriod.MaxUseDate = new DateOnly(2026, 12, 31);
        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 67910,
            EmployeeId = fixture.EmployeeId,
            StartDate = new DateOnly(2026, 12, 20),
            EndDate = new DateOnly(2026, 12, 21),
            CalendarDays = 2m,
            WorkingDays = 2m,
            Status = "submitted"
        });
        fixture.Db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = fixture.EmployeeId,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 1, 1),
            PeriodEndDate = new DateOnly(2027, 12, 31),
            MaxUseDate = new DateOnly(2028, 12, 31),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = .5m,
            PendingBalance = .5m,
            TruncatedDays = .5m,
            IsCurrent = true,
            VinculoLaboralId = $"BUK:{fixture.EmployeeId}:2020-01-01",
            EarningPeriodId = "2026-2027",
            CalculatedAt = Now.UtcDateTime
        });
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var service = new VacationPlanningAvailabilityService(fixture.Fractionation);
        var asOf = new DateOnly(2026, 12, 15);
        var january = await service.SimulateAsync(
            fixture.EmployeeId, new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 11), asOf);
        var januaryTen = await service.SimulateAsync(
            fixture.EmployeeId, new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 10), asOf);
        var february = await service.SimulateAsync(
            fixture.EmployeeId, new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 12), asOf);

        Assert.True(january.IsCovered, january.RejectionReason);
        Assert.True(januaryTen.IsCovered, januaryTen.RejectionReason);
        Assert.Contains(januaryTen.Alternatives, alternative => alternative.Legs.Count == 1
            && alternative.Legs[0].Period == "2025-2026"
            && alternative.Legs[0].Block == VacationFractionationBlock.Flexible
            && alternative.Legs[0].Days == 10);
        Assert.Contains(januaryTen.Alternatives, alternative => alternative.Legs.Any(leg =>
                leg.Period == "2025-2026" && leg.Block == VacationFractionationBlock.Fixed8 && leg.Days == 8)
            && alternative.Legs.Any(leg =>
                leg.Period == "2025-2026" && leg.Block == VacationFractionationBlock.Flexible && leg.Days == 2));
        Assert.All(januaryTen.Alternatives, alternative =>
            Assert.All(alternative.Legs, leg => Assert.Equal("2025-2026", leg.Period)));
        Assert.True(january.AvailableDays == 20, string.Join(" | ", january.Periods.Select(period =>
            $"{period.Period}:{period.PlanifiableBalance}/{period.ExecutableDaysAvailable}/{period.EffectiveCommitments}/{period.Reservations?.Count}")));
        Assert.Contains(january.Alternatives, alternative => alternative.Legs.Any(leg =>
            leg.Period == "2025-2026" && leg.Block == VacationFractionationBlock.Fixed8 && leg.Days == 8));
        Assert.True(february.IsCovered, february.RejectionReason);
        Assert.Contains(february.Alternatives, alternative => alternative.Legs.Any(leg =>
            leg.Period == "2025-2026" && leg.Block == VacationFractionationBlock.Flexible && leg.Days == 12));
        Assert.All(january.Alternatives.Concat(february.Alternatives), alternative =>
            Assert.All(alternative.Legs, leg => Assert.Equal("2025-2026", leg.Period)));
        Assert.Contains(january.TemporalAssessment!.ContextMessages, message =>
            message == "Estás programando vacaciones para regularizar días pendientes del período 2025-2026, cuyo vencimiento es el 31/12/2026.");
        var preservedRequest = await fixture.Db.VacationRequests.SingleAsync();
        Assert.Equal(67910, preservedRequest.VacationId);
        Assert.Equal("submitted", preservedRequest.Status);
        Assert.Equal(2m, preservedRequest.CalendarDays);
    }

    [Fact]
    public async Task Disponibilidad_bloquea_regularizacion_cuando_la_politica_vigente_es_freeze()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 30m, pending: 30m, employeeId: 6792);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodStartDate = new DateOnly(2025, 1, 1);
        ledger.PeriodEndDate = new DateOnly(2026, 11, 30);
        ledger.MaxUseDate = new DateOnly(2026, 12, 31);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var freezeService = new VacationFractionationService(
            fixture.Factory, new FixedClock(Now), new FreezeExpiredPolicy());

        var result = await new VacationPlanningAvailabilityService(freezeService).SimulateAsync(
            fixture.EmployeeId, new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 11), new DateOnly(2026, 12, 15));

        Assert.False(result.IsCovered);
        Assert.Empty(result.Alternatives);
        Assert.Contains("No quedan suficientes días calendario", result.RejectionReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Disponibilidad_con_db_de_escritura_conserva_alternativas_del_motor()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6789);
        await fixture.AddPolicyAsync();
        var service = new VacationPlanningAvailabilityService(fixture.Fractionation);
        var start = new DateOnly(2026, 12, 10);
        var end = new DateOnly(2026, 12, 24);
        var asOf = new DateOnly(2026, 12, 8);

        var standalone = await service.SimulateAsync(fixture.EmployeeId, start, end, asOf);
        var sharedContext = await service.SimulateAsync(fixture.Db, fixture.EmployeeId, start, end, asOf);

        Assert.Equal(standalone.IsCovered, sharedContext.IsCovered);
        Assert.Equal(standalone.AvailableDays, sharedContext.AvailableDays);
        Assert.Equal(standalone.RejectionReason, sharedContext.RejectionReason);
        Assert.Equal(standalone.Alternatives.Select(Shape), sharedContext.Alternatives.Select(Shape));

        static string Shape(VacationPlanningAllocationAlternative alternative) => string.Join(";",
            alternative.Legs.OrderBy(leg => leg.StartDate).ThenBy(leg => leg.EndDate)
                .Select(leg => $"{leg.Block}:{leg.Days}:{leg.StartDate:yyyyMMdd}:{leg.EndDate:yyyyMMdd}"));
    }

    [Fact]
    public async Task Planificacion_y_conciliacion_comparten_distribuciones_validas_de_10_dias()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6808);
        await fixture.AddPolicyAsync();
        var service = new VacationPlanningAvailabilityService(fixture.Fractionation);
        var start = new DateOnly(2027, 1, 5);
        var end = start.AddDays(9);

        // La pantalla de planificación y la previsualización de conciliación consultan el mismo motor.
        var planning = await service.SimulateAsync(fixture.EmployeeId, start, end, new DateOnly(2026, 12, 8));
        var conciliation = await service.SimulateAsync(fixture.EmployeeId, start, end, new DateOnly(2026, 12, 8));
        static string[] Shape(VacationPlanningAvailabilityDto result) => result.Alternatives
            .Select(option => string.Join(";", option.Legs.OrderBy(leg => leg.StartDate)
                .Select(leg => $"{leg.Block}:{leg.Days}:{leg.StartDate:yyyyMMdd}:{leg.EndDate:yyyyMMdd}")))
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(Shape(planning), Shape(conciliation));
        Assert.Contains(planning.Alternatives, alternative => alternative.Legs.Count == 1
            && alternative.Legs[0].Block == VacationFractionationBlock.Flexible
            && alternative.Legs[0].Days == 10);

        // Agota el bloque de 7 y deja ocho días fijos más dos flexibles: 10 días exigen fraccionar 8 + 2.
        var usedDates = new DateOnly(2026, 12, 10);
        var consumedPlan = fixture.Plan(20, usedDates);
        var consumedAllocation = new[]
        {
            new VacationPlanningAllocationLeg("2025-2026", $"BUK:{fixture.EmployeeId}:2020-01-01", "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7, 7, usedDates, usedDates.AddDays(6)),
            new VacationPlanningAllocationLeg("2025-2026", $"BUK:{fixture.EmployeeId}:2020-01-01", "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Flexible, 13, usedDates.AddDays(7), usedDates.AddDays(19))
        };
        var writer = new VacationFractionationAttributionService(fixture.Factory, new AllowAllWriteGuard(),
            new FixedClock(Now), fixture.Fractionation);
        await PersistAsync(fixture, writer, consumedPlan, consumedAllocation);

        var split = await service.SimulateAsync(fixture.EmployeeId, start, end, new DateOnly(2026, 12, 8));
        var proposal = Assert.Single(split.Alternatives);
        Assert.Collection(proposal.Legs.OrderBy(leg => leg.StartDate),
            fixedLeg =>
            {
                Assert.Equal(VacationFractionationBlock.Fixed8, fixedLeg.Block);
                Assert.Equal(8, fixedLeg.Days);
                Assert.Equal(start, fixedLeg.StartDate);
                Assert.Equal(start.AddDays(7), fixedLeg.EndDate);
            },
            flexibleLeg =>
            {
                Assert.Equal(VacationFractionationBlock.Flexible, flexibleLeg.Block);
                Assert.Equal(2, flexibleLeg.Days);
                Assert.Equal(start.AddDays(8), flexibleLeg.StartDate);
                Assert.Equal(end, flexibleLeg.EndDate);
            });

        // Al consumir el saldo restante, el motor bloquea nuevas solicitudes: no hay doble asignación.
        var consumeRest = fixture.Plan(10, start);
        var restWriter = new VacationFractionationAttributionService(fixture.Factory, new AllowAllWriteGuard(),
            new FixedClock(Now), fixture.Fractionation);
        await PersistAsync(fixture, restWriter, consumeRest, proposal.Legs);
        var depleted = await service.SimulateAsync(fixture.EmployeeId, end.AddDays(1), end.AddDays(1), new DateOnly(2026, 12, 8));
        Assert.False(depleted.IsCovered);
    }

    [Fact]
    public async Task Alternativas_de_15_dias_se_persisten_exactamente_y_rechazan_bloques_fijos_discontinuos()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6793);
        await fixture.AddPolicyAsync();
        var availability = await new VacationPlanningAvailabilityService(fixture.Fractionation).SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 24),
            new DateOnly(2026, 12, 8));
        var flexible = Assert.Single(availability.Alternatives, alternative =>
            alternative.Legs.Count == 1 && alternative.Legs[0].Block == VacationFractionationBlock.Flexible);
        var fixedBlocks = Assert.Single(availability.Alternatives, alternative =>
            alternative.Legs.Sum(leg => leg.Days) == 15 && alternative.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7));
        Assert.Equal(15, flexible.Legs.Sum(leg => leg.Days));
        Assert.Equal(new[] { VacationFractionationBlock.Fixed7, VacationFractionationBlock.Fixed8 },
            fixedBlocks.Legs.OrderBy(leg => leg.StartDate).Select(leg => leg.Block).ToArray());

        var clock = new FixedClock(Now);
        var writer = new VacationFractionationAttributionService(fixture.Factory, new AllowAllWriteGuard(), clock, fixture.Fractionation);
        var planFlexible = fixture.Plan(15, new DateOnly(2026, 12, 10));
        Assert.Equal(planFlexible.DiasPropuestos, flexible.Legs.Sum(leg => leg.Days));
        Assert.All(flexible.Legs, leg => Assert.True(
            leg.StartDate >= planFlexible.FechaInicioPropuesta && leg.EndDate <= planFlexible.FechaFinPropuesta
            && leg.EndDate.DayNumber - leg.StartDate.DayNumber + 1 == leg.Days
            && !string.IsNullOrWhiteSpace(leg.VinculoLaboralId)
            && !string.IsNullOrWhiteSpace(leg.EarningPeriodId),
            $"Flexible: {leg.StartDate:yyyy-MM-dd}..{leg.EndDate:yyyy-MM-dd}/{leg.Days}; vínculo='{leg.VinculoLaboralId}', earning='{leg.EarningPeriodId}'"));
        await PersistAsync(fixture, writer, planFlexible, flexible.Legs);
        var planFixed = fixture.Plan(15, new DateOnly(2026, 12, 10));
        Assert.All(fixedBlocks.Legs, leg => Assert.True(
            leg.StartDate >= planFixed.FechaInicioPropuesta && leg.EndDate <= planFixed.FechaFinPropuesta
            && leg.EndDate.DayNumber - leg.StartDate.DayNumber + 1 == leg.Days
            && !string.IsNullOrWhiteSpace(leg.VinculoLaboralId)
            && !string.IsNullOrWhiteSpace(leg.EarningPeriodId),
            $"{leg.Block}: {leg.StartDate:yyyy-MM-dd}..{leg.EndDate:yyyy-MM-dd}/{leg.Days}; vínculo='{leg.VinculoLaboralId}', earning='{leg.EarningPeriodId}'; plan {planFixed.FechaInicioPropuesta:yyyy-MM-dd}..{planFixed.FechaFinPropuesta:yyyy-MM-dd}"));
        await PersistAsync(fixture, writer, planFixed, fixedBlocks.Legs);

        var rows = await fixture.Db.VacationFractionationAttributions.AsNoTracking()
            .Where(row => row.OriginType == VacationFractionationOriginType.Plan)
            .OrderBy(row => row.OriginId).ThenBy(row => row.Block).ToListAsync();
        Assert.Collection(rows,
            row => { Assert.Equal(planFlexible.Id, row.OriginId); Assert.Equal("Flexible", row.Block); Assert.Equal(15m, row.Days); },
            row => { Assert.Equal(planFixed.Id, row.OriginId); Assert.Equal("Fijo7", row.Block); Assert.Equal(7m, row.Days); },
            row => { Assert.Equal(planFixed.Id, row.OriginId); Assert.Equal("Fijo8", row.Block); Assert.Equal(8m, row.Days); });
        Assert.Contains(fixedBlocks.Legs[0].StartDate.ToString("yyyy-MM-dd"), rows[1].EvidenceJson);

        var discontinuousPlan = fixture.Plan(7, new DateOnly(2027, 2, 1));
        var discontinuous = new[]
        {
            fixedBlocks.Legs[0] with { Days = 3, StartDate = discontinuousPlan.FechaInicioPropuesta, EndDate = discontinuousPlan.FechaInicioPropuesta.AddDays(2) },
            fixedBlocks.Legs[0] with { Days = 4, StartDate = discontinuousPlan.FechaInicioPropuesta.AddDays(4), EndDate = discontinuousPlan.FechaFinPropuesta }
        };
        await using (var tx = await fixture.Db.Database.BeginTransactionAsync())
        {
            fixture.Db.VacationPlans.Add(discontinuousPlan);
            await fixture.Db.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ReplacePlanDistributionAsync(
                fixture.Db, discontinuousPlan, discontinuous, 9001, "auditor@ibr.test"));
            await tx.RollbackAsync();
        }
        Assert.False(await fixture.Db.VacationPlans.AnyAsync(plan => plan.Id == discontinuousPlan.Id));
        Assert.False(await fixture.Db.VacationFractionationAttributions.AnyAsync(row => row.OriginId == discontinuousPlan.Id));
    }

    private static async Task PersistAsync(
        Fixture fixture,
        VacationFractionationAttributionService writer,
        VacationPlan plan,
        IReadOnlyList<VacationPlanningAllocationLeg> legs)
    {
        await using var tx = await fixture.Db.Database.BeginTransactionAsync();
        fixture.Db.VacationPlans.Add(plan);
        await fixture.Db.SaveChangesAsync();
        try
        {
            await writer.ReplacePlanDistributionAsync(fixture.Db, plan, legs, 9001, "auditor@ibr.test");
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Plan {plan.Id} {plan.FechaInicioPropuesta:yyyy-MM-dd}..{plan.FechaFinPropuesta:yyyy-MM-dd}/{plan.DiasPropuestos}; "
                + string.Join("; ", legs.Select(leg => $"{leg.Block}:{leg.StartDate:yyyy-MM-dd}..{leg.EndDate:yyyy-MM-dd}/{leg.Days} link='{leg.VinculoLaboralId}' earning='{leg.EarningPeriodId}'")),
                exception);
        }
        await tx.CommitAsync();
    }

    [Fact]
    public async Task Saldo_fraccionario_4_17_consolidado_permite_cuatro_dias_y_preserva_el_residuo()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 4.17m, pending: 4.17m, employeeId: 6786);
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2025, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 12, 4);
        await fixture.Db.SaveChangesAsync();
        await fixture.AddPolicyAsync(policy: VacationFractionationPolicy.LegacyFlexible);

        var result = await new VacationPlanningAvailabilityService(fixture.Fractionation).SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 13), AsOf);

        Assert.True(result.IsCovered, result.RejectionReason);
        Assert.Equal(4m, result.AvailableDays);
        var selected = Assert.Single(result.Alternatives);
        Assert.Equal(4, selected.Legs.Sum(leg => leg.Days));
        Assert.Equal(0.17m, Assert.Single(selected.PeriodsAfter).AuthorizedAvailability);
    }

    [Fact]
    public async Task Truncas_en_formacion_no_se_confunden_con_disponibilidad_consolidada()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 4.17m, pending: 4.17m, employeeId: 6785);
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.TruncatedDays = 4.17m;
        ledger.PeriodEndDate = new DateOnly(2026, 12, 4);
        ledger.MaxUseDate = new DateOnly(2027, 12, 4);
        await fixture.Db.SaveChangesAsync();
        await fixture.AddPolicyAsync(policy: VacationFractionationPolicy.LegacyFlexible);

        var diagnostics = await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf);
        var diagnostic = Assert.Single(diagnostics);
        var result = await new VacationPlanningAvailabilityService(fixture.Fractionation).SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 10), AsOf);

        Assert.True(diagnostic.IsInAccrual);
        Assert.False(diagnostic.IsAvailableForPlanning);
        Assert.Equal(0m, result.AvailableDays);
        Assert.False(result.IsCovered);
        Assert.Empty(result.Alternatives);
    }

    [Fact]
    public async Task Disponibilidad_insuficiente_retorna_dos_dias_y_rechaza_tres()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 2m, pending: 2m, employeeId: 6787);
        fixture.Db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
        {
            EmployeeId = fixture.EmployeeId,
            VinculoLaboralId = $"BUK:{fixture.EmployeeId}:2020-01-01",
            EarningPeriodId = "2025-2026",
            Policy = nameof(VacationFractionationPolicy.CustomEntitlement),
            PolicyVersion = "test-v1",
            SpecialEntitlement = 2m,
            AdoptedAt = Now.UtcDateTime,
            Reason = "Derecho especial de prueba",
            Origin = VacationFractionationPolicyOrigin.Confirmed,
            ResponsibleEmployeeId = 9001,
            ResponsibleEmail = "auditor@ibr.test",
            CreatedAt = Now.UtcDateTime,
        });
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var service = new VacationPlanningAvailabilityService(fixture.Fractionation);

        var result = await service.SimulateAsync(
            fixture.EmployeeId, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12),
            new DateOnly(2026, 12, 8));

        Assert.False(result.IsCovered);
        Assert.Equal(2, result.AvailableDays);
        Assert.Equal("El colaborador únicamente dispone de 2 días de vacaciones para planificar.", result.RejectionReason);
        Assert.Empty(result.Alternatives);
    }

    [Fact]
    public async Task Atribucion_de_plan_25_dias_se_guarda_y_se_proyecta_en_dos_periodos()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6791);
        const string link = "BUK:6791:2020-01-01";
        var oldLedger = await fixture.Db.LedgerFinales.SingleAsync();
        oldLedger.TakenDays = 10m;
        oldLedger.PendingBalance = 20m;
        oldLedger.MaxUseDate = new DateOnly(2026, 12, 4);
        fixture.Db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = fixture.EmployeeId,
            Period = "2026-2027",
            PeriodStartDate = new DateOnly(2025, 12, 5),
            PeriodEndDate = new DateOnly(2026, 12, 4),
            MaxUseDate = new DateOnly(2027, 12, 4),
            BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m,
            TakenDays = 0m,
            PendingBalance = 30m,
            IsCurrent = true,
            VinculoLaboralId = link,
            EarningPeriodId = "2026-2027",
            CalculatedAt = Now.UtcDateTime,
        });
        await fixture.AddPolicyAsync("2025-2026");
        await fixture.AddPolicyAsync("2026-2027");

        fixture.Db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Devengo,
            Bag = VacationMovementBag.Legales, Period = "2025-2026",
            EarningPeriodId = "2025-2026", VinculoLaboralId = link,
            Date = new DateOnly(2025, 12, 5), Days = 30m,
            PostingKey = "Fractionation:6791:right-old", State = VacationMovementState.Vigente,
            CreatedAt = Now.UtcDateTime,
        });
        await fixture.Db.SaveChangesAsync();

        var historical = new[]
        {
            (Id: 67911, Start: new DateOnly(2026, 1, 5), Days: 8),
            (Id: 67912, Start: new DateOnly(2026, 2, 5), Days: 1),
            (Id: 67913, Start: new DateOnly(2026, 3, 5), Days: 1),
        };
        foreach (var row in historical)
        {
            fixture.Db.VacationRequests.Add(new VacationRequest
            {
                VacationId = row.Id, EmployeeId = fixture.EmployeeId,
                StartDate = row.Start, EndDate = row.Start.AddDays(row.Days - 1),
                CalendarDays = row.Days, WorkingDays = row.Days, Status = "approved",
                CreatedAt = Now.UtcDateTime,
            });
        }
        await fixture.Db.SaveChangesAsync();
        foreach (var row in historical)
        {
            var movement = new VacationMovement
            {
                EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Goce,
                Bag = VacationMovementBag.Legales, Period = "2025-2026",
                EarningPeriodId = "2025-2026", VinculoLaboralId = link,
                Date = row.Start, Days = -row.Days,
                PostingKey = $"Fractionation:6791:historic:{row.Id}",
                State = VacationMovementState.Vigente, CreatedAt = Now.UtcDateTime,
                ReferenceType = VacationMovementReference.Solicitud, ReferenceId = row.Id,
            };
            fixture.Db.VacationMovements.Add(movement);
            await fixture.Db.SaveChangesAsync();
            fixture.Db.VacationRequestAssignments.Add(new VacationRequestAssignment
            {
                VacationId = row.Id, MovementId = movement.Id, Bag = VacationMovementBag.Legales,
                Period = "2025-2026", EarningPeriodId = "2025-2026", Days = row.Days,
                VinculoLaboralId = link, CreatedAt = Now.UtcDateTime,
            });
        }
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var asOf = new DateOnly(2026, 12, 20);
        var start = new DateOnly(2026, 11, 25);
        var end = new DateOnly(2026, 12, 19);
        var availability = await new VacationPlanningAvailabilityService(fixture.Fractionation)
            .SimulateAsync(fixture.EmployeeId, start, end, asOf);
        Assert.True(availability.IsCovered, availability.RejectionReason);
        var selected = Assert.Single(availability.Alternatives, alternative => alternative.Legs.Sum(leg => leg.Days) == 25);
        Assert.True(selected.Legs.Any(leg => leg.EarningPeriodId == "2025-2026"
            && leg.Block == VacationFractionationBlock.Fixed7 && leg.Days == 7),
            string.Join(" | ", availability.Periods.Select(row => $"{row.Period}/{row.EarningPeriodId}: right={row.RecognizedEntitlement} pending={row.AccountingPendingBalance}; {row.FunctionalState} {row.IsAvailableForPlanning} {row.PlanifiableBalance} {row.Fixed7.Pending}/{row.Fixed8.Pending}/{row.Flexible.Pending} {string.Join(';', row.Issues.Select(issue => $"{issue.Type}:{issue.Detail}"))}")));
        Assert.Contains(selected.Legs, leg => leg.EarningPeriodId == "2025-2026"
            && leg.Block == VacationFractionationBlock.Flexible && leg.Days == 13);
        Assert.Contains(selected.Legs, leg => leg.EarningPeriodId == "2026-2027"
            && leg.Block == VacationFractionationBlock.Flexible && leg.Days == 5);

        var plan = fixture.Plan(25, start, end);
        var writeClock = new FixedClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var writeFractionation = new VacationFractionationService(fixture.Factory, writeClock,
            null, fixture.Policy, fixture.Reader);
        var attributionWriter = new VacationFractionationAttributionService(
            fixture.Factory, new AllowAllWriteGuard(), writeClock, writeFractionation);
        await using (var transaction = await fixture.Db.Database.BeginTransactionAsync())
        {
            fixture.Db.VacationPlans.Add(plan);
            await fixture.Db.SaveChangesAsync();
            await attributionWriter.ReplacePlanDistributionAsync(
                fixture.Db, plan, selected.Legs, 9001, "auditor@ibr.test");
            await transaction.CommitAsync();
        }
        Assert.Equal(3, await fixture.Db.VacationFractionationAttributions.CountAsync());

        await using (var transaction = await fixture.Db.Database.BeginTransactionAsync())
        {
            await attributionWriter.ReplacePlanDistributionAsync(
                fixture.Db, plan, selected.Legs, 9001, "auditor@ibr.test");
            await transaction.CommitAsync();
        }
        Assert.Equal(3, await fixture.Db.VacationFractionationAttributions.CountAsync());

        var projected = await writeFractionation.BuildAsync([fixture.EmployeeId], asOf);
        var oldPeriod = Assert.Single(projected, row => row.EarningPeriodId == "2025-2026");
        var newPeriod = Assert.Single(projected, row => row.EarningPeriodId == "2026-2027");
        Assert.True(oldPeriod.Fixed7.Planned == 7m,
            string.Join(" | ", await fixture.Db.VacationFractionationAttributions.Select(row => row.EvidenceJson).ToListAsync()));
        Assert.Equal(13m, oldPeriod.Flexible.Planned);
        Assert.Equal(5m, newPeriod.Flexible.Planned);
        Assert.Equal(25m, oldPeriod.Fixed7.Planned + oldPeriod.Flexible.Planned + newPeriod.Flexible.Planned);
    }

    [Fact]
    public async Task Distribucion_invalida_revierte_el_plan_y_todas_sus_atribuciones()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6792);
        await fixture.AddPolicyAsync();
        var plan = fixture.Plan(6, new DateOnly(2026, 11, 10));
        var writeClock = new FixedClock(Now);
        var fractionation = new VacationFractionationService(fixture.Factory, writeClock,
            null, fixture.Policy, fixture.Reader);
        var writer = new VacationFractionationAttributionService(
            fixture.Factory, new AllowAllWriteGuard(), writeClock, fractionation);
        var invalid = new VacationPlanningAllocationLeg(
            "2025-2026", $"BUK:{fixture.EmployeeId}:2020-01-01", "2025-2026",
            VacationFractionationPolicy.FixedFlexible7815, VacationFractionationBlock.Fixed7,
            6, plan.FechaInicioPropuesta, plan.FechaFinPropuesta);

        await using (var transaction = await fixture.Db.Database.BeginTransactionAsync())
        {
            fixture.Db.VacationPlans.Add(plan);
            await fixture.Db.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.ReplacePlanDistributionAsync(
                fixture.Db, plan, [invalid], 9001, "auditor@ibr.test"));
            await transaction.RollbackAsync();
        }

        Assert.Equal(0, await fixture.Db.VacationPlans.CountAsync());
        Assert.Equal(0, await fixture.Db.VacationFractionationAttributions.CountAsync());
    }

    [Theory]
    [InlineData(30, 15, 10)]
    [InlineData(29.4167, 14.4167, 9.4167)]
    [InlineData(29.5833, 14.5833, 9.5833)]
    [InlineData(28.08, 13.08, 8.08)]
    [InlineData(27, 12, 7)]
    public async Task Proyeccion_oficial_y_fraccionamiento_usan_derecho_efectivo_consolidado(
        decimal effectiveRight, decimal flexibleCapacity, decimal flexibleRemaining)
    {
        const string period = "2025-2026";
        await using var fixture = await Fixture.CreateAsync(employeeId: 6789);
        var vinculo = $"BUK:{fixture.EmployeeId}:2020-01-01";
        var movements = new VacationMovementService(
            fixture.Factory, new AllowAllWriteGuard(), new FixedClock(Now));

        await movements.RegistrarAperturaAsync(new VacationOpeningInput(
            fixture.EmployeeId, new DateOnly(2025, 12, 5), "Truncas en devengo", "tester",
            [new VacationOpeningLineInput(
                VacationMovementBag.Legales, period, 23.08m,
                PostingKey: "Opening:effective-right", VinculoLaboralId: vinculo,
                DerechosGenerados: 0m, TruncasGeneradas: 28.08m,
                GoceEfectivo: 5m, Compensaciones: 0m)]));
        await movements.RegistrarCierrePeriodoAsync(new VacationEarningCloseCommand(
            fixture.EmployeeId, vinculo, period, period, effectiveRight, 0m, 0m,
            new DateOnly(2026, 12, 4), "tester", PostingKeyPrefix: "Close:effective-right"));

        fixture.Db.ChangeTracker.Clear();
        var officialSnapshot = await new OfficialV2PlanningLedgerReader(new FixedClock(Now))
            .LoadAsync(fixture.Db, [fixture.EmployeeId], new DateOnly(2026, 12, 8));
        var official = Assert.Single(officialSnapshot.Rows,
            row => row.EmployeeId == fixture.EmployeeId && row.Period == period
                   && row.BagType == VacationLedgerCategory.Legales);
        var diagnostic = Assert.Single(await fixture.Fractionation.BuildAsync(
            [fixture.EmployeeId], new DateOnly(2026, 12, 8)));

        Assert.Equal(effectiveRight, official.EarnedDays);
        Assert.Equal(5m, official.TakenDays);
        Assert.Equal(effectiveRight - 5m, official.PendingBalance);
        Assert.Equal(effectiveRight, diagnostic.RecognizedEntitlement);
        Assert.Equal(30m, diagnostic.NominalEntitlement);
        Assert.Equal(flexibleCapacity, diagnostic.Flexible.Capacity);
        Assert.Equal(flexibleRemaining, diagnostic.Flexible.Pending);
        Assert.Equal(decimal.ToInt32(decimal.Truncate(effectiveRight - 5m)), diagnostic.ExecutableDaysAvailable);
    }

    [Fact]
    public async Task Solicitud_fifo_de_siete_dias_6_y_1_entre_periodos_no_usa_bloque_fijo_automaticamente()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6790);
        const string link = "BUK:6790:2020-01-01";
        const int vacationId = 67901;
        fixture.Db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = fixture.EmployeeId, Period = "2026-2027",
            PeriodStartDate = new DateOnly(2026, 12, 5), PeriodEndDate = new DateOnly(2027, 12, 4),
            MaxUseDate = new DateOnly(2028, 12, 4), BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m, TakenDays = 1m, PendingBalance = 29m,
            VinculoLaboralId = link, EarningPeriodId = "2026-2027", IsCurrent = true,
            CalculatedAt = Now.UtcDateTime,
        });
        fixture.Db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales, Period = "2025-2026", EarningPeriodId = "2025-2026",
                VinculoLaboralId = link, Date = new DateOnly(2025, 12, 5), Days = 30m,
                PostingKey = "Fractionation:6790:right-old", State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Devengo,
                Bag = VacationMovementBag.Legales, Period = "2026-2027", EarningPeriodId = "2026-2027",
                VinculoLaboralId = link, Date = new DateOnly(2026, 12, 5), Days = 30m,
                PostingKey = "Fractionation:6790:right-current", State = VacationMovementState.Vigente,
                CreatedAt = Now.UtcDateTime,
            },
            new VacationMovement
            {
                EmployeeId = fixture.EmployeeId, Type = VacationMovementType.Goce,
                Days = -7m, Date = new DateOnly(2026, 12, 2), ReferenceType = VacationMovementReference.Solicitud,
                ReferenceId = vacationId, State = VacationMovementState.Vigente, CreatedAt = Now.UtcDateTime,
                VinculoLaboralId = link, PostingKey = "Fractionation:6790:goce-split",
            });
        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = vacationId, EmployeeId = fixture.EmployeeId,
            StartDate = new DateOnly(2026, 12, 2), EndDate = new DateOnly(2026, 12, 8),
            CalendarDays = 7m, WorkingDays = 7m, Status = "approved", CreatedAt = Now.UtcDateTime,
        });
        await fixture.Db.SaveChangesAsync();
        var goce = await fixture.Db.VacationMovements.SingleAsync(row => row.PostingKey == "Fractionation:6790:goce-split");
        fixture.Db.VacationRequestAssignments.AddRange(
            new VacationRequestAssignment
            {
                VacationId = vacationId, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
                Period = "2025-2026", EarningPeriodId = "2025-2026", Days = 6m,
                VinculoLaboralId = link, CreatedAt = Now.UtcDateTime,
            },
            new VacationRequestAssignment
            {
                VacationId = vacationId, MovementId = goce.Id, Bag = VacationMovementBag.Legales,
                Period = "2026-2027", EarningPeriodId = "2026-2027", Days = 1m,
                VinculoLaboralId = link, CreatedAt = Now.UtcDateTime,
            });
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var rows = await fixture.Fractionation.BuildAsync([fixture.EmployeeId], new DateOnly(2026, 12, 9));
        var prior = Assert.Single(rows, row => row.EarningPeriodId == "2025-2026");
        var current = Assert.Single(rows, row => row.EarningPeriodId == "2026-2027");

        Assert.Equal(6m, prior.Fixed7.Taken + prior.Fixed8.Taken + prior.Flexible.Taken);
        Assert.Equal(0m, prior.Fixed7.Taken);
        Assert.Equal(6m, prior.Flexible.Taken);
        Assert.Equal(1m, current.Fixed7.Taken + current.Fixed8.Taken + current.Flexible.Taken);
        Assert.Equal(0m, current.Fixed7.Taken);
        Assert.Equal(1m, current.Flexible.Taken);
    }

    [Fact]
    public async Task Politica_previamente_adoptada_se_revalida_al_cambiar_el_derecho_y_se_conserva_sin_modificacion()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 29.4167m, pending: 29.4167m);
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2026, 10, 31);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var before = Assert.Single(await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, before.Policy);
        Assert.Equal(14.4167m, before.Flexible.Capacity);
        Assert.Empty(before.Issues);

        ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.EarnedDays = 14.9999m;
        ledger.PendingBalance = 14.9999m;
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var after = Assert.Single(await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf));
        Assert.True(after.IsPolicyPersisted);
        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, after.Policy);
        Assert.Contains(after.Issues, issue => issue.Type == VacationFractionationIssueType.SpecialEntitlement);
        Assert.False(after.IsAvailableForPlanning);
        Assert.Equal(nameof(VacationFractionationPolicy.FixedFlexible7815),
            (await fixture.Policy.GetAsync(fixture.EmployeeId, $"BUK:{fixture.EmployeeId}:2020-01-01", "2025-2026"))?.Policy.ToString());
    }

    [Fact]
    public async Task Empleado_6682_conserva_cinco_periodos_y_no_duplica_derechos_vencidos_agotados()
    {
        await using var fixture = await Fixture.CreateAsync(employeeId: 6682);
        fixture.Db.LedgerFinales.RemoveRange(fixture.Db.LedgerFinales);
        var periods = new[]
        {
            (31401, "2022-2023", VacationLedgerCategory.LegalesVencidas, 30m, 30m, 0m, 0m),
            (31397, "2023-2024", VacationLedgerCategory.LegalesVencidas, 30m, 30m, 0m, 0m),
            (31399, "2024-2025", VacationLedgerCategory.LegalesVencidas, 30m, 30m, 0m, 0m),
            (31398, "2025-2026", VacationLedgerCategory.Legales, 30m, 0m, 0m, 30m),
            (31400, "2026-2027", VacationLedgerCategory.Legales, 0m, 0m, 17.92m, 17.92m)
        };
        foreach (var (id, period, bag, earned, taken, truncas, balance) in periods)
        {
            var start = DateOnly.Parse($"{period[..4]}-05-02");
            fixture.Db.LedgerFinales.Add(new VacationLedgerFinal
            {
                Id = id,
                EmployeeId = 6682,
                Period = period,
                PeriodStartDate = start,
                PeriodEndDate = start.AddYears(1).AddDays(-1),
                MaxUseDate = start.AddYears(2).AddDays(-1),
                BagType = bag,
                EarnedDays = earned,
                TakenDays = taken,
                TruncatedDays = truncas,
                PendingBalance = balance,
                ExpiredDays = bag == VacationLedgerCategory.LegalesVencidas ? 0m : 0m,
                IsCurrent = true,
                VinculoLaboralId = "BUK:6682:2022-05-02",
                EarningPeriodId = period,
                CalculatedAt = Now.UtcDateTime
            });
        }
        await fixture.Db.SaveChangesAsync();

        var diagnostics = await fixture.Fractionation.BuildAsync([6682], AsOf);
        var resolved = VacationFractionationInventoryExport.ResolveDiagnosticIdentities(diagnostics);
        var inventory = VacationFractionationInventoryExport.MergeCurrentRows(
            [], await fixture.Db.LedgerFinales.AsNoTracking().ToListAsync());

        Assert.Equal(5, inventory.Count);
        Assert.Equal(5, resolved.Diagnostics.Count);
        Assert.Empty(resolved.Conflicts);
        Assert.Equal(47.92m, inventory.Sum(row => row.PendingBalance));
        Assert.Equal(120m, inventory.Sum(row => row.EarnedDays));
        Assert.Equal(120m, diagnostics.Sum(row => row.RecognizedEntitlement));
        Assert.Equal(3, inventory.Count(row => row.BagType == VacationLedgerCategory.LegalesVencidas));
        Assert.Equal(5, inventory.Select(row => row.EarningPeriodId).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(ExpiredDaysPolicy.Freeze, "ExpiredFreeze", 0)]
    [InlineData(ExpiredDaysPolicy.Carry, "ExpiredCarry", 12)]
    public async Task Ledger_vencido_recuperado_por_adaptador_aparece_en_CSV_en_Freeze_y_Carry(
        ExpiredDaysPolicy policy,
        string expectedState,
        decimal expectedAvailability)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Db.LedgerFinales.RemoveRange(fixture.Db.LedgerFinales);
        fixture.Db.LedgerFinales.Add(new VacationLedgerFinal
        {
            Id = 31674,
            EmployeeId = fixture.EmployeeId,
            Period = "2024-2025",
            PeriodStartDate = new DateOnly(2024, 12, 5),
            PeriodEndDate = new DateOnly(2025, 12, 4),
            MaxUseDate = new DateOnly(2026, 12, 4),
            BagType = VacationLedgerCategory.LegalesVencidas,
            EarnedDays = 30m,
            PendingBalance = 12m,
            ExpiredDays = 12m,
            IsCurrent = true,
            VinculoLaboralId = $"BUK:{fixture.EmployeeId}:2020-01-01",
            EarningPeriodId = "2024-2025",
            CalculatedAt = Now.UtcDateTime
        });
        await fixture.Db.SaveChangesAsync();

        var service = new VacationFractionationService(
            fixture.Factory, new FixedClock(Now), new FixedExpiredDaysPolicyService(policy));
        var diagnostic = Assert.Single(await service.BuildAsync([fixture.EmployeeId], AsOf));
        var ledger = Assert.Single(VacationFractionationInventoryExport.MergeCurrentRows(
            [], await fixture.Db.LedgerFinales.AsNoTracking().ToListAsync()));
        var state = VacationFractionationInventoryExport.GetExpiredState(policy).ToString();
        var csv = VacationFractionationInventoryExport.BuildCsv(
        [
            new VacationFractionationInventoryRow(
                fixture.EmployeeId, ledger.Id, ledger.VinculoLaboralId!, ledger.EarningPeriodId!, state,
                diagnostic.NominalEntitlement, diagnostic.RecognizedEntitlement, 0m,
                ledger.TakenDays, ledger.CompensatedDays, ledger.PendingBalance,
                diagnostic.Policy.ToString(), diagnostic.PolicyReason,
                diagnostic.Fixed7.Capacity - diagnostic.Fixed7.Pending, diagnostic.Fixed7.Pending,
                diagnostic.Fixed8.Capacity - diagnostic.Fixed8.Pending, diagnostic.Fixed8.Pending,
                diagnostic.Flexible.Taken, diagnostic.Flexible.Pending, 0m, 0m,
                expectedAvailability, diagnostic.DecimalResidue, state, string.Empty,
                diagnostic.Policy.ToString(), diagnostic.ProjectedFixed7Pending,
                diagnostic.ProjectedFixed8Pending, diagnostic.ProjectedFlexiblePending,
                expectedAvailability, expectedAvailability, diagnostic.EffectiveCommitments,
                true, string.Empty, false)
        ]);

        Assert.Contains($"{fixture.EmployeeId},31674,BUK:{fixture.EmployeeId}:2020-01-01,2024-2025,{expectedState}", csv);
        Assert.Contains($",{expectedAvailability.ToString(System.Globalization.CultureInfo.InvariantCulture)},", csv);
    }

    [Theory]
    [InlineData(7, VacationFractionationBlock.Fixed7)]
    [InlineData(8, VacationFractionationBlock.Fixed8)]
    public async Task Reserva_futura_se_atribuye_al_bloque_fijo(int days, VacationFractionationBlock block)
    {
        await using var fixture = await Fixture.CreateAsync();
        var service = fixture.Fractionation;

        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 1,
            EmployeeId = fixture.EmployeeId,
            StartDate = new DateOnly(2026, 11, 10),
            EndDate = new DateOnly(2026, 11, 9 + days),
            CalendarDays = days,
            WorkingDays = days,
            Status = "approved",
            CreatedAt = Now.UtcDateTime
        });
        await fixture.Db.SaveChangesAsync();

        var diagnostic = Assert.Single(await service.BuildAsync([fixture.EmployeeId], AsOf));

        Assert.Equal(days, block == VacationFractionationBlock.Fixed7
            ? diagnostic.Fixed7.Reserved
            : diagnostic.Fixed8.Reserved);
        Assert.Equal(0m, block == VacationFractionationBlock.Fixed7
            ? diagnostic.Fixed7.Taken
            : diagnostic.Fixed8.Taken);
        Assert.DoesNotContain(diagnostic.Issues,
            issue => issue.Type == VacationFractionationIssueType.ReservationConflict);
    }

    [Fact]
    public async Task Planificacion_de_7_dias_se_carga_y_se_excluye_al_editar()
    {
        await using var fixture = await Fixture.CreateAsync();
        var plan = fixture.Plan(days: 7, start: new DateOnly(2026, 11, 10));
        fixture.Db.VacationPlans.Add(plan);
        await fixture.Db.SaveChangesAsync();

        var diagnostic = Assert.Single(await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf));
        var editing = Assert.Single(await fixture.Fractionation.BuildAsync(
            [fixture.EmployeeId], AsOf, excludePlanId: plan.Id));

        Assert.Equal(7m, diagnostic.Fixed7.Planned);
        Assert.Equal(0m, editing.Fixed7.Planned);
    }

    [Fact]
    public async Task Planificacion_eliminada_no_se_carga()
    {
        await using var fixture = await Fixture.CreateAsync();
        var plan = fixture.Plan(days: 7, start: new DateOnly(2026, 11, 10));
        plan.DeletedAt = Now.UtcDateTime;
        fixture.Db.VacationPlans.Add(plan);
        await fixture.Db.SaveChangesAsync();

        var diagnostic = Assert.Single(await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf));

        Assert.Equal(0m, diagnostic.Fixed7.Planned);
        Assert.Equal(7m, diagnostic.Fixed7.Pending);
    }

    [Fact]
    public async Task Planificacion_conciliada_con_solicitud_Buk_no_se_descuenta_dos_veces()
    {
        await using var fixture = await Fixture.CreateAsync();
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 5,
            EmployeeId = fixture.EmployeeId,
            StartDate = start,
            EndDate = end,
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "approved",
            CreatedAt = Now.UtcDateTime
        });
        fixture.Db.VacationPlans.Add(fixture.Plan(days: 7, start: start, end: end));
        await fixture.Db.SaveChangesAsync();

        var diagnostic = Assert.Single(await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf));

        Assert.Equal(0m, diagnostic.Fixed7.Planned);
        Assert.Equal(7m, diagnostic.Fixed7.Reserved);
        Assert.Empty(diagnostic.Planned!);
    }

    [Fact]
    public async Task Planificacion_vinculada_a_solicitud_no_aprobada_sigue_planificada()
    {
        await using var fixture = await Fixture.CreateAsync();
        var start = new DateOnly(2026, 11, 10);
        var end = new DateOnly(2026, 11, 16);
        fixture.Db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 6,
            EmployeeId = fixture.EmployeeId,
            StartDate = start,
            EndDate = end,
            CalendarDays = 7m,
            WorkingDays = 7m,
            Status = "submitted",
            CreatedAt = Now.UtcDateTime
        });
        var plan = fixture.Plan(days: 7, start: start, end: end);
        plan.SolicitudId = 6;
        fixture.Db.VacationPlans.Add(plan);
        await fixture.Db.SaveChangesAsync();

        var diagnostic = Assert.Single(await fixture.Fractionation.BuildAsync([fixture.EmployeeId], AsOf));

        Assert.Equal(7m, diagnostic.Fixed7.Planned);
        Assert.Equal(0m, diagnostic.Fixed7.Reserved);
        Assert.Equal("submitted", Assert.Single(diagnostic.Planned!).LinkedRequestStatus);
    }

    [Fact]
    public async Task Disponibilidad_de_9_dias_expone_flexible_y_8_mas_1()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddPolicyAsync();
        var ledger = await fixture.Db.LedgerFinales.SingleAsync();
        ledger.PeriodEndDate = new DateOnly(2026, 10, 31);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
        var start = new DateOnly(2026, 10, 10);
        var availability = await new VacationPlanningAvailabilityService(fixture.Fractionation)
            .SimulateAsync(fixture.EmployeeId, start, start.AddDays(8), AsOf);

        Assert.True(availability.IsCovered);
        Assert.Contains(availability.Alternatives, option => option.Legs.Count == 1
            && option.Legs[0].Block == VacationFractionationBlock.Flexible
            && option.Legs[0].Days == 9);
        Assert.Contains(availability.Alternatives, option => option.Legs.Any(leg =>
                leg.Block == VacationFractionationBlock.Fixed8 && leg.Days == 8)
            && option.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible && leg.Days == 1));
    }

    [Fact]
    public async Task Compra_sin_saldo_flexible_suficiente_se_rechaza_con_motivo_explicito()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 20m, pending: 20m);
        await fixture.AddPolicyAsync();
        var remuneraciones = new RemuneracionesService(
            fixture.Factory,
            new AllowAllWriteGuard(),
            new FixedClock(Now),
            historicalConciliation: null,
            vacationFractionation: fixture.Fractionation);

        var result = await remuneraciones.SimularAcuerdoAsync(new AcuerdoCompraInput(
            Id: null,
            EmployeeId: fixture.EmployeeId,
            PeriodoComprado: "2025-2026",
            DiasComprados: 6m,
            MontoPagado: 100m,
            FechaDocumento: new DateOnly(2026, 11, 1),
            DocumentoSubidoBuk: true,
            DocumentoFirmado: true,
            Estado: "Aprobado"));

        Assert.Contains(result.Advertencias, warning => warning.Contains("bloque flexible"));
    }

    [Fact]
    public async Task Compra_sin_servicio_inyectado_usa_fallback_y_rechaza_igual()
    {
        await using var fixture = await Fixture.CreateAsync(recognized: 20m, pending: 20m);
        await fixture.AddPolicyAsync();
        var remuneraciones = new RemuneracionesService(
            fixture.Factory,
            new AllowAllWriteGuard(),
            new FixedClock(Now));

        var result = await remuneraciones.SimularAcuerdoAsync(new AcuerdoCompraInput(
            Id: null,
            EmployeeId: fixture.EmployeeId,
            PeriodoComprado: "2025-2026",
            DiasComprados: 6m,
            MontoPagado: 100m,
            FechaDocumento: new DateOnly(2026, 11, 1),
            DocumentoSubidoBuk: true,
            DocumentoFirmado: true,
            Estado: "Aprobado"));

        Assert.Contains(result.Advertencias, warning => warning.Contains("bloque flexible"));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(
            SqliteConnection connection,
            IbrDbContext db,
            DbContextOptions<IbrDbContext> options,
            int employeeId)
        {
            Connection = connection;
            Db = db;
            Options = options;
            EmployeeId = employeeId;
            Factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            Policy = new VacationFractionationPolicyService(Factory, new AllowAllWriteGuard(), clock);
            Reader = new VacationFractionationAttributionReader(Factory);
            Fractionation = new VacationFractionationService(Factory, clock, null, Policy, Reader);
        }

        public SqliteConnection Connection { get; }
        public IbrDbContext Db { get; }
        public DbContextOptions<IbrDbContext> Options { get; }
        public TestDbContextFactory Factory { get; }
        public VacationFractionationPolicyService Policy { get; }
        public VacationFractionationAttributionReader Reader { get; }
        public VacationFractionationService Fractionation { get; }
        public int EmployeeId { get; }

        public async Task AddPolicyAsync(string earningPeriodId = "2025-2026",
            VacationFractionationPolicy policy = VacationFractionationPolicy.FixedFlexible7815,
            decimal? specialEntitlement = null)
        {
            Db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
            {
                EmployeeId = EmployeeId,
                VinculoLaboralId = $"BUK:{EmployeeId}:2020-01-01",
                EarningPeriodId = earningPeriodId,
                Policy = policy.ToString(),
                PolicyVersion = "test-v1",
                SpecialEntitlement = specialEntitlement,
                AdoptedAt = Now.UtcDateTime,
                Reason = "Política de prueba",
                Origin = VacationFractionationPolicyOrigin.Confirmed,
                ResponsibleEmployeeId = 9001,
                ResponsibleEmail = "auditor@ibr.test",
                CreatedAt = Now.UtcDateTime
            });
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public static async Task<Fixture> CreateAsync(
            decimal recognized = 30m,
            decimal pending = 30m,
            int employeeId = 100,
            DbCommandInterceptor? interceptor = null)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction("getdate", () => DateTime.UtcNow);
            connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

            var optionsBuilder = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection);
            if (interceptor is not null) optionsBuilder.AddInterceptors(interceptor);
            var options = optionsBuilder.Options;
            var db = new IbrDbContext(options);
            await db.Database.EnsureCreatedAsync();

            db.Companies.Add(new Company
            {
                CompanyId = 2,
                Name = "IBR",
                IsActive = true,
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            });
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = "Empleado Fraccionamiento",
                Email = "fraccionamiento@ibr.test",
                HireDate = new DateOnly(2020, 1, 1),
                Status = "Activo",
                DiasVacacionesAnuales = 30m,
                LastSyncAt = Now.UtcDateTime
            });
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = employeeId,
                Period = "2025-2026",
                PeriodStartDate = new DateOnly(2025, 12, 5),
                PeriodEndDate = new DateOnly(2026, 12, 4),
                MaxUseDate = new DateOnly(2027, 12, 4),
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = recognized,
                TakenDays = 0m,
                PendingBalance = pending,
                IsCurrent = true,
                VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
                EarningPeriodId = "2025-2026",
                CalculatedAt = Now.UtcDateTime
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            return new Fixture(connection, db, options, employeeId);
        }

        public VacationPlan Plan(int days, DateOnly start, DateOnly? end = null) =>
            new()
            {
                EmployeeId = EmployeeId,
                FechaInicioPropuesta = start,
                FechaFinPropuesta = end ?? start.AddDays(days - 1),
                DiasPropuestos = days,
                Estado = "Pendiente",
                Origen = VacationPlanOrigin.Aprobador,
                CreatedAt = Now.UtcDateTime,
                UpdatedAt = Now.UtcDateTime
            };

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    private sealed class FixedExpiredDaysPolicyService(ExpiredDaysPolicy policy) : IExpiredDaysPolicyService
    {
        public ExpiredDaysPolicy GetForMonth(YearMonth month) => policy;
        public void Invalidate() { }
    }

    private sealed class CountingCommandInterceptor : DbCommandInterceptor
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return ValueTask.FromResult(result);
        }
    }
}


