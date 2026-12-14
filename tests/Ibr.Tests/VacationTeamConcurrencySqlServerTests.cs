using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Fractionation;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Data.Common;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationTeamConcurrencySqlServerTests
{
    [SqlServerFact]
    public async Task Lecturas_frías_y_planificaciones_concurrentes_sobre_base_temporal()
    {
        var source = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION"));
        var database = $"ibr_team_concurrency_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var counter = new CountingCommandInterceptor();
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(target.ConnectionString)
                .AddInterceptors(counter)
                .Options;
            const int bossId = 92001;
            var employeeIds = new[] { bossId, 92002, 92003, 92004 };
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR prueba", IsActive = true });
                foreach (var employeeId in employeeIds)
                {
                    setup.Employees.Add(new Employee
                    {
                        EmployeeId = employeeId,
                        CompanyId = 2,
                        FullName = $"Colaborador {employeeId}",
                        Email = $"employee-{employeeId}@ibr.test",
                        DocumentType = "DNI",
                        DocumentNumber = employeeId.ToString(),
                        HireDate = new DateOnly(2020, 1, 1),
                        Status = "activo",
                        BossId = employeeId == bossId ? null : bossId
                    });
                    setup.LedgerFinales.Add(Ledger(employeeId));
                    setup.EmployeePeriods.Add(Period(employeeId));
                    if (employeeId != bossId) setup.VacationFractionationPolicies.Add(Policy(employeeId));
                }
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
            var factory = new TestDbContextFactory(options);
            var cache = new MemoryCache(new MemoryCacheOptions());
            var team = CreateTeamService(factory, clock, cache);

			// Calentar solo el universo de empleados; comparar lecturas de balances con el mismo estado base.
			await team.GetBalancesAsync(bossId, unrestricted: false);
			team.InvalidateBalances(bossId, unrestricted: false);
            counter.Reset();
            var baseline = await team.GetBalancesAsync(bossId, unrestricted: false);
            var oneColdReadCommands = counter.Count;
            Assert.Equal(4, baseline.Count);
            Assert.True(oneColdReadCommands > 0);

            team.InvalidateBalances(bossId, unrestricted: false);
            counter.Reset();
            var coldReads = await Task.WhenAll(Enumerable.Range(0, 50)
                .Select(_ => team.GetBalancesAsync(bossId, unrestricted: false)));
            Assert.Equal(oneColdReadCommands, counter.Count);
            Assert.All(coldReads, result => Assert.Equal(4, result.Count));

            var writeGuard = new AllowAllWriteGuard();
            var gate = new VacationPlanningGate(factory, clock, writeGuard);
            var writers = new[]
            {
                CreateTeamService(factory, clock, cache, gate),
                CreateTeamService(factory, clock, cache, gate)
            };
            var reconciliation = writers[0].GetMatrizAsync(
                bossId, unrestricted: false, horizonMonths: 1, targetEmployeeId: 92002);
            var independentPlansTask = Task.WhenAll(
                PlanAsync(writers[0], 92002, new DateOnly(2026, 12, 10)),
                PlanAsync(writers[1], 92003, new DateOnly(2026, 12, 20)));
            await Task.WhenAll(reconciliation, independentPlansTask);
            var independentPlans = independentPlansTask.Result;
            Assert.Single(reconciliation.Result.Rows);
            Assert.All(independentPlans, result => Assert.True(result.Succeeded, result.Error));

            var duplicate = await Task.WhenAll(
                PlanAsync(writers[0], 92004, new DateOnly(2026, 12, 10)),
                PlanAsync(writers[1], 92004, new DateOnly(2026, 12, 10)));
            Assert.Single(duplicate, result => result.Succeeded);
            Assert.Single(duplicate, result => !result.Succeeded);

            await using var verify = new IbrDbContext(options);
            Assert.Equal(3, await verify.VacationPlans.CountAsync());
            Assert.Equal(3, await verify.VacationFractionationAttributions.CountAsync());
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static async Task<VacationPlanResult> PlanAsync(
        VacationTeamService team,
        int employeeId,
        DateOnly start)
    {
        var end = start.AddDays(6);
        var link = $"BUK:{employeeId}:2020-01-01";
        var allocation = new VacationPlanningAllocationLeg(
            "2025-2026", link, "2025-2026", VacationFractionationPolicy.FixedFlexible7815,
            VacationFractionationBlock.Fixed7, 7, start, end);
        return await team.PlanificarAsync(92001, employeeId, start, end,
            unrestricted: false, allocation: [allocation]);
    }

    private static VacationTeamService CreateTeamService(
        IDbContextFactory<IbrDbContext> factory,
        TimeProvider clock,
        IMemoryCache cache,
        IVacationPlanningGate? gate = null)
    {
        var guard = new AllowAllWriteGuard();
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var fractionation = new VacationFractionationService(factory, clock);
        return new VacationTeamService(
            factory, new TestSettings(), new TestAdmin(), clock, cache, scopes,
            NullLogger<VacationTeamService>.Instance,
            writeGuard: guard,
            fractionationService: fractionation,
            attributionService: new VacationFractionationAttributionService(factory, guard, clock),
            vacationPlanningGate: gate);
    }

    private static VacationLedgerFinal Ledger(int employeeId) => new()
    {
        EmployeeId = employeeId,
        Period = "2025-2026",
        PeriodStartDate = new DateOnly(2025, 12, 5),
        PeriodEndDate = new DateOnly(2026, 12, 4),
        MaxUseDate = new DateOnly(2027, 12, 4),
        BagType = VacationLedgerCategory.Legales,
        EarnedDays = 30m,
        PendingBalance = 30m,
        IsCurrent = true,
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = "2025-2026",
        CalculatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static EmployeePeriod Period(int employeeId) => new()
    {
        EmployeeId = employeeId,
        PreviousHireDate = new DateOnly(2015, 1, 1),
        TerminationDate = new DateOnly(2019, 12, 31),
        CompanyID = 2,
        VinculoLaboralId = $"BUK:{employeeId}:2015-01-01",
        MotivoCese = "Prueba concurrente",
        CreadoEl = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    private static VacationFractionationPolicyRecord Policy(int employeeId) => new()
    {
        EmployeeId = employeeId,
        VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = "2025-2026",
        Policy = VacationFractionationPolicy.FixedFlexible7815.ToString(),
        PolicyVersion = "test-v1",
        AdoptedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc),
        Reason = "Prueba concurrente",
        Origin = VacationFractionationPolicyOrigin.Confirmed,
        ResponsibleEmployeeId = 9001,
        ResponsibleEmail = "qa@ibr.test",
        CreatedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc)
    };

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class TestSettings : IVacationSettingsService
    {
        public VacationSettingsDto Current { get; } = new(90, 30);
        public Task<VacationSettingsDto> SaveAsync(int alertDays, int criticalDays, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class TestAdmin : IVacationAdminService
    {
        public Task<VacationKpisDto> GetKpisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new VacationKpisDto(0, 0, 0, 0));
        public Task<IReadOnlyList<VacationRequestDto>> SearchRequestsAsync(VacationRequestFilterDto filter, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationRequestDto>>([]);
        public Task<IReadOnlyList<EmployeeSearchDto>> SearchEmployeesAsync(string term, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSearchDto>>([]);
        public Task<EmployeeVacationDto?> GetEmployeeVacationsAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmployeeVacationDto?>(null);
        public Task<IReadOnlyList<VacationAuditDto>> GetAuditoriaAsync(int employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VacationAuditDto>>([]);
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
