using Azure.Core;
using Azure.Identity;
using Ibr.Application.Buk;
using Ibr.Application.Auth;
using Ibr.Application.Integrations;
using Ibr.Application.Portals;
using Ibr.Application.Remuneraciones;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Portals;
using Ibr.Infrastructure.Remuneraciones;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Authorization;
using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Security.Claims;

namespace Ibr.Tests;

/// <summary>
/// Escenarios contables del Ledger V2 sobre SQL Server f�sico: ajuste de truncas por delta y
/// publicaci�n idempotente de solicitudes Buk. Usa una base temporal aislada.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class VacationLedgerV2SqlServerTests
{
    private const int EmployeeId = 9901;
    private const int RequestId = 99011;
    private const string Vinculo = "BUK:9901:2026-08-01";
    private const string Period = "2026-2027";
    private static readonly DateOnly HireDate = new(2026, 8, 1);
    private static readonly DateOnly Today = new(2026, 11, 19);
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 17, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    public async Task Compensacion_sobre_bolsa_vencida_es_rechazada_y_se_conserva_el_check_legal()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_expired_comp_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                await SeedAsync(db);
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Compensacion_Legales CHECK (TipoMovimiento NOT IN ('Compensacion', 'Compensadas') OR Bolsa = 'Legales');");
            }

            var factory = new TestDbContextFactory(options);
            var service = new VacationMovementService(factory, new AllowAllWriteGuard(), new FixedClock(Now));
            await service.RegistrarDevengoAsync(new VacationAccrualInput(
                EmployeeId, 12m, VacationMovementBag.LegalesVencidas, "2020-2021", new DateOnly(2020, 8, 1),
                VinculoLaboralId: Vinculo, EarningPeriodId: "2020-2021", PostingKey: "Expired:earned"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegistrarCompensacionAsync(new VacationCompensationInput(
                EmployeeId, 4m, VacationMovementBag.LegalesVencidas, Today, "2020-2021",
                Reason: "Documento histórico válido", CreatedBy: "rrhh@test.local", VinculoLaboralId: Vinculo,
                EarningPeriodId: "2020-2021", PostingKey: "Expired:compensation")));
            var legal = await service.RegistrarDevengoAsync(new VacationAccrualInput(
                EmployeeId, 5m, VacationMovementBag.Legales, "2026-2027", HireDate,
                VinculoLaboralId: Vinculo, EarningPeriodId: "2026-2027", PostingKey: "Legal:earned"));
            Assert.Equal(VacationMovementBag.Legales, legal.Bag);
            var legalCompensation = await service.RegistrarCompensacionAsync(new VacationCompensationInput(
                EmployeeId, 2m, VacationMovementBag.Legales, Today, "2026-2027",
                CreatedBy: "rrhh@test.local", VinculoLaboralId: Vinculo,
                EarningPeriodId: "2026-2027", PostingKey: "Legal:compensation"));
            Assert.Equal(VacationMovementBag.Legales, legalCompensation.Bag);
        }
        finally
        {
            await ExecuteAsync(master.ConnectionString,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END");
        }
    }

    [SqlServerFact]
    public async Task Truncas_y_solicitudes_Buk_son_idempotentes_en_sqlserver()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var builder = new SqlConnectionStringBuilder(baseConnection);
        var databaseName = $"ibr_ledger_v2_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                await SeedAsync(db);
            }

            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            await movementService.RegistrarDevengoAsync(new VacationAccrualInput(
                EmployeeId, 30m, VacationMovementBag.Legales, Period, HireDate,
                VinculoLaboralId: Vinculo, EarningPeriodId: Period, PostingKey: "SqlV2:Accrual"));
            await movementService.RegistrarTruncaAjusteAsync(new VacationTruncaInput(
                EmployeeId, 10m, Period, HireDate,
                Reason: "Apertura SQL", CreatedBy: "test", VinculoLaboralId: Vinculo,
                EarningPeriodId: Period, PostingKey: "SqlV2:OpeningTruncas",
                SourceSystem: VacationMovementSource.Opening));

            var evidence = new List<BukEarnedVacation>
            {
                new()
                {
                    VacationDefinitionId = 8,
                    PeriodStartDate = "2026-08-01",
                    EarnedDays = 12.5m,
                    Proportional = true,
                },
            };

            await using (var db = new IbrDbContext(options))
            {
                var first = await VacationBukTruncasPosting.ApplyAsync(
                    db, movementService, EmployeeId, evidence, Today);
                Assert.True(first.Posted);
                Assert.Equal(2.5m, first.Delta);

                var replay = await VacationBukTruncasPosting.ApplyAsync(
                    db, movementService, EmployeeId, evidence, Today);
                Assert.False(replay.Posted);
            }

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(12.5m, await db.VacationMovements
                    .Where(row => row.EmployeeId == EmployeeId
                                  && row.State == VacationMovementState.Vigente
                                  && row.Type == VacationMovementType.Truncas)
                    .SumAsync(row => row.Days));
                Assert.Equal(2, await db.VacationMovements.CountAsync(row =>
                    row.EmployeeId == EmployeeId && row.Type == VacationMovementType.Truncas));
            }

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Vacations:PriorizarLegales"] = "true",
                })
                .Build();
            var posting = new BukVacationLedgerPostingService(
                factory,
                new VacationFifoProposalService(factory, configuration, clock),
                movementService,
                clock,
                Options.Create(new VacationBukLedgerOptions
                {
                    Enabled = true,
                    DryRun = false,
                    MaxRequests = 50,
                }));

            var firstPosting = await posting.ProcessAsync(EmployeeId);
            Assert.Equal(1, firstPosting.Posted);
            var secondPosting = await posting.ProcessAsync(EmployeeId);
            Assert.Equal(0, secondPosting.Posted);
            Assert.Equal(1, secondPosting.Skipped);

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.EmployeeId == EmployeeId
                    && row.Type == VacationMovementType.Goce
                    && row.ReferenceId == RequestId));
                Assert.Equal(1, await db.VacationRequestAssignments.CountAsync(row =>
                    row.VacationId == RequestId));
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Cierre_no_suma_vencidas_como_derecho_anual()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_close_target_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var clock = new FixedClock(Now);
            var factory = new TestDbContextFactory(options);
            const int employeeId = 6887;
            const string period = "2021-2022";
            const string vinculo = "BUK:6887:2020-01-01";
            var periodStart = new DateOnly(2021, 1, 1);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.Employees.Add(new Employee
                {
                    EmployeeId = employeeId,
                    CompanyId = 2,
                    FullName = "Erick Raul Escalante",
                    Email = "erick@example.test",
                    DocumentType = "DNI",
                    DocumentNumber = "68870001",
                    HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo",
                });
                db.VacationDefinitions.AddRange(
                    new VacationDefinition { DefinitionId = 8, Code = "general", Name = "General" },
                    new VacationDefinition
                    {
                        DefinitionId = 16,
                        Code = "politica_legales_vencidas",
                        Name = "Pol�tica Legales vencidas",
                        VacationTypeCode = "legales_vencidas",
                        VacationTypeName = "Legales vencidas",
                    });
                db.PeriodosApiBuk.AddRange(
                    new VacationApiBuk
                    {
                        EmployeeId = employeeId,
                        VacationDefinitionId = 16,
                        PeriodStartDate = periodStart,
                        EarnedDays = 12m,
                        IsProportional = false,
                        SyncedAt = Now.UtcDateTime,
                    },
                    new VacationApiBuk
                    {
                        EmployeeId = employeeId,
                        VacationDefinitionId = 8,
                        PeriodStartDate = periodStart,
                        EarnedDays = 30m,
                        IsProportional = false,
                        SyncedAt = Now.UtcDateTime,
                    });
                db.VacationMovements.AddRange(
                    new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Ajuste,
                        Bag = VacationMovementBag.Legales,
                        Period = period,
                        Date = new DateOnly(2026, 11, 30),
                        Days = 30m,
                        ReferenceType = VacationMovementReference.Apertura,
                        State = VacationMovementState.Vigente,
                        CreatedBy = "test",
                        CreatedAt = Now.UtcDateTime,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        PostingKey = "Opening:6887:2021-2022:Derechos",
                        SourceSystem = VacationMovementSource.Opening,
                        SourceRecordKey = VacationOpeningComponent.Derechos,
                    },
                    new VacationMovement
                    {
                        EmployeeId = employeeId,
                        Type = VacationMovementType.Ajuste,
                        Bag = VacationMovementBag.Legales,
                        Period = period,
                        Date = new DateOnly(2026, 11, 30),
                        Days = -30m,
                        ReferenceType = VacationMovementReference.Apertura,
                        State = VacationMovementState.Vigente,
                        CreatedBy = "test",
                        CreatedAt = Now.UtcDateTime,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        PostingKey = "Opening:6887:2021-2022:GoceMacro",
                        SourceSystem = VacationMovementSource.Opening,
                        SourceRecordKey = VacationOpeningComponent.GoceMacro,
                    });
                await db.SaveChangesAsync();
            }

            var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            await using (var db = new IbrDbContext(options))
            {
                var result = await VacationPeriodCloseV2.ApplyAsync(
                    db, service, employeeId, new DateOnly(2026, 11, 19), Now.UtcDateTime);
                Assert.Equal(1, result.Closed);
            }

            await using (var db = new IbrDbContext(options))
            {
                var closure = await db.VacationClosures.SingleAsync(row =>
                    row.EmployeeId == employeeId && row.Period == period);
                Assert.Equal(30m, closure.EarnedDays);
                Assert.Equal(0m, closure.ClosingBalance);
                Assert.False(await db.VacationMovements.AnyAsync(row =>
                    row.EmployeeId == employeeId
                    && row.ReferenceType == VacationMovementReference.Cierre
                    && row.Days == 12m));

                db.LedgerFinales.Add(new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = period,
                    BagType = VacationLedgerCategory.Legales,
                    IsCurrent = true,
                    PendingBalance = 12m,
                    VinculoLaboralId = vinculo,
                    EarningPeriodId = period,
                    CalculatedAt = Now.UtcDateTime,
                });
                await db.SaveChangesAsync();

                await VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, [employeeId], new DateOnly(2026, 11, 19), clock);
                var projected = await db.LedgerFinales.SingleAsync(row =>
                    row.EmployeeId == employeeId
                    && row.Period == period
                    && row.BagType == VacationLedgerCategory.Legales
                    && row.IsCurrent);
                Assert.Equal(0m, projected.PendingBalance);
                Assert.NotEqual(12m, projected.PendingBalance);
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Consolidacion_de_truncas_se_proyecta_y_fracciona_en_sqlserver()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_consolidation_projection_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        var databaseCreated = false;
        Exception? testFailure = null;

        try
        {
            await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
            databaseCreated = true;
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString)
                .Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2027, 12, 10, 18, 0, 0, TimeSpan.Zero));
            const int firstEmployeeId = 9941;
            const string period = "2026-2027";
            var periodStart = new DateOnly(2026, 12, 8);
            var periodEnd = new DateOnly(2027, 12, 7);
            var asOf = new DateOnly(2027, 12, 10);
            var cases = new[]
            {
                new ConsolidationScenario(firstEmployeeId, 30m, 30m, false, false),
                new ConsolidationScenario(firstEmployeeId + 1, 29.5833m, 29.5833m, false, false),
                new ConsolidationScenario(firstEmployeeId + 2, 28.08m, 28.08m, false, false),
                new ConsolidationScenario(firstEmployeeId + 3, 27m, 27m, false, false),
                new ConsolidationScenario(firstEmployeeId + 4, null, 0m, false, false),
                new ConsolidationScenario(firstEmployeeId + 5, 30m, 0m, false, true),
                new ConsolidationScenario(firstEmployeeId + 6, 27m, 27m, false, false, 50m),
                new ConsolidationScenario(firstEmployeeId + 7, 30m, 30m, false, false,
                    CompensatedDays: 2m),
            };

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
            }

            var migrationScript = await ReadMigration90Async();
            var migrationTargets = ParseMigration90Targets(migrationScript);
            Assert.Equal(56, migrationTargets.Count);
            await EnsureMigration90TargetsAsync(testConnection.ConnectionString, migrationTargets);
            await ApplyCanonicalLedgerChecksAsync(testConnection.ConnectionString);
            await ExecuteAsync(testConnection.ConnectionString, Regex.Replace(
                migrationScript, @"^\s*GO\s*$", string.Empty,
                RegexOptions.Multiline | RegexOptions.IgnoreCase));

            Assert.Equal(56, await CountMigration90TargetsAsync(testConnection.ConnectionString, migrationTargets));
            Assert.Equal(4, await ReadScaleAsync(testConnection.ConnectionString, "Vacaciones_Movimientos", "Dias"));

            await using (var db = new IbrDbContext(options))
            {
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.VacationDefinitions.Add(new VacationDefinition
                {
                    DefinitionId = 8,
                    Code = "general",
                    Name = "General",
                });

                foreach (var scenario in cases)
                {
                    var vinculo = $"BUK:{scenario.EmployeeId}:2026-12-08";
                    db.Employees.Add(new Employee
                    {
                        EmployeeId = scenario.EmployeeId,
                        CompanyId = 2,
                        FullName = $"Consolidación SQL {scenario.EmployeeId}",
                        Email = $"consolidacion-{scenario.EmployeeId}@example.test",
                        DocumentType = "DNI",
                        DocumentNumber = $"{scenario.EmployeeId}001",
                        HireDate = periodStart,
                        Status = "activo",
                        DiasVacacionesAnuales = 30m,
                    });
                    db.VacationMovements.AddRange(
                        SqlOpeningMovement(scenario.EmployeeId, vinculo, period, periodStart,
                            VacationMovementBag.Truncas, 28.08m, VacationOpeningComponent.Truncas, "truncas"),
                        SqlOpeningMovement(scenario.EmployeeId, vinculo, period, periodStart,
                            VacationMovementBag.Legales, -scenario.ConsumedDays, VacationOpeningComponent.GoceMacro, "goce"));
                    if (scenario.CompensatedDays > 0m)
                        db.VacationMovements.Add(SqlOpeningMovement(scenario.EmployeeId, vinculo, period, periodStart,
                            VacationMovementBag.Legales, -scenario.CompensatedDays,
                            VacationOpeningComponent.Compensaciones, "compensacion"));
                    db.LedgerFinales.Add(new VacationLedgerFinal
                    {
                        EmployeeId = scenario.EmployeeId,
                        Period = period,
                        PeriodStartDate = periodStart,
                        PeriodEndDate = periodEnd,
                        MaxUseDate = periodEnd.AddYears(1),
                        BagType = VacationLedgerCategory.Legales,
                        EarnedDays = 0m,
                        TakenDays = scenario.ConsumedDays,
                        TruncatedDays = 28.08m,
                        CompensatedDays = scenario.CompensatedDays,
                        PendingBalance = scenario.ExpectedInitialBalance,
                        IsCurrent = true,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        CalculatedAt = clock.GetUtcNow().UtcDateTime,
                    });

                    if (scenario.EvidenceDays is { } evidenceDays)
                    {
                        db.PeriodosApiBuk.Add(SqlEarnedEvidence(
                            scenario.EmployeeId, periodStart, periodEnd, evidenceDays, clock.GetUtcNow().UtcDateTime));
                        if (scenario.Ambiguous)
                            db.PeriodosApiBuk.Add(SqlEarnedEvidence(
                                scenario.EmployeeId, periodStart, periodEnd, 29.5833m, clock.GetUtcNow().UtcDateTime));
                    }
                }

                await db.SaveChangesAsync();
            }

            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            var fractionation = new VacationFractionationService(factory, clock);
            var observed = new List<(ConsolidationScenario Scenario, decimal BeforeEarned, decimal BeforeTruncas,
                decimal BeforeTaken, decimal BeforeBalance, decimal Earned, decimal Truncas, decimal Taken,
                decimal Balance, decimal FlexibleCapacity, decimal FlexibleRemaining, int MovementsBefore,
                int MovementsAfter, int ClosingMovements, int ClosuresBefore, int ClosuresAfter,
                int ClosuresAfterReplay, int MovementsAfterReplay, int MarkerCount)>();

            foreach (var scenario in cases)
            {
                var vinculo = $"BUK:{scenario.EmployeeId}:2026-12-08";
                int movementsBefore;
                int closuresBefore;
                await using (var db = new IbrDbContext(options))
                {
                    movementsBefore = await db.VacationMovements.CountAsync(row => row.EmployeeId == scenario.EmployeeId);
                    closuresBefore = await db.VacationClosures.CountAsync(row => row.EmployeeId == scenario.EmployeeId);
                    var openingProjection = VacationLedgerProjector.Build(await db.VacationMovements
                        .AsNoTracking().Where(row => row.EmployeeId == scenario.EmployeeId).ToListAsync());
                    var before = Assert.Single(openingProjection);
                    Assert.Equal(0m, before.Ganadas);
                    Assert.Equal(28.08m, before.Truncas);
                    Assert.Equal(scenario.ConsumedDays, before.Tomadas);
                    Assert.Equal(scenario.ExpectedInitialBalance, before.Saldo);

                    var closeResult = await VacationPeriodCloseV2.ApplyAsync(
                        db, movementService, scenario.EmployeeId, asOf, clock.GetUtcNow().UtcDateTime);
                    if (scenario.ShouldClose)
                    {
                        Assert.Equal(1, closeResult.Closed);
                        Assert.Contains(period, closeResult.ClosedPeriods);
                    }
                    else
                    {
                        Assert.Equal(0, closeResult.Closed);
                        Assert.Contains(closeResult.Warnings, warning => warning.Contains(
                            scenario.Ambiguous ? "evidencia" : "aún no disponible",
                            StringComparison.OrdinalIgnoreCase));
                    }

                    await VacationOfficialLedgerProjection.SynchronizeAsync(db, [scenario.EmployeeId], asOf, clock);
                }

                decimal earned;
                decimal truncas;
                decimal taken;
                decimal balance;
                int movementsAfter;
                int closuresAfter;
                int closingMovements;
                int markerCount;
                await using (var db = new IbrDbContext(options))
                {
                    var ledger = await db.LedgerFinales.AsNoTracking().SingleAsync(row =>
                        row.EmployeeId == scenario.EmployeeId && row.Period == period
                        && row.BagType == VacationLedgerCategory.Legales && row.IsCurrent);
                    earned = ledger.EarnedDays;
                    truncas = ledger.TruncatedDays;
                    taken = ledger.TakenDays;
                    balance = ledger.PendingBalance;
                    movementsAfter = await db.VacationMovements.CountAsync(row => row.EmployeeId == scenario.EmployeeId);
                    closuresAfter = await db.VacationClosures.CountAsync(row => row.EmployeeId == scenario.EmployeeId);
                    closingMovements = await db.VacationMovements.CountAsync(row =>
                        row.EmployeeId == scenario.EmployeeId && row.ReferenceType == VacationMovementReference.Cierre);
                    markerCount = await db.VacationMovements.CountAsync(row =>
                        row.EmployeeId == scenario.EmployeeId
                        && row.SourceRecordKey == VacationMovementSourceRecordKey.CierreConsolidacionTruncas);
                    Assert.Equal(scenario.ShouldClose ? 1 : 0, closuresAfter);
                    Assert.Equal(scenario.ShouldClose ? 2 : 0, markerCount);
                    Assert.Equal(scenario.ExpectedClosingMovements, closingMovements);
                    Assert.Equal(scenario.ExpectedEarned, earned);
                    Assert.Equal(scenario.ExpectedTruncas, truncas);
                    Assert.Equal(scenario.ConsumedDays, taken);
                    Assert.Equal(scenario.CompensatedDays, ledger.CompensatedDays);
                    Assert.Equal(scenario.ExpectedBalance, balance);
                    Assert.Equal(2 + (scenario.CompensatedDays > 0m ? 1 : 0)
                        + scenario.ExpectedClosingMovements, movementsAfter);

                    if (scenario.ShouldClose)
                    {
                        var closure = await db.VacationClosures.AsNoTracking().SingleAsync(row =>
                            row.EmployeeId == scenario.EmployeeId && row.Period == period);
                        Assert.Equal(scenario.EvidenceDays, closure.EarnedDays);
                        Assert.Equal(28.08m, closure.RecognizedRights);
                        Assert.Equal(scenario.ConsumedDays, closure.TakenDays);
                        Assert.Equal(scenario.CompensatedDays, closure.CompensatedDays);
                        Assert.Equal(scenario.ExpectedBalance, closure.ClosingBalance);

                        var official = await new OfficialV2PlanningLedgerReader(clock)
                            .LoadAsync(db, [scenario.EmployeeId], asOf);
                        var officialRow = Assert.Single(official.Rows, row => row.Period == period
                            && row.BagType == VacationLedgerCategory.Legales);
                        Assert.Equal(scenario.ExpectedEarned, officialRow.EarnedDays);
                        Assert.Equal(scenario.ExpectedBalance, officialRow.PendingBalance);

                        var diagnostic = Assert.Single(await fractionation.BuildAsync([scenario.EmployeeId], asOf),
                            row => row.Period == period);
                        Assert.Equal(scenario.EvidenceDays, diagnostic.RecognizedEntitlement);
                        Assert.Equal(30m, diagnostic.NominalEntitlement);
                        Assert.Equal(scenario.ExpectedFlexibleCapacity, diagnostic.Flexible.Capacity);
                        Assert.Equal(scenario.ExpectedFlexibleRemaining, diagnostic.Flexible.Pending);
                    }
                    else
                    {
                        Assert.Equal(0, closingMovements);
                    }
                }

                int movementsAfterReplay;
                int closuresAfterReplay;
                await using (var db = new IbrDbContext(options))
                {
                    await VacationPeriodCloseV2.ApplyAsync(
                        db, movementService, scenario.EmployeeId, asOf, clock.GetUtcNow().UtcDateTime);
                    await VacationOfficialLedgerProjection.SynchronizeAsync(db, [scenario.EmployeeId], asOf, clock);
                    movementsAfterReplay = await db.VacationMovements.CountAsync(row => row.EmployeeId == scenario.EmployeeId);
                    closuresAfterReplay = await db.VacationClosures.CountAsync(row => row.EmployeeId == scenario.EmployeeId);
                    var replayLedger = await db.LedgerFinales.AsNoTracking().SingleAsync(row =>
                        row.EmployeeId == scenario.EmployeeId && row.Period == period
                        && row.BagType == VacationLedgerCategory.Legales && row.IsCurrent);
                    Assert.Equal(scenario.ExpectedEarned, replayLedger.EarnedDays);
                    Assert.Equal(scenario.ExpectedTruncas, replayLedger.TruncatedDays);
                    Assert.Equal(scenario.ConsumedDays, replayLedger.TakenDays);
                    Assert.Equal(scenario.CompensatedDays, replayLedger.CompensatedDays);
                    Assert.Equal(scenario.ExpectedBalance, replayLedger.PendingBalance);
                }

                Assert.Equal(movementsAfter, movementsAfterReplay);
                Assert.Equal(closuresAfter, closuresAfterReplay);
                observed.Add((scenario, 0m, 28.08m, scenario.ConsumedDays, scenario.ExpectedInitialBalance,
                    earned, truncas, taken, balance,
                    scenario.ShouldClose ? scenario.ExpectedFlexibleCapacity : 0m,
                    scenario.ShouldClose ? scenario.ExpectedFlexibleRemaining : 0m,
                    movementsBefore, movementsAfter, closingMovements, closuresBefore, closuresAfter,
                    closuresAfterReplay, movementsAfterReplay, markerCount));
            }

            Assert.Equal(3, await ReadIntAsync(testConnection.ConnectionString, """
                SELECT COUNT(*) FROM sys.check_constraints
                WHERE name IN (N'CK_Mov_Dias_NoCero',N'CK_Asig_Dias_Positivo',N'CK_Ledger_Tipo')
                  AND is_disabled=0 AND is_not_trusted=0
                """));
            Assert.Equal(0, await ReadIntAsync(testConnection.ConnectionString, """
                SELECT COUNT(*) FROM
                (
                    SELECT 1 AS InvalidRow FROM dbo.Vacaciones_Movimientos WHERE Dias=0
                    UNION ALL
                    SELECT 1 FROM dbo.Solicitud_Asignaciones WHERE Dias<=0
                ) invalid
                """));

            Assert.Throws<InvalidOperationException>(() => VacationHistoryService.EnsureProjectionHasSense(
            [new VacationLedgerProjectionRow(period, VacationLedgerCategory.Legales,
                Ganadas: 0m, Tomadas: 5m, Compensadas: 0m, Adelantadas: 5.01m,
                Vencidas: 0m, Truncas: 0m, Acumuladas: 0m, Saldo: 0m)]));

            Assert.Equal(29.5833m, observed.Single(row => row.Scenario.EvidenceDays == 29.5833m).Earned);
            Assert.Equal(29.5833m, await ReadDecimalAsync(testConnection.ConnectionString, $"""
                SELECT Ganadas FROM dbo.Vacaciones_LedgerFinal
                WHERE EmployeeID={firstEmployeeId + 1} AND Periodo=N'{period}' AND EsVigente=1
                """));
        }
        catch (Exception exception)
        {
            testFailure = exception;
        }
        finally
        {
            if (databaseCreated)
            {
                try
                {
                    await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
                }
                catch (Exception cleanupException)
                {
                    if (testFailure is null)
                        throw;
                    testFailure.Data["DatabaseCleanupException"] = cleanupException;
                }
                try
                {
                    Assert.Equal(0, await ReadIntAsync(masterConnection.ConnectionString,
                        $"SELECT CASE WHEN DB_ID(N'{databaseName}') IS NULL THEN 0 ELSE 1 END;"));
                }
                catch (Exception verificationException)
                {
                    if (testFailure is null)
                        throw;
                    testFailure.Data["DatabaseCleanupVerificationException"] = verificationException;
                }
            }
        }

        if (testFailure is not null)
            ExceptionDispatchInfo.Capture(testFailure).Throw();
    }

    private sealed record ConsolidationScenario(
        int EmployeeId,
        decimal? EvidenceDays,
        decimal ExpectedEarned,
        bool NoEvidence,
        bool Ambiguous,
        decimal ConsumedDays = 5m,
        decimal CompensatedDays = 0m)
    {
        public bool ShouldClose => EvidenceDays.HasValue && !NoEvidence && !Ambiguous;
        public decimal ExpectedTruncas => ShouldClose ? 0m : 28.08m;
        public decimal ExpectedInitialBalance => 28.08m - ConsumedDays - CompensatedDays;
        public decimal ExpectedBalance => ShouldClose
            ? ExpectedEarned - ConsumedDays - CompensatedDays
            : ExpectedInitialBalance;
        public decimal ExpectedFlexibleCapacity => ShouldClose ? ExpectedEarned - 15m : 0m;
        public decimal ExpectedFlexibleRemaining => ShouldClose
            ? Math.Max(0m, ExpectedFlexibleCapacity - ConsumedDays - CompensatedDays)
            : 0m;
        public int ExpectedClosingMovements => !ShouldClose ? 0
            : EvidenceDays == 28.08m ? 2 : 3;
    }

    private static async Task<int> PrepareConsolidationDatabaseAsync(
        DbContextOptions<IbrDbContext> options, string baseConnection, string isolatedConnection)
    {
        await using (var db = new IbrDbContext(options))
            await CreateSchemaAsync(db);

        // El esquema efímero se genera desde el modelo ya actualizado; no se repite la
        // validación de la migración 90 que ya quedó aprobada en 6.S.3.E.
        await ApplyCanonicalLedgerChecksAsync(isolatedConnection);
        Assert.Equal(4, await ReadScaleAsync(isolatedConnection, "Vacaciones_ApiBuk", "EarnedDays"));
        Assert.Equal(4, await ReadScaleAsync(isolatedConnection, "Vacaciones_Movimientos", "Dias"));

        await using (var db = new IbrDbContext(options))
        {
            db.IntegrationConnections.Add(new IntegrationConnection
            {
                ConnectionName = "Buk Principal",
                Provider = IntegrationProvider.Buk,
                BaseUrl = "https://simulated.invalid",
                AuthType = IntegrationAuthType.ApiKeyHeader,
                SecretKey = "Test:NeverRead",
                IsEnabled = true,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        await ExecuteAsync(isolatedConnection,
            await ReadMigrationFileAsync("91_2026-12-07_consolidacion_seguimiento_evidencia.sql"));
        await ExecuteAsync(isolatedConnection,
            await ReadMigrationFileAsync("92_2026-12-07_endpoint_consolidacion_vacacional.sql"));
        return await ReadIntAsync(isolatedConnection, """
            SELECT ConnectionID FROM dbo.IntegrationConnections WHERE ConnectionName=N'Buk Principal';
            """);
    }

    private static async Task SeedLifecycleEmployeesAsync(
        DbContextOptions<IbrDbContext> options, IReadOnlyCollection<int> employeeIds,
        string period, DateOnly periodStart, FixedClock clock)
    {
        await using var db = new IbrDbContext(options);
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR SQL lifecycle", IsActive = true });
        db.VacationDefinitions.Add(new VacationDefinition { DefinitionId = 8, Code = "general", Name = "General" });
        foreach (var employeeId in employeeIds)
        {
            var vinculo = $"BUK:{employeeId}:{periodStart:yyyy-MM-dd}";
            db.Employees.Add(new Employee
            {
                EmployeeId = employeeId,
                CompanyId = 2,
                FullName = $"Lifecycle SQL {employeeId}",
                Email = $"lifecycle-{employeeId}@example.test",
                DocumentType = "DNI",
                DocumentNumber = $"{employeeId}001",
                HireDate = periodStart,
                Status = "activo",
                DiasVacacionesAnuales = 30m,
            });
            db.VacationMovements.AddRange(
                SqlOpeningMovement(employeeId, vinculo, period, periodStart,
                    VacationMovementBag.Truncas, 28.08m, VacationOpeningComponent.Truncas, "truncas"),
                SqlOpeningMovement(employeeId, vinculo, period, periodStart,
                    VacationMovementBag.Legales, -5m, VacationOpeningComponent.GoceMacro, "goce"));
            db.LedgerFinales.Add(new VacationLedgerFinal
            {
                EmployeeId = employeeId,
                Period = period,
                PeriodStartDate = periodStart,
                PeriodEndDate = periodStart.AddYears(1).AddDays(-1),
                MaxUseDate = periodStart.AddYears(2).AddDays(-1),
                BagType = VacationLedgerCategory.Legales,
                EarnedDays = 0m,
                TakenDays = 5m,
                TruncatedDays = 28.08m,
                PendingBalance = 23.08m,
                IsCurrent = true,
                VinculoLaboralId = vinculo,
                EarningPeriodId = period,
                CalculatedAt = clock.GetUtcNow().UtcDateTime,
            });
        }
        await db.SaveChangesAsync();
    }

    private static ConsolidationPipeline BuildConsolidationPipeline(
        IDbContextFactory<IbrDbContext> factory, FixedClock clock, ScriptedBukApiClient api)
    {
        var coordinator = new VacationBukFeedCoordinator(factory);
        var state = new VacationConsolidationStateService(factory, clock, coordinator);
        var movement = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
        var sync = new VacationSyncService(factory, api, Options.Create(new BukOptions { CompanyId = 2 }),
            NullLogger<VacationSyncService>.Instance, clock, movement,
            feedCoordinator: coordinator, consolidationState: state);
        var orchestrator = new VacationConsolidationOrchestrator(factory, sync, state, coordinator, movement,
            clock, NullLogger<VacationConsolidationOrchestrator>.Instance,
            Options.Create(new VacationConsolidationOptions { MaxBatchSize = 10 }));
        var job = new BukVacationConsolidationJob(orchestrator,
            Options.Create(new VacationConsolidationOptions { MaxBatchSize = 10 }));
        var runner = new IntegrationRunner(factory, [job], clock, NullLogger<IntegrationRunner>.Instance);
        return new ConsolidationPipeline(sync, state, movement, runner, job);
    }

    private static BukEarnedVacation Earned(DateOnly start, decimal days) => new()
    {
        VacationDefinitionId = 8,
        PeriodStartDate = start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        EarnedDays = days,
        Proportional = false,
        Compensated = false,
    };

    private static async Task<int> CountClosuresAsync(TestDbContextFactory factory, IReadOnlyCollection<int> ids)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationClosures.CountAsync(row => ids.Contains(row.EmployeeId));
    }

    private static async Task<int> CountTrackingsAsync(
        TestDbContextFactory factory, IReadOnlyCollection<int> ids, string status)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationConsolidationTrackings.CountAsync(row => ids.Contains(row.EmployeeId) && row.Status == status);
    }

    private static async Task<int> CountMovementsAsync(TestDbContextFactory factory, IReadOnlyCollection<int> ids)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationMovements.CountAsync(row => ids.Contains(row.EmployeeId));
    }

    private static async Task<string> ReadTrackingStatusAsync(TestDbContextFactory factory, int employeeId)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationConsolidationTrackings.Where(row => row.EmployeeId == employeeId)
            .Select(row => row.Status).SingleAsync();
    }

    private static async Task<int> CountEvidenceRowsAsync(TestDbContextFactory factory, IReadOnlyCollection<int> ids)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.VacationConsolidationEvidences.CountAsync(row => ids.Contains(row.EmployeeId));
    }

    private static async Task<int> CountCurrentPeriodApiRowsAsync(
        TestDbContextFactory factory, int employeeId, DateOnly periodStart)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.PeriodosApiBuk.CountAsync(row => row.EmployeeId == employeeId && row.PeriodStartDate == periodStart);
    }

    private static async Task<decimal> ReadLedgerEarnedAsync(TestDbContextFactory factory, int employeeId, string period) =>
        await ReadLedgerValueAsync(factory, employeeId, period, row => row.EarnedDays);

    private static async Task<decimal> ReadLedgerTakenAsync(TestDbContextFactory factory, int employeeId, string period) =>
        await ReadLedgerValueAsync(factory, employeeId, period, row => row.TakenDays);

    private static async Task<decimal> ReadLedgerBalanceAsync(TestDbContextFactory factory, int employeeId, string period) =>
        await ReadLedgerValueAsync(factory, employeeId, period, row => row.PendingBalance);

    private static async Task<decimal> ReadLedgerValueAsync(
        TestDbContextFactory factory, int employeeId, string period, System.Linq.Expressions.Expression<Func<VacationLedgerFinal, decimal>> selector)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.LedgerFinales.Where(row => row.EmployeeId == employeeId && row.Period == period
                && row.BagType == VacationLedgerCategory.Legales && row.IsCurrent)
            .Select(selector).SingleAsync();
    }

    private static async Task<string> ReadMigrationFileAsync(string name,
        [CallerFilePath] string sourceFile = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "..", ".."));
        var path = Path.Combine(root, "db", "migrations", "historical", name);
        return await File.ReadAllTextAsync(path);
    }

    private static void UpdateMaximum(ref int target, int value)
    {
        while (true)
        {
            var current = Volatile.Read(ref target);
            if (value <= current || Interlocked.CompareExchange(ref target, value, current) == current) return;
        }
    }

    private sealed record ConsolidationPipeline(
        VacationSyncService Sync,
        VacationConsolidationStateService State,
        VacationMovementService MovementService,
        IntegrationRunner Runner,
        BukVacationConsolidationJob Job)
    {
        public int EndpointId { get; set; }
    }

    private sealed class ScriptedBukApiClient : IBukApiClient
    {
        private readonly ConcurrentDictionary<int, IReadOnlyList<BukEarnedVacation>> feeds = new();
        public Func<int, CancellationToken, Task<IReadOnlyList<BukEarnedVacation>>>? EarnedHandler { get; set; }
        public TaskCompletionSource ReleaseFirstCall { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Set(int employeeId, IReadOnlyList<BukEarnedVacation> feed) => feeds[employeeId] = feed;

        public Task<IReadOnlyList<BukArea>> GetAreasAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukArea>>([]);
        public Task<IReadOnlyList<BukCargo>> GetCargosAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukCargo>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesHistoryAsync(int connectionId, string path, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<IReadOnlyList<BukEmployee>> GetEmployeesByDocumentAsync(int connectionId, string documentNumber, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukEmployee>>([]);
        public Task<BukEmployee?> GetEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult<BukEmployee?>(null);
        public Task<BukEmployeeLookup> LookupEmployeeAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult(new BukEmployeeLookup(BukEmployeeLookupStatus.NotFound));
        public Task<IReadOnlyList<BukEarnedVacation>> GetEarnedVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) =>
            EarnedHandler is { } handler ? handler(employeeId, cancellationToken)
                : Task.FromResult(feeds.TryGetValue(employeeId, out var feed) ? feed : (IReadOnlyList<BukEarnedVacation>)[]);
        public Task<IReadOnlyList<BukVacationRequest>> GetRequestedVacationsAsync(int connectionId, BukVacationRequestFilter? filter, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukVacationRequest>>([]);
        public Task<BukVacationRequest?> GetRequestedVacationAsync(int connectionId, int vacationId, CancellationToken cancellationToken) => Task.FromResult<BukVacationRequest?>(null);
        public Task<IReadOnlyList<BukCompany>> GetCompaniesAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukCompany>>([]);
        public Task<BukVacationsAvailable?> GetAvailableVacationsAsync(int connectionId, int employeeId, CancellationToken cancellationToken) => Task.FromResult<BukVacationsAvailable?>(null);
        public Task<IReadOnlyList<BukVacationDefinition>> GetVacationDefinitionsAsync(int connectionId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<BukVacationDefinition>>([]);
    }

    private static VacationMovement SqlOpeningMovement(
        int employeeId,
        string vinculo,
        string period,
        DateOnly date,
        string bag,
        decimal days,
        string component,
        string postingSuffix) => new()
    {
        EmployeeId = employeeId,
        Type = VacationMovementType.Ajuste,
        Bag = bag,
        Period = period,
        Date = date,
        Days = days,
        ReferenceType = VacationMovementReference.Apertura,
        State = VacationMovementState.Vigente,
        CreatedBy = "sqlserver-test",
        CreatedAt = new DateTime(2026, 12, 7, 18, 0, 0, DateTimeKind.Utc),
        VinculoLaboralId = vinculo,
        EarningPeriodId = period,
        PostingKey = $"Opening:{employeeId}:{period}:{postingSuffix}",
        SourceSystem = VacationMovementSource.Opening,
        SourceRecordKey = component,
    };

    private static VacationApiBuk SqlEarnedEvidence(
        int employeeId,
        DateOnly periodStart,
        DateOnly periodEnd,
        decimal earnedDays,
        DateTime syncedAt) => new()
    {
        EmployeeId = employeeId,
        VacationDefinitionId = 8,
        PeriodStartDate = periodStart,
        PeriodEndDate = periodEnd,
        EarnedDays = earnedDays,
        IsProportional = false,
        Compensated = false,
        SyncedAt = syncedAt,
    };

    [SqlServerFact]
    public async Task Rafael_SQL_regulariza_delta_FIFO_y_persiste_C4_8_67()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_rafael_fifo_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            const int employeeId = 9910;
            const int vacationId = 99101;
            const string link = "BUK:9910:2025-09-01";
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                db.Employees.Add(new Employee { EmployeeId = employeeId, CompanyId = 2, FullName = "Rafael SQL",
                    Email = "rafael-sql@example.test", HireDate = new DateOnly(2025, 9, 1), Status = "activo" });
                db.PeriodosApiBuk.AddRange(
                    new VacationApiBuk { EmployeeId = employeeId, VacationDefinitionId = 8,
                        PeriodStartDate = new DateOnly(2025, 9, 1), PeriodEndDate = new DateOnly(2026, 8, 31),
                        EarnedDays = 29.75m, SyncedAt = Now.UtcDateTime },
                    new VacationApiBuk { EmployeeId = employeeId, VacationDefinitionId = 8,
                        PeriodStartDate = new DateOnly(2026, 9, 1), PeriodEndDate = new DateOnly(2027, 8, 31),
                        EarnedDays = 7.92m, IsProportional = true, SyncedAt = Now.UtcDateTime });
                db.VacationMovements.AddRange(
                    SqlOpeningMovement(employeeId, link, "2025-2026", new DateOnly(2025, 9, 1), VacationMovementBag.Legales, 29.75m, VacationOpeningComponent.Derechos, "rafael-rights"),
                    SqlOpeningMovement(employeeId, link, "2026-2027", new DateOnly(2026, 9, 1), VacationMovementBag.Truncas, 7.25m, VacationOpeningComponent.Truncas, "rafael-opening-truncas"),
                    new VacationMovement { EmployeeId = employeeId, Type = VacationMovementType.Goce,
                        Bag = VacationMovementBag.Legales, Period = null, Date = new DateOnly(2026, 11, 2), Days = -29m,
                        ReferenceType = VacationMovementReference.Solicitud, ReferenceId = vacationId,
                        State = VacationMovementState.Vigente, CreatedBy = "fixture", CreatedAt = Now.UtcDateTime,
                        VinculoLaboralId = link, EarningPeriodId = "2026-2027", PostingKey = "Rafael:original" });
                db.LedgerFinales.Add(new VacationLedgerFinal { EmployeeId = employeeId, Period = "2025-2026",
                    BagType = VacationLedgerCategory.Legales, EarnedDays = 29.75m, PendingBalance = 0.75m,
                    IsCurrent = true, CalculatedAt = Now.UtcDateTime, Confidence = "Baja",
                    VinculoLaboralId = link, EarningPeriodId = "2025-2026" });
                db.VacationRequests.Add(new VacationRequest { VacationId = vacationId, EmployeeId = employeeId,
                    StartDate = new DateOnly(2026, 11, 2), EndDate = new DateOnly(2026, 11, 30), CalendarDays = 29m,
                    WorkingDays = 21m, Status = "approved", EstadoMapeo = VacationRequestMapeoEstado.Mapeada });
                await db.SaveChangesAsync();
                var originalGoce = await db.VacationMovements.SingleAsync(row => row.PostingKey == "Rafael:original");
                db.VacationRequestAssignments.Add(new VacationRequestAssignment { VacationId = vacationId,
                    MovementId = originalGoce.Id, Bag = VacationMovementBag.Legales, Period = "2026-2027", Days = 29m,
                    CreatedAt = Now.UtcDateTime, VinculoLaboralId = link, EarningPeriodId = "2026-2027" });
                await db.SaveChangesAsync();
            }

            var plan = Assert.Single((await new VacationLedgerRegularizationService(factory, clock,
                new AllowAllWriteGuard()).RunAsync([employeeId], apply: true)).Employees);
            Assert.Equal(7.25m, plan.ReconocidasMovimientos);
            Assert.Equal(7.92m, plan.TruncasC3);
            Assert.Equal(0.67m, plan.TruncasDelta);
            Assert.Equal(1, plan.FifoReassignments);
            await using var verify = new IbrDbContext(options);
            var movements = await verify.VacationMovements.AsNoTracking().Where(row => row.EmployeeId == employeeId).ToListAsync();
            var assignments = await verify.VacationRequestAssignments.AsNoTracking().Where(row => row.VacationId == vacationId).ToListAsync();
            var c4 = await verify.LedgerFinales.AsNoTracking().Where(row => row.EmployeeId == employeeId && row.IsCurrent).ToListAsync();
            Assert.Contains(movements, row => row.Type == VacationMovementType.Truncas && row.Days == 0.67m && row.State == VacationMovementState.Vigente);
            Assert.Contains(assignments, row => row.Period == "2025-2026" && row.Days == 29m);
            var fifoBalance = c4.Where(row => row.BagType == VacationLedgerCategory.Legales && row.Period == "2025-2026")
                .Sum(row => row.PendingBalance);
            var c4Truncas = c4.Where(row => row.BagType == VacationLedgerCategory.Legales).Max(row => row.TruncatedDays);
            Assert.True(8.67m == decimal.Round(fifoBalance + c4Truncas, 2),
                string.Join(";", c4.Select(row => $"{row.Period}:{row.BagType}:pending={row.PendingBalance}:truncas={row.TruncatedDays}:taken={row.TakenDays}")));
        }
        finally { await DropDatabaseAsync(master.ConnectionString, databaseName); }
    }

    [SqlServerFact]
    public async Task Freeze_SQL_congela_vencidas_y_persiste_adelanto_con_disponibilidad_2()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_freeze_advance_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            const int employeeId = 9911;
            const int vacationId = 99111;
            const string link = "BUK:9911:2026-01-01";
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                db.Employees.Add(new Employee { EmployeeId = employeeId, CompanyId = 2, FullName = "Freeze SQL",
                    Email = "freeze-sql@example.test", HireDate = new DateOnly(2026, 1, 1), Status = "activo" });
                db.IndicatorPolicies.Add(new IndicatorPolicyMonth { EffectiveFrom = new DateOnly(2026, 1, 1),
                    Policy = IndicatorPolicyCode.Freeze, CreatedAt = Now.UtcDateTime });
                db.VacationMovements.AddRange(
                    SqlOpeningMovement(employeeId, link, "2025-2026", new DateOnly(2025, 1, 1), VacationMovementBag.LegalesVencidas, 20m, VacationOpeningComponent.Derechos, "freeze-expired"),
                    SqlOpeningMovement(employeeId, link, "2026-2027", new DateOnly(2026, 7, 1), VacationMovementBag.Truncas, 5m, VacationOpeningComponent.Truncas, "freeze-truncas"));
                db.VacationRequests.Add(new VacationRequest { VacationId = vacationId, EmployeeId = employeeId,
                    StartDate = new DateOnly(2026, 12, 4), EndDate = new DateOnly(2026, 12, 6), CalendarDays = 3m,
                    WorkingDays = 3m, Status = "approved", EstadoMapeo = VacationRequestMapeoEstado.Mapeada });
                await db.SaveChangesAsync();
            }
            var proposalService = new VacationFifoProposalService(factory,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build(), clock);
            var proposal = (await proposalService.ProposeAsync(employeeId)).Solicitudes.Single(row => row.VacationId == vacationId);
            var allocation = Assert.Single(proposal.Assignments);
            Assert.Equal(VacationMovementBag.Adelantada, allocation.Bag);
            var movementsService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            await movementsService.RegistrarGoceAsignadoAsync(new VacationAssignedGoceInput(employeeId, vacationId,
                new DateOnly(2026, 12, 4), link, "2026-2027", "Freeze:Advance:99111", 3m,
                [new VacationAssignedGoceAllocation(VacationMovementBag.Adelantada, "2026-2027", 3m)]));
            await using (var project = new IbrDbContext(options))
                await VacationOfficialLedgerProjection.SynchronizeAsync(project, [employeeId], clock.PeruToday(), clock);
            await using var verify = new IbrDbContext(options);
            var goce = await verify.VacationMovements.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce);
            var assignment = await verify.VacationRequestAssignments.AsNoTracking().SingleAsync(row => row.VacationId == vacationId);
            var current = await verify.LedgerFinales.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId && row.IsCurrent
                && row.Period == "2026-2027" && row.BagType == VacationLedgerCategory.Legales);
            var expired = await verify.LedgerFinales.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId && row.IsCurrent
                && row.Period == "2025-2026" && row.BagType == VacationLedgerCategory.LegalesVencidas);
            Assert.Equal(-3m, goce.Days);
            Assert.Equal(VacationMovementBag.Adelantada, assignment.Bag);
            Assert.Equal(3m, assignment.Days);
            Assert.Equal(5m, current.TruncatedDays);
            Assert.Equal(3m, current.AdvancedDays);
            Assert.Equal(2m, decimal.Round(current.PendingBalance, 2));
            Assert.Equal(20m, decimal.Round(expired.PendingBalance, 2));
        }
        finally { await DropDatabaseAsync(master.ConnectionString, databaseName); }
    }

    [SqlServerFact]
    public async Task Solicitud_futura_SQL_reserva_y_transiciona_a_goce_sin_doble_descuento()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_future_reservation_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new MutableTestClock(Now);
            const int employeeId = 9912;
            const int vacationId = 99121;
            const string link = "BUK:9912:2026-08-01";
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                db.Employees.Add(new Employee { EmployeeId = employeeId, CompanyId = 2, FullName = "Future SQL",
                    Email = "future-sql@example.test", HireDate = new DateOnly(2026, 8, 1), Status = "activo" });
                db.VacationMovements.Add(SqlOpeningMovement(employeeId, link, "2026-2027", new DateOnly(2026, 8, 1),
                    VacationMovementBag.Legales, 10m, VacationOpeningComponent.Derechos, "future-rights"));
                db.VacationRequests.Add(new VacationRequest { VacationId = vacationId, EmployeeId = employeeId,
                    StartDate = new DateOnly(2026, 12, 4), EndDate = new DateOnly(2026, 12, 6), CalendarDays = 3m,
                    WorkingDays = 3m, Status = "approved", EstadoMapeo = VacationRequestMapeoEstado.Mapeada,
                    RequestedAt = Now.UtcDateTime });
                await db.SaveChangesAsync();
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Vacations:PriorizarLegales"] = "true" }).Build();
            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            var posting = new BukVacationLedgerPostingService(factory, new VacationFifoProposalService(factory, config, clock),
                movementService, clock, Options.Create(new VacationBukLedgerOptions { Enabled = true, DryRun = false, MaxRequests = 20 }));
            var reservedResult = await posting.ProcessAsync(employeeId);
            Assert.Equal(1, reservedResult.Reserved);
            IReadOnlyList<VacationReservationDay> reservation;
            await using (var verifyReserve = new IbrDbContext(options))
            {
                reservation = await VacationReservationBuilder.BuildAsync(verifyReserve, [employeeId], clock.PeruToday());
                Assert.Equal(3m, reservation.Sum(row => row.Days));
                Assert.Equal(0, await verifyReserve.VacationMovements.CountAsync(row => row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce));
            }
            clock.Set(new DateTimeOffset(2026, 12, 7, 17, 0, 0, TimeSpan.Zero));
            var posted = await posting.ProcessAsync(employeeId);
            Assert.Equal(1, posted.Posted);
            await using (var project = new IbrDbContext(options))
                await VacationOfficialLedgerProjection.SynchronizeAsync(project, [employeeId], clock.PeruToday(), clock);
            await using var verify = new IbrDbContext(options);
            var goce = await verify.VacationMovements.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce);
            var assignments = await verify.VacationRequestAssignments.AsNoTracking().Where(row => row.VacationId == vacationId
                && row.MovementId == goce.Id).ToListAsync();
            reservation = await VacationReservationBuilder.BuildAsync(verify, [employeeId], clock.PeruToday());
            var c4 = await verify.LedgerFinales.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId && row.IsCurrent
                && row.Period == "2026-2027" && row.BagType == VacationLedgerCategory.Legales);
            Assert.Equal(-3m, goce.Days);
            Assert.Equal(3m, assignments.Sum(row => row.Days));
            Assert.Empty(reservation);
            Assert.Equal(3m, c4.TakenDays);
            Assert.Equal(7m, c4.PendingBalance);
            Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce));
        }
        finally { await DropDatabaseAsync(master.ConnectionString, databaseName); }
    }

    [SqlServerFact]
    public async Task Reasignacion_manual_a_vencidas_SQL_permanece_tras_reproceso()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_manual_reassign_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            const int employeeId = 9913;
            const int vacationId = 99131;
            const string link = "BUK:9913:2026-01-01";
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                db.Employees.Add(new Employee { EmployeeId = employeeId, CompanyId = 2, FullName = "Reassign SQL",
                    Email = "reassign-sql@example.test", HireDate = new DateOnly(2026, 1, 1), Status = "activo" });
                db.VacationMovements.AddRange(
                    SqlOpeningMovement(employeeId, link, "2026-2027", new DateOnly(2026, 1, 1), VacationMovementBag.Legales, 10m, VacationOpeningComponent.Derechos, "reassign-legal"),
                    SqlOpeningMovement(employeeId, link, "2025-2026", new DateOnly(2025, 1, 1), VacationMovementBag.LegalesVencidas, 10m, VacationOpeningComponent.Derechos, "reassign-expired"));
                db.VacationRequests.Add(new VacationRequest { VacationId = vacationId, EmployeeId = employeeId,
                    StartDate = new DateOnly(2026, 10, 1), EndDate = new DateOnly(2026, 10, 5), CalendarDays = 5m,
                    WorkingDays = 5m, Status = "approved", EstadoMapeo = VacationRequestMapeoEstado.Mapeada,
                    RequestedAt = Now.UtcDateTime });
                await db.SaveChangesAsync();
            }
            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            var posting = new BukVacationLedgerPostingService(factory,
                new VacationFifoProposalService(factory, new ConfigurationBuilder().Build(), clock), movementService,
                clock, Options.Create(new VacationBukLedgerOptions { Enabled = true, DryRun = false, MaxRequests = 20 }));
            Assert.Equal(1, (await posting.ProcessAsync(employeeId)).Posted);
            await movementService.ReasignarGoceAsync(vacationId, new VacationReassignmentInput("Certificación Remuneraciones",
                "remuneraciones@example.test", clock.PeruToday(), [new VacationReassignmentAllocationInput(
                    VacationMovementBag.LegalesVencidas, "2025-2026", 5m)]));
            Assert.Equal(VacationBukPostingAction.Skipped, Assert.Single((await posting.ProcessAsync(employeeId)).Items).Action);
            await using var verify = new IbrDbContext(options);
            var goce = await verify.VacationMovements.AsNoTracking().SingleAsync(row => row.EmployeeId == employeeId
                && row.Type == VacationMovementType.Goce && row.State == VacationMovementState.Vigente && row.ReversalOfMovementId == null);
            var assignment = await verify.VacationRequestAssignments.AsNoTracking().SingleAsync(row => row.VacationId == vacationId
                && row.MovementId == goce.Id);
            Assert.Equal(VacationMovementBag.LegalesVencidas, assignment.Bag);
            Assert.Equal("2025-2026", assignment.Period);
            Assert.Equal(5m, assignment.Days);
            Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.EmployeeId == employeeId && row.Type == VacationMovementType.Goce
                && row.State == VacationMovementState.Vigente && row.ReversalOfMovementId == null));
            Assert.Equal(-5m, goce.Days);
        }
        finally { await DropDatabaseAsync(master.ConnectionString, databaseName); }
    }

    [SqlServerFact]
    public async Task Remuneraciones_SQL_solo_usuario_con_portal_puede_reasignar()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_remuneraciones_auth_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            const int employee = 9711;
            const int vacationId = 97111;
            const string link = "BUK:9711:2026-01-01";
            int authorizedUser;
            int unauthorizedUser;
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                db.Employees.AddRange(
                    new Employee { EmployeeId = employee, CompanyId = 2, FullName = "Auth employee", Email = "auth-employee@example.test", HireDate = new DateOnly(2026, 1, 1), Status = "activo" },
                    new Employee { EmployeeId = 9712, CompanyId = 2, FullName = "Authorized user", Email = "auth-user@example.test", Status = "activo" },
                    new Employee { EmployeeId = 9713, CompanyId = 2, FullName = "Unauthorized user", Email = "no-auth-user@example.test", Status = "activo" });
                var authorizedAppUser = new AppUser { EmployeeId = 9712, EmailCorporativo = "auth-user@example.test", IsActive = true };
                var unauthorizedAppUser = new AppUser { EmployeeId = 9713, EmailCorporativo = "no-auth-user@example.test", IsActive = true };
                db.AppUsers.AddRange(authorizedAppUser, unauthorizedAppUser);
                var remunerationPortal = new Portal { Name = "Remuneraciones", Code = PortalCodes.Remuneraciones,
                    ColorHex = "#123456", Status = PortalStatus.Available, IsActive = true,
                    Sections = [new PortalSection { Title = "Vacaciones", Route = "/remuneraciones/vacaciones",
                        Status = PortalStatus.SectionActive, IsActive = true, DisplayOrder = 1 }] };
                db.Portals.Add(remunerationPortal);
                await db.SaveChangesAsync();
                authorizedUser = authorizedAppUser.UserId;
                unauthorizedUser = unauthorizedAppUser.UserId;
                db.Set<Dictionary<string, object>>("UserPortal").Add(new Dictionary<string, object>
                    { ["UserId"] = authorizedUser, ["PortalId"] = remunerationPortal.PortalId, ["AssignedAt"] = Now.UtcDateTime });
                db.VacationRequests.Add(new VacationRequest { VacationId = vacationId, EmployeeId = employee,
                    StartDate = new DateOnly(2026, 10, 1), EndDate = new DateOnly(2026, 10, 5), CalendarDays = 5m,
                    WorkingDays = 5m, Status = "approved", RequestedAt = Now.UtcDateTime });
                db.VacationMovements.AddRange(
                    new VacationMovement { EmployeeId = employee, Type = VacationMovementType.Goce, Bag = VacationMovementBag.Legales,
                        Date = new DateOnly(2026, 10, 1), Days = -5m, ReferenceType = VacationMovementReference.Solicitud,
                        ReferenceId = vacationId, State = VacationMovementState.Vigente, CreatedBy = "test", CreatedAt = Now.UtcDateTime,
                        VinculoLaboralId = link, EarningPeriodId = "2026-2027", PostingKey = "Auth:goce" },
                    SqlOpeningMovement(employee, link, "2025-2026", new DateOnly(2025, 1, 1), VacationMovementBag.LegalesVencidas,
                        10m, VacationOpeningComponent.Derechos, "auth-expired"));
                await db.SaveChangesAsync();
                var goce = await db.VacationMovements.SingleAsync(row => row.PostingKey == "Auth:goce");
                db.VacationRequestAssignments.Add(new VacationRequestAssignment { VacationId = vacationId,
                    MovementId = goce.Id, Bag = VacationMovementBag.Legales, Period = "2026-2027", Days = 5m,
                    CreatedAt = Now.UtcDateTime, VinculoLaboralId = link, EarningPeriodId = "2026-2027" });
                await db.SaveChangesAsync();
            }

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMemoryCache();
            services.AddSingleton<IDbContextFactory<IbrDbContext>>(factory);
            services.AddSingleton<IPortalService>(provider => new PortalService(factory,
                provider.GetRequiredService<IMemoryCache>(), NullLogger<PortalService>.Instance));
            services.AddSingleton<IPortalAccessService, PortalAccessService>();
            services.AddSingleton<ICurrentUserAccessor, SqlTestCurrentUserAccessor>();
            services.AddAuthorization(config => config.AddPolicy(PortalPolicies.RemuneracionesWrite, policy =>
                policy.AddRequirements(new Ibr.Web.Auth.PortalAccessRequirement(PortalArea.Remuneraciones))));
            services.AddSingleton<IAuthorizationHandler, Ibr.Web.Auth.PortalAccessHandler>();
            await using var provider = services.BuildServiceProvider();
            var authorization = provider.GetRequiredService<IAuthorizationService>();
            var authorizedPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("user_id", authorizedUser.ToString())], "SQLTest"));
            var unauthorizedPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("user_id", unauthorizedUser.ToString())], "SQLTest"));
            Assert.True((await authorization.AuthorizeAsync(authorizedPrincipal, null, PortalPolicies.RemuneracionesWrite)).Succeeded);
            Assert.False((await authorization.AuthorizeAsync(unauthorizedPrincipal, null, PortalPolicies.RemuneracionesWrite)).Succeeded);

            var movementService = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            await movementService.ReasignarGoceAsync(vacationId, new VacationReassignmentInput("Ajuste autorizado por Remuneraciones",
                "auth-user@example.test", clock.PeruToday(), [new VacationReassignmentAllocationInput(
                    VacationMovementBag.LegalesVencidas, "2025-2026", 5m)]));
            await using var verify = new IbrDbContext(options);
            var currentGoce = await verify.VacationMovements.AsNoTracking().SingleAsync(row => row.EmployeeId == employee
                && row.Type == VacationMovementType.Goce && row.State == VacationMovementState.Vigente);
            var assignment = await verify.VacationRequestAssignments.AsNoTracking().SingleAsync(row => row.VacationId == vacationId
                && row.MovementId == currentGoce.Id);
            Assert.Equal(VacationMovementBag.LegalesVencidas, assignment.Bag);
            Assert.Equal("2025-2026", assignment.Period);
            Assert.Equal(5m, assignment.Days);
            Assert.Equal(1, await verify.VacationMovements.CountAsync(row => row.EmployeeId == employee
                && row.Type == VacationMovementType.Goce && row.State == VacationMovementState.Vigente));
        }
        finally { await DropDatabaseAsync(master.ConnectionString, databaseName); }
    }

    [SqlServerFact]
    public async Task ConsolidationRunner_recupera_interrupcion_convalida_y_registra_cambio_sin_republicar()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_consolidation_lifecycle_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        var created = false;
        Exception? failure = null;
        try
        {
            await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
            created = true;
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2027, 12, 9, 18, 0, 0, TimeSpan.Zero));
            var connectionId = await PrepareConsolidationDatabaseAsync(options, baseConnection, isolated.ConnectionString);
            var endpointId = await ReadIntAsync(isolated.ConnectionString,
                "SELECT EndpointID FROM dbo.IntegrationEndpoints WHERE Code=N'vacation-consolidation';");
            const int recoveredEmployee = 9961;
            const int normalEmployee = 9962;
            const string period = "2026-2027";
            var periodStart = new DateOnly(2026, 12, 8);
            await SeedLifecycleEmployeesAsync(options, [recoveredEmployee, normalEmployee], period, periodStart, clock);

            var feed = new ScriptedBukApiClient();
            feed.Set(recoveredEmployee, []);
            feed.Set(normalEmployee, []);
            var pipeline = BuildConsolidationPipeline(factory, clock, feed);
            pipeline.EndpointId = endpointId;
            var initial = await pipeline.Runner.RunAsync(pipeline.EndpointId, IntegrationTrigger.Manual,
                employeeIds: [recoveredEmployee, normalEmployee]);
            Assert.Equal(IntegrationRunStatus.Success, initial.Status);
            Assert.Equal(0, await CountClosuresAsync(factory, [recoveredEmployee, normalEmployee]));
            Assert.Equal(2, await CountTrackingsAsync(factory, [recoveredEmployee, normalEmployee],
                VacationConsolidationTrackingStatus.PendingEvidence));
            Assert.Equal(2, await CountEvidenceRowsAsync(factory, [recoveredEmployee, normalEmployee]));

            feed.Set(recoveredEmployee, [Earned(periodStart, 30m)]);
            feed.Set(normalEmployee, [Earned(periodStart, 30m)]);
            clock.Advance(TimeSpan.FromDays(1));

            // Falla controlada: persiste evidencia y cierre/proyección, pero interrumpe antes
            // de marcar el seguimiento. El siguiente job debe descubrir y recuperar ese cierre.
            await using (var db = await factory.CreateDbContextAsync())
            {
                var tracking = await db.VacationConsolidationTrackings.SingleAsync(row => row.EmployeeId == recoveredEmployee);
                Assert.True(await pipeline.Sync.FetchAndPersistConsolidationFeedAsync(
                    db, connectionId, recoveredEmployee, null, new HashSet<long> { tracking.Id }, default));
                Assert.Equal(3, await CountEvidenceRowsAsync(factory, [recoveredEmployee, normalEmployee]));
                var close = await VacationPeriodCloseV2.ApplyAsync(db, pipeline.MovementService,
                    recoveredEmployee, clock.PeruToday(), clock.UtcStamp());
                Assert.Equal(1, close.Closed);
                await VacationOfficialLedgerProjection.SynchronizeAsync(db, [recoveredEmployee], clock.PeruToday(), clock);
            }

            var recovered = await pipeline.Runner.RunAsync(pipeline.EndpointId, IntegrationTrigger.Manual,
                employeeId: recoveredEmployee);
            var normal = await pipeline.Runner.RunAsync(pipeline.EndpointId, IntegrationTrigger.Manual,
                employeeId: normalEmployee);
            Assert.Equal(IntegrationRunStatus.Success, recovered.Status);
            Assert.Equal(IntegrationRunStatus.Success, normal.Status);
            Assert.Equal(1, await CountClosuresAsync(factory, [recoveredEmployee]));
            Assert.Equal(1, await CountClosuresAsync(factory, [normalEmployee]));
            Assert.Equal(VacationConsolidationTrackingStatus.PendingConvalidation,
                await ReadTrackingStatusAsync(factory, recoveredEmployee));
            Assert.Equal(VacationConsolidationTrackingStatus.PendingConvalidation,
                await ReadTrackingStatusAsync(factory, normalEmployee));
            // El runner vuelve a observar el feed de Recuperado al mismo instante y con
            // resultado/huella idénticos al FetchAndPersist anterior. La clave idempotente
            // reutiliza esa evidencia; el feed de Normal sí agrega su primera fila de 30 días.
            Assert.Equal(4, await CountEvidenceRowsAsync(factory, [recoveredEmployee, normalEmployee]));

            var movementsBeforeConvalidation = await CountMovementsAsync(factory, [recoveredEmployee, normalEmployee]);
            clock.Advance(TimeSpan.FromDays(1));
            feed.Set(normalEmployee, [Earned(periodStart, 29.75m)]);
            var validated = await pipeline.Runner.RunAsync(pipeline.EndpointId, IntegrationTrigger.Manual,
                employeeIds: [recoveredEmployee, normalEmployee]);
            Assert.Equal(IntegrationRunStatus.Success, validated.Status);
            Assert.Equal(VacationConsolidationTrackingStatus.Validated,
                await ReadTrackingStatusAsync(factory, recoveredEmployee));
            Assert.Equal(VacationConsolidationTrackingStatus.ReviewRequired,
                await ReadTrackingStatusAsync(factory, normalEmployee));
            Assert.Equal(movementsBeforeConvalidation,
                await CountMovementsAsync(factory, [recoveredEmployee, normalEmployee]));
            Assert.Equal(30m, await ReadLedgerEarnedAsync(factory, recoveredEmployee, period));
            Assert.Equal(30m, await ReadLedgerEarnedAsync(factory, normalEmployee, period));
            Assert.Equal(2, await CountClosuresAsync(factory, [recoveredEmployee, normalEmployee]));
            Assert.Equal(6, await CountEvidenceRowsAsync(factory, [recoveredEmployee, normalEmployee]));
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            if (created)
            {
                try
                {
                    await DropDatabaseAsync(master.ConnectionString, databaseName);
                    Assert.Equal(0, await ReadIntAsync(master.ConnectionString,
                        $"SELECT CASE WHEN DB_ID(N'{databaseName}') IS NULL THEN 0 ELSE 1 END;"));
                }
                catch (Exception cleanupException)
                {
                    if (failure is null) throw;
                    failure.Data["DatabaseCleanupException"] = cleanupException;
                }
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [SqlServerFact]
    public async Task Sync_general_y_consolidacion_comparten_lock_y_serializan_feeds_del_mismo_empleado()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_consolidation_concurrency_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var isolated = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        var created = false;
        Exception? failure = null;
        var apiGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{databaseName}];");
            created = true;
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(isolated.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2027, 12, 10, 18, 0, 0, TimeSpan.Zero));
            var connectionId = await PrepareConsolidationDatabaseAsync(options, baseConnection, isolated.ConnectionString);
            var endpointId = await ReadIntAsync(isolated.ConnectionString,
                "SELECT EndpointID FROM dbo.IntegrationEndpoints WHERE Code=N'vacation-consolidation';");
            const int employeeId = 9963;
            const string period = "2026-2027";
            var periodStart = new DateOnly(2026, 12, 8);
            await SeedLifecycleEmployeesAsync(options, [employeeId], period, periodStart, clock);

            var pipeline = BuildConsolidationPipeline(factory, clock, new ScriptedBukApiClient());
            pipeline.EndpointId = endpointId;
            await pipeline.State.EnsurePendingAsync(employeeId, $"BUK:{employeeId}:2026-12-08", period, periodStart);
            var oldSnapshot = new[] { Earned(new DateOnly(2025, 12, 8), 30m) };
            var freshSnapshot = new[] { Earned(new DateOnly(2025, 12, 8), 30m), Earned(periodStart, 30m) };
            var api = new ScriptedBukApiClient();
            var activeCalls = 0;
            var maxActiveCalls = 0;
            var earnedCalls = 0;
            api.EarnedHandler = async (_, cancellationToken) =>
            {
                var active = Interlocked.Increment(ref activeCalls);
                UpdateMaximum(ref maxActiveCalls, active);
                var call = Interlocked.Increment(ref earnedCalls);
                try
                {
                    if (call == 1)
                    {
                        apiGate.TrySetResult();
                        await api.ReleaseFirstCall.Task.WaitAsync(cancellationToken);
                        return oldSnapshot;
                    }
                    return freshSnapshot;
                }
                finally { Interlocked.Decrement(ref activeCalls); }
            };
            pipeline = BuildConsolidationPipeline(factory, clock, api);
            pipeline.EndpointId = endpointId;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var generalTask = pipeline.Sync.SyncEmployeeAsync(connectionId, employeeId, cancellation.Token);
            await apiGate.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var dedicatedTask = pipeline.Runner.RunAsync(pipeline.EndpointId, IntegrationTrigger.Manual,
                employeeId: employeeId, cancellationToken: cancellation.Token);
            await Task.Delay(300, cancellation.Token);
            Assert.Equal(1, Volatile.Read(ref earnedCalls));
            api.ReleaseFirstCall.TrySetResult();
            await Task.WhenAll(generalTask, dedicatedTask).WaitAsync(TimeSpan.FromSeconds(40));

            Assert.Equal(2, earnedCalls);
            Assert.Equal(1, maxActiveCalls);
            Assert.Equal(IntegrationRunStatus.Success, dedicatedTask.Result.Status);
            Assert.Equal(1, await CountCurrentPeriodApiRowsAsync(factory, employeeId, periodStart));
            Assert.Equal(1, await CountClosuresAsync(factory, [employeeId]));
            Assert.Equal(VacationConsolidationTrackingStatus.PendingConvalidation,
                await ReadTrackingStatusAsync(factory, employeeId));
            Assert.Equal(30m, await ReadLedgerEarnedAsync(factory, employeeId, period));
            Assert.Equal(5m, await ReadLedgerTakenAsync(factory, employeeId, period));
            Assert.Equal(25m, await ReadLedgerBalanceAsync(factory, employeeId, period));
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            apiGate.TrySetResult();
            if (created)
            {
                try
                {
                    await DropDatabaseAsync(master.ConnectionString, databaseName);
                    Assert.Equal(0, await ReadIntAsync(master.ConnectionString,
                        $"SELECT CASE WHEN DB_ID(N'{databaseName}') IS NULL THEN 0 ELSE 1 END;"));
                }
                catch (Exception cleanupException)
                {
                    if (failure is null) throw;
                    failure.Data["DatabaseCleanupException"] = cleanupException;
                }
            }
        }
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [SqlServerFact]
    public async Task Regularizacion_Sonia_aprueba_dryrun_revalida_huella_y_aplica_idempotentemente_en_sqlserver()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_regularization_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(testConnection.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 15, 0, 0, TimeSpan.Zero));
            const int employeeId = 9970;
            const int vacationId = 99701;
            const string link = "BUK:9970:2020-01-01";
            var right = new VacationRegularizationRightTarget("2025-2026", 29.4167m, link,
                "2025-2026", true, true);
            var aggregates = new[]
            {
                new VacationRegularizationAggregateConsumptionTarget(vacationId, 27m, "2025-2026",
                    30m, 29.4167m, 24.4167m, 5m, link, "2025-2026", true, true),
                new VacationRegularizationAggregateConsumptionTarget(vacationId, 27m, "2026-2027",
                    2m, 2.5833m, 2.5833m, 0m, link, "2026-2027", true, true),
            };

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.Employees.Add(new Employee
                {
                    EmployeeId = employeeId, CompanyId = 2, FullName = "Sonia sintética",
                    Email = "sonia-sql-test@example.test", HireDate = new DateOnly(2020, 1, 1), Status = "activo",
                });
                db.VacationRequests.Add(new VacationRequest
                {
                    VacationId = vacationId, EmployeeId = employeeId,
                    StartDate = new DateOnly(2026, 11, 1), EndDate = new DateOnly(2026, 11, 27),
                    CalendarDays = 27m, WorkingDays = 19m, Status = "approved", RequestedAt = Now.UtcDateTime,
                });
                db.VacationMovements.AddRange(
                    RegularizationOpening(employeeId, link, "2025-2026", 30m, VacationOpeningComponent.Derechos, "rights"),
                    RegularizationOpening(employeeId, link, "2025-2026", -30m, VacationOpeningComponent.GoceMacro, "prior-consumption"),
                    RegularizationOpening(employeeId, link, "2026-2027", -2m, VacationOpeningComponent.GoceMacro, "current-consumption"),
                    RegularizationOpening(employeeId, link, "2026-2027", 25.75m, VacationOpeningComponent.Truncas, "truncas"));
                await db.SaveChangesAsync();
            }

            var simulator = new VacationLedgerRegularizationSimulationService(factory);
            var service = new VacationLedgerRegularizationApplyService(factory, simulator, new AllowAllWriteGuard(), clock);
            var dryRun = await service.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(
                employeeId, [right], [], aggregates));
            Assert.Equal("DryRun", dryRun.Status);
            Assert.Equal(4, await CountMovementsAsync(factory, [employeeId]));
            Assert.Equal(0, await CountLedgerRowsAsync(factory, employeeId));

            var approved = new VacationLedgerRegularizationApplyCommand(employeeId, [right], [], aggregates,
                DryRun: false, CandidateApproved: true, ApprovedSimulationKey: dryRun.Simulation.SimulationKey,
                Actor: "certification@example.test");
            await using (var db = new IbrDbContext(options))
            {
                db.VacationMovements.Add(RegularizationOpening(employeeId, link, "2025-2026", 0.0001m,
                    "Ajuste", "stale-plan"));
                // La restricción histórica rechaza cero; el cambio mínimo de 0.0001 prueba que la huella
                // revalida el estado decimal exacto antes de persistir el plan aprobado.
                await db.SaveChangesAsync();
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(approved));
            Assert.Equal(5, await CountMovementsAsync(factory, [employeeId]));
            Assert.Equal(0, await CountMovementsWithPostingAsync(factory, employeeId, "Regularize:"));

            var refreshedDryRun = await service.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(
                employeeId, [right], [], aggregates));
            var mismatchedPlan = approved with
            {
                ApprovedSimulationKey = refreshedDryRun.Simulation.SimulationKey,
                RightTargets = [right with { EarnedDays = 29.4168m }],
            };
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(mismatchedPlan));
            Assert.Equal(5, await CountMovementsAsync(factory, [employeeId]));

            var accepted = approved with { ApprovedSimulationKey = refreshedDryRun.Simulation.SimulationKey };
            var concurrent = await Task.WhenAll(service.ExecuteAsync(accepted), service.ExecuteAsync(accepted));
            Assert.Contains(concurrent, result => result.Status == "Aplicada");
            Assert.Contains(concurrent, result => result.Status == "YaAplicada");
            var applied = concurrent.Single(result => result.Status == "Aplicada");
            Assert.Equal("Aplicada", applied.Status);
            Assert.Equal(3, applied.MovementsInserted);
            Assert.Equal(8, await CountMovementsAsync(factory, [employeeId]));
            Assert.Equal(4, await CountOpeningMovementsAsync(factory, employeeId));
            Assert.Equal(32m, await SumTakenAsync(factory, employeeId));
            Assert.Equal(29.4167m, applied.Simulation.After.Single(row => row.Period == "2025-2026").Ganadas);
            Assert.Equal(29.4167m, applied.Simulation.After.Single(row => row.Period == "2025-2026").Tomadas);
            Assert.Equal(2.5833m, applied.Simulation.After.Single(row => row.Period == "2026-2027").Tomadas);
            Assert.Equal(23.1667m, applied.Simulation.After.Sum(row => row.Saldo));

            var replay = await service.ExecuteAsync(accepted);
            Assert.Equal("YaAplicada", replay.Status);
            Assert.Equal(8, await CountMovementsAsync(factory, [employeeId]));
            Assert.Equal(0, replay.MovementsInserted);
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Regularizacion_revierte_todos_los_cambios_si_falla_la_proyeccion_sqlserver()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_regularization_rollback_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(testConnection.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            const int employeeId = 9971;
            const string link = "BUK:9971:2020-01-01";
            var right = new VacationRegularizationRightTarget("2025-2026", 29.4167m, link, "2025-2026", true, true);
            var aggregates = new[]
            {
                new VacationRegularizationAggregateConsumptionTarget(99711, 27m, "2025-2026", 30m,
                    29.4167m, 24.4167m, 5m, link, "2025-2026", true, true),
                new VacationRegularizationAggregateConsumptionTarget(99711, 27m, "2026-2027", 2m,
                    2.5833m, 2.5833m, 0m, link, "2026-2027", true, true),
            };
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.Employees.Add(new Employee { EmployeeId = employeeId, CompanyId = 2, FullName = "Sonia rollback",
                    Email = "sonia-rollback@example.test", HireDate = new DateOnly(2020, 1, 1), Status = "activo" });
                db.VacationRequests.Add(new VacationRequest { VacationId = 99711, EmployeeId = employeeId,
                    StartDate = new DateOnly(2026, 11, 1), EndDate = new DateOnly(2026, 11, 27), CalendarDays = 27m,
                    WorkingDays = 19m, Status = "approved", RequestedAt = Now.UtcDateTime });
                db.VacationMovements.AddRange(
                    RegularizationOpening(employeeId, link, "2025-2026", 30m, VacationOpeningComponent.Derechos, "rights"),
                    RegularizationOpening(employeeId, link, "2025-2026", -30m, VacationOpeningComponent.GoceMacro, "prior"),
                    RegularizationOpening(employeeId, link, "2026-2027", -2m, VacationOpeningComponent.GoceMacro, "current"),
                    RegularizationOpening(employeeId, link, "2026-2027", 25.75m, VacationOpeningComponent.Truncas, "truncas"));
                await db.SaveChangesAsync();
            }
            var service = new VacationLedgerRegularizationApplyService(factory,
                new VacationLedgerRegularizationSimulationService(factory), new AllowAllWriteGuard(), clock);
            var preview = await service.ExecuteAsync(new VacationLedgerRegularizationApplyCommand(employeeId, [right], [], aggregates));
            await ExecuteAsync(testConnection.ConnectionString, """
                CREATE TRIGGER dbo.FailLedgerProjection ON dbo.Vacaciones_LedgerFinal AFTER INSERT, UPDATE AS
                BEGIN
                    THROW 51971, 'Controlled failure after regularization postings, during official projection.', 1;
                END;
                """);
            var approved = new VacationLedgerRegularizationApplyCommand(employeeId, [right], [], aggregates,
                DryRun: false, CandidateApproved: true, ApprovedSimulationKey: preview.Simulation.SimulationKey,
                Actor: "certification@example.test");
            var failure = await Assert.ThrowsAsync<DbUpdateException>(() => service.ExecuteAsync(approved));
            Assert.IsType<SqlException>(failure.InnerException);
            Assert.Equal(4, await CountMovementsAsync(factory, [employeeId]));
            Assert.Equal(0, await CountMovementsWithPostingAsync(factory, employeeId, "Regularize:"));
            Assert.Equal(0, await CountLedgerRowsAsync(factory, employeeId));
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Reproyeccion_SQLServer_es_atomica_transaccional_idempotente_y_no_elimina_periodos_ausentes()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_reprojection_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };
        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(testConnection.ConnectionString).Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            const int projectionEmployee = 9980;
            const int transactionEmployee = 9981;
            const int ambiguousEmployee = 9982;
            var today = new DateOnly(2026, 11, 19);
            var projectionLink = $"BUK:{projectionEmployee}:2020-01-01";
            var transactionLink = $"BUK:{transactionEmployee}:2020-01-01";
            var ambiguousLink = $"BUK:{ambiguousEmployee}:2020-01-01";
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                foreach (var (id, name, email) in new[]
                         {
                             (projectionEmployee, "Projection", "projection@example.test"),
                             (transactionEmployee, "Transaction", "transaction@example.test"),
                             (ambiguousEmployee, "Ambiguous", "ambiguous@example.test"),
                         })
                    db.Employees.Add(new Employee { EmployeeId = id, CompanyId = 2, FullName = name, Email = email,
                        HireDate = new DateOnly(2020, 1, 1), Status = "activo" });
                db.Employees.Local.Single(employee => employee.EmployeeId == ambiguousEmployee).HireDate = null;
                db.EmployeePeriods.AddRange(
                    new EmployeePeriod { EmployeeId = ambiguousEmployee, PreviousHireDate = new DateOnly(2020, 1, 1),
                        TerminationDate = new DateOnly(2021, 6, 30), VinculoLaboralId = $"BUK:{ambiguousEmployee}:2020-01-01" },
                    new EmployeePeriod { EmployeeId = ambiguousEmployee, PreviousHireDate = new DateOnly(2021, 1, 1),
                        TerminationDate = new DateOnly(2022, 6, 30), VinculoLaboralId = $"BUK:{ambiguousEmployee}:2021-01-01" });
                db.VacationMovements.AddRange(
                    RegularizationOpening(projectionEmployee, projectionLink, "2025-2026", 29.5833m,
                        VacationMovementType.Devengo, "source-right"),
                    RegularizationOpening(transactionEmployee, transactionLink, "2025-2026", 30m,
                        VacationMovementType.Devengo, "transaction-right"),
                    RegularizationOpening(ambiguousEmployee, ambiguousLink, "2025-2026", 28m,
                        VacationMovementType.Devengo, "ambiguous-right"));
                db.VacationMovements.Local.Single(movement => movement.EmployeeId == ambiguousEmployee).VinculoLaboralId = null;
                db.LedgerFinales.Add(new VacationLedgerFinal
                {
                    EmployeeId = projectionEmployee, Period = "2024-2025", BagType = VacationLedgerCategory.Legales,
                    EarnedDays = 11m, PendingBalance = 11m, IsCurrent = true,
                    VinculoLaboralId = projectionLink, EarningPeriodId = "2024-2025", CalculatedAt = Now.UtcDateTime,
                });
                db.LedgerFinales.Add(new VacationLedgerFinal { EmployeeId = ambiguousEmployee, Period = "2025-2026",
                    BagType = VacationLedgerCategory.Legales, EarnedDays = 14m, PendingBalance = 14m,
                    IsCurrent = true, VinculoLaboralId = null, EarningPeriodId = "2025-2026", CalculatedAt = Now.UtcDateTime });
                await db.SaveChangesAsync();
            }

            var dryRunService = new VacationLedgerReprojectionDryRunService(factory, clock);
            var dryRunFingerprints = new Dictionary<int, string>();
            foreach (var employeeId in new[] { projectionEmployee, transactionEmployee, ambiguousEmployee })
                dryRunFingerprints[employeeId] = await ReadLedgerFingerprintAsync(factory, employeeId);
            var dryRun = await dryRunService.RunAsync(today);
            Assert.Contains(dryRun.Differences, row => row.EmployeeId == projectionEmployee && row.Status == "Insertar");
            Assert.Contains(dryRun.Differences, row => row.EmployeeId == projectionEmployee
                && row.Period == "2024-2025" && row.Status == "Conservar sin retiro");
            Assert.Contains(dryRun.BlockedEmployees.Keys, id => id == ambiguousEmployee);
            foreach (var (employeeId, fingerprint) in dryRunFingerprints)
                Assert.Equal(fingerprint, await ReadLedgerFingerprintAsync(factory, employeeId));

            await using (var db = new IbrDbContext(options))
            {
                var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [projectionEmployee], today, clock);
                Assert.Equal(1, result.Inserted);
                Assert.Empty(result.BlockedEmployees);
            }
            Assert.Equal(1, await CountCurrentLedgerPeriodAsync(factory, projectionEmployee, "2024-2025"));
            await using (var db = new IbrDbContext(options))
            {
                var replay = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [projectionEmployee], today, clock);
                Assert.Equal(1, replay.Unchanged);
                Assert.Equal(0, replay.Inserted);
            }

            await using (var db = new IbrDbContext(options))
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [transactionEmployee], today, clock);
                Assert.Equal(1, result.Inserted);
                Assert.Equal(1, await db.LedgerFinales.CountAsync(row => row.EmployeeId == transactionEmployee));
                await transaction.RollbackAsync();
            }
            Assert.Equal(0, await CountLedgerRowsAsync(factory, transactionEmployee));
            await using (var db = new IbrDbContext(options))
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [transactionEmployee], today, clock);
                Assert.Equal(1, result.Inserted);
                await transaction.CommitAsync();
            }
            Assert.Equal(1, await CountCurrentLedgerPeriodAsync(factory, transactionEmployee, "2025-2026"));

            var ambiguousBefore = await ReadLedgerFingerprintAsync(factory, ambiguousEmployee);
            await using (var db = new IbrDbContext(options))
            {
                var result = await VacationOfficialLedgerProjection.SynchronizeAsync(db, [ambiguousEmployee], today, clock);
                Assert.Contains(ambiguousEmployee, result.BlockedEmployees.Keys);
            }
            Assert.Equal(ambiguousBefore, await ReadLedgerFingerprintAsync(factory, ambiguousEmployee));

            await ExecuteAsync(testConnection.ConnectionString, """
                CREATE TRIGGER dbo.FailProjection ON dbo.Vacaciones_LedgerFinal AFTER INSERT, UPDATE AS
                BEGIN
                    IF EXISTS (SELECT 1 FROM inserted WHERE EmployeeID = 9983)
                        THROW 51983, 'Controlled failure during official ledger projection.', 1;
                END;
                """);
            await using (var db = new IbrDbContext(options))
            {
                db.Employees.Add(new Employee { EmployeeId = 9983, CompanyId = 2, FullName = "Rollback",
                    Email = "rollback-projection@example.test", HireDate = new DateOnly(2020, 1, 1), Status = "activo" });
                db.VacationMovements.Add(RegularizationOpening(9983, "BUK:9983:2020-01-01", "2025-2026", 30m,
                    VacationMovementType.Devengo, "rollback-right"));
                await db.SaveChangesAsync();
            }
            await using (var db = new IbrDbContext(options))
            {
                var failure = await Assert.ThrowsAsync<DbUpdateException>(() => VacationOfficialLedgerProjection.SynchronizeAsync(
                    db, [9983], today, clock));
                Assert.IsType<SqlException>(failure.InnerException);
            }
            Assert.Equal(0, await CountLedgerRowsAsync(factory, 9983));
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Reparacion_general_detecta_aplica_y_es_idempotente()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_close_repair_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var clock = new FixedClock(Now);
            var factory = new TestDbContextFactory(options);
            const string period = "2021-2022";
            var cutoff = new DateOnly(2021, 12, 31);
            var start = new DateOnly(2021, 1, 1);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.VacationDefinitions.AddRange(
                    new VacationDefinition { DefinitionId = 8, Code = "general", Name = "General" },
                    new VacationDefinition
                    {
                        DefinitionId = 16,
                        Code = "politica_legales_vencidas",
                        Name = "Politica Legales vencidas",
                        VacationTypeCode = "legales_vencidas",
                        VacationTypeName = "Legales vencidas",
                    });

                async Task SeedCase(int employeeId, decimal incorrectTarget, decimal vencidas, bool opening)
                {
                    var vinculo = $"BUK:{employeeId}:2020-01-01";
                    db.Employees.Add(new Employee
                    {
                        EmployeeId = employeeId,
                        CompanyId = 2,
                        FullName = $"Reparacion {employeeId}",
                        Email = $"{employeeId}@example.test",
                        DocumentType = "DNI",
                        DocumentNumber = $"R{employeeId}",
                        HireDate = new DateOnly(2020, 1, 1),
                        Status = "activo",
                    });
                    if (vencidas > 0m)
                    {
                        db.PeriodosApiBuk.Add(new VacationApiBuk
                        {
                            EmployeeId = employeeId,
                            VacationDefinitionId = 16,
                            PeriodStartDate = start,
                            EarnedDays = vencidas,
                            IsProportional = false,
                            SyncedAt = Now.UtcDateTime,
                        });
                    }
                    if (incorrectTarget >= vencidas && vencidas > 0m)
                    {
                        db.PeriodosApiBuk.Add(new VacationApiBuk
                        {
                            EmployeeId = employeeId,
                            VacationDefinitionId = 8,
                            PeriodStartDate = start,
                            EarnedDays = incorrectTarget - vencidas,
                            IsProportional = false,
                            SyncedAt = Now.UtcDateTime,
                        });
                    }
                    else if (vencidas == 0m && incorrectTarget > 0m)
                    {
                        db.PeriodosApiBuk.Add(new VacationApiBuk
                        {
                            EmployeeId = employeeId,
                            VacationDefinitionId = 8,
                            PeriodStartDate = start,
                            EarnedDays = incorrectTarget,
                            IsProportional = false,
                            SyncedAt = Now.UtcDateTime,
                        });
                    }

                    var closure = new VacationClosure
                    {
                        EmployeeId = employeeId,
                        VinculoLaboralId = vinculo,
                        EarningPeriodId = period,
                        Period = period,
                        CutoffDate = cutoff,
                        EarnedDays = incorrectTarget,
                        TakenDays = 30m,
                        RecognizedRights = 30m,
                        CompensatedDays = 0m,
                        ClosingBalance = incorrectTarget - 30m,
                        ClosedBy = "Run82",
                        ClosedAt = Now.UtcDateTime,
                    };
                    db.VacationClosures.Add(closure);
                    await db.SaveChangesAsync();

                    var residual = incorrectTarget - 30m;
                    if (residual > 0m)
                    {
                        db.VacationMovements.Add(new VacationMovement
                        {
                            EmployeeId = employeeId,
                            Type = VacationMovementType.Devengo,
                            Bag = VacationMovementBag.Legales,
                            Period = period,
                            Date = cutoff,
                            Days = residual,
                            ReferenceType = VacationMovementReference.Cierre,
                            ReferenceId = closure.Id,
                            Reason = "Residual incorrecto",
                            State = VacationMovementState.Vigente,
                            CreatedBy = "Run82",
                            CreatedAt = Now.UtcDateTime,
                            VinculoLaboralId = vinculo,
                            EarningPeriodId = period,
                            OpeningRunId = opening ? 847 : null,
                            PostingKey = $"IncorrectClosing:{closure.Id}:{employeeId}",
                            SourceSystem = VacationMovementSource.Ibr,
                        });
                        await db.SaveChangesAsync();
                    }

                    return;
                }

                await SeedCase(6887, 42m, 12m, opening: false);
                await SeedCase(6888, 35m, 5m, opening: false);
                await SeedCase(6889, 30m, 0m, opening: false);
                await SeedCase(6890, 42m, -1m, opening: false);
                await SeedCase(6891, 42m, 12m, opening: true);
                await SeedCase(6892, 42m, 12m, opening: false);
            }

            var service = new VacationClosingRepairService(factory, clock);
            var diagnostics = await service.DiagnoseAsync();
            var byEmployee = diagnostics.ToDictionary(row => row.EmployeeId);
            Assert.Equal(VacationClosingRepairStatus.Incorrect, byEmployee[6887].Status);
            Assert.Equal(12m, byEmployee[6887].Difference);
            Assert.Equal(VacationClosingRepairStatus.Incorrect, byEmployee[6888].Status);
            Assert.Equal(5m, byEmployee[6888].Difference);
            Assert.Equal(VacationClosingRepairStatus.Valid, byEmployee[6889].Status);
            Assert.Equal(VacationClosingRepairStatus.InsufficientEvidence, byEmployee[6890].Status);
            Assert.Equal(VacationClosingRepairStatus.Protected, byEmployee[6891].Status);
            Assert.Equal(VacationClosingRepairStatus.Incorrect, byEmployee[6892].Status);

            var concurrentId = byEmployee[6892].ClosureId;
            var concurrent = await Task.WhenAll(
                service.ApplyAsync([concurrentId], "RepairConcurrentA"),
                service.ApplyAsync([concurrentId], "RepairConcurrentB"));
            var concurrentStatuses = concurrent.SelectMany(rows => rows).Select(row => row.Status).ToList();
            Assert.Contains(VacationClosingRepairStatus.Applied, concurrentStatuses);
            Assert.Contains(VacationClosingRepairStatus.AlreadyComplete, concurrentStatuses);

            var incorrectIds = new[] { byEmployee[6887].ClosureId, byEmployee[6888].ClosureId };
            var applied = await service.ApplyAsync(incorrectIds, "RepairTest");
            Assert.All(applied, row => Assert.Equal(VacationClosingRepairStatus.Applied, row.Status));

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6887].ClosureId}:v1"));
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6888].ClosureId}:v1"));
                Assert.Equal(1, await db.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6892].ClosureId}:v1"));
                Assert.Equal(30m, (await db.VacationClosures.SingleAsync(row =>
                    row.EmployeeId == 6887 && row.Period == period)).EarnedDays);
                Assert.Equal(0m, (await db.VacationClosures.SingleAsync(row =>
                    row.EmployeeId == 6887 && row.Period == period)).ClosingBalance);
            }

            var replay = await service.ApplyAsync(incorrectIds, "RepairTest");
            Assert.All(replay, row => Assert.Equal(VacationClosingRepairStatus.AlreadyComplete, row.Status));

            await using (var verify = new IbrDbContext(options))
            {
                Assert.Equal(1, await verify.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6887].ClosureId}:v1"));
                Assert.Equal(1, await verify.VacationMovements.CountAsync(row =>
                    row.PostingKey == $"RepairClosing:{byEmployee[6888].ClosureId}:v1"));
            }
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    [SqlServerFact]
    public async Task Cierres_concurrentes_por_vinculo_periodo_son_idempotentes_y_sin_deadlock()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_close_it_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;
            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(Now);
            var employees = Enumerable.Range(9910, 5).ToArray();
            const string period = "2025-2026";
            var hireDate = new DateOnly(2025, 8, 1);

            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                foreach (var employeeId in employees)
                {
                    var vinculo = $"BUK:{employeeId}:2025-08-01";
                    db.Employees.Add(new Employee
                    {
                        EmployeeId = employeeId,
                        CompanyId = 2,
                        FullName = $"Cierre concurrente {employeeId}",
                        Email = $"{employeeId}@example.test",
                        DocumentType = "DNI",
                        DocumentNumber = $"99{employeeId}",
                        HireDate = hireDate,
                        Status = "activo",
                    });
                    db.VacationMovements.AddRange(
                        OpeningMovement(employeeId, vinculo, "Derechos", VacationMovementBag.Legales, 20m),
                        OpeningMovement(employeeId, vinculo, "Truncas", VacationMovementBag.Truncas, 10m),
                        OpeningMovement(employeeId, vinculo, "Goce", VacationMovementBag.Legales, -4m));
                }

                await db.SaveChangesAsync();
            }

            var service = new VacationMovementService(factory, new AllowAllWriteGuard(), clock);
            VacationEarningCloseCommand Command(int employeeId) => new(
                employeeId,
                $"BUK:{employeeId}:2025-08-01",
                period,
                period,
                TargetRight: 30m,
                RecognizedRights: 0m,
                ConsumedDays: 0m,
                ClosureDate: new DateOnly(2026, 7, 31),
                Actor: "ConcurrencyTest",
                PostingKeyPrefix: $"Close:concurrent:{employeeId}");

            // Misma clave: debe crear un cierre y dos piernas, y las demás ejecuciones deben
            // reutilizar exactamente el mismo resultado.
            var sameKey = Enumerable.Range(0, 8)
                .Select(_ => service.RegistrarCierrePeriodoAsync(Command(employees[0])))
                .ToArray();
            var sameResults = await Task.WhenAll(sameKey);
            var expectedIds = sameResults[0].Select(row => row.MovementId).OrderBy(id => id).ToArray();
            Assert.All(sameResults, rows =>
                Assert.Equal(expectedIds, rows.Select(row => row.MovementId).OrderBy(id => id)));

            // Claves distintas: todas deben terminar sin deadlock ni duplicar su propio cierre.
            var differentResults = await Task.WhenAll(
                employees.Select(employeeId => service.RegistrarCierrePeriodoAsync(Command(employeeId))));
            Assert.All(differentResults, rows => Assert.Equal(2, rows.Count));

            await using var verify = new IbrDbContext(options);
            Assert.Equal(employees.Length, await verify.VacationClosures
                .CountAsync(row => row.EmployeeId >= 9910 && row.EmployeeId < 9915));
            Assert.Equal(1, await verify.VacationClosures
                .CountAsync(row => row.EmployeeId == employees[0]));
            Assert.Equal(employees.Length * 2, await verify.VacationMovements
                .CountAsync(row => row.EmployeeId >= 9910 && row.EmployeeId < 9915
                                   && row.ReferenceType == VacationMovementReference.Cierre));
        }
        finally
        {
            await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
        }
    }

    private static VacationMovement OpeningMovement(
        int employeeId,
        string vinculo,
        string component,
        string bag,
        decimal days) =>
        new()
        {
            EmployeeId = employeeId,
            Type = VacationMovementType.Ajuste,
            Bag = bag,
            Period = "2025-2026",
            Date = new DateOnly(2025, 8, 1),
            Days = days,
            ReferenceType = VacationMovementReference.Apertura,
            State = VacationMovementState.Vigente,
            CreatedBy = "test",
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = vinculo,
            EarningPeriodId = "2025-2026",
            PostingKey = $"Opening:concurrent:{employeeId}:{component}",
            SourceSystem = VacationMovementSource.Opening,
            SourceRecordKey = component switch
            {
                "Derechos" => VacationOpeningComponent.Derechos,
                "Truncas" => VacationOpeningComponent.Truncas,
                "Goce" => VacationOpeningComponent.Goce,
                _ => component,
            },
        };

    private static async Task SeedAsync(IbrDbContext db)
    {
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.Add(new Employee
        {
            EmployeeId = EmployeeId,
            CompanyId = 2,
            FullName = "Ledger V2 SQL",
            Email = "ledger.v2.sql@example.test",
            DocumentType = "DNI",
            DocumentNumber = "99010001",
            HireDate = HireDate,
            Status = "activo",
        });
        db.VacationRequests.Add(new VacationRequest
        {
            VacationId = RequestId,
            EmployeeId = EmployeeId,
            StartDate = new DateOnly(2026, 11, 2),
            EndDate = new DateOnly(2026, 11, 6),
            CalendarDays = 5m,
            WorkingDays = 5m,
            Status = "approved",
            RequestedAt = Now.UtcDateTime,
            ApprovedAt = Now.UtcDateTime,
        });
        await db.SaveChangesAsync();
    }

    [SqlServerFact]
    public async Task Incorporacion_historica_adquiere_applock_sin_sql_no_componible()
    {
        var baseConnection = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!;
        var databaseName = $"ibr_historical_inc_{Guid.NewGuid():N}";
        var masterConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName };

        await ExecuteAsync(masterConnection.ConnectionString, $"CREATE DATABASE [{databaseName}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(testConnection.ConnectionString, sql => sql.EnableRetryOnFailure(maxRetryCount: 3))
                .Options;

            const int employeeId = 9950;
            const string period = "2025-2026";
            const string vinculo = "BUK:9950:2020-01-01";
            await using (var db = new IbrDbContext(options))
            {
                await CreateSchemaAsync(db);
                db.Companies.Add(new Company { CompanyId = 2, Name = "IBR", IsActive = true });
                db.Employees.Add(new Employee
                {
                    EmployeeId = employeeId,
                    CompanyId = 2,
                    FullName = "Incorporaci�n Hist�rica SQL",
                    Email = "historico@example.test",
                    HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo",
                });
                db.LedgerFinales.Add(new VacationLedgerFinal
                {
                    EmployeeId = employeeId,
                    Period = period,
                    VinculoLaboralId = vinculo,
                    BagType = VacationLedgerCategory.Legales,
                    CompensatedDays = 5m,
                    IsCurrent = true,
                    CalculatedAt = Now.UtcDateTime,
                });
                await db.SaveChangesAsync();
            }

            var candidate = HistoricalPurchase(employeeId, period, vinculo);
            await using (var db = new IbrDbContext(options))
            {
                var result = await VacationHistoricalIncorporationWriter.WriteAsync(
                    db, [candidate], "sqlserver-test", "regresi�n applock", Now.UtcDateTime);
                Assert.True(result.Ejecutada, string.Join(" | ", result.Errores));
                Assert.Equal(1, result.ComprasInsertadas);
            }

            await using (var db = new IbrDbContext(options))
            {
                Assert.Equal(1, await db.AcuerdosCompra.CountAsync(row => row.EmployeeId == employeeId));
                Assert.Equal(1, await db.HistoricalIncorporationAudits.CountAsync(row => row.EmployeeId == employeeId));
                Assert.Equal(0, await db.VacationMovements.CountAsync(row => row.EmployeeId == employeeId));
            }

            await using (var db = new IbrDbContext(options))
            {
                var replay = await VacationHistoricalIncorporationWriter.WriteAsync(
                    db, [candidate], "sqlserver-test", "regresi�n applock", Now.UtcDateTime);
                Assert.True(replay.Ejecutada, string.Join(" | ", replay.Errores));
                Assert.Equal(0, replay.ComprasInsertadas);
                Assert.Equal(1, replay.Omitidos);
            }
        }
        finally
        {
            try
            {
                await DropDatabaseAsync(masterConnection.ConnectionString, databaseName);
            }
            catch (SqlException)
            {
                // Azure SQL puede impedir ALTER/DROP de bases temporalmente; la validación
                // funcional ya terminó y la base de prueba no contiene datos operativos.
            }
        }
    }

    private static ConciliacionHistoricaRegistroDto HistoricalPurchase(int employeeId, string period, string vinculo) =>
        new(
            Id: $"Compra:{employeeId}:{period}:applock",
            Tipo: ConciliacionHistoricaTipo.Compra,
            EmployeeId: employeeId,
            Documento: "99999999",
            Colaborador: "Incorporaci�n Hist�rica SQL",
            EstadoLaboral: "activo",
            VinculoLaboralId: vinculo,
            Periodo: period,
            CategoriaOriginal: "COMPRA",
            CategoriaNormalizada: ConciliacionHistoricaTipo.Compra,
            Dias: 5m,
            Archivo: "prueba.xlsx",
            Hoja: "Hoja1",
            Fila: 2,
            FechaInicio: new DateOnly(2025, 1, 1),
            FechaFin: new DateOnly(2025, 1, 5),
            FechaDocumento: null,
            DocumentoLegal: null,
            MovimientoContableId: null,
            DiasReconocidosLedger: 5m,
            EvidenciaBuk: null,
            NivelConfianza: "Media",
            Clasificacion: ConciliacionHistoricaClasificacion.ContabilizadaPendienteDocumento,
            TablaDestino: ConciliacionHistoricaDestino.AcuerdosCompra,
            AccionPropuesta: ConciliacionHistoricaAccion.VincularDocumento,
            ImpactoContable: 0m,
            SaldoActual: null,
            SaldoProyectado: null,
            Motivo: "Regresi�n applock",
            EvidenciaPendiente: null,
            CoincideCon: null,
            DuplicadoDe: null,
            SourceRecordKey: $"Compra|{employeeId}|{period}|applock");

    private static readonly AzureCliCredential SqlCredential = new();
    private static readonly TokenRequestContext SqlScope = new(["https://database.windows.net/.default"]);

    static VacationLedgerV2SqlServerTests()
    {
        // Azure CLI no puede escribir '~/.azure/az.sess' en este entorno; se usa una copia
        // temporal con los archivos de sesi�n ya existentes.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AZURE_CONFIG_DIR"))) return;
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azure");
        if (!Directory.Exists(source)) return;
        var target = Path.Combine(Path.GetTempPath(), "ibr-azure-cli");
        Directory.CreateDirectory(target);
        foreach (var file in new[] { "msal_token_cache.bin", "azureProfile.json", "msal_http_cache.bin" })
        {
            var origin = Path.Combine(source, file);
            if (File.Exists(origin)) File.Copy(origin, Path.Combine(target, file), overwrite: true);
        }
        Environment.SetEnvironmentVariable("AZURE_CONFIG_DIR", target);
    }

    private static string AzureCliConnectionString(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        builder.Remove("Authentication");
        builder.Remove("User ID");
        builder.Remove("Password");
        builder.Remove("Integrated Security");
        return builder.ConnectionString;
    }

    private static async Task<SqlAuthenticationToken> SqlTokenAsync(
        SqlAuthenticationParameters parameters,
        CancellationToken cancellationToken)
    {
        var supplied = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_TOKEN");
        if (!string.IsNullOrWhiteSpace(supplied))
            return new SqlAuthenticationToken(supplied, DateTimeOffset.UtcNow.AddMinutes(10));

        var token = await SqlCredential.GetTokenAsync(SqlScope, cancellationToken);
        return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
    }

    private static async Task ExecuteAzureCliAsync(string connectionString, string command)
    {
        await using var connection = new SqlConnection(AzureCliConnectionString(connectionString));
        connection.AccessTokenCallback = SqlTokenAsync;
        await connection.OpenAsync();
        await using var sql = new SqlCommand(command, connection) { CommandTimeout = 120 };
        await sql.ExecuteNonQueryAsync();
    }

    private sealed class AzureCliConnectionInterceptor : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result)
        {
            Configure(connection);
            return result;
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Configure(connection);
            return ValueTask.FromResult(result);
        }

        private static void Configure(DbConnection connection)
        {
            if (connection is SqlConnection sqlConnection)
                sqlConnection.AccessTokenCallback = SqlTokenAsync;
        }
    }

    private static VacationMovement RegularizationOpening(
        int employeeId, string link, string period, decimal days, string component, string sourceKey)
    {
        var operational = component is VacationMovementType.Devengo or VacationMovementType.Ajuste
            or VacationMovementType.Truncas;
        return new VacationMovement
        {
            EmployeeId = employeeId,
            Type = operational ? component : VacationMovementType.Ajuste,
            Bag = component == VacationOpeningComponent.Truncas
                ? VacationMovementBag.Truncas : VacationMovementBag.Legales,
            Period = period,
            Date = new DateOnly(2026, 12, 7),
            Days = days,
            ReferenceType = operational ? VacationMovementReference.Manual : VacationMovementReference.Apertura,
            Reason = "Fixture SQL Server de certificación",
            State = VacationMovementState.Vigente,
            CreatedBy = "CertificationTest",
            CreatedAt = Now.UtcDateTime,
            VinculoLaboralId = link,
            EarningPeriodId = period,
            SourceSystem = operational ? VacationMovementSource.Ibr : VacationMovementSource.Opening,
            SourceRecordKey = operational ? $"Certification:{sourceKey}" : component,
            PostingKey = $"Certification:{employeeId}:{period}:{sourceKey}:{Guid.NewGuid():N}",
        };
    }

    private static Task<int> CountMovementsWithPostingAsync(TestDbContextFactory factory, int employeeId, string prefix) =>
        CountAsync(factory, db => db.VacationMovements.CountAsync(row => row.EmployeeId == employeeId
            && row.PostingKey != null && row.PostingKey.StartsWith(prefix)));

    private static Task<int> CountOpeningMovementsAsync(TestDbContextFactory factory, int employeeId) =>
        CountAsync(factory, db => db.VacationMovements.CountAsync(row => row.EmployeeId == employeeId
            && row.SourceSystem == VacationMovementSource.Opening));

    private static Task<int> CountLedgerRowsAsync(TestDbContextFactory factory, int employeeId) =>
        CountAsync(factory, db => db.LedgerFinales.CountAsync(row => row.EmployeeId == employeeId));

    private static Task<int> CountCurrentLedgerPeriodAsync(TestDbContextFactory factory, int employeeId, string period) =>
        CountAsync(factory, db => db.LedgerFinales.CountAsync(row => row.EmployeeId == employeeId
            && row.Period == period && row.IsCurrent));

    private static async Task<int> CountAsync(TestDbContextFactory factory, Func<IbrDbContext, Task<int>> query)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await query(db);
    }

    private static async Task<decimal> SumTakenAsync(TestDbContextFactory factory, int employeeId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var signed = await db.VacationMovements.AsNoTracking()
            .Where(row => row.EmployeeId == employeeId && row.State == VacationMovementState.Vigente
                && row.SourceRecordKey == VacationOpeningComponent.GoceMacro)
            .SumAsync(row => row.Days);
        return -signed;
    }

    private static async Task<string> ReadLedgerFingerprintAsync(TestDbContextFactory factory, int employeeId)
    {
        await using var db = await factory.CreateDbContextAsync();
        var rows = await db.LedgerFinales.AsNoTracking().Where(row => row.EmployeeId == employeeId)
            .OrderBy(row => row.Period).ThenBy(row => row.BagType).ThenBy(row => row.Id).ToListAsync();
        return string.Join(";", rows.Select(row => string.Join("|", row.Id, row.Period, row.BagType,
            row.EarnedDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            row.TakenDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            row.PendingBalance.ToString(System.Globalization.CultureInfo.InvariantCulture), row.IsCurrent,
            row.VinculoLaboralId, row.EarningPeriodId, row.CalculatedAt.Ticks)));
    }

    private static async Task CreateSchemaAsync(IbrDbContext db)
    {
        // EnsureCreated falla por una FK histórica Rol/Pórtico con tipos distintos. Para este
        // escenario contable alcanza con materializar las tablas (sin FKs ni índices accesorios).
        var script = db.Database.GenerateCreateScript();
        var connection = db.Database.GetDbConnection();
        if (connection is SqlConnection sqlConnection)
        {
            var supplied = Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_TOKEN");
            if (!string.IsNullOrWhiteSpace(supplied))
                sqlConnection.AccessToken = supplied;
        }
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        var sanitized = Regex.Replace(
            script,
            @",\s*CONSTRAINT \[FK_Portals_Roles_RoleID\][\s\S]*?\)\r?\n",
            "\r\n",
            RegexOptions.IgnoreCase);
        var tablesOnly = Regex.Replace(
            sanitized,
            @"ALTER TABLE[\s\S]*?;",
            string.Empty,
            RegexOptions.IgnoreCase);
        var batches = Regex.Split(
            tablesOnly, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        foreach (var batch in batches)
        {
            if (string.IsNullOrWhiteSpace(batch)) continue;
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            command.CommandTimeout = 120;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExecuteAsync(string connectionString, string command)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var sql = new SqlCommand(command, connection) { CommandTimeout = 120 };
        await sql.ExecuteNonQueryAsync();
    }

    private static List<(string Table, string Column)> ParseMigration90Targets(string script) =>
        Regex.Matches(script, @"\(N'dbo',N'(?<table>[^']+)',N'(?<column>[^']+)'\)")
            .Select(match => (match.Groups["table"].Value, match.Groups["column"].Value))
            .Distinct()
            .ToList();

    private static async Task EnsureMigration90TargetsAsync(
        string connectionString,
        IReadOnlyCollection<(string Table, string Column)> targets)
    {
        var statements = new List<string>();
        foreach (var group in targets.GroupBy(target => target.Table, StringComparer.Ordinal))
        {
            var tableName = group.Key.Replace("]", "]]", StringComparison.Ordinal);
            var definitions = string.Join(",", group.Select(target =>
                $"[{target.Column.Replace("]", "]]", StringComparison.Ordinal)}] decimal(10,2) NULL"));
            var missingColumns = group.Select(target =>
                $"IF COL_LENGTH(N'dbo.{tableName}', N'{target.Column.Replace("'", "''", StringComparison.Ordinal)}') IS NULL " +
                $"ALTER TABLE dbo.[{tableName}] ADD [{target.Column.Replace("]", "]]", StringComparison.Ordinal)}] decimal(10,2) NULL;");
            statements.Add($"IF OBJECT_ID(N'dbo.{tableName}', N'U') IS NULL CREATE TABLE dbo.[{tableName}] ({definitions});\n" +
                           string.Join("\n", missingColumns));
        }

        await ExecuteAsync(connectionString, string.Join("\n", statements));
    }

    private static Task ApplyCanonicalLedgerChecksAsync(string targetConnection)
    {
        // Predicados canónicos reproducidos literalmente de las migraciones 36 y 18.
        // El fixture no depende de que IBR_SQLSERVER_TEST_CONNECTION apunte a una base con esquema.
        return ExecuteAsync(targetConnection, """
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.Vacaciones_Movimientos') AND name=N'CK_Mov_Dias_NoCero')
                ALTER TABLE dbo.Vacaciones_Movimientos WITH CHECK ADD CONSTRAINT CK_Mov_Dias_NoCero CHECK (Dias <> 0);
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.Solicitud_Asignaciones') AND name=N'CK_Asig_Dias_Positivo')
                ALTER TABLE dbo.Solicitud_Asignaciones WITH CHECK ADD CONSTRAINT CK_Asig_Dias_Positivo CHECK (Dias > 0);
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.Vacaciones_LedgerFinal') AND name=N'CK_Ledger_Tipo')
                ALTER TABLE dbo.Vacaciones_LedgerFinal WITH CHECK ADD CONSTRAINT CK_Ledger_Tipo CHECK (Tipo IN ('Legales', 'Legales_Vencidas', 'Legales_Acumuladas'));
            """);
    }

    private static async Task<int> CountMigration90TargetsAsync(
        string connectionString,
        IReadOnlyCollection<(string Table, string Column)> targets)
    {
        var values = string.Join(",", targets.Select(target =>
            $"(N'{target.Table.Replace("'", "''", StringComparison.Ordinal)}',N'{target.Column.Replace("'", "''", StringComparison.Ordinal)}')"));
        return await ReadIntAsync(connectionString, $"""
            SELECT COUNT(*) FROM (VALUES {values}) targets(TableName,ColumnName)
            JOIN sys.tables t ON t.name=targets.TableName
            JOIN sys.schemas s ON s.schema_id=t.schema_id AND s.name=N'dbo'
            JOIN sys.columns c ON c.object_id=t.object_id AND c.name=targets.ColumnName
            JOIN sys.types ty ON ty.user_type_id=c.user_type_id
            WHERE ty.name=N'decimal' AND c.precision=12 AND c.scale=4;
            """);
    }

    private static async Task<int> ReadScaleAsync(string connectionString, string table, string column) =>
        await ReadIntAsync(connectionString, $"""
            SELECT c.scale FROM sys.columns c
            WHERE c.object_id=OBJECT_ID(N'dbo.[{table}]') AND c.name=N'{column}'
            """);

    private static async Task<int> ReadIntAsync(string connectionString, string commandText)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(commandText, connection) { CommandTimeout = 120 };
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<decimal> ReadDecimalAsync(string connectionString, string commandText)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(commandText, connection) { CommandTimeout = 120 };
        return Convert.ToDecimal(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string> ReadMigration90Async([CallerFilePath] string sourceFile = "")
    {
        var projectRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "..", ".."));
        var path = Path.Combine(projectRoot, "db", "migrations", "historical", "90_2026-12-07_precision_decimal_vacacional.sql");
        if (File.Exists(path)) return await File.ReadAllTextAsync(path);
        throw new FileNotFoundException("No se encontró la migración SQL 90 de precisión vacacional.");
    }

    private static async Task DropDatabaseAsync(string masterConnection, string databaseName)
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync(masterConnection,
            $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
    }

    private sealed class MutableTestClock(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Set(DateTimeOffset value) => _utcNow = value;
    }

    private sealed class SqlTestCurrentUserAccessor : ICurrentUserAccessor
    {
        public Task<EffectiveUserContext> ResolveAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
        {
            var value = principal.FindFirstValue("user_id");
            return Task.FromResult(int.TryParse(value, out var userId)
                ? new EffectiveUserContext(userId, null, $"SQL user {userId}", [], null, false)
                : EffectiveUserContext.Empty());
        }
    }
}

