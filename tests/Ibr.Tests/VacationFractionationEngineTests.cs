using Ibr.Application.Vacations.Fractionation;

namespace Ibr.Tests;

/// <summary>
/// Motor funcional 7-8-15 sobre fixtures reproducibles. No depende de producción ni modifica el Ledger.
/// </summary>
public sealed class VacationFractionationEngineTests
{
    private static readonly DateOnly Cutoff = new(2026, 12, 7);
    private static readonly DateOnly PeriodStart = new(2025, 12, 5);
    private static readonly DateOnly PeriodEnd = new(2026, 12, 4);

    [Fact]
    public void Erick_6887_acredita_fijo_7_y_deja_pendientes_fijo_8_y_flexible_14()
    {
        var input = Input(6887, recognized: 30m, taken: 8m,
            consumptions: [Consumption(1, 7m)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, diagnostic.Policy);
        Assert.Equal(7m, diagnostic.Fixed7.Taken);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(14m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Los_bloques_fijos_son_exactamente_7_y_8_dias()
    {
        var diagnostic = VacationFractionationEngine.BuildDiagnostic(Input(
            6887, recognized: 30m, taken: 7.005m,
            consumptions: [Consumption(1, 7.005m)]));

        Assert.Equal(0m, diagnostic.Fixed7.Taken);
        Assert.Equal(7.005m, diagnostic.Flexible.Taken);
    }

    [Fact]
    public void Bianco_13664_acredita_ambos_fijos_y_deja_flexible_2()
    {
        var input = Input(13664, recognized: 30m, taken: 28m,
            consumptions: [Consumption(1, 7m), Consumption(2, 8m)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(0m, diagnostic.Fixed8.Pending);
        Assert.Equal(2m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Winny_10005_tiene_fijo_7_cumplido_y_solo_pendiente_fijo_8()
    {
        var input = Input(10005, recognized: 30m, taken: 7m, compensated: 15m,
            consumptions: [Consumption(1, 7m)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(0m, diagnostic.Flexible.Pending);
        Assert.Equal(0m, diagnostic.PurchasableFlexible);
    }

    [Fact]
    public void Jorge_16137_tiene_fijos_pendientes_y_flexible_agotado_por_compra()
    {
        var input = Input(16137, recognized: 30m, taken: 0m, compensated: 15m);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Pending);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(0m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Martha_6854_es_transicion_flexible_sin_certificar_incumplimiento()
    {
        var input = Input(6854, recognized: 30m, taken: 15m, compensated: 2m, consumptions: []);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.LegacyFlexible, diagnostic.Policy);
        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(0m, diagnostic.Fixed8.Pending);
        Assert.Equal(13m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Jairo_13552_conserva_decimales_7_8_y_14_92()
    {
        var input = Input(13552, recognized: 29.92m, taken: 0m);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Pending);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(14.92m, diagnostic.FlexibleCapacity);
        Assert.Equal(0.92m, diagnostic.DecimalResidue);
    }

    [Fact]
    public void Daisy_17344_propone_7_8_y_7_33()
    {
        var input = Input(17344, recognized: 22.33m, taken: 0m);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Pending);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(7.33m, diagnostic.FlexibleCapacity);
        Assert.Equal(0.33m, diagnostic.DecimalResidue);
    }

    [Fact]
    public void Juan_Reupo_17852_en_devengo_reconoce_fijo_solo_con_evidencia_y_no_da_disponibilidad()
    {
        var input = Input(17852, recognized: 30m, taken: 7m, consolidated: false, accrual: true,
            consumptions: [Consumption(1, 7m)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);
        var simulation = VacationFractionationEngine.Simulate(input, 4);

        Assert.Equal(7m, diagnostic.Fixed7.Taken);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.True(diagnostic.IsInAccrual);
        Assert.False(diagnostic.IsAvailableForPlanning);
        Assert.False(simulation.HasValidDistribution);
    }

    [Fact]
    public void Alejandra_17678_con_saldo_negativo_no_genera_disponibilidad_artificial()
    {
        var input = Input(17678, recognized: 3.08m, taken: 7m, pending: -3.92m,
            consumptions: [Consumption(1, 7m)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);
        var simulation = VacationFractionationEngine.Simulate(input, 1);

        Assert.Equal(VacationFractionationPolicy.ReviewRequired, diagnostic.Policy);
        Assert.False(diagnostic.IsAvailableForPlanning);
        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(0m, diagnostic.ProjectedAvailability);
        Assert.False(simulation.HasValidDistribution);
        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.NegativeBalance);
    }

    [Fact]
    public void Derecho_reconocido_negativo_en_devengo_requiere_diagnostico()
    {
        var input = Input(17245, recognized: -0.33m, taken: 0m, pending: 0m,
            nominal: 30m, consolidated: false, accrual: true);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationFunctionalState.PendingConsolidation, diagnostic.FunctionalState);
        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.NegativeBalance);
        Assert.False(diagnostic.IsAvailableForPlanning);
    }

    [Fact]
    public void Simula_solicitud_de_4_dias_como_flexible()
    {
        var input = Input(1, recognized: 30m, taken: 0m);

        var simulation = VacationFractionationEngine.Simulate(input, 4);

        var distribution = Assert.Single(simulation.ValidDistributions, item => item.TotalDays == 4);
        Assert.Contains(distribution.Legs, leg => leg.Block == VacationFractionationBlock.Flexible && leg.Days == 4);
    }

    [Fact]
    public void Simula_solicitud_de_10_dias_con_7_mas_3_u_8_mas_2()
    {
        var input = Input(2, recognized: 30m, taken: 0m);

        var simulation = VacationFractionationEngine.Simulate(input, 10);

        Assert.Contains(simulation.ValidDistributions, distribution =>
            distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible && leg.Days == 3));
        Assert.Contains(simulation.ValidDistributions, distribution =>
            distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible && leg.Days == 2));
    }

    [Fact]
    public void Simula_9_dias_tanto_en_flexible_como_en_8_fijos_mas_1_flexible()
    {
        var input = Input(9001, recognized: 30m, taken: 0m);

        var simulation = VacationFractionationEngine.Simulate(input, 9);

        Assert.Contains(simulation.ValidDistributions, distribution =>
            distribution.Legs.Count == 1
            && distribution.Legs[0].Block == VacationFractionationBlock.Flexible
            && distribution.Legs[0].Days == 9);
        Assert.Contains(simulation.ValidDistributions, distribution =>
            distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8 && leg.Days == 8)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible && leg.Days == 1));
    }

    [Fact]
    public void Simula_solicitud_de_20_dias_como_7_mas_8_mas_5()
    {
        var input = Input(3, recognized: 30m, taken: 0m);

        var simulation = VacationFractionationEngine.Simulate(input, 20);

        Assert.Contains(simulation.ValidDistributions, distribution =>
            distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed8)
            && distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Flexible && leg.Days == 5));
    }

    [Fact]
    public void Valida_distribucion_y_rechaza_bloque_fijo_incompleto()
    {
        var input = Input(4, recognized: 30m, taken: 0m);
        var valid = new VacationFractionationDistribution(
            VacationFractionationPolicy.FixedFlexible7815,
            [
                new(VacationFractionationBlock.Fixed7, 7, 1, 7),
                new(VacationFractionationBlock.Flexible, 3, 8, 10)
            ],
            "7 + 3");
        var invalid = new VacationFractionationDistribution(
            VacationFractionationPolicy.FixedFlexible7815,
            [
                new(VacationFractionationBlock.Fixed7, 5, 1, 5),
                new(VacationFractionationBlock.Flexible, 5, 6, 10)
            ],
            "5 + 5");

        Assert.True(VacationFractionationEngine.Validate(input, valid).IsValid);
        Assert.False(VacationFractionationEngine.Validate(input, invalid).IsValid);
    }

    [Fact]
    public void Freeze_excluye_vencido_y_Carry_lo_mantiene_planificable()
    {
        var freeze = Input(5, recognized: 30m, taken: 0m, pending: 5m, expired: 5m,
            expiredPolicy: VacationExpiredPolicy.Freeze);
        var carry = Input(5, recognized: 30m, taken: 0m, pending: 5m, expired: 5m,
            expiredPolicy: VacationExpiredPolicy.Carry);

        Assert.Equal(0m, VacationFractionationEngine.BuildDiagnostic(freeze).PlanifiableBalance);
        Assert.False(VacationFractionationEngine.BuildDiagnostic(freeze).IsAvailableForPlanning);
        Assert.Equal(VacationFractionationFunctionalState.ExpiredFreeze,
            VacationFractionationEngine.BuildDiagnostic(freeze).FunctionalState);
        Assert.Equal(5m, VacationFractionationEngine.BuildDiagnostic(carry).PlanifiableBalance);
        Assert.True(VacationFractionationEngine.BuildDiagnostic(carry).IsAvailableForPlanning);
        Assert.Equal(VacationFractionationFunctionalState.ExpiredCarry,
            VacationFractionationEngine.BuildDiagnostic(carry).FunctionalState);
    }

    [Fact]
    public void Reserva_de_bloque_fijo_no_equivale_a_gozado()
    {
        var input = Input(6, recognized: 30m, taken: 0m,
            reservations:
            [
                new VacationFractionationReservation(
                    1, "BUK:6:2020-01-01", "2025-2026", "2025-2026",
                    VacationFractionationBlock.Fixed7, 7m,
                    new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 26))
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(0m, diagnostic.Fixed7.Taken);
        Assert.Equal(7m, diagnostic.Fixed7.Reserved);
        Assert.Equal(0m, diagnostic.Fixed7.Pending);
    }

    [Fact]
    public void Un_goce_ejecutado_en_su_ultimo_dia_no_se_cuenta_tambien_como_reserva()
    {
        var date = new DateOnly(2026, 12, 6);
        var input = Input(20, recognized: 30m, taken: 7m,
            consumptions: [Consumption(20, 7m, start: date.AddDays(-6), end: date)],
            reservations: [new VacationFractionationReservation(
                20, "BUK:20:2020-01-01", "2025-2026", "2025-2026",
                VacationFractionationBlock.Fixed7, 7m, date.AddDays(-6), date)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Taken);
        Assert.Equal(0m, diagnostic.Fixed7.Reserved);
    }

    [Fact]
    public void Compra_parcial_reduce_solo_flexible()
    {
        var input = Input(7, recognized: 30m, taken: 0m, compensated: 3m);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Pending);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(12m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Derecho_especial_usa_politica_custom_y_no_impone_7_8_15()
    {
        var input = Input(8, recognized: 10m, taken: 0m, pending: 10m,
            explicitPolicy: VacationFractionationPolicy.CustomEntitlement,
            customEntitlement: 10m);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.CustomEntitlement, diagnostic.Policy);
        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(0m, diagnostic.Fixed8.Pending);
        Assert.Equal(10m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Devengo_con_ganadas_cero_es_pendiente_de_consolidacion_y_no_derecho_especial()
    {
        var input = Input(19, recognized: 0m, taken: 0m, pending: 17.92m,
            nominal: 30m, consolidated: false, accrual: true);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, diagnostic.Policy);
        Assert.Equal(VacationFractionationFunctionalState.PendingConsolidation, diagnostic.FunctionalState);
        Assert.DoesNotContain(diagnostic.Issues,
            issue => issue.Type == VacationFractionationIssueType.SpecialEntitlement);
        Assert.False(diagnostic.IsAvailableForPlanning);
    }

    [Fact]
    public void Devengo_nominal_30_proyecta_30_sin_disponibilidad_actual()
    {
        var input = Input(21, recognized: 0m, taken: 0m, nominal: 30m,
            pending: 30m, consolidated: false, accrual: true);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(0m, diagnostic.RecognizedEntitlement);
        Assert.Equal(30m, diagnostic.ProjectedAvailability);
        Assert.Equal(7m, diagnostic.ProjectedFixed7Pending);
        Assert.Equal(8m, diagnostic.ProjectedFixed8Pending);
        Assert.Equal(15m, diagnostic.ProjectedFlexiblePending);
        Assert.False(diagnostic.IsAvailableForPlanning);
        Assert.Equal(0m, diagnostic.AuthorizedAvailability);
    }

    [Fact]
    public void Proyeccion_nominal_descuenta_consumo_flexible_anticipado()
    {
        var input = Input(22, recognized: 0m, taken: 3m, nominal: 30m,
            pending: 27m, consolidated: false, accrual: true);

        Assert.Equal(27m, VacationFractionationEngine.BuildDiagnostic(input).ProjectedAvailability);
    }

    [Fact]
    public void Proyeccion_nominal_descuenta_bloque_fijo_7_acreditado()
    {
        var input = Input(23, recognized: 0m, taken: 7m, nominal: 30m,
            pending: 23m, consolidated: false, accrual: true,
            consumptions: [Consumption(23, 7m)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Taken);
        Assert.Equal(23m, diagnostic.ProjectedAvailability);
    }

    [Fact]
    public void Legacy_proyectado_descuenta_consumo_historico_incompatible()
    {
        var input = Input(24, recognized: 0m, taken: 20m, nominal: 30m,
            pending: 10m, consolidated: false, accrual: true);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.LegacyFlexible, diagnostic.Policy);
        Assert.Equal(10m, diagnostic.ProjectedAvailability);
    }

    [Fact]
    public void Proyeccion_y_compromisos_incluyen_plan_del_mismo_periodo()
    {
        var input = Input(25, recognized: 0m, taken: 0m, nominal: 30m,
            pending: 30m, consolidated: false, accrual: true,
            planned: [new VacationFractionationPlanned(
                250, "BUK:25:2020-01-01", "2025-2026", "2025-2026",
                VacationFractionationBlock.Flexible, 1m,
                new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10))]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(1m, diagnostic.EffectiveCommitments);
        Assert.Equal(29m, diagnostic.ProjectedAvailability);
        Assert.Equal(0m, diagnostic.AuthorizedAvailability);
    }

    [Fact]
    public void Planificaciones_flexibles_superiores_a_capacidad_generan_conflicto()
    {
        var input = Input(26, recognized: 0m, taken: 0m, nominal: 30m,
            pending: 30m, consolidated: false, accrual: true,
            planned: [new VacationFractionationPlanned(
                260, "BUK:26:2020-01-01", "2025-2026", "2025-2026",
                VacationFractionationBlock.Flexible, 33m,
                new DateOnly(2026, 12, 10), new DateOnly(2027, 1, 11))]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.ReservationConflict);
        Assert.Equal(0m, diagnostic.ProjectedAvailability);
        Assert.Equal(33m, diagnostic.EffectiveCommitments);
    }

    [Fact]
    public void Movimiento_revertido_no_acredita_bloque_fijo()
    {
        var input = Input(9, recognized: 30m, taken: 8m,
            consumptions: [Consumption(1, 7m, reversed: true)]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(0m, diagnostic.Fixed7.Taken);
        Assert.Equal(8m, diagnostic.Fixed8.Pending);
        Assert.Equal(7m, diagnostic.Flexible.Pending);
    }

    [Fact]
    public void Antes_del_corte_un_consumo_incompatible_permanece_legacy_flexible()
    {
        var input = Input(10, recognized: 30m, taken: 20m);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.LegacyFlexible, diagnostic.Policy);
        Assert.DoesNotContain(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.PostAdoptionConflict);
    }

    [Fact]
    public void Despues_del_corte_un_consumo_incompatible_no_degrada_a_legacy()
    {
        var input = Input(11, recognized: 30m, taken: 20m,
            periodStart: new DateOnly(2027, 1, 1),
            consumptions:
            [
                Consumption(1, 20m, start: new DateOnly(2027, 2, 1), end: new DateOnly(2027, 2, 20))
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, diagnostic.Policy);
        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.PostAdoptionConflict);
        Assert.DoesNotContain(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.HistoricalIncompatible);
        Assert.False(diagnostic.IsAvailableForPlanning);
    }

    [Fact]
    public void Periodo_posterior_al_corte_con_consumo_historico_permite_legacy_y_conserva_saldo()
    {
        var input = Input(12, recognized: 30m, taken: 20m, pending: 10m,
            periodStart: new DateOnly(2027, 1, 1),
            consumptions:
            [
                Consumption(1, 20m, start: new DateOnly(2026, 10, 1), end: new DateOnly(2026, 10, 20))
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.LegacyFlexible, diagnostic.Policy);
        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.HistoricalIncompatible);
        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(0m, diagnostic.Fixed8.Pending);
        Assert.Equal(10m, diagnostic.Flexible.Pending);
        Assert.True(diagnostic.IsAvailableForPlanning);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Reserva_futura_de_7_u_8_dias_se_infiere_como_bloque_fijo(int days)
    {
        var input = Input(13, recognized: 30m, taken: 0m,
            reservations:
            [
                new VacationFractionationReservation(
                    1, "BUK:13:2020-01-01", "2025-2026", "2025-2026",
                    days == 7 ? VacationFractionationBlock.Fixed7 : VacationFractionationBlock.Fixed8,
                    days, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 9 + days))
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);
        var block = days == 7 ? diagnostic.Fixed7 : diagnostic.Fixed8;

        Assert.Equal(days, block.Reserved);
        Assert.Equal(days, block.InferredReserved);
        Assert.Equal(0m, block.Taken);
        Assert.Equal(0m, block.Pending);
        Assert.DoesNotContain(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.ReservationConflict);
    }

    [Fact]
    public void Atribucion_confirmada_prevalece_sobre_la_inferencia_por_dias()
    {
        var input = Input(14, recognized: 30m, taken: 0m,
            reservations:
            [
                new VacationFractionationReservation(
                    1, "BUK:14:2020-01-01", "2025-2026", "2025-2026",
                    VacationFractionationBlock.Flexible, 7m,
                    new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16),
                    VacationFractionationAttribution.Confirmed)
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(0m, diagnostic.Fixed7.Reserved);
        Assert.Equal(7m, diagnostic.Flexible.Reserved);
        Assert.Equal(7m, diagnostic.Flexible.ConfirmedReserved);
    }

    [Fact]
    public void Reserva_con_identidad_ambigua_reporta_conflicto_sin_inventar_disponibilidad()
    {
        var input = Input(14, recognized: 30m, taken: 0m,
            reservations:
            [
                new VacationFractionationReservation(
                    1, null, null, null,
                    VacationFractionationBlock.Fixed7, 7m,
                    new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16),
                    VacationFractionationAttribution.Unresolved,
                    HasCompleteIdentity: false,
                    IsContinuous: true,
                    IsCompleteInPeriod: false)
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.ReservationConflict);
        Assert.Equal(0m, diagnostic.Fixed7.Reserved);
        Assert.False(diagnostic.IsAvailableForPlanning);
    }

    [Fact]
    public void Planificacion_existente_de_7_dias_se_infiere_como_bloque_fijo()
    {
        var input = Input(15, recognized: 30m, taken: 0m,
            planned:
            [
                new VacationFractionationPlanned(
                    10, "BUK:15:2020-01-01", "2025-2026", "2025-2026",
                    VacationFractionationBlock.Fixed7, 7m,
                    new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16))
            ]);

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(7m, diagnostic.Fixed7.Planned);
        Assert.Equal(7m, diagnostic.Fixed7.InferredPlanned);
        Assert.Equal(0m, diagnostic.Fixed7.Pending);
        Assert.Equal(0m, diagnostic.Fixed7.Taken);
    }

    [Fact]
    public void Simulacion_permite_excluir_la_planificacion_propia_antes_de_revalidar()
    {
        var withPlan = Input(16, recognized: 30m, taken: 0m,
            planned:
            [
                new VacationFractionationPlanned(
                    10, "BUK:16:2020-01-01", "2025-2026", "2025-2026",
                    VacationFractionationBlock.Fixed7, 7m,
                    new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 16))
            ]);
        var withoutOwnPlan = withPlan with { Planned = [] };

        var withPlanSimulation = VacationFractionationEngine.Simulate(withPlan, 7);
        var withoutPlanSimulation = VacationFractionationEngine.Simulate(withoutOwnPlan, 7);

        Assert.DoesNotContain(withPlanSimulation.ValidDistributions,
            distribution => distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7));
        Assert.Contains(withoutPlanSimulation.ValidDistributions,
            distribution => distribution.Legs.Any(leg => leg.Block == VacationFractionationBlock.Fixed7));
    }

    [Fact]
    public void Politica_explicita_es_estable_por_vinculo_y_periodo()
    {
        var input = Input(17, recognized: 30m, taken: 15m, pending: 15m,
            explicitPolicy: VacationFractionationPolicy.LegacyFlexible);

        var first = VacationFractionationEngine.BuildDiagnostic(input);
        var second = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.LegacyFlexible, first.Policy);
        Assert.Equal(first.Policy, second.Policy);
        Assert.Equal(first.PolicyReason, second.PolicyReason);
        Assert.Equal(first.VinculoLaboralId, second.VinculoLaboralId);
        Assert.Equal(first.EarningPeriodId, second.EarningPeriodId);
    }

    [Fact]
    public void Capacidad_7_3424_solo_habilita_siete_dias_y_el_incremento_de_06576_habilita_ocho()
    {
        var fixedBlocks = new[]
        {
            Consumption(71, 7m) with { RequestDays = 7m, ConfirmedBlock = VacationFractionationBlock.Fixed7 },
            Consumption(72, 8m) with { RequestDays = 8m, ConfirmedBlock = VacationFractionationBlock.Fixed8 },
        };
        var withoutExtra = Input(70, recognized: 22.3424m, taken: 15m, pending: 7.3424m,
            explicitPolicy: VacationFractionationPolicy.FixedFlexible7815, consumptions: fixedBlocks);
        var diagnostic = VacationFractionationEngine.BuildDiagnostic(withoutExtra);

        Assert.Equal(7.3424m, diagnostic.Flexible.Capacity);
        Assert.Equal(7m, diagnostic.ExecutableDaysAvailable);
        Assert.True(VacationFractionationEngine.Simulate(diagnostic, 7).HasValidDistribution);
        Assert.False(VacationFractionationEngine.Simulate(diagnostic, 8).HasValidDistribution);

        var withExtra = VacationFractionationEngine.BuildDiagnostic(withoutExtra with
        {
            RecognizedEntitlement = 23m,
            AccountingPendingBalance = 8m,
        });
        Assert.Equal(8m, withExtra.ExecutableDaysAvailable);
        Assert.True(VacationFractionationEngine.Simulate(withExtra, 8).HasValidDistribution);
    }

    [Theory]
    [InlineData(7, 6, 1)]
    [InlineData(8, 7, 1)]
    public void Imputacion_fifo_parcial_entre_periodos_no_cumple_automaticamente_bloque_fijo(
        int physicalDays, decimal firstPeriodDays, decimal secondPeriodDays)
    {
        var firstConsumption = Consumption(80, firstPeriodDays) with
        {
            RequestDays = physicalDays,
            IsCompleteInPeriod = false,
            ConfirmedBlock = physicalDays == 7
                ? VacationFractionationBlock.Fixed7 : VacationFractionationBlock.Fixed8,
        };
        var first = VacationFractionationEngine.BuildDiagnostic(Input(80, 30m, firstPeriodDays,
            explicitPolicy: VacationFractionationPolicy.FixedFlexible7815,
            consumptions: [firstConsumption]));
        var secondConsumption = Consumption(80, secondPeriodDays) with
        {
            RequestDays = physicalDays,
            IsCompleteInPeriod = false,
            ConfirmedBlock = physicalDays == 7
                ? VacationFractionationBlock.Fixed7 : VacationFractionationBlock.Fixed8,
        };
        var second = VacationFractionationEngine.BuildDiagnostic(Input(81, 30m, secondPeriodDays,
            explicitPolicy: VacationFractionationPolicy.FixedFlexible7815,
            consumptions: [secondConsumption]));

        Assert.Equal(0m, first.Fixed7.Taken);
        Assert.Equal(0m, first.Fixed8.Taken);
        Assert.Equal(firstPeriodDays, first.Flexible.Taken);
        Assert.Equal(0m, second.Fixed7.Taken);
        Assert.Equal(0m, second.Fixed8.Taken);
        Assert.Equal(secondPeriodDays, second.Flexible.Taken);
    }

    [Fact]
    public void Politica_adoptada_se_revalida_ante_reduccion_del_derecho_sin_reclasificar_consumos()
    {
        var adoptedAt = new DateTime(2026, 10, 1);
        var input = Input(82, recognized: 14m, taken: 0m,
            explicitPolicy: VacationFractionationPolicy.FixedFlexible7815) with
        {
            PolicyAdoptedAt = adoptedAt,
        };

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, diagnostic.Policy);
        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.SpecialEntitlement);
        Assert.False(diagnostic.IsAvailableForPlanning);
        Assert.Equal(VacationFractionationFunctionalState.ReviewRequired, diagnostic.FunctionalState);
    }

    [Fact]
    public void Consumo_historico_incompatible_con_politica_persistida_queda_en_revision_sin_degradarla()
    {
        var input = Input(83, recognized: 30m, taken: 20m,
            explicitPolicy: VacationFractionationPolicy.FixedFlexible7815,
            consumptions: [Consumption(830, 20m, start: new DateOnly(2026, 1, 1), end: new DateOnly(2026, 1, 20))]) with
        {
            PolicyAdoptedAt = new DateTime(2026, 10, 1),
        };

        var diagnostic = VacationFractionationEngine.BuildDiagnostic(input);

        Assert.Equal(VacationFractionationPolicy.FixedFlexible7815, diagnostic.Policy);
        Assert.Contains(diagnostic.Issues, issue => issue.Type == VacationFractionationIssueType.PersistedPolicyConflict);
        Assert.False(diagnostic.IsAvailableForPlanning);
        Assert.Equal(VacationFractionationFunctionalState.ReviewRequired, diagnostic.FunctionalState);
    }

    private static VacationFractionationPeriodInput Input(
        int employeeId,
        decimal recognized,
        decimal taken,
        decimal? nominal = null,
        decimal? pending = null,
        decimal compensated = 0m,
        decimal expired = 0m,
        bool consolidated = true,
        bool accrual = false,
        VacationExpiredPolicy expiredPolicy = VacationExpiredPolicy.Carry,
        VacationFractionationPolicy? explicitPolicy = null,
        decimal? customEntitlement = null,
        IReadOnlyList<VacationFractionationConsumption>? consumptions = null,
        IReadOnlyList<VacationFractionationReservation>? reservations = null,
        IReadOnlyList<VacationFractionationPlanned>? planned = null,
        DateOnly? periodStart = null,
        DateTime? policyAdoptedAt = null)
    {
        var vinculo = $"BUK:{employeeId}:2020-01-01";
        return new VacationFractionationPeriodInput(
            employeeId,
            vinculo,
            "2025-2026",
            "2025-2026",
            periodStart ?? PeriodStart,
            PeriodEnd,
            new DateOnly(2026, 12, 6),
            Cutoff,
            consolidated,
            accrual,
            IsExpired: expired > 0m,
            NominalEntitlement: nominal ?? 30m,
            RecognizedEntitlement: recognized,
            AccountingTakenDays: taken,
            CompensatedDays: compensated,
            AdvancedDays: 0m,
            AccountingPendingBalance: pending ?? recognized - taken - compensated,
            ExpiredBalance: expired,
            ExpiredPolicy: expiredPolicy,
            HasSufficientIdentity: true,
            ExplicitPolicy: explicitPolicy,
            CustomEntitlement: customEntitlement,
            Consumptions: consumptions ?? [],
            Reservations: reservations ?? [],
            Planned: planned ?? [],
            PolicyAdoptedAt: policyAdoptedAt);
    }

    private static VacationFractionationConsumption Consumption(
        int vacationId,
        decimal days,
        bool reversed = false,
        DateOnly? start = null,
        DateOnly? end = null) =>
        new(
            vacationId,
            "BUK:1:2020-01-01",
            "2025-2026",
            "2025-2026",
            days,
            days,
            start ?? new DateOnly(2026, 6, 1),
            end ?? new DateOnly(2026, 6, (int)days),
            IsApproved: true,
            IsExecuted: true,
            IsReserved: false,
            IsReversed: reversed,
            IsCompleteInPeriod: true);
}
