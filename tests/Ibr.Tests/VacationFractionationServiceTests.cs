using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Application.Vacations.Indicators;
using Ibr.Application.Vacations.Planning;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

public sealed class VacationFractionationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly AsOf = new(2026, 11, 1);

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

        public async Task AddPolicyAsync()
        {
            Db.VacationFractionationPolicies.Add(new VacationFractionationPolicyRecord
            {
                EmployeeId = EmployeeId,
                VinculoLaboralId = $"BUK:{EmployeeId}:2020-01-01",
                EarningPeriodId = "2025-2026",
                Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
                PolicyVersion = "test-v1",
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
            int employeeId = 100)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            connection.CreateFunction("getdate", () => DateTime.UtcNow);
            connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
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
}


