using Ibr.Application.Vacations.Planning;
using Xunit.Abstractions;

namespace Ibr.Tests;

/// <summary>H1–H3: dominio puro MPAV (sin BD ni UI).</summary>
public sealed class PlanningDomainTests
{
    private static readonly DateOnly Today = new(2026, 11, 27);

    private readonly ITestOutputHelper _output;

    public PlanningDomainTests(ITestOutputHelper output) => _output = output;

    private static PlanningPolicy Policy(
        int maxConsecutivos = 3,
        int margenBukDias = 7,
        int separacion = 1,
        int mesesVencimiento = 6,
        int mesesSalvacion = 3,
        int holguraBaja = 10,
        int histeresis = 2) => new(
        Id: "test",
        Scope: PolicyScope.Global,
        ScopeId: null,
        ValidFrom: new DateOnly(2026, 1, 1),
        ValidTo: null,
        MaxConsecutivos: maxConsecutivos,
        MargenBukDias: margenBukDias,
        SeparacionMinimaDias: separacion,
        MesesVencimiento: mesesVencimiento,
        MesesSalvacion: mesesSalvacion,
        HolguraBajaDias: holguraBaja,
        HolguraHisteresisDias: histeresis);

    [Fact]
    public void Erick_22_8_14_33_con_margen_buk_7_da_holgura_8()
    {
        var policy = Policy();
        var blocks = new List<PlanningBlockInput>
        {
            new(1, VacationBlockState.Planned, 300, Today, Today.AddDays(2)),
            new(2, VacationBlockState.Planned, 300, Today.AddDays(3), Today.AddDays(5)),
            new(3, VacationBlockState.Planned, 200, Today.AddDays(6), Today.AddDays(7))
        };
        var meta = PlanningCents.FromDays(22m);

        var coverage = CoverageCalculator.Calculate(meta, blocks);
        Assert.Equal(0, coverage.FirmCents);
        Assert.Equal(800, coverage.TentativeCents);
        Assert.Equal(2200, coverage.RiskFirmCents);
        Assert.Equal(1400, coverage.FeasibilityGapCents);

        var feasibility = FeasibilityCalculator.Calculate(
            Today, Today.AddDays(33), policy.MargenBukDias,
            coverage.FeasibilityGapCents, policy.MaxConsecutivos, policy.SeparacionMinimaDias);

        Assert.Equal(26, feasibility.WindowDays);
        Assert.Equal(14, feasibility.GapDays);
        Assert.Equal(5, feasibility.Blocks);
        Assert.Equal(18, feasibility.RequiredDays);
        Assert.Equal(8, feasibility.HolguraDays);
        Assert.True(feasibility.Feasible);

        var envelope = EnvelopeCalculator.Calculate(new EnvelopeInput(
            10, "Erick", meta, blocks, Today, Today.AddDays(33), MonthsToMaxGoce: 1,
            ProjectionExceedsCap: false, CurrentMode: null, policy, DecimalCents: 0));

        Assert.Equal(VacationMode.Salvacion, envelope.Mode);
        Assert.Equal("CRITICA", envelope.Urgency);
        Assert.Equal(2200, envelope.RiskFirmCents);
        Assert.Equal(1400, envelope.GapCents);
        Assert.Equal(5, envelope.Blocks.Count);
        Assert.Equal([300, 300, 300, 300, 200], envelope.Blocks.Select(block => block.DaysCents));
        Assert.All(envelope.Blocks, block => Assert.True(block.DaysCents <= policy.MaxConsecutivos * 100));
        Assert.Equal(envelope.GapCents, envelope.Blocks.Sum(block => block.DaysCents));
        for (var i = 1; i < envelope.Blocks.Count; i++)
        {
            Assert.True(envelope.Blocks[i].StartDate.DayNumber - envelope.Blocks[i - 1].EndDate.DayNumber - 1 >= policy.SeparacionMinimaDias);
        }
        Assert.True(envelope.Blocks[^1].EndDate <= Today.AddDays(feasibility.WindowDays - 1));
        Assert.Contains(envelope.Reasons, reason => reason.Contains("Ventana calendario=26"));

        _output.WriteLine($"Erick Mode={envelope.Mode} Urgency={envelope.Urgency} Base={envelope.Base}");
        _output.WriteLine($"Meta={PlanningCents.ToDays(envelope.MetaCents)} Firm={PlanningCents.ToDays(envelope.FirmCents)} Tentative={PlanningCents.ToDays(envelope.TentativeCents)} RiskFirm={PlanningCents.ToDays(envelope.RiskFirmCents)} Gap={PlanningCents.ToDays(envelope.GapCents)}");
        _output.WriteLine($"Window={envelope.Feasibility.WindowDays} D={envelope.Feasibility.GapDays} B={envelope.Feasibility.Blocks} Required={envelope.Feasibility.RequiredDays} Holgura={envelope.Feasibility.HolguraDays} Feasible={envelope.Feasibility.Feasible}");
        _output.WriteLine("Blocks=" + string.Join(", ", envelope.Blocks.Select(block => $"{PlanningCents.ToDays(block.DaysCents)}d [{block.StartDate:yyyy-MM-dd}..{block.EndDate:yyyy-MM-dd}]")));
    }

    [Fact]
    public void Decimal_7_5_se_expresa_en_centesimas_sin_float()
    {
        Assert.Equal(750, PlanningCents.FromDays(7.5m));
        Assert.Equal(50, PlanningCents.Fraction(PlanningCents.FromDays(7.5m)));

        var policy = Policy(mesesVencimiento: 3, mesesSalvacion: 1, holguraBaja: 0);
        var envelope = EnvelopeCalculator.Calculate(new EnvelopeInput(
            11, "Decimal 7.5", PlanningCents.FromDays(7.5m), [],
            Today, Today.AddDays(200), MonthsToMaxGoce: 6,
            ProjectionExceedsCap: false, CurrentMode: VacationMode.Preventivo, policy,
            DecimalCents: 50));

        Assert.Equal(750, envelope.Blocks.Sum(block => block.DaysCents));
        Assert.All(envelope.Blocks, block => Assert.True(block.DaysCents <= policy.MaxConsecutivos * 100));
        Assert.True(envelope.Blocks[0].IncludesDecimal);
        Assert.Equal("FLEX", envelope.Base);
    }

    [Fact]
    public void Cancelar_APROBADO_recalcula_cobertura_firme_y_sube_el_riesgo()
    {
        var approved = new PlanningBlockInput(1, VacationBlockState.Approved, 700, Today, Today.AddDays(6));
        var before = CoverageCalculator.Calculate(PlanningCents.FromDays(10m), [approved]);
        Assert.Equal(700, before.FirmCents);
        Assert.Equal(300, before.RiskFirmCents);

        Assert.True(VacationBlockStates.CanTransition(VacationBlockState.Approved, VacationBlockState.Cancelled));
        Assert.False(VacationBlockStates.CanTransition(VacationBlockState.Taken, VacationBlockState.Cancelled));

        var cancelled = approved with { State = VacationBlockState.Cancelled };
        var after = CoverageCalculator.Calculate(PlanningCents.FromDays(10m), [cancelled]);
        Assert.Equal(0, after.FirmCents);
        Assert.Equal(0, after.TentativeCents);
        Assert.Equal(1000, after.RiskFirmCents);
    }

    [Fact]
    public void Bloque_que_excede_perfil_se_respeta_y_solo_exige_ajuste_al_replan()
    {
        var policy = Policy(maxConsecutivos: 3);
        var block = new PlanningBlockInput(99, VacationBlockState.Planned, 700, Today, Today.AddDays(6));

        var violation = Assert.Single(ProfileChecker.Check([block], policy));
        Assert.True(violation.ExceedsProfile);
        Assert.True(violation.RequiresAdjustmentOnReplan);
        Assert.Equal(700, block.DaysCents); // no se rechaza ni se recorta
    }

    [Fact]
    public void Politica_precedencia_empleado_equipo_global_y_solapes_invalidos()
    {
        var policies = new List<PlanningPolicy>
        {
            Policy() with { Id = "global" },
            Policy() with { Id = "team", Scope = PolicyScope.Team, ScopeId = "T1" },
            Policy() with { Id = "employee", Scope = PolicyScope.Employee, ScopeId = "10" }
        };

        var resolution = PolicyResolver.Resolve(policies, 10, "T1", Today);
        Assert.Equal("employee", resolution.Policy?.Id);
        Assert.False(resolution.IsFallback);

        var invalid = Policy() with { Id = "bad", ValidFrom = Today, BloqueA = 0 };
        var withInvalid = policies.Append(invalid).ToList();
        var resolution2 = PolicyResolver.Resolve(withInvalid, 10, "T1", Today);
        Assert.Equal("employee", resolution2.Policy?.Id);
        Assert.Contains(resolution2.Warnings, warning => warning.StartsWith("POLITICA_INVALIDA:bad"));

        var duplicateTeam = new List<PlanningPolicy>
        {
            Policy() with { Id = "global" },
            Policy() with { Id = "team", Scope = PolicyScope.Team, ScopeId = "T1" },
            Policy() with { Id = "team2", Scope = PolicyScope.Team, ScopeId = "T1" }
        };
        var resolution3 = PolicyResolver.Resolve(duplicateTeam, 10, "T1", Today);
        Assert.Contains(resolution3.Warnings, warning => warning.StartsWith("POLITICAS_SOLAPADAS:Team"));
    }

    [Fact]
    public void Modos_usan_meses_sin_histeresis_y_holgura_con_histeresis()
    {
        var policy = Policy();
        var feasible = new FeasibilityResult(WindowDays: 100, GapDays: 10, Blocks: 1, SeparationDays: 1, RequiredDays: 10, HolguraDays: 15, Feasible: true);

        Assert.Equal(VacationMode.Vencimiento,
            ModeSelector.Select(new ModeInput(5, feasible, false, VacationMode.Preventivo), policy));
        Assert.Equal(VacationMode.Salvacion,
            ModeSelector.Select(new ModeInput(2, feasible, false, VacationMode.Preventivo), policy));
        Assert.Equal(VacationMode.Salvacion,
            ModeSelector.Select(new ModeInput(9, feasible with { HolguraDays = -1, Feasible = false }, false, VacationMode.Preventivo), policy));

        // Histéresis: salir de Vencimiento exige holgura > UmbralBaja + Histéresis.
        Assert.Equal(VacationMode.Vencimiento,
            ModeSelector.Select(new ModeInput(9, feasible with { HolguraDays = 11 }, false, VacationMode.Vencimiento), policy));
        Assert.Equal(VacationMode.Preventivo,
            ModeSelector.Select(new ModeInput(9, feasible with { HolguraDays = 13 }, false, VacationMode.Vencimiento), policy));
    }

    [Fact]
    public void T_desde_C4_periodo_en_curso_e_hipoteticos_pendiente_de_remuneraciones()
    {
        // 2383/2408/2700 son filas reales del periodo EN CURSO (Ganadas=0 + Truncas).
        // 29.74/28.42 son hipotéticos; el ajuste de tardanza queda PENDIENTE de Remuneraciones.
        var policy = new AccrualPolicy();
        Assert.Equal(2383, PeriodEntitlementCalculator.TotalCents(0m, 23.83m, periodClosed: false, policy));
        Assert.Equal(2408, PeriodEntitlementCalculator.TotalCents(0m, 24.08m, periodClosed: false, policy));
        Assert.Equal(2700, PeriodEntitlementCalculator.TotalCents(0m, 27.00m, periodClosed: false, policy));
        Assert.Equal(2974, PeriodEntitlementCalculator.TotalCents(29.74m, 0m, periodClosed: true, policy));
        Assert.Equal(2842, PeriodEntitlementCalculator.TotalCents(28.42m, 0m, periodClosed: true, policy));

        var withAdjustment = policy with { TardanzaAdjustmentDays = 1.16m };
        Assert.Equal(2726, PeriodEntitlementCalculator.TotalCents(28.42m, 0m, periodClosed: true, withAdjustment));
        Assert.Equal(2250, PeriodEntitlementCalculator.AccruedCents(9, policy));
    }

    [Fact]
    public void Mapeo_Buk_incluye_signature_required_y_desconocidos()
    {
        Assert.Equal(VacationBlockState.PendingApproval, BukStatusMap.Map("submitted").State);
        Assert.Equal(VacationBlockState.PendingApproval, BukStatusMap.Map("pre_approved").State);
        Assert.Equal(VacationBlockState.PendingApproval, BukStatusMap.Map("signature_required").State);
        Assert.Equal(VacationBlockState.Approved, BukStatusMap.Map("approved").State);
        Assert.Equal(VacationBlockState.Rejected, BukStatusMap.Map("rejected").State);
        Assert.Equal(VacationBlockState.Cancelled, BukStatusMap.Map("cancelled").State);
        Assert.Equal(VacationBlockState.Cancelled, BukStatusMap.Map("canceled").State);

        var unknown = BukStatusMap.Map("pending_legal_review");
        Assert.Null(unknown.State);
        Assert.True(unknown.RequiresReview);

        // Buk borra por completo: solo REJECTED, con RequiereAuditoria.
        var deleted = BukStatusMap.Map("approved", deletedInBuk: true);
        Assert.Equal(VacationBlockState.Rejected, deleted.State);
        Assert.True(deleted.RequiresReview);

        Assert.Equal(VacationBlockState.Taken,
            VacationBlockStates.DeriveFromBuk(VacationBlockState.Approved, consumedInC4: true));
        Assert.Equal(VacationBlockState.Approved,
            VacationBlockStates.DeriveFromBuk(VacationBlockState.Approved, consumedInC4: false));
    }

    [Fact]
    public void Marcell_real_saldo_44_17_gap_23_cubiertos_4_vence_2027_04_28()
    {
        // Datos reales declarados. Marcell no tiene MaxConsecutivos declarado: se usa el default
        // de la política (3) y se marca como pendiente de Remuneraciones.
        var policy = Policy(maxConsecutivos: 3, margenBukDias: 7);
        var maxGoce = new DateOnly(2027, 4, 28);
        var blocks = new List<PlanningBlockInput>
        {
            new(1, VacationBlockState.Planned, 400, new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 30))
        };
        var envelope = EnvelopeCalculator.Calculate(new EnvelopeInput(
            12, "Marcell", PlanningCents.FromDays(27m), blocks,
            Today, maxGoce, MonthsToMaxGoce: 5,
            ProjectionExceedsCap: true, CurrentMode: null, policy,
            BalanceCents: PlanningCents.FromDays(44.17m)));

        Assert.Equal(VacationMode.Vencimiento, envelope.Mode); // vencimiento cercano manda sobre exceso
        Assert.Equal(0, envelope.FirmCents);
        Assert.Equal(400, envelope.TentativeCents);
        Assert.Equal(2700, envelope.RiskFirmCents);
        Assert.Equal(2300, envelope.GapCents);
        Assert.Equal(145, envelope.Feasibility.WindowDays);
        Assert.Equal(23, envelope.Feasibility.GapDays);
        Assert.Equal(8, envelope.Feasibility.Blocks);
        Assert.Equal(30, envelope.Feasibility.RequiredDays);
        Assert.Equal(115, envelope.Feasibility.HolguraDays);
        Assert.Equal(8, envelope.Blocks.Count);
        Assert.Equal(2300, envelope.Blocks.Sum(block => block.DaysCents));
        Assert.All(envelope.Blocks, block => Assert.True(block.DaysCents <= 300));

        _output.WriteLine($"Marcell Mode={envelope.Mode} Urgency={envelope.Urgency} Base={envelope.Base}");
        _output.WriteLine($"Meta={PlanningCents.ToDays(envelope.MetaCents)} Firm={PlanningCents.ToDays(envelope.FirmCents)} Tentative={PlanningCents.ToDays(envelope.TentativeCents)} RiskFirm={PlanningCents.ToDays(envelope.RiskFirmCents)} Gap={PlanningCents.ToDays(envelope.GapCents)}");
        _output.WriteLine($"Window={envelope.Feasibility.WindowDays} D={envelope.Feasibility.GapDays} B={envelope.Feasibility.Blocks} Required={envelope.Feasibility.RequiredDays} Holgura={envelope.Feasibility.HolguraDays} Feasible={envelope.Feasibility.Feasible}");
        _output.WriteLine("Blocks=" + string.Join(", ", envelope.Blocks.Select(block => $"{PlanningCents.ToDays(block.DaysCents)}d")));
    }

    [Fact]
    public void Josue_30_83_sin_vencimiento_es_modo_exceso_y_plazo_actual()
    {
        var policy = Policy(maxConsecutivos: 3, margenBukDias: 7);
        var balance = PlanningCents.FromDays(30.83m);
        var envelope = EnvelopeCalculator.Calculate(new EnvelopeInput(
            13, "Josue", PlanningCents.FromDays(0.83m), [],
            Today, Today.AddYears(10), MonthsToMaxGoce: 120,
            ProjectionExceedsCap: true, CurrentMode: null, policy,
            BalanceCents: balance));

        Assert.Equal(VacationMode.Exceso, envelope.Mode);
        Assert.Equal(Today, envelope.ExcessDeadline);
        Assert.Equal(83, envelope.GapCents);
        Assert.Single(envelope.Blocks);
        Assert.Equal(83, envelope.Blocks[0].DaysCents);

        _output.WriteLine($"Josue Mode={envelope.Mode} Deadline={envelope.ExcessDeadline:yyyy-MM-dd} Gap={PlanningCents.ToDays(envelope.GapCents)}d");
        _output.WriteLine("Blocks=" + string.Join(", ", envelope.Blocks.Select(block => $"{PlanningCents.ToDays(block.DaysCents)}d")));
    }

    [Fact]
    public void Bianco_2_por_vencer_2_tentativos_y_8_confirmados()
    {
        var policy = Policy(maxConsecutivos: 3, margenBukDias: 7);
        var blocks = new List<PlanningBlockInput>
        {
            new(1, VacationBlockState.Approved, 800, new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30)),
            new(2, VacationBlockState.Planned, 200, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2))
        };
        var envelope = EnvelopeCalculator.Calculate(new EnvelopeInput(
            14, "Bianco", PlanningCents.FromDays(2m), blocks,
            Today, new DateOnly(2027, 1, 18), MonthsToMaxGoce: 1,
            ProjectionExceedsCap: false, CurrentMode: null, policy));

        Assert.Equal(800, envelope.FirmCents);
        Assert.Equal(200, envelope.TentativeCents);
        Assert.Equal(0, envelope.RiskFirmCents); // el confirmado ya cubre los 2 por vencer
        Assert.Equal(0, envelope.GapCents);
        Assert.Empty(envelope.Blocks);
        var violation = Assert.Single(envelope.ProfileViolations, item => item.ExceedsProfile);
        Assert.Equal(1, violation.BlockId); // el bloque confirmado de 8 d excede C=3 y se respeta

        _output.WriteLine($"Bianco Mode={envelope.Mode} Firm={PlanningCents.ToDays(envelope.FirmCents)} Tentative={PlanningCents.ToDays(envelope.TentativeCents)} RiskFirm={PlanningCents.ToDays(envelope.RiskFirmCents)} Gap={PlanningCents.ToDays(envelope.GapCents)}");
        _output.WriteLine("Blocks=" + (envelope.Blocks.Count == 0 ? "(sin planificación requerida)" : string.Join(", ", envelope.Blocks.Select(block => $"{PlanningCents.ToDays(block.DaysCents)}d"))));
    }

    [Fact]
    public void Precedencia_de_modos_salvacion_vencimiento_exceso_preventivo()
    {
        var policy = Policy();
        var feasible = new FeasibilityResult(100, 10, 1, 1, 10, 50, true);

        Assert.Equal(VacationMode.Salvacion,
            ModeSelector.Select(new ModeInput(5, feasible with { HolguraDays = -1, Feasible = false }, true, null), policy));
        Assert.Equal(VacationMode.Vencimiento,
            ModeSelector.Select(new ModeInput(5, feasible, true, null), policy));
        Assert.Equal(VacationMode.Exceso,
            ModeSelector.Select(new ModeInput(12, feasible, true, null), policy));
        Assert.Equal(VacationMode.Preventivo,
            ModeSelector.Select(new ModeInput(12, feasible, false, null), policy));
    }

    [Fact]
    public void Freeze_vs_carry_30_5_contra_51_5()
    {
        var legal = PlanningCents.FromDays(30m);
        var truncas = PlanningCents.FromDays(0.5m);
        var vencidas = PlanningCents.FromDays(20m);

        var freeze = AvailabilityCalculator.Calculate(new AvailabilityInput(
            legal, truncas, vencidas, 0, ExpiredDaysPolicy.Freeze));
        var carry = AvailabilityCalculator.Calculate(new AvailabilityInput(
            legal, truncas, vencidas, 0, ExpiredDaysPolicy.Carry));

        Assert.Equal(3050, freeze.UsableCents);
        Assert.Equal(2000, freeze.ExcludedVencidasCents);
        Assert.Equal(5050, carry.UsableCents);
        Assert.Equal(0, carry.ExcludedVencidasCents);
    }

    [Fact]
    public void Franja_de_eleccion_reserva_riesgo_y_topa_dias_libres()
    {
        // 30.5 usables, 20 de riesgo → quedan 10.5, pero el máximo de elección es 5.
        var band = ChoiceBandCalculator.Calculate(new ChoiceBandInput(3050, 2000, MaxChoiceDays: 5));
        Assert.Equal(2000, band.ObligatoryCents);
        Assert.Equal(500, band.ChoiceCents);
        Assert.False(band.Forced);

        // Sin holgura: todo obligatorio.
        var forced = ChoiceBandCalculator.Calculate(new ChoiceBandInput(2000, 2200, MaxChoiceDays: 5));
        Assert.True(forced.Forced);
        Assert.Equal(0, forced.ChoiceCents);
        Assert.Equal(200, forced.ForcedCents);
    }

    [Fact]
    public void Acumuladas_vencidas_siempre_entran_freeze_35_5_carry_55_5()
    {
        var input = new AvailabilityBucketsInput(
            LegalCurrentCents: 3000,
            TruncasCurrentCents: 50,
            AcumuladasCurrentCents: 0,
            LegalExpiredCents: 2000,
            AcumuladasExpiredCents: 500,
            Policy: ExpiredDaysPolicy.Freeze);

        var freeze = AvailabilityCalculator.Calculate(input);
        var carry = AvailabilityCalculator.Calculate(input with { Policy = ExpiredDaysPolicy.Carry });

        Assert.Equal(3550, freeze.UsableCents);
        Assert.Equal(2000, freeze.ExcludedVencidasCents);
        Assert.Equal(5550, carry.UsableCents);
        Assert.Equal(0, carry.ExcludedVencidasCents);
    }

    [Fact]
    public void Postergar_sube_bloque_obligatorio_y_recomienda_planificar_ahora()
    {
        var result = PostponementCalculator.Calculate(new PostponementInput(
            UsableNowCents: 3000,
            RiskNowCents: 700,
            Today: Today,
            MaxGoceDate: Today.AddMonths(12),
            MinFirstBlockCents: 700,
            MaxConsecutivos: 15,
            SeparacionMinimaDias: 1,
            MargenBukDias: 7,
            MaxChoiceDays: 5,
            LaterMonths:
            [
                new PostponementMonthInput(1, Today.AddMonths(1), 3000, 1200)
            ]));

        Assert.Equal(0, result.RecommendedOffset);
        Assert.True(result.PostponePossible);
        Assert.True(result.RequiresJustification);
        Assert.Equal(700, result.Months[0].MandatoryCents);
        Assert.Equal(1200, result.Months[1].MandatoryCents);
        Assert.Equal(500, result.Months[1].DelayCostCents);
        Assert.Contains("sube", result.Warning);
    }

    [Fact]
    public void Erick_20_dias_por_vencer_en_un_mes_no_permite_postergar()
    {
        var maxGoce = Today.AddMonths(1);
        var result = PostponementCalculator.Calculate(new PostponementInput(
            UsableNowCents: 2000,
            RiskNowCents: 2000,
            Today: Today,
            MaxGoceDate: maxGoce,
            MinFirstBlockCents: 700,
            MaxConsecutivos: 7,
            SeparacionMinimaDias: 2,
            MargenBukDias: 7,
            MaxChoiceDays: 5,
            LaterMonths:
            [
                new PostponementMonthInput(1, Today.AddMonths(1), 2500, 2000)
            ]));

        Assert.Equal(0, result.RecommendedOffset);
        Assert.False(result.PostponePossible);
        Assert.All(result.Months, month => Assert.True(month.Impossible));
        Assert.Contains("no es viable", result.Warning);
    }

    [Fact]
    public void Codigo_de_error_max_goce_esta_corregido()
    {
        Assert.Equal("REPLAN_EXCEEDS_MAX_GOCE", PlanningErrors.ReplanExceedsMaxGoce);
    }
}
