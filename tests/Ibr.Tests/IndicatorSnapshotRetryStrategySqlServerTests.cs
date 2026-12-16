using Ibr.Application.Time;
using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Indicators;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Reproduce la configuraciÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Â ÃƒÂ¢Ã¢â€šÂ¬Ã¢â€žÂ¢ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬ÃƒÂ¢Ã¢â‚¬Å¾Ã‚Â¢ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â³n de Azure SQL (EnableRetryOnFailure) y valida que la unidad
/// transaccional de apertura se ejecute dentro de la estrategia de reintentos, con idempotencia,
/// rollback y reintento sobre SQL Server real.
/// </summary>
[Collection("SqlServerIntegration")]
public sealed class IndicatorSnapshotRetryStrategySqlServerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Endpoint_manual_SQL_Server_persiste_apertura_V2_incluso_con_universo_vacio(bool emptyUniverse)
    {
        var (master, options, database) = await CreateDatabaseAsync();
        try
        {
            int endpointId;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR integration test", IsActive = true });
                if (!emptyUniverse)
                {
                    setup.Employees.Add(new Employee
                    {
                        EmployeeId = 92009, CompanyId = 2, FullName = "Runner test", Email = "runner@ibr.test",
                        DocumentType = "DNI", DocumentNumber = "92009001", HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                    });
                    setup.IndicatorSnapshots.Add(new IndicatorSnapshot
                    {
                        Anio = 2026, Mes = 12, EmployeeId = 92009, CicloHito = "operativo",
                        VersionCalculo = 1, DiasNecesarios = 7m
                    });
                }
                var connection = new IntegrationConnection
                {
                    ConnectionName = $"Indicators {Guid.NewGuid():N}", Provider = IntegrationProvider.Internal,
                    BaseUrl = "internal://", SecretKey = "", AuthType = IntegrationAuthType.None,
                    Endpoints =
                    {
                        new IntegrationEndpoint
                        {
                            Code = IndicatorsOpeningJob.JobCode, Path = "", IsEnabled = true,
                            AllowManualRun = true, Category = IntegrationEndpointCategory.InternalProcess
                        }
                    }
                };
                setup.IntegrationConnections.Add(connection);
                await setup.SaveChangesAsync();
                endpointId = connection.Endpoints.Single().EndpointId;
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
            var snapshotService = Service(options, 92009, clock.GetUtcNow());
            var runner = new IntegrationRunner(new TestDbContextFactory(options),
                [new IndicatorsOpeningJob(snapshotService)], clock, NullLogger<IntegrationRunner>.Instance);
            var result = await runner.RunAsync(endpointId, IntegrationTrigger.Manual);

            Assert.Equal(IntegrationRunStatus.Success, result.Status);
            Assert.Equal(1, result.Counts.Fetched); // Un ciclo procesado; no un colaborador.
            Assert.Equal(emptyUniverse ? 0 : 1, result.Counts.Inserted);
            Assert.Equal(0, result.Counts.Updated);
            Assert.Contains("ciclo=2026-12", result.ErrorMessage ?? string.Empty);

            await using var verify = new IbrDbContext(options);
            var manifest = await verify.IndicatorCaptureManifests.AsNoTracking().SingleAsync(x =>
                x.Anio == 2026 && x.Mes == 12 && x.CicloHito == "apertura" && x.VersionCalculo == 2);
            Assert.True(manifest.Finalizada);
            Assert.Equal(emptyUniverse ? 0 : 1, manifest.UniversoEsperado);
            Assert.Equal(manifest.UniversoEsperado, manifest.FilasCapturadas);
            Assert.Equal(new DateOnly(2026, 12, 10), manifest.FechaReferencia);
            Assert.Equal(new DateOnly(2026, 12, 5), manifest.FechaProgramada);
            Assert.True(manifest.FechaCapturaUtc.HasValue);
            Assert.Equal("Tardia", manifest.Estado);
            if (!emptyUniverse)
                Assert.Equal(7m, await verify.IndicatorSnapshots.AsNoTracking()
                    .Where(x => x.EmployeeId == 92009 && x.VersionCalculo == 1)
                    .Select(x => x.DiasNecesarios).SingleAsync());
            Assert.Equal(emptyUniverse ? 0 : 1, await verify.IndicatorSnapshots.AsNoTracking().CountAsync(x =>
                x.Anio == 2026 && x.Mes == 12 && x.CicloHito == "apertura" && x.VersionCalculo == 2));
            Assert.Equal(emptyUniverse ? 0 : 1, await verify.IndicatorSnapshotNeedDetails.AsNoTracking().CountAsync());
            var finalizedManifestSql = await verify.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS [Value]
                FROM dbo.Indicadores_Ciclo_Captura
                WHERE Anio = 2026 AND Mes = 12 AND CicloHito = 'apertura' AND VersionCalculo = 2
                  AND Finalizada = 1 AND FilasCapturadas = UniversoEsperado
                """).SingleAsync();
            var v2SnapshotsSql = await verify.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS [Value]
                FROM dbo.Indicadores_Snapshot_Mensual
                WHERE Anio = 2026 AND Mes = 12 AND CicloHito = 'apertura' AND VersionCalculo = 2
                """).SingleAsync();
            var needDetailsSql = await verify.Database.SqlQueryRaw<int>("""
                SELECT COUNT(*) AS [Value]
                FROM dbo.Indicadores_Ciclo_Necesidad_Detalle
                WHERE InicioHorizonte = '2026-12-01' AND FinHorizonte = '2027-02-28'
                """).SingleAsync();
            Assert.Equal(1, finalizedManifestSql);
            Assert.Equal(emptyUniverse ? 0 : 1, v2SnapshotsSql);
            Assert.Equal(emptyUniverse ? 0 : 1, needDetailsSql);
            Assert.IsType<SqlServerRetryingExecutionStrategy>(verify.Database.CreateExecutionStrategy());
            Assert.Equal(IntegrationTrigger.Manual, await verify.IntegrationRuns.AsNoTracking()
                .Where(x => x.EndpointId == endpointId).Select(x => x.TriggerType).SingleAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Endpoint_manual_publica_captura_provisional_con_excepcion_del_ledger_bloqueado()
    {
        var (master, options, database) = await CreateDatabaseAsync();
        try
        {
            int endpointId;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR blocked test", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92010, CompanyId = 2, FullName = "Blocked test", Email = "blocked@ibr.test",
                    DocumentType = "DNI", DocumentNumber = "92010001", HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                var connection = new IntegrationConnection
                {
                    ConnectionName = $"Indicators blocked {Guid.NewGuid():N}", Provider = IntegrationProvider.Internal,
                    BaseUrl = "internal://", SecretKey = "", AuthType = IntegrationAuthType.None,
                    Endpoints = { new IntegrationEndpoint { Code = IndicatorsOpeningJob.JobCode, Path = "", IsEnabled = true, AllowManualRun = true } }
                };
                setup.IntegrationConnections.Add(connection);
                await setup.SaveChangesAsync();
                endpointId = connection.Endpoints.Single().EndpointId;
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
            var snapshotService = Service(options, 92010, clock.GetUtcNow(), blocked: true);
            var runner = new IntegrationRunner(new TestDbContextFactory(options), [new IndicatorsOpeningJob(snapshotService)],
                clock, NullLogger<IntegrationRunner>.Instance);
            var result = await runner.RunAsync(endpointId, IntegrationTrigger.Manual);

            Assert.Equal(IntegrationRunStatus.Success, result.Status);
            Assert.Equal(0, result.Counts.Failed);
            await using var verify = new IbrDbContext(options);
            var manifest = await verify.IndicatorCaptureManifests.AsNoTracking()
                .SingleAsync(x => x.CicloHito == "apertura");
            Assert.True(manifest.Finalizada);
            Assert.Equal("ConExcepciones", manifest.Estado);
            Assert.Equal(1, manifest.UniversoIndeterminado);
            Assert.Empty(await verify.IndicatorSnapshots.AsNoTracking().Where(x => x.VersionCalculo == 2).ToListAsync());
            Assert.Single(await verify.IndicatorCaptureExceptions.AsNoTracking().ToListAsync());
            var storedRun = await verify.IntegrationRuns.AsNoTracking().SingleAsync(x => x.EndpointId == endpointId);
            Assert.Equal(IntegrationTrigger.Manual, storedRun.TriggerType);
            Assert.Equal(IntegrationRunStatus.Success, storedRun.Status);
            Assert.Equal(0, storedRun.Failed);
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task IntegrationRunner_completa_apertura_seguimiento_y_cierre_con_fotografias_no_retroactivas()
    {
        var (master, options, database) = await CreateDatabaseAsync();
        try
        {
            int openingEndpointId;
            int snapshotEndpointId;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR cycle journey", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92011, CompanyId = 2, FullName = "Cycle journey", Email = "journey@ibr.test",
                    DocumentType = "DNI", DocumentNumber = "92011001", HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                var connection = new IntegrationConnection
                {
                    ConnectionName = $"Indicators journey {Guid.NewGuid():N}", Provider = IntegrationProvider.Internal,
                    BaseUrl = "internal://", SecretKey = "", AuthType = IntegrationAuthType.None,
                    Endpoints =
                    {
                        new IntegrationEndpoint { Code = IndicatorsOpeningJob.JobCode, Path = "", IsEnabled = true, AllowManualRun = true },
                        new IntegrationEndpoint { Code = IndicatorsSnapshotJob.JobCode, Path = "", IsEnabled = true, AllowManualRun = true }
                    }
                };
                setup.IntegrationConnections.Add(connection);
                await setup.SaveChangesAsync();
                openingEndpointId = connection.Endpoints.Single(x => x.Code == IndicatorsOpeningJob.JobCode).EndpointId;
                snapshotEndpointId = connection.Endpoints.Single(x => x.Code == IndicatorsSnapshotJob.JobCode).EndpointId;
            }

            async Task<IntegrationRunSummary> Run(int endpointId, DateOnly date, string trigger)
            {
                var now = new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
                var snapshotService = Service(options, 92011, now);
                var runner = new IntegrationRunner(new TestDbContextFactory(options),
                    [new IndicatorsOpeningJob(snapshotService), new IndicatorsSnapshotJob(snapshotService)],
                    new FixedClock(now), NullLogger<IntegrationRunner>.Instance);
                return await runner.RunAsync(endpointId, trigger);
            }

            Assert.Equal(IntegrationRunStatus.Success,
                (await Run(openingEndpointId, new DateOnly(2026, 12, 10), IntegrationTrigger.Manual)).Status);
            Assert.Equal(IntegrationRunStatus.Success,
                (await Run(snapshotEndpointId, new DateOnly(2027, 1, 5), IntegrationTrigger.Cron)).Status);
            Assert.Equal(IntegrationRunStatus.Success,
                (await Run(snapshotEndpointId, new DateOnly(2027, 3, 5), IntegrationTrigger.Cron)).Status);

            await using var verify = new IbrDbContext(options);
            var baseline = await verify.IndicatorCaptureManifests.AsNoTracking().SingleAsync(x => x.CicloHito == "apertura");
            var followup = await verify.IndicatorCaptureManifests.AsNoTracking().SingleAsync(x => x.CicloHito == "seguimiento");
            var close = await verify.IndicatorCaptureManifests.AsNoTracking().SingleAsync(x => x.CicloHito == "cierre");
            Assert.True(baseline.Finalizada && followup.Finalizada && close.Finalizada);
            Assert.Equal(new DateOnly(2026, 12, 10), baseline.FechaReferencia);
            Assert.Equal(new DateOnly(2027, 1, 5), followup.FechaFotografia);
            Assert.Equal(new DateOnly(2027, 1, 5), followup.FechaProgramada);
            Assert.Equal(new DateOnly(2027, 3, 5), close.FechaReferencia);
            Assert.Equal(new DateOnly(2027, 3, 5), close.FechaProgramada);
            Assert.Equal(3, await verify.IntegrationRuns.AsNoTracking().CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Migration_96_primera_segunda_ejecucion_y_rollback_preservan_historico_V1()
    {
        var (master, options, database) = await CreateDatabaseAsync();
        try
        {
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup, applyIndicatorsMigration: false);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR migration test", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92012, CompanyId = 2, FullName = "Legacy V1", Email = "legacy@ibr.test",
                    DocumentType = "DNI", DocumentNumber = "92012001", HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.IntegrationConnections.Add(new IntegrationConnection
                {
                    ConnectionName = $"Indicators migration {Guid.NewGuid():N}", Provider = IntegrationProvider.Internal,
                    BaseUrl = "internal://", SecretKey = "", AuthType = IntegrationAuthType.None,
                    Endpoints = { new IntegrationEndpoint { Code = IndicatorsSnapshotJob.JobCode, Path = "", IsEnabled = true } }
                });
                setup.IndicatorSnapshots.Add(new IndicatorSnapshot
                {
                    Anio = 2026, Mes = 12, EmployeeId = 92012, CicloHito = "operativo", VersionCalculo = 1,
                    DiasNecesarios = 123.4567m
                });
                await setup.SaveChangesAsync();
            }

            await ExecuteAsync(ConnectionFor(database), """
                DROP INDEX UX_Indicadores_Ciclo_Empleado ON dbo.Indicadores_Snapshot_Mensual;
                DROP INDEX UX_Indicadores_Captura_Ciclo_Hito_Version ON dbo.Indicadores_Ciclo_Captura;
                DROP TABLE dbo.Indicadores_Objetivos;
                ALTER TABLE dbo.Indicadores_Snapshot_Mensual DROP COLUMN FechaFotografia;
                ALTER TABLE dbo.Indicadores_Ciclo_Captura DROP COLUMN FechaFotografia, ObjetivoPlanificacion, ObjetivoRegistroBuk, ObjetivoGoce;
                """);

            var migration = await File.ReadAllTextAsync(FindMigration96());
            var target = new SqlConnectionStringBuilder(ConnectionFor(database)) { Pooling = false };
            await using (var connection = new SqlConnection(target.ConnectionString))
            {
                await connection.OpenAsync();
                await ExecuteOnAsync(connection, "BEGIN TRANSACTION;");
                await ExecuteOnAsync(connection, migration);
                await ExecuteOnAsync(connection, "ROLLBACK TRANSACTION;");
            }

            await using (var afterRollback = new IbrDbContext(options))
            {
                Assert.Equal(123.4567m, await afterRollback.Database.SqlQueryRaw<decimal>("SELECT DiasNecesarios AS [Value] FROM dbo.Indicadores_Snapshot_Mensual WHERE EmployeeID=92012 AND VersionCalculo=1").SingleAsync());
                Assert.Equal(0, await afterRollback.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.columns WHERE object_id=OBJECT_ID('dbo.Indicadores_Snapshot_Mensual') AND name='FechaFotografia'").SingleAsync());
                Assert.Equal(0, await afterRollback.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.IntegrationEndpoints WHERE Code='indicators-opening'").SingleAsync());
            }

            await ExecuteAsync(ConnectionFor(database), migration);
            await ExecuteAsync(ConnectionFor(database), migration);
            await using (var afterMigration = new IbrDbContext(options))
            {
                Assert.Equal(123.4567m, await afterMigration.Database.SqlQueryRaw<decimal>("SELECT DiasNecesarios AS [Value] FROM dbo.Indicadores_Snapshot_Mensual WHERE EmployeeID=92012 AND VersionCalculo=1").SingleAsync());
                Assert.Single(await afterMigration.IndicatorGoalPolicies.AsNoTracking().ToListAsync());
                Assert.Equal(1, await afterMigration.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.IntegrationEndpoints WHERE Code='indicators-opening'").SingleAsync());
                Assert.Equal(1, await afterMigration.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.Indicadores_Snapshot_Mensual') AND name='UX_Indicadores_Ciclo_Empleado' AND is_unique=1").SingleAsync());
            }
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Apertura_manual_y_segunda_ejecucion_son_idempotentes_con_retry_on_failure()
    {
        var (master, options, database) = await CreateDatabaseAsync();
        try
        {
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92001,
                    CompanyId = 2,
                    FullName = "Retry test",
                    Email = "retry-test@ibr.test",
                    DocumentType = "DNI",
                    DocumentNumber = "92001001",
                    HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo"
                });
                await setup.SaveChangesAsync();
            }

            var service = Service(options, 92001, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
            var first = await service.CaptureOpeningPendingAsync(manual: true);

            Assert.Single(first);
            await using (var verify = new IbrDbContext(options))
            {
                var apertura = await verify.IndicatorCaptureManifests.SingleAsync(x => x.CicloHito == "apertura");
                Assert.Equal((short)2026, apertura.Anio);
                Assert.Equal((byte)12, apertura.Mes);
                Assert.Equal(new DateOnly(2026, 12, 10), apertura.FechaReferencia);
                Assert.True(apertura.Finalizada);

                var snapshot = await verify.IndicatorSnapshots.SingleAsync(x =>
                    x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12 && x.EmployeeId == 92001);
                Assert.Equal(10m, snapshot.DiasNecesarios);
                Assert.True(await verify.IndicatorSnapshotNeedDetails
                    .AnyAsync(x => x.SnapshotId == snapshot.SnapshotId && x.EmployeeId == 92001));

                Assert.IsType<SqlServerRetryingExecutionStrategy>(verify.Database.CreateExecutionStrategy());
            }

            var second = await service.CapturePendingAsync(manual: true);
            await using (var verify = new IbrDbContext(options))
            {
                Assert.Single(await verify.IndicatorCaptureManifests.Where(x => x.CicloHito == "apertura").ToListAsync());
                Assert.Equal(10m, await verify.IndicatorSnapshots
                    .Where(x => x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12)
                    .SumAsync(x => x.DiasNecesarios));
                Assert.True(await verify.IndicatorSnapshots.AnyAsync(x =>
                    x.CicloHito == "avance" && x.Anio == 2026 && x.Mes == 12 && x.EmployeeId == 92001));
            }
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Fallo_transitorio_reintenta_con_contexto_limpio_y_no_duplica_la_apertura()
    {
        var (master, options, database) = await CreateDatabaseAsync(retryProbe: true);
        try
        {
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92002,
                    CompanyId = 2,
                    FullName = "Retry probe",
                    Email = "retry-probe@ibr.test",
                    DocumentType = "DNI",
                    DocumentNumber = "92002001",
                    HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo"
                });
                await setup.SaveChangesAsync();
            }

            var service = Service(options, 92002, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
            var result = await service.CaptureOpeningPendingAsync(manual: true);

            Assert.Single(result);
            await using var verify = new IbrDbContext(options);
            Assert.Single(await verify.IndicatorCaptureManifests.Where(x => x.CicloHito == "apertura").ToListAsync());
            Assert.Equal(1, await verify.IndicatorSnapshots.CountAsync(x =>
                x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12 && x.EmployeeId == 92002));
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Fallo_no_transitorio_revierte_la_transaccion_y_el_reintento_completa()
    {
        var interceptor = new FailFirstSnapshotInsertInterceptor();
        var (master, options, database) = await CreateDatabaseAsync(interceptor: interceptor);
        try
        {
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Employee
                {
                    EmployeeId = 92003,
                    CompanyId = 2,
                    FullName = "Rollback test",
                    Email = "rollback-test@ibr.test",
                    DocumentType = "DNI",
                    DocumentNumber = "92003001",
                    HireDate = new DateOnly(2020, 1, 1),
                    Status = "activo"
                });
                await setup.SaveChangesAsync();
            }

            interceptor.Arm();
            var service = Service(options, 92003, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.CaptureOpeningPendingAsync(manual: true));

            await using (var afterFailure = new IbrDbContext(options))
            {
                Assert.Empty(await afterFailure.IndicatorCaptureManifests.ToListAsync());
                Assert.Empty(await afterFailure.IndicatorSnapshots.Where(x => x.CicloHito == "apertura").ToListAsync());
            }

            var retry = await service.CaptureOpeningPendingAsync(manual: true);
            Assert.Single(retry);
            await using var verify = new IbrDbContext(options);
            Assert.Single(await verify.IndicatorCaptureManifests.Where(x => x.CicloHito == "apertura").ToListAsync());
            Assert.Equal(1, await verify.IndicatorSnapshots.CountAsync(x =>
                x.CicloHito == "apertura" && x.Anio == 2026 && x.Mes == 12 && x.EmployeeId == 92003));
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    [Fact]
    public async Task Migration_99_rollback_reintento_idempotente_y_backfill_de_universo()
    {
        var (master, options, database) = await CreateDatabaseAsync();
        try
        {
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
            }

            await ExecuteAsync(ConnectionFor(database), """
                DROP TABLE IF EXISTS dbo.Indicadores_Ciclo_Excepcion;
                DROP INDEX IF EXISTS UX_Indicadores_Necesidad_Snapshot_NeedKey_Clase ON dbo.Indicadores_Ciclo_Necesidad_Detalle;
                DROP INDEX IF EXISTS IX_Indicadores_Necesidad_NeedKey ON dbo.Indicadores_Ciclo_Necesidad_Detalle;
                DROP INDEX IF EXISTS UX_Indicadores_Ciclo_Empleado ON dbo.Indicadores_Snapshot_Mensual;
                DROP INDEX IF EXISTS UX_Indicadores_Captura_Ciclo_Hito_Version ON dbo.Indicadores_Ciclo_Captura;
                DECLARE @dropDefaults nvarchar(max) = N'';
                SELECT @dropDefaults += N'ALTER TABLE ' + QUOTENAME(OBJECT_SCHEMA_NAME(dc.parent_object_id)) + N'.'
                    + QUOTENAME(OBJECT_NAME(dc.parent_object_id)) + N' DROP CONSTRAINT ' + QUOTENAME(dc.name) + N';'
                FROM sys.default_constraints dc
                JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
                WHERE c.name IN ('UniversoEsperado','UniversoEvaluado','UniversoIndeterminado',
                    'UniversoExcluidoJustificado','CapturaVersion','EsProvisional')
                  AND dc.parent_object_id IN (OBJECT_ID('dbo.Indicadores_Ciclo_Captura'),
                    OBJECT_ID('dbo.Indicadores_Snapshot_Mensual'));
                EXEC sys.sp_executesql @dropDefaults;
                ALTER TABLE dbo.Indicadores_Ciclo_Necesidad_Detalle DROP COLUMN NeedKey;
                ALTER TABLE dbo.Indicadores_Snapshot_Mensual DROP COLUMN CapturaVersion, EsProvisional;
                ALTER TABLE dbo.Indicadores_Ciclo_Captura DROP COLUMN UniversoEsperado, UniversoEvaluado,
                    UniversoIndeterminado, UniversoExcluidoJustificado, CapturaVersion;
                """);

            var migration = await File.ReadAllTextAsync(FindMigration99());
            var target = new SqlConnectionStringBuilder(ConnectionFor(database)) { Pooling = false };
            await using (var connection = new SqlConnection(target.ConnectionString))
            {
                await connection.OpenAsync();
                await ExecuteOnAsync(connection, "BEGIN TRANSACTION;");
                await ExecuteOnAsync(connection, migration);
                await ExecuteOnAsync(connection, "ROLLBACK TRANSACTION;");
            }

            await using (var afterRollback = new IbrDbContext(options))
            {
                Assert.Equal(0, await afterRollback.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS [Value] FROM sys.columns WHERE object_id=OBJECT_ID('dbo.Indicadores_Ciclo_Captura') AND name='UniversoEvaluado'").SingleAsync());
                Assert.Equal(0, await afterRollback.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name='Indicadores_Ciclo_Excepcion'").SingleAsync());
            }

            await ExecuteAsync(ConnectionFor(database), migration);
            await using (var seedLegacy = new IbrDbContext(options))
            {
                seedLegacy.IndicatorCaptureManifests.Add(new IndicatorCaptureManifest
                {
                    Anio = 2026, Mes = 12, CicloHito = "apertura", VersionCalculo = 2,
                    CapturaVersion = 1, FechaFotografia = null,
                    InicioHorizonte = new DateOnly(2026, 12, 1),
                    FinHorizonte = new DateOnly(2027, 2, 28),
                    FechaProgramada = new DateOnly(2026, 12, 5),
                    FechaReferencia = new DateOnly(2026, 12, 5),
                    Estado = "Capturada", UniversoEsperado = 0, FilasCapturadas = 1,
                    UniversoEvaluado = 0, Finalizada = true
                });
                await seedLegacy.SaveChangesAsync();
            }
            await ExecuteAsync(ConnectionFor(database), migration);
            await ExecuteAsync(ConnectionFor(database), migration);

            await using (var verify = new IbrDbContext(options))
            {
                var manifest = await verify.IndicatorCaptureManifests.AsNoTracking()
                    .SingleAsync(x => x.Anio == 2026 && x.Mes == 12);
                Assert.Equal(1, manifest.UniversoEvaluado);
                Assert.Equal(1, manifest.UniversoEsperado);
                Assert.Equal(0, manifest.UniversoIndeterminado);
                Assert.Equal(1, await verify.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.Indicadores_Snapshot_Mensual') AND name='UX_Indicadores_Ciclo_Empleado' AND is_unique=1").SingleAsync());
                Assert.Equal(1, await verify.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name='Indicadores_Ciclo_Excepcion'").SingleAsync());
            }
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static async Task<(SqlConnectionStringBuilder Master, DbContextOptions<IbrDbContext> Options, string Database)> CreateDatabaseAsync(
        bool retryProbe = false,
        DbCommandInterceptor? interceptor = null)
    {
        var source = new SqlConnectionStringBuilder(BaseConnectionString());
        var database = $"ibr_indicator_retry_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master", Pooling = false };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database, Pooling = false };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");

        var builder = new DbContextOptionsBuilder<IbrDbContext>();
        builder.UseSqlServer(target.ConnectionString, sql =>
        {
            sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null);
            if (retryProbe)
                sql.ExecutionStrategy(dependencies => new RetryProbeExecutionStrategy(dependencies));
        });
        if (retryProbe) builder.AddInterceptors(new RetryProbeInterceptor());
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return (master, builder.Options, database);
    }

    private static IndicatorSnapshotService Service(
        DbContextOptions<IbrDbContext> options,
        int employeeId,
        DateTimeOffset now,
        bool blocked = false) =>
        new(
            new TestDbContextFactory(options),
            new FixedClock(now),
            new FakeSettings(),
            planningLedgerReader: new FakeLedgerReader(employeeId, blocked));

    private static string BaseConnectionString() =>
        Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")
        ?? "Server=localhost;Database=master;Integrated Security=True;Encrypt=False;TrustServerCertificate=True;Connect Timeout=15";

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string ConnectionFor(string database) =>
        new SqlConnectionStringBuilder(BaseConnectionString()) { InitialCatalog = database, Pooling = false }.ConnectionString;

    private static async Task ExecuteOnAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string FindMigration96()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", "96_2026-12-12_indicadores_fotos_objetivos.sql");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("No se encuentra la migraciÃ³n SQL 96 de Indicadores.");
    }

    private static string FindMigration99()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "db", "migrations", "historical", "99_2026-12-12_indicadores_excepciones_versionado.sql");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("No se encontro la migracion SQL 99 de Indicadores.");
    }
    private sealed class FakeLedgerReader(int employeeId, bool blocked = false) : IPlanningLedgerReader
    {
        public Task<PlanningLedgerSnapshot> LoadAsync(
            IbrDbContext db,
            IReadOnlyCollection<int> employeeIds,
            DateOnly asOf,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlanningLedgerSnapshot(
                [
                    new VacationLedgerFinal
                    {
                        EmployeeId = employeeId,
                        Period = "2026-2027",
                        BagType = VacationLedgerCategory.Legales,
                        MaxUseDate = new DateOnly(2027, 2, 28),
                        PeriodStartDate = new DateOnly(2026, 8, 1),
                        PeriodEndDate = new DateOnly(2027, 7, 31),
                        EarnedDays = 10m,
                        PendingBalance = 10m,
                        IsCurrent = true,
                        CalculatedAt = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)
                    }
                ],
                new Dictionary<int, decimal>()) { BlockedEmployees = blocked ? new HashSet<int> { employeeId } : new HashSet<int>() });
    }

    private sealed class FakeSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 60);

        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class RetryProbeException : Exception;

    /// <summary>Envuelve la estrategia real y aÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Â ÃƒÂ¢Ã¢â€šÂ¬Ã¢â€žÂ¢ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬ÃƒÂ¢Ã¢â‚¬Å¾Ã‚Â¢ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â±ade un reintento ante la excepciÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Â ÃƒÂ¢Ã¢â€šÂ¬Ã¢â€žÂ¢ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬ÃƒÂ¢Ã¢â‚¬Å¾Ã‚Â¢ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â³n marcadora del test.</summary>
    private sealed class RetryProbeExecutionStrategy(ExecutionStrategyDependencies dependencies) : IExecutionStrategy
    {
        private readonly SqlServerRetryingExecutionStrategy _inner = new(dependencies);
        private int _attempts;

        public bool RetriesOnFailure => true;

        public TResult Execute<TState, TResult>(TState state, Func<DbContext, TState, TResult> operation, Func<DbContext, TState, ExecutionResult<TResult>>? verifySucceeded) =>
            Run(() => _inner.Execute(state, operation, verifySucceeded));

        public Task<TResult> ExecuteAsync<TState, TResult>(
            TState state,
            Func<DbContext, TState, CancellationToken, Task<TResult>> operation,
            Func<DbContext, TState, CancellationToken, Task<ExecutionResult<TResult>>>? verifySucceeded,
            CancellationToken cancellationToken = default) =>
            RunAsync(() => _inner.ExecuteAsync(state, operation, verifySucceeded, cancellationToken));

        private TResult Run<TResult>(Func<TResult> action)
        {
            try { return action(); }
            catch (Exception exception) when (IsRetryProbe(exception) && Interlocked.Increment(ref _attempts) == 1)
            {
                return action();
            }
        }

        private async Task<TResult> RunAsync<TResult>(Func<Task<TResult>> action)
        {
            try { return await action(); }
            catch (Exception exception) when (IsRetryProbe(exception) && Interlocked.Increment(ref _attempts) == 1)
            {
                return await action();
            }
        }

        private static bool IsRetryProbe(Exception exception)
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is RetryProbeException) return true;
            }
            return false;
        }
    }

    private sealed class RetryProbeInterceptor : DbCommandInterceptor
    {
        private int _armed = 1;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfArmed(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfArmed(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfArmed(DbCommand command)
        {
            if (command.CommandText.Contains("Indicadores_Snapshot_Mensual", StringComparison.OrdinalIgnoreCase)
                && (command.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase)
                    || command.CommandText.Contains("MERGE", StringComparison.OrdinalIgnoreCase))
                && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                throw new RetryProbeException();
            }
        }
    }

    private sealed class FailFirstSnapshotInsertInterceptor : DbCommandInterceptor
    {
        private int _armed;

        public void Arm() => Interlocked.Exchange(ref _armed, 1);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfArmed(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfArmed(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfArmed(DbCommand command)
        {
            if (command.CommandText.Contains("Indicadores_Snapshot_Mensual", StringComparison.OrdinalIgnoreCase)
                && (command.CommandText.Contains("INSERT", StringComparison.OrdinalIgnoreCase)
                    || command.CommandText.Contains("MERGE", StringComparison.OrdinalIgnoreCase))
                && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                throw new InvalidOperationException("Fallo sintÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Â ÃƒÂ¢Ã¢â€šÂ¬Ã¢â€žÂ¢ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬ÃƒÂ¢Ã¢â‚¬Å¾Ã‚Â¢ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã‚Â¢ÃƒÂ¢Ã¢â‚¬Å¡Ã‚Â¬Ãƒâ€¦Ã‚Â¡ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã…Â¡ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â©tico no transitorio para validar rollback.");
            }
        }
    }
}


