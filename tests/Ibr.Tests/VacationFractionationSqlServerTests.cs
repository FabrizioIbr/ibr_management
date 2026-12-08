using Ibr.Application.Time;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationFractionationSqlServerTests
{
    [SqlServerFact]
    public async Task Dos_instancias_adoptan_idempotentemente_sobre_base_temporal()
    {
        var source = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!);
        var database = $"ibr_fractionation_it_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91001, CompanyId = 2, FullName = "SQL test",
                    Email = "sql-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91001001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91001));
                await setup.SaveChangesAsync();
            }

            var factory = new TestDbContextFactory(options);
            var first = new VacationFractionationPolicyService(factory, new AllowAllWriteGuard(), new FixedClock(
                new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            var second = new VacationFractionationPolicyService(factory, new AllowAllWriteGuard(), new FixedClock(
                new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            var request = new VacationFractionationPolicyAdoptionRequest(
                91001, "BUK:91001:2020-01-01", "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, "test-v1", null,
                "Prueba de concurrencia", VacationFractionationPolicyOrigin.Confirmed,
                9001, "sql-test@ibr.test");

            var results = await Task.WhenAll(first.AdoptAsync(request), second.AdoptAsync(request));

            Assert.Single(results, result => result.Status == VacationFractionationPolicyAdoptionStatus.Created);
            Assert.Single(results, result => result.Status == VacationFractionationPolicyAdoptionStatus.AlreadyAdopted);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.VacationFractionationPolicies.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [SqlServerFact]
    public async Task La_politica_adoptada_se_conserva_en_historial_temporal()
    {
        var source = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!);
        var database = $"ibr_fractionation_temporal_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91002, CompanyId = 2, FullName = "Temporal test",
                    Email = "temporal-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91002001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91002));
                await setup.SaveChangesAsync();
            }

            var service = new VacationFractionationPolicyService(
                new TestDbContextFactory(options), new AllowAllWriteGuard(), new FixedClock(
                    new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero)));
            await service.AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
                91002, "BUK:91002:2020-01-01", "2025-2026",
                VacationFractionationPolicy.FixedFlexible7815, "test-v1", null,
                "Prueba temporal", VacationFractionationPolicyOrigin.Confirmed,
                9001, "sql-test@ibr.test"));

            await using (var update = new IbrDbContext(options))
                await update.Database.ExecuteSqlRawAsync("UPDATE dbo.Vacaciones_Fraccionamiento_Politica SET Motivo = N'Prueba temporal actualizada' WHERE EmployeeID = 91002;");
            await using var verify = new IbrDbContext(options);
            var versions = await verify.VacationFractionationPolicies
                .TemporalAll()
                .CountAsync(row => row.EmployeeId == 91002);
            Assert.Equal(2, versions);
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [SqlServerFact]
    public async Task Atribuciones_concurrentes_compiten_por_la_capacidad_del_bloque_en_SQL_Server()
    {
        var source = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!);
        var database = $"ibr_fractionation_capacity_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91003, CompanyId = 2, FullName = "Capacity test",
                    Email = "capacity-test@ibr.test", DocumentType = "DNI", DocumentNumber = "91003001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91003, "2026-2027", new DateOnly(2026, 12, 5), new DateOnly(2027, 12, 4)));
                setup.VacationFractionationPolicies.Add(Policy(91003, "2026-2027"));
                setup.VacationRequests.AddRange(
                    Request(910031, 91003, new DateOnly(2026, 12, 10)),
                    Request(910032, 91003, new DateOnly(2026, 12, 20)));
                await setup.SaveChangesAsync();
            }

            var factory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var first = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var second = new VacationFractionationAttributionService(factory, new AllowAllWriteGuard(), clock);
            var writes = await Task.WhenAll(
                TrySaveAsync(first, 910031),
                TrySaveAsync(second, 910032));

            Assert.Single(writes, success => success);
            Assert.Single(writes, success => !success);
            await using var verify = new IbrDbContext(options);
            Assert.Equal(1, await verify.VacationFractionationAttributions.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [SqlServerFact]
    public async Task Adopcion_espera_cambio_concurrente_de_evidencia_y_revalida_en_la_misma_transaccion()
    {
        var source = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!);
        var database = $"ibr_fractionation_evidence_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91004, CompanyId = 2, FullName = "Evidence race",
                    Email = "evidence-race@ibr.test", DocumentType = "DNI", DocumentNumber = "91004001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91004));
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationFractionationPolicyService(
                new TestDbContextFactory(options), new AllowAllWriteGuard(), clock);
            await using var writer = new IbrDbContext(options);
            await using var writerTransaction = await writer.Database.BeginTransactionAsync();
            await writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Vacaciones_LedgerFinal
                SET SaldoPendiente = -1
                WHERE EmployeeID = {91004} AND Periodo = {"2025-2026"};
                """);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var adoption = Task.Run(async () =>
            {
                started.SetResult();
                return await service.AdoptAsync(new VacationFractionationPolicyAdoptionRequest(
                    91004, "BUK:91004:2020-01-01", "2025-2026",
                    VacationFractionationPolicy.FixedFlexible7815, "test-v1", null,
                    "Prueba de revalidación concurrente", VacationFractionationPolicyOrigin.Confirmed,
                    9001, "sql-test@ibr.test"));
            });
            await started.Task;
            await Task.Delay(500);
            Assert.False(adoption.IsCompleted, "La adopción no respetó el bloqueo distribuido sobre LedgerFinal.");

            await writerTransaction.CommitAsync();
            await Assert.ThrowsAnyAsync<InvalidOperationException>(async () => await adoption);

            await using var verify = new IbrDbContext(options);
            Assert.Equal(0, await verify.VacationFractionationPolicies.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    [SqlServerFact]
    public async Task Atribucion_espera_cambio_concurrente_de_solicitud_y_revalida_en_la_misma_transaccion()
    {
        var source = new SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION")!);
        var database = $"ibr_fractionation_request_evidence_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR test", IsActive = true });
                setup.Employees.Add(new Ibr.Domain.Entities.Employee
                {
                    EmployeeId = 91005, CompanyId = 2, FullName = "Request evidence race",
                    Email = "request-evidence@ibr.test", DocumentType = "DNI", DocumentNumber = "91005001",
                    HireDate = new DateOnly(2020, 1, 1), Status = "activo"
                });
                setup.LedgerFinales.Add(Ledger(91005, "2026-2027", new DateOnly(2026, 12, 5), new DateOnly(2027, 12, 4)));
                setup.VacationFractionationPolicies.Add(Policy(91005, "2026-2027"));
                setup.VacationRequests.Add(Request(910051, 91005, new DateOnly(2026, 12, 10)));
                await setup.SaveChangesAsync();
            }

            var optionsFactory = new TestDbContextFactory(options);
            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var service = new VacationFractionationAttributionService(
                optionsFactory, new AllowAllWriteGuard(), clock);
            await using var writer = new IbrDbContext(options);
            await using var writerTransaction = await writer.Database.BeginTransactionAsync();
            await writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Solicitudes_Vacaciones
                SET Status = {"cancelled"}
                WHERE VacationID = {910051};
                """);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attribution = Task.Run(async () =>
            {
                started.SetResult();
                await service.SaveAsync(new VacationFractionationAttributionWriteRequest(
                    91005, "BUK:91005:2020-01-01", "2026-2027",
                    VacationFractionationOriginType.Request, 910051,
                    VacationFractionationBlock.Fixed7, 7m,
                    VacationFractionationAttribution.Confirmed, null, 9001, "sql-test@ibr.test"));
            });
            await started.Task;
            await Task.Delay(500);
            Assert.False(attribution.IsCompleted, "La atribución no respetó el bloqueo distribuido sobre la solicitud.");

            await writerTransaction.CommitAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await attribution);

            await using var verify = new IbrDbContext(options);
            Assert.Equal(0, await verify.VacationFractionationAttributions.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(
                master.ConnectionString, database);
        }
    }

    private static Ibr.Domain.Entities.VacationRequest Request(int id, int employeeId, DateOnly start) => new()
    {
        VacationId = id,
        EmployeeId = employeeId,
        StartDate = start,
        EndDate = start.AddDays(6),
        CalendarDays = 7,
        WorkingDays = 7,
        Status = "approved",
        CreatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static Ibr.Domain.Entities.VacationLedgerFinal Ledger(
        int employeeId,
        string period = "2025-2026",
        DateOnly? periodStart = null,
        DateOnly? periodEnd = null) => new()
    {
        EmployeeId = employeeId,
        Period = period,
        PeriodStartDate = periodStart ?? new DateOnly(2025, 12, 5),
        PeriodEndDate = periodEnd ?? new DateOnly(2026, 12, 4),
        MaxUseDate = (periodEnd ?? new DateOnly(2026, 12, 4)).AddYears(1),
        BagType = Ibr.Domain.Entities.VacationLedgerCategory.Legales,
        EarnedDays = 30m,
        PendingBalance = 30m,
        IsCurrent = true,
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = period,
        CalculatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static Ibr.Domain.Entities.VacationFractionationPolicyRecord Policy(int employeeId, string earning) => new()
    {
        EmployeeId = employeeId,
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = earning,
        Policy = nameof(VacationFractionationPolicy.FixedFlexible7815),
        PolicyVersion = "test-v1",
        AdoptedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc),
        Reason = "Semilla de prueba de concurrencia",
        Origin = VacationFractionationPolicyOrigin.Confirmed,
        ResponsibleEmployeeId = 9001,
        ResponsibleEmail = "sql-test@ibr.test",
        CreatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static async Task<bool> TrySaveAsync(VacationFractionationAttributionService service, int requestId)
    {
        try
        {
            await service.SaveAsync(new VacationFractionationAttributionWriteRequest(
                91003, "BUK:91003:2020-01-01", "2026-2027",
                VacationFractionationOriginType.Request, requestId,
                VacationFractionationBlock.Fixed7, 7m,
                VacationFractionationAttribution.Confirmed, null, 9001, "sql-test@ibr.test"));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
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
