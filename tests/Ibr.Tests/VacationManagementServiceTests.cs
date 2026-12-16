using Ibr.Application.Auth;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.Sqlite;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ibr.Tests;

public sealed class VacationManagementServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private SqliteConnection connection = null!;
    private DbContextOptions<IbrDbContext> options = null!;
    private IbrDbContext db = null!;
    private VacationManagementService service = null!;
    private const string Link = "BUK:10:2020-01-01";

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        connection.CreateFunction("getdate", () => Now.UtcDateTime);
        options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = 10, CompanyId = 2, FullName = "Ana Pérez", Email = "ana@test.local",
            DocumentType = "DNI", DocumentNumber = "12345678", HireDate = new DateOnly(2020, 1, 1),
            Status = "activo", SaldoActualBuk = 27m, SaldosBukSyncAt = Now.UtcDateTime
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10, Period = "2024-2025", PeriodStartDate = new DateOnly(2024, 1, 1),
            PeriodEndDate = new DateOnly(2024, 12, 31), BagType = VacationLedgerCategory.Legales,
            MaxUseDate = new DateOnly(2025, 12, 31),
            EarnedDays = 30m, PendingBalance = 20m, SuspenseDays = 0m,
            VinculoLaboralId = null, EarningPeriodId = "2024-2025", IsCurrent = true,
            CalculatedAt = Now.UtcDateTime
        });
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10, Period = "Suspense", BagType = "Suspense", PendingBalance = -3m,
            SuspenseDays = 3m, IsCurrent = true, CalculatedAt = Now.UtcDateTime
        });
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Compensacion, Bag = VacationMovementBag.Legales,
                Period = "   ", EarningPeriodId = "", Date = new DateOnly(2024, 6, 1), Days = -3m,
                State = VacationMovementState.Vigente, VinculoLaboralId = null, PostingKey = "legacy:suspense:10",
                SourceSystem = VacationMovementSource.Historico, SourceRecordKey = "historic:comp:10",
                CreatedAt = Now.UtcDateTime, CreatedBy = "fixture", Reason = "suspense"
            },
            new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Goce, Bag = null, Period = null,
                Date = new DateOnly(2025, 2, 1), Days = -2m, ReferenceType = VacationMovementReference.Solicitud,
                ReferenceId = 100, State = VacationMovementState.Vigente, VinculoLaboralId = Link,
                EarningPeriodId = "2024-2025", PostingKey = "goce:100", CreatedAt = Now.UtcDateTime,
                CreatedBy = "fixture", Reason = "vacación"
            },
            new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Ajuste, Bag = VacationMovementBag.Legales,
                Period = "2024-2025", EarningPeriodId = "2024-2025", Date = new DateOnly(2024, 6, 1),
                Days = -3m, State = VacationMovementState.Vigente, VinculoLaboralId = Link,
                PostingKey = "opening:evidence:net", SourceSystem = VacationMovementSource.Opening,
                SourceRecordKey = "C4Evidence:Neto", CreatedAt = Now.UtcDateTime,
                CreatedBy = "fixture", Reason = "evidencia neta de apertura"
            },
            new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Ajuste, Bag = VacationMovementBag.Legales,
                Period = " ", EarningPeriodId = null, Date = new DateOnly(2024, 6, 1), Days = -1m,
                State = VacationMovementState.Vigente, VinculoLaboralId = Link,
                PostingKey = "historic:c4-adjustment:1", SourceSystem = VacationMovementSource.Opening,
                SourceRecordKey = "Opening:C4Adjustment:1", CreatedAt = Now.UtcDateTime,
                CreatedBy = "fixture", Reason = "ajuste histórico sin período"
            });
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 100, EmployeeId = 10, StartDate = new DateOnly(2025, 2, 1),
            EndDate = new DateOnly(2025, 2, 2), CalendarDays = 2m, WorkingDays = 2m,
            Status = "Aprobado", EstadoMapeo = VacationRequestMapeoEstado.Mapeada
        });
        db.VacationRequestAssignments.Add(new VacationRequestAssignment
        {
            VacationId = 100, MovementId = 2, Bag = VacationMovementBag.Legales,
            Period = "2024-2025", EarningPeriodId = "2024-2025", VinculoLaboralId = Link,
            Days = 2m, CreatedAt = Now.UtcDateTime
        });
        db.AcuerdosCompra.Add(new AcuerdoCompra
        {
            EmployeeId = 10, PeriodoComprado = "2023-2024", DiasComprados = 4m, EsHistorico = true,
            EstadoContable = EstadoContableHistorico.YaContabilizado, MovementId = null,
            Estado = "Aprobado", CreatedAt = Now.UtcDateTime
        });
        db.ConveniosAcumulacion.Add(new ConvenioAcumulacion
        {
            EmployeeId = 10, PeriodoAcumulado = "2023-2024", DiasAcumulados = 5m, EsHistorico = true,
            EstadoContable = EstadoContableHistorico.SinImpacto, MovementId = null,
            Estado = "Activo", CreatedAt = Now.UtcDateTime
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        service = new VacationManagementService(new TestDbContextFactory(options),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Employee_search_matches_exact_employee_id()
    {
        var matches = await service.SearchEmployeesAsync("10");

        var employee = Assert.Single(matches);
        Assert.Equal(10, employee.EmployeeId);
        Assert.Equal("Ana Pérez", employee.Name);
    }

    [Theory]
    [InlineData("Erick")]
    [InlineData("Erick Escalante")]
    [InlineData("Escalante Villarreal")]
    [InlineData("Erick Villarreal")]
    [InlineData("6887")]
    [InlineData("44556677")]
    [InlineData("  éRiCk   vIlLaRrEaL ")]
    public async Task Employee_search_matches_independent_normalized_tokens(string term)
    {
        db.Employees.Add(new Employee
        {
            EmployeeId = 6887, CompanyId = 2, FullName = "Erick Raul Escalante Villarreal",
            Email = "erick@test.local", DocumentType = "DNI", DocumentNumber = "44556677",
            HireDate = new DateOnly(2020, 1, 1), Status = "activo"
        });
        await db.SaveChangesAsync();

        var matches = await service.SearchEmployeesAsync(term);

        Assert.Contains(matches, employee => employee.EmployeeId == 6887);
    }

    [Fact]
    public async Task Dashboard_does_not_flag_valid_allocations_or_documentary_historical_agreements()
    {
        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());

        var suspenseFinding = Assert.Single(dashboard.Findings, item =>
            item.Type == "Compensación sin atribución" && item.MovementId == 1);
        Assert.Equal("2024-2025", suspenseFinding.Period);
        Assert.Equal("Media", suspenseFinding.Confidence);
        Assert.Contains(dashboard.Findings, item => item.Type == "Ajuste histórico sin período explícito");
        Assert.DoesNotContain(dashboard.Findings, item => item.MovementId == 2
            && item.Type == "Goce sin asignación válida");
        Assert.DoesNotContain(dashboard.Findings, item => item.Id.Contains("ACUERDO:1", StringComparison.Ordinal));
        Assert.DoesNotContain(dashboard.Findings, item => item.Id.Contains("HCONV:1", StringComparison.Ordinal));
        Assert.DoesNotContain(dashboard.Findings, item => item.Type == "Diferencia de corte Buk / histórico");
        Assert.Single(dashboard.Findings, item => item.Type == "Bloqueo operativo confirmado"
                                                  && item.Status == "Bloqueante" && item.AffectsPlanning);
        var caseFile = await service.GetEmployeeCaseAsync(10);
        Assert.Equal(20m, caseFile!.ConsolidatedBalance);
        Assert.Equal(-7m, caseFile.BukBalanceDifference);
    }

    [Fact]
    public async Task Truncas_match_against_earned_vacations_and_keep_available_api_as_reference_only()
    {
        var employee = await db.Employees.SingleAsync(row => row.EmployeeId == 10);
        employee.SaldoActualBuk = 10.83m;
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 10, PeriodStartDate = new DateOnly(2026, 1, 1), EarnedDays = 9.33m,
            IsProportional = true, SyncedAt = Now.UtcDateTime
        });
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 10, Type = VacationMovementType.Truncas, Bag = VacationMovementBag.Truncas,
            Period = "2026-2027", EarningPeriodId = "2026-2027", VinculoLaboralId = Link,
            Date = new DateOnly(2026, 12, 1), Days = 9.33m, State = VacationMovementState.Vigente,
            PostingKey = "test:trunca:1", SourceSystem = VacationMovementSource.Buk,
            CreatedBy = "test", CreatedAt = Now.UtcDateTime, Reason = "Trunca sintética"
        });
        await db.SaveChangesAsync();

        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(dashboard.Findings, row => row.Type == "Diferencia de corte Buk / histórico");
        Assert.DoesNotContain(dashboard.Findings, row => row.Type == "Diferencia de truncas devengadas");

        var evidence = await db.PeriodosApiBuk.SingleAsync();
        evidence.EarnedDays = 10.83m;
        await db.SaveChangesAsync();
        dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        var truncaFinding = Assert.Single(dashboard.Findings, row => row.Type == "Diferencia de truncas devengadas");
        Assert.Equal(1.5m, truncaFinding.Days);
        Assert.Equal("Requiere acción", truncaFinding.Status);
    }

    [Fact]
    public async Task Expediente_separa_saldo_contable_reservas_y_disponibilidad_oficial()
    {
        db.VacationRequestAssignments.RemoveRange(db.VacationRequestAssignments);
        db.VacationRequests.RemoveRange(db.VacationRequests);
        db.VacationMovements.RemoveRange(db.VacationMovements);
        db.LedgerFinales.RemoveRange(db.LedgerFinales);
        db.PeriodosApiBuk.RemoveRange(db.PeriodosApiBuk);
        await db.SaveChangesAsync();

        var employee = await db.Employees.SingleAsync(row => row.EmployeeId == 10);
        employee.SaldoActualBuk = 6.92m;
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10, Period = "2026-2027", PeriodStartDate = new DateOnly(2026, 1, 1),
            PeriodEndDate = new DateOnly(2026, 12, 31), MaxUseDate = new DateOnly(2027, 12, 31),
            BagType = VacationLedgerCategory.Legales, EarnedDays = 30m, TakenDays = 7.58m,
            PendingBalance = 22.42m, VinculoLaboralId = Link, EarningPeriodId = "2026-2027",
            IsCurrent = true, CalculatedAt = Now.UtcDateTime
        });
        db.VacationMovements.AddRange(
            new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Devengo, Bag = VacationMovementBag.Legales,
                Period = "2026-2027", EarningPeriodId = "2026-2027", VinculoLaboralId = Link,
                Date = new DateOnly(2026, 1, 1), Days = 30m, State = VacationMovementState.Vigente,
                PostingKey = "test:earned:2026", SourceSystem = VacationMovementSource.Buk,
                CreatedBy = "test", CreatedAt = Now.UtcDateTime, Reason = "Devengo"
            },
            new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
                Period = "2026-2027", EarningPeriodId = "2026-2027", VinculoLaboralId = Link,
                Date = new DateOnly(2026, 3, 1), Days = -7.58m, State = VacationMovementState.Vigente,
                PostingKey = "test:goce:2026", SourceSystem = VacationMovementSource.Buk,
                CreatedBy = "test", CreatedAt = Now.UtcDateTime, Reason = "Goce"
            });
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 10, PeriodStartDate = new DateOnly(2026, 1, 1), EarnedDays = 30m,
            IsProportional = false, SyncedAt = Now.UtcDateTime
        });
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = 220, EmployeeId = 10, StartDate = new DateOnly(2027, 2, 1),
            EndDate = new DateOnly(2027, 2, 17), CalendarDays = 17m, WorkingDays = 17m,
            Status = "approved", RequiereAuditoria = false
        });
        await db.SaveChangesAsync();

        var caseFile = await service.GetEmployeeCaseAsync(10);
        Assert.NotNull(caseFile);
        Assert.Equal(22.42m, caseFile!.ConsolidatedBalance);
        Assert.Equal(17m, caseFile.ReservedDays);
        Assert.Equal(5.42m, caseFile.AvailableAfterReservations);
        Assert.Equal(15.5m, caseFile.BukBalanceDifference);
    }

    [Fact]
    public async Task Historico_contable_correcto_no_se_vuelve_incidencia_por_vacations_available()
    {
        var employee = new Employee
        {
            EmployeeId = 11, CompanyId = 2, FullName = "Histórico sintético", Email = "hist@test.local",
            HireDate = new DateOnly(2010, 1, 1), Status = "activo", SaldoActualBuk = 63.25m,
            SaldosBukSyncAt = Now.UtcDateTime
        };
        db.Employees.Add(employee);
        const string period = "2018-2019";
        const string link = "BUK:11:2010-01-01";
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 11, Period = period, PeriodStartDate = new DateOnly(2018, 1, 1),
            PeriodEndDate = new DateOnly(2018, 12, 31), BagType = VacationLedgerCategory.Legales,
            EarnedDays = 238.75m, TakenDays = 132m, CompensatedDays = 15m,
            PendingBalance = 91.75m, VinculoLaboralId = link, EarningPeriodId = period,
            IsCurrent = true, CalculatedAt = Now.UtcDateTime
        });
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 11, PeriodStartDate = new DateOnly(2018, 1, 1), EarnedDays = 238.75m,
            IsProportional = false, SyncedAt = Now.UtcDateTime
        });
        db.VacationMovements.AddRange(
            HistoricalMovement(11, VacationMovementType.Devengo, 238.75m, period, link, "hist-earned"),
            HistoricalMovement(11, VacationMovementType.Goce, -132m, period, link, "hist-goce"),
            HistoricalMovement(11, VacationMovementType.Compensacion, -15m, period, link, "hist-comp"));
        await db.SaveChangesAsync();

        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == 11
            && row.Type is "Diferencia de derecho adquirido" or "Diferencia de corte Buk / histórico");
        var caseFile = await service.GetEmployeeCaseAsync(11);
        Assert.Equal(91.75m, caseFile!.ConsolidatedBalance);
        Assert.Equal(28.5m, caseFile.BukBalanceDifference);
    }

    [Fact]
    public async Task Colaborador_inactivo_sale_de_la_cola_pero_conserva_su_expediente()
    {
        db.Employees.Add(new Employee
        {
            EmployeeId = 12, CompanyId = 2, FullName = "Inactivo sintético", Email = "inactive@test.local",
            HireDate = new DateOnly(2018, 1, 1), Status = "inactivo", SaldoActualBuk = 42m,
            SaldosBukSyncAt = null
        });
        var inactiveMovement = HistoricalMovement(12, VacationMovementType.Compensacion, -2m,
            "2023-2024", "BUK:12:2018-01-01", "inactive-comp");
        inactiveMovement.PostingKey = null;
        db.VacationMovements.Add(inactiveMovement);
        await db.SaveChangesAsync();

        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == 12);
        var caseFile = await service.GetEmployeeCaseAsync(12);
        Assert.NotNull(caseFile);
        Assert.Contains(caseFile!.Movements, row => row.SourceRecordKey == "inactive-comp");
        Assert.All(caseFile.Findings, row => Assert.Equal("Observación", row.Status));
    }

    [Fact]
    public async Task Evidencia_de_origen_insuficiente_permanece_en_revision_sin_fingir_un_bloqueo()
    {
        var movement = HistoricalMovement(10, VacationMovementType.Compensacion, -1m,
            "2023-2024", Link, "traceability-review");
        movement.PostingKey = null;
        db.VacationMovements.Add(movement);
        await db.SaveChangesAsync();

        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        var finding = Assert.Single(dashboard.Findings, row => row.Type == "Trazabilidad incompleta"
            && row.MovementId == movement.Id);
        Assert.Equal("En revisión", finding.Status);
        Assert.False(finding.AffectsPlanning);
    }

    [Fact]
    public async Task Dashboard_reusa_snapshot_y_lo_invalida_con_cambios_de_colaborador_o_fuente()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var signal = new Ibr.Infrastructure.Integrations.FunctionalCacheRefreshSignal(cache);
        var cachedService = new VacationManagementService(new TestDbContextFactory(options),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard(), signal,
            dashboardCache: cache);
        var query = new VacationManagementDashboardQuery();
        var uncachedInitial = await service.GetDashboardAsync(query);
        var initial = await cachedService.GetDashboardAsync(query);
        AssertDashboardEquivalent(uncachedInitial, initial);
        var originalName = initial.Findings.First().EmployeeName;

        var pageQuery = query with { Page = 2 };
        AssertDashboardEquivalent(await service.GetDashboardAsync(pageQuery),
            await cachedService.GetDashboardAsync(pageQuery));
        var categoryQuery = query with { Type = "Trazabilidad incompleta" };
        AssertDashboardEquivalent(await service.GetDashboardAsync(categoryQuery),
            await cachedService.GetDashboardAsync(categoryQuery));

        var employee = await db.Employees.SingleAsync(row => row.EmployeeId == 10);
        employee.FullName = "Ana actualizada";
        await db.SaveChangesAsync();
        var cached = await cachedService.GetDashboardAsync(new VacationManagementDashboardQuery(Page: 1));
        Assert.Contains(cached.Findings, row => row.EmployeeName == originalName);

        signal.NotifyEmployeeChanged(10);
        var afterEmployeeChange = await cachedService.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.Contains(afterEmployeeChange.Findings, row => row.EmployeeName == "Ana actualizada");

        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 10, PeriodStartDate = new DateOnly(2024, 1, 1), EarnedDays = 29m,
            SyncedAt = Now.UtcDateTime
        });
        await db.SaveChangesAsync();
        var beforeBukSignal = await cachedService.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(beforeBukSignal.Findings, row => row.Type == "Diferencia de derecho adquirido");
        signal.NotifyRefreshed();
        var afterBukSignal = await cachedService.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.Contains(afterBukSignal.Findings, row => row.Type == "Diferencia de derecho adquirido");
    }

    private static void AssertDashboardEquivalent(
        VacationManagementDashboardDto expected,
        VacationManagementDashboardDto actual)
    {
        Assert.Equal(expected.EmployeesPending, actual.EmployeesPending);
        Assert.Equal(expected.CriticalFindings, actual.CriticalFindings);
        Assert.Equal(expected.PendingAttributions, actual.PendingAttributions);
        Assert.Equal(expected.PendingPurchases, actual.PendingPurchases);
        Assert.Equal(expected.PlanningImpacts, actual.PlanningImpacts);
        Assert.Equal(expected.Total, actual.Total);
        Assert.Equal(expected.Areas, actual.Areas);
        Assert.Equal(FindingFingerprint(expected.Findings), FindingFingerprint(actual.Findings));
        Assert.Equal(FindingFingerprint(expected.Resolved), FindingFingerprint(actual.Resolved));
    }

    private static string[] FindingFingerprint(IEnumerable<VacationManagementFindingDto> findings) =>
        findings.Select(row => string.Join('\u001f', row.Id, row.EmployeeId, row.Type, row.Severity,
            row.Confidence, row.Status, row.Title, row.Detail, row.Recommendation, row.Period,
            row.Days, row.AffectsPlanning, row.MovementId, string.Join(',', row.RelatedMovementIds)))
            .ToArray();

    [Fact]
    public async Task Excepcion_de_indicadores_aparece_en_el_expediente_de_remuneraciones()
    {
        db.IndicatorCaptureExceptions.Add(new IndicatorCaptureException
        {
            Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
            CapturaVersion = 1, EmployeeId = 10, TipoExcepcion = "IdentidadPendiente",
            Estado = "Indeterminada", Motivo = "obligacion_en_horizonte_indeterminable",
            DiasConocidos = null, DiasIndeterminados = true,
            NeedKey = "clave-demo", DetectadoEnUtc = Now.UtcDateTime
        });
        await db.SaveChangesAsync();

        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        var finding = Assert.Single(dashboard.Findings, item =>
            item.Type == "Necesidad vacacional indeterminada");
        Assert.Equal(10, finding.EmployeeId);
        Assert.Equal("En revisión", finding.Status);
        Assert.False(finding.AffectsPlanning);
        Assert.Null(finding.Days);

        var caseFile = await service.GetEmployeeCaseAsync(10);
        Assert.Contains(caseFile!.Findings, item => item.Type == "Necesidad vacacional indeterminada");
    }

    [Fact]
    public async Task Buk_rights_difference_is_recommended_and_changed_evidence_invalidates_simulation()
    {
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 10, PeriodStartDate = new DateOnly(2025, 1, 1),
            PeriodEndDate = new DateOnly(2025, 12, 31), EarnedDays = 29.4167m,
            IsProportional = false, SyncedAt = Now.UtcDateTime
        });
        await db.SaveChangesAsync();

        var dashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.Contains(dashboard.Findings, item => item.EmployeeId == 10
            && item.Type == "Diferencia de derecho adquirido" && item.Period == "2025-2026");

        var input = new VacationRightAdjustmentInput(10, "2025-2026", 29.4167m, Link,
            "2025-2026", "Buk API · devengo 2025", "Corrección sustentada", "rrhh@test.local", string.Empty);
        var simulation = await service.SimulateRightAdjustmentAsync(input);
        Assert.True(simulation.CanApply);
        Assert.Equal(29.4167m, simulation.TargetEarnedDays);
        Assert.Equal(simulation.GlobalBefore + simulation.DeltaDays, simulation.GlobalAfter);
        Assert.Equal(64, simulation.SimulationKey.Length);

        var bukRow = await db.PeriodosApiBuk.SingleAsync();
        bukRow.EarnedDays = 28m;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyRightAdjustmentAsync(
            input with { SimulationKey = simulation.SimulationKey }));
        var applyService = new VacationLedgerRegularizationApplyService(
            new TestDbContextFactory(options), new VacationLedgerRegularizationSimulationService(new TestDbContextFactory(options)),
            new AllowAllWriteGuard(), new FixedClock(Now));
        var staleTarget = new VacationRegularizationRightTarget("2025-2026", 29.4167m, Link,
            "2025-2026", true, true, BukEvidenceKey: simulation.BukEvidenceKey);
        await Assert.ThrowsAsync<InvalidOperationException>(() => applyService.ExecuteAsync(
            new VacationLedgerRegularizationApplyCommand(10, [staleTarget], [], DryRun: false,
                CandidateApproved: true, ApprovedSimulationKey: simulation.SimulationKey, Actor: "rrhh@test.local")
            { AuditRightAdjustment = true, EvidenceReference = "Buk", Justification = "Corrección" }));
        Assert.DoesNotContain(await db.VacationMovements.ToListAsync(), row =>
            row.PostingKey?.StartsWith("RegularizeRight:", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Derecho_Opening_en_bolsa_vencida_no_genera_hallazgo_ni_simula_duplicado()
    {
        await using var isolatedConnection = new SqliteConnection("Data Source=:memory:");
        await isolatedConnection.OpenAsync();
        isolatedConnection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        isolatedConnection.CreateFunction("getdate", () => Now.UtcDateTime);
        var isolatedOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(isolatedConnection).Options;
        await using (var isolatedDb = new IbrDbContext(isolatedOptions))
        {
            await isolatedDb.Database.EnsureCreatedAsync();
            isolatedDb.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            isolatedDb.Employees.Add(new Employee
            {
                EmployeeId = 91, CompanyId = 2, FullName = "Apertura histórica", Email = "opening@test.local",
                HireDate = new DateOnly(2020, 1, 1), Status = "activo"
            });
            isolatedDb.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = 91, VacationDefinitionId = 8,
                PeriodStartDate = new DateOnly(2024, 1, 1), PeriodEndDate = new DateOnly(2024, 12, 31),
                EarnedDays = 30m, SyncedAt = Now.UtcDateTime
            });
            isolatedDb.VacationDefinitions.Add(new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" });
            isolatedDb.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = 91, Type = VacationMovementType.Ajuste,
                Bag = VacationMovementBag.LegalesVencidas, Period = "2024-2025",
                EarningPeriodId = "2024-2025", VinculoLaboralId = "BUK:91:2020-01-01",
                Date = new DateOnly(2024, 1, 1), Days = 30m,
                ReferenceType = VacationMovementReference.Apertura, SourceRecordKey = VacationOpeningComponent.Derechos,
                State = VacationMovementState.Vigente, PostingKey = "opening:rights:91",
                SourceSystem = VacationMovementSource.Opening, CreatedAt = Now.UtcDateTime,
            });
            isolatedDb.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 91, Period = "2024-2025", BagType = VacationLedgerCategory.LegalesVencidas,
                EarnedDays = 30m, PendingBalance = 30m, IsCurrent = true,
                VinculoLaboralId = "BUK:91:2020-01-01", EarningPeriodId = "2024-2025",
                CalculatedAt = Now.UtcDateTime,
            });
            await isolatedDb.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(isolatedOptions);
        var management = new VacationManagementService(factory, new FixedClock(Now),
            new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await management.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == 91
            && row.Type == "Diferencia de derecho adquirido");

        var simulation = await management.SimulateRightAdjustmentAsync(new VacationRightAdjustmentInput(
            91, "2024-2025", 30m, "BUK:91:2020-01-01", "2024-2025",
            "Buk earned_vacations", "Derecho ya reconocido en apertura", "rrhh@test.local", string.Empty));
        Assert.False(simulation.CanApply);
        Assert.Equal(30m, simulation.CurrentEarnedDays);
        Assert.Equal(0m, simulation.DeltaDays);
    }

    [Fact]
    public async Task Derechos_historicos_resuelven_periodo_con_dia_desplazado_y_definiciones_multiples()
    {
        await using var isolatedConnection = new SqliteConnection("Data Source=:memory:");
        await isolatedConnection.OpenAsync();
        isolatedConnection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        isolatedConnection.CreateFunction("getdate", () => Now.UtcDateTime);
        var isolatedOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(isolatedConnection).Options;
        await using (var isolatedDb = new IbrDbContext(isolatedOptions))
        {
            await isolatedDb.Database.EnsureCreatedAsync();
            isolatedDb.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            isolatedDb.Employees.Add(new Employee
            {
                EmployeeId = 92, CompanyId = 2, FullName = "Período contractual histórico", Email = "period@test.local",
                HireDate = new DateOnly(2020, 1, 1), Status = "activo"
            });
            isolatedDb.VacationDefinitions.AddRange(
                new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" },
                new VacationDefinition { DefinitionId = 12, Code = "legal-partial", Name = "Legales jornada parcial" });
            isolatedDb.PeriodosApiBuk.AddRange(
                BukLegalEvidence(92, 8, 15m),
                BukLegalEvidence(92, 12, 15m));
            isolatedDb.VacationMovements.AddRange(
                OpeningRight(92, "2024-2025", 30m),
                new VacationMovement
                {
                    EmployeeId = 92, Type = VacationMovementType.Ajuste, Bag = VacationMovementBag.LegalesVencidas,
                    Period = "2024-2025", EarningPeriodId = "2024-2025", VinculoLaboralId = "BUK:92:2020-01-01",
                    Date = new DateOnly(2024, 1, 1), Days = -30m,
                    ReferenceType = VacationMovementReference.Apertura, SourceRecordKey = VacationOpeningComponent.GoceSolicitud,
                    State = VacationMovementState.Vigente, PostingKey = "opening:goce:92",
                    SourceSystem = VacationMovementSource.Opening, CreatedAt = Now.UtcDateTime,
                });
            isolatedDb.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 92, Period = "2024-2025", PeriodStartDate = new DateOnly(2024, 1, 1),
                PeriodEndDate = new DateOnly(2024, 12, 31), BagType = VacationLedgerCategory.LegalesVencidas,
                EarnedDays = 30m, TakenDays = 30m, PendingBalance = 0m, IsCurrent = true,
                VinculoLaboralId = "BUK:92:2020-01-01", EarningPeriodId = "2024-2025",
                CalculatedAt = Now.UtcDateTime,
            });
            await isolatedDb.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(isolatedOptions);
        var management = new VacationManagementService(factory, new FixedClock(Now),
            new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await management.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == 92
            && row.Type == "Diferencia de derecho adquirido");

        var simulation = await management.SimulateRightAdjustmentAsync(new VacationRightAdjustmentInput(
            92, "2024-2025", 30m, "BUK:92:2020-01-01", "2024-2025",
            "Buk earned_vacations IDs 8/12", "Validar apertura histórica ya consumida", "rrhh@test.local", string.Empty));
        Assert.False(simulation.CanApply);
        Assert.Equal(30m, simulation.CurrentEarnedDays);
        Assert.Equal(30m, simulation.TargetEarnedDays);
        Assert.Equal(0m, simulation.DeltaDays);
    }

    [Fact]
    public async Task Dashboard_no_reporta_apertura_vencida_totalmente_gozada_con_goce_macro()
    {
        await using var isolatedConnection = new SqliteConnection("Data Source=:memory:");
        await isolatedConnection.OpenAsync();
        isolatedConnection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        isolatedConnection.CreateFunction("getdate", () => Now.UtcDateTime);
        var isolatedOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(isolatedConnection).Options;
        await using (var isolatedDb = new IbrDbContext(isolatedOptions))
        {
            await isolatedDb.Database.EnsureCreatedAsync();
            isolatedDb.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            isolatedDb.Employees.Add(new Employee
            {
                EmployeeId = 94, CompanyId = 2, FullName = "Apertura vencida gozada",
                Email = "apertura94@test.local", DocumentType = "DNI", DocumentNumber = "94",
                HireDate = new DateOnly(2020, 1, 1), Status = "activo"
            });
            isolatedDb.VacationDefinitions.AddRange(
                new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" },
                new VacationDefinition { DefinitionId = 12, Code = "legal-partial", Name = "Legales jornada parcial" });
            isolatedDb.PeriodosApiBuk.AddRange(
                BukLegalEvidence(94, 8, 15m),
                BukLegalEvidence(94, 12, 15m));
            isolatedDb.VacationMovements.AddRange(
                OpeningRight(94, "2023-2024", 30m, VacationMovementBag.Legales),
                new VacationMovement
                {
                    EmployeeId = 94, Type = VacationMovementType.Ajuste,
                    Bag = VacationMovementBag.LegalesVencidas,
                    Period = "2023-2024", EarningPeriodId = "2023-2024",
                    VinculoLaboralId = "BUK:94:2020-01-01", Date = new DateOnly(2023, 12, 31),
                    Days = -30m, ReferenceType = VacationMovementReference.Apertura,
                    SourceRecordKey = VacationOpeningComponent.GoceMacro,
                    State = VacationMovementState.Vigente, PostingKey = "opening:goce-macro:94",
                    SourceSystem = VacationMovementSource.Opening, OpeningRunId = 1,
                    Confidence = "Alta", ReviewState = "Aprobado", CreatedAt = Now.UtcDateTime
                });
            isolatedDb.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 94, Period = "2023-2024", PeriodStartDate = new DateOnly(2023, 12, 31),
                PeriodEndDate = new DateOnly(2024, 12, 30), BagType = VacationLedgerCategory.LegalesVencidas,
                EarnedDays = 30m, TakenDays = 30m, PendingBalance = 0m, IsCurrent = true,
                VinculoLaboralId = "BUK:94:2020-01-01", EarningPeriodId = "2023-2024",
                CalculatedAt = Now.UtcDateTime
            });
            await isolatedDb.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(isolatedOptions);
        var management = new VacationManagementService(factory, new FixedClock(Now),
            new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await management.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.True(dashboard.Findings.All(row => row.EmployeeId != 94
            || row.Type != "Diferencia de derecho adquirido"),
            string.Join(" | ", dashboard.Findings.Where(row => row.EmployeeId == 94)
                .Select(row => $"{row.Type}: {row.Detail}")));

        var simulation = await management.SimulateRightAdjustmentAsync(new VacationRightAdjustmentInput(
            94, "2024-2025", 30m, "BUK:94:2020-01-01", "2024-2025",
            "Buk earned_vacations IDs 8/12", "Apertura vencida ya gozada", "rrhh@test.local", string.Empty));
        Assert.False(simulation.CanApply, simulation.Detail);
        Assert.Equal(30m, simulation.CurrentEarnedDays);
        Assert.Equal(0m, simulation.DeltaDays);
    }

    [Fact]
    public async Task Dashboard_no_trata_periodos_historicos_sin_ledger_como_derechos_cero()
    {
        await using var isolatedConnection = new SqliteConnection("Data Source=:memory:");
        await isolatedConnection.OpenAsync();
        isolatedConnection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        isolatedConnection.CreateFunction("getdate", () => Now.UtcDateTime);
        var isolatedOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(isolatedConnection).Options;
        const string link = "BUK:95:2013-01-01";
        await using (var isolatedDb = new IbrDbContext(isolatedOptions))
        {
            await isolatedDb.Database.EnsureCreatedAsync();
            isolatedDb.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            isolatedDb.Employees.Add(new Employee
            {
                EmployeeId = 95, CompanyId = 2, FullName = "Histórico sin snapshot",
                Email = "historico95@test.local", DocumentType = "DNI", DocumentNumber = "95",
                HireDate = new DateOnly(2013, 1, 1), Status = "activo"
            });
            isolatedDb.VacationDefinitions.AddRange(
                new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" },
                new VacationDefinition { DefinitionId = 12, Code = "legal-partial", Name = "Legales jornada parcial" });
            for (var year = 2013; year <= 2024; year++)
            {
                foreach (var definitionId in new[] { 8, 12 })
                {
                    isolatedDb.PeriodosApiBuk.Add(new VacationApiBuk
                    {
                        EmployeeId = 95, VacationDefinitionId = definitionId,
                        PeriodStartDate = new DateOnly(year, 12, 31),
                        PeriodEndDate = new DateOnly(year + 1, 12, 30),
                        EarnedDays = 15m, IsProportional = false, Compensated = false,
                        SyncedAt = Now.UtcDateTime
                    });
                }
            }
            isolatedDb.VacationMovements.AddRange(
                new VacationMovement
                {
                    EmployeeId = 95, Type = VacationMovementType.Ajuste,
                    Bag = VacationMovementBag.LegalesVencidas,
                    Period = "2024-2025", EarningPeriodId = "2024-2025",
                    VinculoLaboralId = link, Date = new DateOnly(2024, 1, 1), Days = 30m,
                    ReferenceType = VacationMovementReference.Apertura,
                    SourceRecordKey = VacationOpeningComponent.Derechos,
                    State = VacationMovementState.Vigente, PostingKey = "opening:rights:95",
                    SourceSystem = VacationMovementSource.Opening, OpeningRunId = 1,
                    Confidence = "Alta", ReviewState = "Aprobado", CreatedAt = Now.UtcDateTime
                },
                new VacationMovement
                {
                    EmployeeId = 95, Type = VacationMovementType.Ajuste,
                    Bag = VacationMovementBag.LegalesVencidas,
                    Period = "2024-2025", EarningPeriodId = "2024-2025",
                    VinculoLaboralId = link, Date = new DateOnly(2024, 1, 1), Days = -30m,
                    ReferenceType = VacationMovementReference.Apertura,
                    SourceRecordKey = VacationOpeningComponent.GoceMacro,
                    State = VacationMovementState.Vigente, PostingKey = "opening:goce:95",
                    SourceSystem = VacationMovementSource.Opening, OpeningRunId = 1,
                    Confidence = "Alta", ReviewState = "Aprobado", CreatedAt = Now.UtcDateTime
                });
            isolatedDb.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 95, Period = "2024-2025", PeriodStartDate = new DateOnly(2024, 1, 1),
                PeriodEndDate = new DateOnly(2024, 12, 31), BagType = VacationLedgerCategory.LegalesVencidas,
                EarnedDays = 30m, TakenDays = 30m, PendingBalance = 0m, IsCurrent = true,
                VinculoLaboralId = link, EarningPeriodId = "2024-2025",
                CalculatedAt = Now.UtcDateTime
            });
            await isolatedDb.SaveChangesAsync();
        }

        var management = new VacationManagementService(new TestDbContextFactory(isolatedOptions),
            new FixedClock(Now), new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var dashboard = await management.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(dashboard.Findings, row => row.EmployeeId == 95
            && row.Type == "Diferencia de derecho adquirido");
    }

    [Fact]
    public async Task Confirmacion_revalida_evidencia_Buk_desplazada_y_agregada_por_definicion()
    {
        await using var isolatedConnection = new SqliteConnection("Data Source=:memory:");
        await isolatedConnection.OpenAsync();
        isolatedConnection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        isolatedConnection.CreateFunction("getdate", () => Now.UtcDateTime);
        var isolatedOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(isolatedConnection).Options;
        await using (var isolatedDb = new IbrDbContext(isolatedOptions))
        {
            await isolatedDb.Database.EnsureCreatedAsync();
            isolatedDb.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            isolatedDb.Employees.Add(new Employee
            {
                EmployeeId = 93, CompanyId = 2, FullName = "Confirmación histórica", Email = "confirm@test.local",
                HireDate = new DateOnly(2020, 1, 1), Status = "activo"
            });
            isolatedDb.VacationDefinitions.AddRange(
                new VacationDefinition { DefinitionId = 8, Code = "legal", Name = "Legales" },
                new VacationDefinition { DefinitionId = 12, Code = "legal-partial", Name = "Legales jornada parcial" });
            isolatedDb.PeriodosApiBuk.AddRange(BukLegalEvidence(93, 8, 15m), BukLegalEvidence(93, 12, 15m));
            isolatedDb.VacationMovements.AddRange(
                OpeningRight(93, "2024-2025", 29m),
                new VacationMovement
                {
                    EmployeeId = 93, Type = VacationMovementType.Ajuste, Bag = VacationMovementBag.LegalesVencidas,
                    Period = "2024-2025", EarningPeriodId = "2024-2025", VinculoLaboralId = "BUK:93:2020-01-01",
                    Date = new DateOnly(2024, 1, 1), Days = -29m,
                    ReferenceType = VacationMovementReference.Apertura, SourceRecordKey = VacationOpeningComponent.GoceSolicitud,
                    State = VacationMovementState.Vigente, PostingKey = "opening:goce:93",
                    SourceSystem = VacationMovementSource.Opening, CreatedAt = Now.UtcDateTime,
                });
            isolatedDb.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = 93, Period = "2024-2025", PeriodStartDate = new DateOnly(2024, 1, 1),
                PeriodEndDate = new DateOnly(2024, 12, 31), BagType = VacationLedgerCategory.LegalesVencidas,
                EarnedDays = 29m, TakenDays = 29m, PendingBalance = 0m, IsCurrent = true,
                VinculoLaboralId = "BUK:93:2020-01-01", EarningPeriodId = "2024-2025",
                CalculatedAt = Now.UtcDateTime,
            });
            await isolatedDb.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(isolatedOptions);
        var management = new VacationManagementService(factory, new FixedClock(Now),
            new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var input = new VacationRightAdjustmentInput(93, "2024-2025", 30m,
            "BUK:93:2020-01-01", "2024-2025", "Buk API definitions 8/12",
            "Derecho contractual validado", "rrhh@test.local", string.Empty);
        var simulation = await management.SimulateRightAdjustmentAsync(input);
        Assert.True(simulation.CanApply, simulation.Detail);
        Assert.Equal(1m, simulation.DeltaDays);

        var result = await management.ApplyRightAdjustmentAsync(input with { SimulationKey = simulation.SimulationKey });

        Assert.True(result.Applied, result.Message);
        Assert.True(result.Verified, result.Message);
    }

    private static VacationApiBuk BukLegalEvidence(int employeeId, int definitionId, decimal days) => new()
    {
        EmployeeId = employeeId, VacationDefinitionId = definitionId,
        PeriodStartDate = new DateOnly(2023, 12, 31), PeriodEndDate = new DateOnly(2024, 12, 30),
        EarnedDays = days, IsProportional = false, Compensated = false, SyncedAt = Now.UtcDateTime,
    };

    private static VacationMovement OpeningRight(int employeeId, string period, decimal days,
        string bag = VacationMovementBag.LegalesVencidas) => new()
    {
        EmployeeId = employeeId, Type = VacationMovementType.Ajuste, Bag = bag,
        Period = period, EarningPeriodId = period, VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        Date = new DateOnly(2024, 1, 1), Days = days,
        ReferenceType = VacationMovementReference.Apertura, SourceRecordKey = VacationOpeningComponent.Derechos,
        State = VacationMovementState.Vigente, PostingKey = $"opening:rights:{employeeId}",
        SourceSystem = VacationMovementSource.Opening, Confidence = "Alta", ReviewState = "Aprobado",
        CreatedAt = Now.UtcDateTime,
    };

    [Fact]
    public async Task Truncas_con_cortes_distintos_no_son_incidencia_hasta_homologar_la_observacion_Buk()
    {
        db.VacationDefinitions.Add(new VacationDefinition { DefinitionId = 8, Code = "proportional", Name = "Truncas" });
        db.PeriodosApiBuk.Add(new VacationApiBuk
        {
            EmployeeId = 10, VacationDefinitionId = 8,
            PeriodStartDate = new DateOnly(2026, 1, 1), PeriodEndDate = new DateOnly(2026, 12, 31),
            EarnedDays = 24.5m, IsProportional = true,
            SyncedAt = Now.AddDays(-4).UtcDateTime,
        });
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 10, Type = VacationMovementType.Truncas, Bag = VacationMovementBag.Truncas,
            Period = "2026-2027", EarningPeriodId = "2026-2027", VinculoLaboralId = Link,
            Date = new DateOnly(2026, 12, 11), Days = 24.1667m,
            State = VacationMovementState.Vigente, PostingKey = "truncas:current-cut",
            CreatedAt = Now.UtcDateTime,
        });
        await db.SaveChangesAsync();

        var staleCutDashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.DoesNotContain(staleCutDashboard.Findings, row => row.EmployeeId == 10
            && row.Type == "Diferencia de truncas devengadas");

        var evidence = await db.PeriodosApiBuk.SingleAsync(row => row.IsProportional);
        evidence.SyncedAt = Now.UtcDateTime;
        await db.SaveChangesAsync();
        var sameCutDashboard = await service.GetDashboardAsync(new VacationManagementDashboardQuery());
        Assert.Contains(sameCutDashboard.Findings, row => row.EmployeeId == 10
            && row.Type == "Diferencia de truncas devengadas");
    }

    [Fact]
    public async Task Right_adjustment_writes_audited_movement_and_verifies_official_reader()
    {
        await using var isolatedConnection = new SqliteConnection("Data Source=:memory:");
        await isolatedConnection.OpenAsync();
        isolatedConnection.CreateFunction("sysutcdatetime", () => Now.UtcDateTime);
        isolatedConnection.CreateFunction("getdate", () => Now.UtcDateTime);
        var isolatedOptions = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(isolatedConnection).Options;
        await using (var isolatedDb = new IbrDbContext(isolatedOptions))
        {
            await isolatedDb.Database.EnsureCreatedAsync();
            isolatedDb.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
            isolatedDb.Employees.Add(new Employee
            {
                EmployeeId = 90, CompanyId = 2, FullName = "Prueba Fase 3", Email = "fase3@test.local",
                HireDate = new DateOnly(2020, 1, 1), Status = "activo"
            });
            isolatedDb.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = 90, PeriodStartDate = new DateOnly(2025, 1, 1),
                PeriodEndDate = new DateOnly(2025, 12, 31), EarnedDays = 30m,
                IsProportional = false, SyncedAt = Now.UtcDateTime
            });
            isolatedDb.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = 90, Type = VacationMovementType.Devengo, Bag = VacationMovementBag.Legales,
                Period = "2025-2026", EarningPeriodId = "2025-2026", VinculoLaboralId = "BUK:90:2020-01-01",
                Date = new DateOnly(2025, 12, 31), Days = 32m, ReferenceType = VacationMovementReference.Manual,
                State = VacationMovementState.Vigente, PostingKey = "fase3:derecho:original",
                CreatedAt = Now.UtcDateTime, CreatedBy = "fixture"
            });
            await isolatedDb.SaveChangesAsync();
        }
        var factory = new TestDbContextFactory(isolatedOptions);
        var management = new VacationManagementService(factory, new FixedClock(Now),
            new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
        var input = new VacationRightAdjustmentInput(90, "2025-2026", 30m, "BUK:90:2020-01-01",
            "2025-2026", "Buk ApiPeriodoID 1", "Devengo validado", "rrhh@test.local", string.Empty);
        var simulation = await management.SimulateRightAdjustmentAsync(input);
        Assert.True(simulation.CanApply, simulation.Detail);

        var result = await management.ApplyRightAdjustmentAsync(input with { SimulationKey = simulation.SimulationKey });
        Assert.True(result.Applied, result.Message);
        Assert.True(result.Verified, result.Message);
        await using var check = new IbrDbContext(isolatedOptions);
        var movement = await check.VacationMovements.SingleAsync(row => row.PostingKey!.StartsWith("RegularizeRight:"));
        Assert.Equal(-2m, movement.Days);
        Assert.Equal(VacationMovementType.Ajuste, movement.Type);
        Assert.Contains("Buk ApiPeriodoID", movement.Reason, StringComparison.Ordinal);
        Assert.Contains("Devengo validado", movement.Reason, StringComparison.Ordinal);
        var audit = await check.HistoricalIncorporationAudits.SingleAsync();
        Assert.Equal("REG_DERECHO", audit.Action);
        Assert.Equal(90, audit.EmployeeId);
        Assert.Equal("2025-2026", audit.Period);
        Assert.Equal(30m, await check.VacationMovements.Where(row => row.EmployeeId == 90
            && row.Bag == VacationMovementBag.Legales && row.Period == "2025-2026"
            && row.State == VacationMovementState.Vigente).SumAsync(row => row.Days));
    }

    [Fact]
    public async Task Historical_attribution_checks_original_date_and_never_targets_expired_bag()
    {
        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Compensación histórica acreditada", "EXP-VENCIDA-10", "rrhh@test.local", string.Empty)
        {
            C4EvidenceMovementId = 3
        };
        var simulation = await service.SimulateAttributionAsync(input);
        Assert.True(simulation.CanApply, simulation.Detail);
        Assert.Equal(17m, simulation.PeriodAfter);
        Assert.Equal(simulation.GlobalBefore, simulation.GlobalAfter);
        var source = await db.VacationMovements.SingleAsync(row => row.Id == 1);
        source.Date = new DateOnly(2026, 1, 1);
        await db.SaveChangesAsync();
        var afterExpiry = await service.SimulateAttributionAsync(input);
        Assert.False(afterExpiry.CanApply);
        Assert.Contains("vencimiento", afterExpiry.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(await db.VacationMovements.ToListAsync(), row =>
            row.PostingKey == "Remuneraciones:AtribucionSuspense:1");
    }

    [Fact]
    public async Task Simulation_uses_hire_date_resolver_without_employee_period_row_and_keeps_global_balance()
    {
        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Evidencia revisada", "EXP-2026-01", "usuario@test.local", "");

        var ambiguous = await service.SimulateAttributionAsync(input);
        Assert.False(ambiguous.CanApply);
        Assert.Contains(ambiguous.C4EvidenceMovementOptions, option => option.MovementId == 3);

        input = input with { C4EvidenceMovementId = 3, CreateHistoricalPurchaseAgreement = true };

        var simulation = await service.SimulateAttributionAsync(input);

        Assert.True(simulation.CanApply, simulation.Detail);
        Assert.Equal(17m, simulation.GlobalBefore);
        Assert.Equal(simulation.GlobalBefore, simulation.GlobalAfter);
        Assert.Equal(20m, simulation.PeriodBefore);
        Assert.Equal(17m, simulation.PeriodAfter);
        Assert.Equal(3m, simulation.SuspenseBefore);
        Assert.Equal(0m, simulation.SuspenseAfter);
        Assert.Contains("2024-2025", simulation.PeriodOptions);

        var changedEvidence = input with
        {
            EvidenceReference = "EXP-OTRO",
            SimulationKey = simulation.SimulationKey
        };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ApplyAttributionAsync(changedEvidence));

        var unresolvedC4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "historic:c4-adjustment:1");
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = unresolvedC4.EmployeeId, Type = unresolvedC4.Type, Bag = unresolvedC4.Bag,
            Period = unresolvedC4.Period, EarningPeriodId = unresolvedC4.EarningPeriodId,
            VinculoLaboralId = unresolvedC4.VinculoLaboralId, Date = DateOnly.FromDateTime(Now.UtcDateTime),
            Days = -unresolvedC4.Days, ReferenceType = unresolvedC4.ReferenceType,
            ReferenceId = unresolvedC4.ReferenceId, State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Ibr, SourceRecordKey = unresolvedC4.SourceRecordKey,
            PostingKey = "test:c4-adjustment:reversal:1", ReversalOfMovementId = unresolvedC4.Id,
            CreatedAt = Now.UtcDateTime, CreatedBy = "test", Reason = "reverso sintético exacto"
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var refreshedSimulation = await service.SimulateAttributionAsync(input);
        var applied = await service.ApplyAttributionAsync(input with { SimulationKey = refreshedSimulation.SimulationKey });
        Assert.True(applied.Applied, applied.Message);
        Assert.True(applied.CauseResolved, applied.Message);
        await using var officialDb = new IbrDbContext(options);
        var official = await new OfficialV2PlanningLedgerReader(new FixedClock(Now))
            .LoadAsync(officialDb, [10], DateOnly.FromDateTime(Now.UtcDateTime));
        Assert.DoesNotContain(10, official.BlockedEmployees);
        Assert.Equal(1, await officialDb.VacationMovements.CountAsync(row =>
            row.PostingKey == "Remuneraciones:AtribucionSuspense:C4:Reverso:3"));
        Assert.Equal(1, await officialDb.VacationMovements.CountAsync(row =>
            row.PostingKey == "Remuneraciones:AtribucionSuspense:1"));
        var createdAgreement = await officialDb.AcuerdosCompra.SingleAsync(row => row.EmployeeId == 10
            && row.PeriodoComprado == "2024-2025");
        Assert.True(createdAgreement.EsHistorico);
        Assert.Equal(EstadoContableHistorico.YaContabilizado, createdAgreement.EstadoContable);
        Assert.Equal(applied.AttributedMovementId, createdAgreement.MovementId);
    }

    [Fact]
    public async Task Confirmation_requires_sensitive_write_authorization()
    {
        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Evidencia revisada", "EXP-SEC-01", "usuario@test.local", "");
        var simulation = await service.SimulateAttributionAsync(input);
        var restricted = new VacationManagementService(new TestDbContextFactory(options),
            new FixedClock(Now), new AllowAllWriteGuard(), new DenyHistoricalWriteGuard());

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restricted.ApplyAttributionAsync(
            input with { SimulationKey = simulation.SimulationKey }));
        await using var verify = new IbrDbContext(options);
        Assert.Equal(0, await verify.VacationMovements.CountAsync(row => row.ReversalOfMovementId == 1));
    }

    [Fact]
    public async Task Recommendation_uses_matching_buk_compensation_when_c4_link_is_absent()
    {
        var c4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "opening:evidence:net");
        db.VacationMovements.Remove(c4);
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = 10, Type = VacationMovementType.Compensacion, Bag = VacationMovementBag.Legales,
            Period = "2024-2025", EarningPeriodId = "2024-2025", VinculoLaboralId = Link,
            Date = new DateOnly(2024, 7, 1), Days = -3m, State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Buk, SourceRecordKey = "Buk:Compensacion:synthetic",
            PostingKey = "test:buk:compensation", CreatedAt = Now.UtcDateTime, CreatedBy = "test"
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Compensación Buk revisada", "BUK-EXP-01", "usuario@test.local", "");

        var simulation = await service.SimulateAttributionAsync(input);

        Assert.Equal("Media", simulation.Confidence);
        Assert.Contains("Buk", simulation.RecommendationBasis, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Multiple_ledger_and_buk_periods_remain_alternatives_without_automatic_recommendation()
    {
        var c4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "opening:evidence:net");
        db.VacationMovements.Remove(c4);
        db.LedgerFinales.Add(new VacationLedgerFinal
        {
            EmployeeId = 10, Period = "2025-2026", PeriodStartDate = new DateOnly(2025, 1, 1),
            PeriodEndDate = new DateOnly(2025, 12, 31), BagType = VacationLedgerCategory.Legales,
            EarnedDays = 30m, PendingBalance = 18m, EarningPeriodId = "2025-2026",
            IsCurrent = true, CalculatedAt = Now.UtcDateTime
        });
        foreach (var (period, year) in new[] { ("2024-2025", 2024), ("2025-2026", 2025) })
            db.VacationMovements.Add(new VacationMovement
            {
                EmployeeId = 10, Type = VacationMovementType.Compensacion, Bag = VacationMovementBag.Legales,
                Period = period, EarningPeriodId = period, VinculoLaboralId = Link,
                Date = new DateOnly(year, 7, 1), Days = -3m, State = VacationMovementState.Vigente,
                SourceSystem = VacationMovementSource.Buk, SourceRecordKey = $"Buk:Compensacion:{period}",
                PostingKey = $"test:buk:compensation:{period}", CreatedAt = Now.UtcDateTime, CreatedBy = "test"
            });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var simulation = await service.SimulateAttributionAsync(new VacationCompensationAttributionInput(
            10, 1, "2024-2025", Link, "Revisión de alternativas", "EXP-MULTI-01", "usuario@test.local", ""));

        Assert.Equal("Revisión humana", simulation.Confidence);
        Assert.Contains("2024-2025", simulation.PeriodOptions);
        Assert.Contains("2025-2026", simulation.PeriodOptions);
        Assert.Contains("no hay evidencia suficiente", simulation.RecommendationBasis, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Applying_attribution_reverses_selected_unperioded_c4_representation_and_official_reader_counts_once()
    {
        var periodedC4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "opening:evidence:net");
        db.VacationMovements.Remove(periodedC4);
        var unperiodedC4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "historic:c4-adjustment:1");
        unperiodedC4.Days = -3m;
        unperiodedC4.SourceRecordKey = "C4Evidence:Compensaciones";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Evidencia C4 vinculada a la compensación", "EXP-C4-01", "usuario@test.local", "")
        { C4EvidenceMovementId = 4 };
        var simulation = await service.SimulateAttributionAsync(input);
        Assert.True(simulation.CanApply, simulation.Detail);
        Assert.Contains(simulation.C4EvidenceMovementOptions, option => option.MovementId == 4);

        var result = await service.ApplyAttributionAsync(input with { SimulationKey = simulation.SimulationKey });

        Assert.True(result.Applied, result.Message);
        await using var officialDb = new IbrDbContext(options);
        var official = await new OfficialV2PlanningLedgerReader(new FixedClock(Now))
            .LoadAsync(officialDb, [10], DateOnly.FromDateTime(Now.UtcDateTime));
        Assert.DoesNotContain(10, official.BlockedEmployees);
        var legal = Assert.Single(official.Rows, row => row.EmployeeId == 10
            && row.Period == "2024-2025" && row.BagType == VacationLedgerCategory.Legales);
        Assert.Equal(3m, legal.CompensatedDays);
    }

    [Fact]
    public async Task Confirmation_reuses_existing_historical_purchase_without_duplicating_agreement()
    {
        db.AcuerdosCompra.Add(new AcuerdoCompra
        {
            EmployeeId = 10, PeriodoComprado = "2024-2025", DiasComprados = 3m,
            EsHistorico = true, EstadoContable = EstadoContableHistorico.YaContabilizado,
            SourceRecordKey = "historic:purchase:reuse-test", VinculoLaboralId = Link,
            EarningPeriodId = "2024-2025", Estado = "Aprobado", CreatedAt = Now.UtcDateTime
        });
        var unresolvedC4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "historic:c4-adjustment:1");
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = unresolvedC4.EmployeeId, Type = unresolvedC4.Type, Bag = unresolvedC4.Bag,
            Period = unresolvedC4.Period, EarningPeriodId = unresolvedC4.EarningPeriodId,
            VinculoLaboralId = unresolvedC4.VinculoLaboralId, Date = DateOnly.FromDateTime(Now.UtcDateTime),
            Days = -unresolvedC4.Days, ReferenceType = unresolvedC4.ReferenceType,
            ReferenceId = unresolvedC4.ReferenceId, State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Ibr, SourceRecordKey = unresolvedC4.SourceRecordKey,
            PostingKey = "test:c4-adjustment:reuse-reversal:1", ReversalOfMovementId = unresolvedC4.Id,
            CreatedAt = Now.UtcDateTime, CreatedBy = "test", Reason = "reverso sintético exacto"
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Compra histórica corroborada", "EXP-REUSE-01", "usuario@test.local", "")
        {
            CreateHistoricalPurchaseAgreement = true,
            C4EvidenceMovementId = 3
        };
        var simulation = await service.SimulateAttributionAsync(input);
        var result = await service.ApplyAttributionAsync(input with { SimulationKey = simulation.SimulationKey });

        Assert.True(result.Applied, result.Message);
        await using var verify = new IbrDbContext(options);
        var agreement = await verify.AcuerdosCompra.SingleAsync(row => row.SourceRecordKey == "historic:purchase:reuse-test");
        Assert.Equal(result.AttributedMovementId, agreement.MovementId);
        Assert.Equal(1, await verify.AcuerdosCompra.CountAsync(row => row.EmployeeId == 10
            && row.PeriodoComprado == "2024-2025" && row.EsHistorico));
    }

    [Fact]
    public async Task Failed_official_projection_rolls_back_all_rows_and_retry_succeeds_after_c4_pair_is_resolved()
    {
        var input = new VacationCompensationAttributionInput(10, 1, "2024-2025", Link,
            "Duplicidad C4 confirmada", "EXP-ROLLBACK-01", "usuario@test.local", "")
        {
            C4EvidenceMovementId = 3,
            CreateHistoricalPurchaseAgreement = true
        };
        var blockedSimulation = await service.SimulateAttributionAsync(input);
        Assert.True(blockedSimulation.CanApply, blockedSimulation.Detail);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyAttributionAsync(
            input with { SimulationKey = blockedSimulation.SimulationKey }));
        db.ChangeTracker.Clear();
        Assert.Equal(0, await db.VacationMovements.CountAsync(row => row.PostingKey == "Remuneraciones:AtribucionSuspense:1"));
        Assert.Equal(0, await db.VacationMovements.CountAsync(row => row.ReversalOfMovementId == 1));
        Assert.Equal(0, await db.HistoricalIncorporationAudits.CountAsync(row => row.Action == "AtribSuspensePendiente"));
        Assert.Equal(0, await db.AcuerdosCompra.CountAsync(row => row.PeriodoComprado == "2024-2025"));

        var unresolvedC4 = await db.VacationMovements.SingleAsync(row => row.PostingKey == "historic:c4-adjustment:1");
        db.VacationMovements.Add(new VacationMovement
        {
            EmployeeId = unresolvedC4.EmployeeId, Type = unresolvedC4.Type, Bag = unresolvedC4.Bag,
            Period = unresolvedC4.Period, EarningPeriodId = unresolvedC4.EarningPeriodId,
            VinculoLaboralId = unresolvedC4.VinculoLaboralId, Date = DateOnly.FromDateTime(Now.UtcDateTime),
            Days = -unresolvedC4.Days, ReferenceType = unresolvedC4.ReferenceType,
            ReferenceId = unresolvedC4.ReferenceId, State = VacationMovementState.Vigente,
            SourceSystem = VacationMovementSource.Ibr, SourceRecordKey = unresolvedC4.SourceRecordKey,
            PostingKey = "test:c4-adjustment:retry-reversal:1", ReversalOfMovementId = unresolvedC4.Id,
            CreatedAt = Now.UtcDateTime, CreatedBy = "test", Reason = "reverso sintético exacto"
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var retriedSimulation = await service.SimulateAttributionAsync(input);
        var result = await service.ApplyAttributionAsync(input with { SimulationKey = retriedSimulation.SimulationKey });

        Assert.True(result.Applied, result.Message);
        Assert.True(result.CauseResolved, result.Message);
        await using var verify = new IbrDbContext(options);
        Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.PostingKey == "Remuneraciones:AtribucionSuspense:1"));
        Assert.Equal(1, await verify.AcuerdosCompra.CountAsync(row => row.PeriodoComprado == "2024-2025"));
        Assert.Equal(1, await verify.HistoricalIncorporationAudits.CountAsync(row => row.Action == "AtribuirSuspense"));
    }

    private static VacationMovement HistoricalMovement(
        int employeeId,
        string type,
        decimal days,
        string period,
        string link,
        string sourceRecordKey) => new()
    {
        EmployeeId = employeeId,
        Type = type,
        Bag = VacationMovementBag.Legales,
        Period = period,
        EarningPeriodId = period,
        VinculoLaboralId = link,
        Date = new DateOnly(2019, 1, 1),
        Days = days,
        State = VacationMovementState.Vigente,
        PostingKey = $"test:{sourceRecordKey}",
        SourceSystem = VacationMovementSource.Historico,
        SourceRecordKey = sourceRecordKey,
        CreatedBy = "test",
        CreatedAt = Now.UtcDateTime,
        Reason = "Evidencia histórica sintética"
    };
}

[Collection("SqlServerIntegration")]
public sealed class VacationManagementSqlServerTests
{
    [SqlServerFact]
    public async Task Confirmar_atribucion_en_base_temporal_reversa_el_suspense_y_no_duplica_descuento()
    {
        var source = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION"));
        var database = $"ibr_vacation_management_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await using (var connection = new SqlConnection(master.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 120;
            command.CommandText = $"CREATE DATABASE [{database}];";
            await command.ExecuteNonQueryAsync();
        }
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup, applyIndicatorsMigration: false);
                await ExecuteAsync(target.ConnectionString, """
                    CREATE TABLE dbo.Areas
                    (
                        AreaID int NOT NULL PRIMARY KEY,
                        Name nvarchar(200) NOT NULL
                    );
                    """);
                await ExecuteAsync(target.ConnectionString, """
                    CREATE TABLE dbo.Indicadores_Ciclo_Excepcion
                    (
                        ExceptionID bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
                        CaptureID int NULL, Anio smallint NOT NULL, Mes tinyint NOT NULL,
                        CicloHito varchar(20) NOT NULL, VersionCalculo smallint NOT NULL,
                        CapturaVersion smallint NOT NULL, FechaFotografia date NULL,
                        EmployeeID int NOT NULL, TipoExcepcion varchar(40) NOT NULL,
                        Estado varchar(30) NOT NULL, Motivo nvarchar(500) NOT NULL,
                        VinculoLaboralId nvarchar(80) NULL, EarningPeriodId nvarchar(40) NULL,
                        Periodo varchar(20) NULL, Bolsa nvarchar(30) NULL,
                        FechaVencimiento date NULL, NeedKey varchar(64) NULL,
                        DiasConocidos decimal(12,4) NULL, DiasIndeterminados bit NOT NULL,
                        Evidencia nvarchar(2000) NULL, DetectadoEnUtc datetime2 NOT NULL,
                        ResueltoEnUtc datetime2 NULL, ResueltoPor nvarchar(150) NULL,
                        EvaluacionOrigenId bigint NULL, EvaluacionResolucionId bigint NULL
                    );
                    """);
                await ExecuteAsync(target.ConnectionString, """
                    CREATE TABLE dbo.Remuneraciones_Historico_Auditoria
                    (
                        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
                        Accion varchar(40) NOT NULL,
                        Actor nvarchar(150) NOT NULL,
                        Tipo varchar(20) NOT NULL,
                        SourceRecordKey nvarchar(200) NOT NULL,
                        EmployeeID int NOT NULL,
                        Periodo nvarchar(20) NOT NULL,
                        Dias decimal(10,2) NOT NULL,
                        MovimientoID int NULL,
                        Detalle nvarchar(2000) NULL,
                        Fecha datetime2 NOT NULL
                    );
                    """);
                await ExecuteAsync(target.ConnectionString, """
                    CREATE TABLE dbo.Convenios_Acumulacion
                    (
                        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
                        EmployeeID int NOT NULL,
                        MovimientoID int NULL,
                        NumeroDocumentoLegal varchar(50) NULL,
                        PeriodoAcumulado varchar(20) NOT NULL,
                        DiasAcumulados decimal(12,4) NOT NULL,
                        FechaDocumento date NULL,
                        DocumentoSubidoBuk bit NOT NULL CONSTRAINT DF_TestConvenio_Buk DEFAULT 0,
                        DocumentoFirmado bit NOT NULL CONSTRAINT DF_TestConvenio_Firmado DEFAULT 0,
                        Estado varchar(20) NOT NULL CONSTRAINT DF_TestConvenio_Estado DEFAULT 'Activo',
                        EsHistorico bit NOT NULL CONSTRAINT DF_TestConvenio_Historico DEFAULT 0,
                        EstadoContable varchar(30) NULL,
                        SourceRecordKey nvarchar(200) NULL,
                        VinculoLaboralId nvarchar(80) NULL,
                        EarningPeriodId nvarchar(40) NULL,
                        CreatedAt datetime2 NOT NULL CONSTRAINT DF_TestConvenio_Created DEFAULT sysutcdatetime()
                    );
                    """);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR temporal", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92001, CompanyId = 2, FullName = "Prueba sintética", Email = "prueba@ibr.test",
                    DocumentType = "DNI", DocumentNumber = "92001", HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo", SaldoActualBuk = 20m
                });
                setup.LedgerFinales.AddRange(
                    new VacationLedgerFinal
                    {
                        EmployeeId = 92001, Period = "2024-2025", PeriodStartDate = new DateOnly(2024, 1, 1),
                        PeriodEndDate = new DateOnly(2024, 12, 31), BagType = VacationLedgerCategory.Legales,
                        MaxUseDate = new DateOnly(2026, 12, 31),
                        EarnedDays = 30m, PendingBalance = 20m, IsCurrent = true,
                        EarningPeriodId = "2024-2025", CalculatedAt = DateTime.UtcNow
                    },
                    new VacationLedgerFinal
                    {
                        EmployeeId = 92001, Period = "Suspense", BagType = "Suspense", PendingBalance = -3m,
                        SuspenseDays = 3m, IsCurrent = true, CalculatedAt = DateTime.UtcNow
                    });
                setup.VacationMovements.Add(new VacationMovement
                {
                    EmployeeId = 92001, Type = VacationMovementType.Compensacion, Bag = VacationMovementBag.Legales,
                    Period = " ", EarningPeriodId = null, Date = new DateOnly(2024, 6, 1), Days = -3m,
                    State = VacationMovementState.Vigente, PostingKey = "synthetic:suspense:92001",
                    SourceSystem = VacationMovementSource.Historico, SourceRecordKey = "synthetic:comp:92001",
                    CreatedBy = "test", CreatedAt = DateTime.UtcNow, Reason = "fixture", ReviewState = "Aprobado",
                    Confidence = "Alta"
                });
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationManagementService(new TestDbContextFactory(options), clock,
                new AllowAllWriteGuard(), new AllowHistoricalWriteGuard());
            var input = new VacationCompensationAttributionInput(92001, 1, "2024-2025", "BUK:92001:2020-01-01",
                "Validación de flujo SQL Server", "EXP-SQL-01", "test@ibr.local", "")
            { CreateHistoricalPurchaseAgreement = true };
            var simulation = await service.SimulateAttributionAsync(input);
            Assert.True(simulation.CanApply, simulation.Detail);

            var concurrentResults = await Task.WhenAll(
                service.ApplyAttributionAsync(input with { SimulationKey = simulation.SimulationKey }),
                service.ApplyAttributionAsync(input with { SimulationKey = simulation.SimulationKey }));
            var applied = Assert.Single(concurrentResults, result => !result.AlreadyApplied);
            Assert.True(applied.Applied, applied.Message);
            Assert.True(applied.CauseResolved, applied.Message);
            Assert.All(concurrentResults, result => Assert.True(result.CauseResolved, result.Message));

            var repeated = await service.ApplyAttributionAsync(input with { SimulationKey = simulation.SimulationKey });
            Assert.True(repeated.AlreadyApplied);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.PostingKey == "Remuneraciones:AtribucionSuspense:1"));
            Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.PostingKey == "Remuneraciones:AtribucionSuspense:Reverso:1"));
            Assert.Equal(1, await verify.HistoricalIncorporationAudits.CountAsync(row => row.Action == "AtribuirSuspense"));
            var agreement = await verify.AcuerdosCompra.SingleAsync(row => row.EmployeeId == 92001);
            Assert.True(agreement.EsHistorico);
            Assert.Equal(EstadoContableHistorico.YaContabilizado, agreement.EstadoContable);
            Assert.Equal(applied.AttributedMovementId, agreement.MovementId);
            Assert.Equal(1, await verify.AcuerdosCompra.CountAsync(row => row.EmployeeId == 92001));
            Assert.Equal(-3m, await verify.VacationMovements.AsNoTracking()
                .Where(row => row.EmployeeId == 92001 && row.State == VacationMovementState.Vigente)
                .SumAsync(row => row.Days));
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}


