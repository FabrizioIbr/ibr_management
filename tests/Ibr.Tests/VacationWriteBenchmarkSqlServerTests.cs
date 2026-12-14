using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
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
using Xunit.Abstractions;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationWriteBenchmarkSqlServerTests(ITestOutputHelper output)
{
    private const int BossId = 97000;
    private const int FirstEmployeeId = 97001;
    private const int EmployeeCount = (50 + 20 + 10 + 1 + 8) * 3;
    private static readonly int[] PoolSizes = [100, 200, 300];
    private static readonly int[] ConcurrencyLevels = [1, 10, 20, 50];
    private static readonly DateTimeOffset CapturedAt = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    public async Task Escrituras_concurrentes_distintas_y_mismo_colaborador()
    {
        var source = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION"));
        var database = $"ibr_write_benchmark_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database, MaxPoolSize = 300 };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var setupOptions = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(target.ConnectionString).Options;
            await using (var setup = new IbrDbContext(setupOptions))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR write benchmark", IsActive = true });
                setup.Employees.Add(Employee(BossId, "Jefe benchmark", null));
                for (var id = FirstEmployeeId; id < FirstEmployeeId + EmployeeCount; id++)
                {
                    setup.Employees.Add(Employee(id, $"Colaborador {id}", BossId));
                    setup.LedgerFinales.Add(Ledger(id));
                    setup.EmployeePeriods.Add(Period(id));
                    setup.VacationFractionationPolicies.Add(Policy(id));
                }
                await setup.SaveChangesAsync();
            }

            var expectedPlans = 0;
            var nextEmployee = FirstEmployeeId;
            foreach (var poolSize in PoolSizes)
            {
            var poolTarget = new SqlConnectionStringBuilder(target.ConnectionString) { MaxPoolSize = poolSize };
            var metrics = new MetricsInterceptor();
            var transactions = new TransactionMetricsInterceptor();
            var connections = new ConnectionMetricsInterceptor();
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(poolTarget.ConnectionString)
                .AddInterceptors(metrics, transactions, connections)
                .Options;
            var clock = new FixedClock(CapturedAt);
            var cache = new MemoryCache(new MemoryCacheOptions());
            var gate = new VacationPlanningGate(new TestDbContextFactory(options), clock);
            var team = CreateTeamService(new TestDbContextFactory(options), clock, cache, gate);
            foreach (var concurrency in ConcurrencyLevels)
            {
                var employees = Enumerable.Range(0, concurrency).Select(_ => nextEmployee++).ToArray();
                metrics.Reset();
                transactions.Reset();
                connections.Reset();
                var wall = Stopwatch.StartNew();
                var results = await Task.WhenAll(employees.Select((employeeId, index) =>
                    MeasureAsync(team, employeeId, new DateOnly(2026, 12, 15))));
                wall.Stop();
                output.WriteLine(Json("distintos", concurrency, poolSize, results, metrics, transactions, connections, wall.Elapsed.TotalMilliseconds));
                Assert.DoesNotContain(results, result => result.Deadlock);
                Assert.DoesNotContain(results, result => !result.Succeeded && !result.Timeout);
                if (concurrency < 50)
                    Assert.All(results, result => Assert.True(result.Succeeded, result.Error));
                else
                    Assert.Contains(results, result => result.Succeeded);
                expectedPlans += results.Count(result => result.Succeeded);
            }

            foreach (var concurrency in ConcurrencyLevels)
            {
                var employeeId = nextEmployee++;
                metrics.Reset();
                transactions.Reset();
                connections.Reset();
                var wall = Stopwatch.StartNew();
                var results = await Task.WhenAll(Enumerable.Range(0, concurrency)
                    .Select(_ => MeasureAsync(team, employeeId, new DateOnly(2026, 12, 15))));
                wall.Stop();
                output.WriteLine(Json("mismo", concurrency, poolSize, results, metrics, transactions, connections, wall.Elapsed.TotalMilliseconds));
                Assert.Equal(1, results.Count(result => result.Succeeded));
                Assert.DoesNotContain(results, result => result.Deadlock);
                Assert.All(results.Where(result => !result.Succeeded),
                    result => Assert.False(string.IsNullOrWhiteSpace(result.Error)));
                expectedPlans += results.Count(result => result.Succeeded);
            }

            SqlConnection.ClearPool(new SqlConnection(poolTarget.ConnectionString));
            }

            await using var verify = new IbrDbContext(setupOptions);
            var plans = await verify.VacationPlans.AsNoTracking().ToListAsync();
            var attributions = await verify.VacationFractionationAttributions.AsNoTracking().ToListAsync();
            Assert.Equal(expectedPlans, plans.Count);
            Assert.Equal(plans.Count, attributions.GroupBy(row => row.OriginId).Count());
            foreach (var plan in plans)
            {
                var attributed = attributions
                    .Where(row => row.OriginType == VacationFractionationOriginType.Plan && row.OriginId == plan.Id)
                    .Sum(row => row.Days);
                Assert.Equal(plan.DiasPropuestos, attributed);
                Assert.InRange(attributed, 1m, 30m);
            }
            var duplicatePlans = plans.GroupBy(plan => (plan.EmployeeId, plan.FechaInicioPropuesta, plan.FechaFinPropuesta))
                .Where(group => group.Count() > 1)
                .ToList();
            Assert.Empty(duplicatePlans);
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static string Json(
        string scenario,
        int concurrency,
        int poolSize,
        IReadOnlyList<WriteResult> results,
        MetricsInterceptor metrics,
        TransactionMetricsInterceptor transactions,
        ConnectionMetricsInterceptor connections,
        double wallMs)
    {
        var latencies = results.Select(result => result.LatencyMs).Order().ToArray();
        var transactionMs = transactions.Snapshot();
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            scenario,
            concurrency,
            maxPoolSize = poolSize,
            operations = results.Count,
            successes = results.Count(result => result.Succeeded),
            failures = results.Count(result => !result.Succeeded),
            deadlocks = results.Count(result => result.Deadlock),
            timeouts = results.Count(result => result.Timeout),
            errors = results.Where(result => !result.Succeeded).Select(result => result.Error).Distinct().Take(3).ToArray(),
            conflicts = results.Count(result => !result.Succeeded && !result.Deadlock),
            p50Ms = Percentile(latencies, .50),
            p95Ms = latencies.Length >= 20 ? Percentile(latencies, .95) : (double?)null,
            p99Ms = latencies.Length >= 100 ? Percentile(latencies, .99) : (double?)null,
            transactionP50Ms = transactionMs.Length > 0 ? Percentile(transactionMs, .50) : (double?)null,
            transactionP95Ms = transactionMs.Length >= 20 ? Percentile(transactionMs, .95) : (double?)null,
            maxTransactionMs = transactionMs.Length > 0 ? Math.Round(transactionMs[^1], 2) : (double?)null,
            sqlCommands = metrics.CommandCount,
            sqlTimeMs = Math.Round(metrics.SqlDurationMs, 2),
            peakLogicalConnections = connections.Peak,
            wallMs = Math.Round(wallMs, 2),
            operationsPerSecond = Math.Round(results.Count / (wallMs / 1000d), 2),
            allocatedMB = Math.Round(GC.GetTotalAllocatedBytes(precise: true) / 1024d / 1024d, 2)
        });
    }

    private static async Task<WriteResult> MeasureAsync(VacationTeamService team, int employeeId, DateOnly start)
    {
        var end = start.AddDays(6);
        var link = $"BUK:{employeeId}:2020-01-01";
        var allocation = new VacationPlanningAllocationLeg(
            "2025-2026", link, "2025-2026", VacationFractionationPolicy.FixedFlexible7815,
            VacationFractionationBlock.Fixed7, 7, start, end);
        var timer = Stopwatch.StartNew();
        try
        {
            var result = await team.PlanificarAsync(BossId, employeeId, start, end,
                unrestricted: false, allocation: [allocation]);
            timer.Stop();
            return new WriteResult(result.Succeeded, result.Error, false, false, timer.Elapsed.TotalMilliseconds);
        }
        catch (Exception exception) when (IsDeadlock(exception))
        {
            timer.Stop();
            return new WriteResult(false, "deadlock 1205", true, false, timer.Elapsed.TotalMilliseconds);
        }
        catch (Exception exception)
        {
            timer.Stop();
            return new WriteResult(false, exception.Message, false, IsTimeout(exception), timer.Elapsed.TotalMilliseconds);
        }
    }

    private static bool IsDeadlock(Exception exception) => HasSqlNumber(exception, 1205);

    private static bool IsTimeout(Exception exception)
    {
        if (HasSqlNumber(exception, -2)) return true;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var message = current.Message;
            if (message.Contains("tiempo de espera", StringComparison.OrdinalIgnoreCase)
                || message.Contains("timeout expired", StringComparison.OrdinalIgnoreCase)
                || message.Contains("agrupación", StringComparison.OrdinalIgnoreCase)
                || message.Contains("pool", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool HasSqlNumber(Exception exception, int number)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is SqlException sql && sql.Number == number) return true;
        return false;
    }

    private static double Percentile(double[] values, double percentile)
    {
        var index = (int)Math.Ceiling(percentile * values.Length) - 1;
        return Math.Round(values[Math.Clamp(index, 0, values.Length - 1)], 2);
    }

    private static VacationTeamService CreateTeamService(
        IDbContextFactory<IbrDbContext> factory,
        TimeProvider clock,
        IMemoryCache cache,
        IVacationPlanningGate gate)
    {
        var guard = new AllowAllWriteGuard();
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        return new VacationTeamService(
            factory, new TestSettings(), new TestAdmin(), clock, cache, scopes,
            NullLogger<VacationTeamService>.Instance,
            writeGuard: guard,
            fractionationService: new VacationFractionationService(factory, clock),
            attributionService: new VacationFractionationAttributionService(factory, guard, clock),
            vacationPlanningGate: gate);
    }

    private static Employee Employee(int id, string name, int? bossId) => new()
    {
        EmployeeId = id, CompanyId = 2, FullName = name, Email = $"employee-{id}@ibr.test",
        DocumentType = "DNI", DocumentNumber = id.ToString(), HireDate = new DateOnly(2020, 1, 1),
        Status = "activo", BossId = bossId
    };

    private static VacationLedgerFinal Ledger(int employeeId) => new()
    {
        EmployeeId = employeeId, Period = "2025-2026", PeriodStartDate = new DateOnly(2025, 12, 5),
        PeriodEndDate = new DateOnly(2026, 12, 4), MaxUseDate = new DateOnly(2027, 12, 4),
        BagType = VacationLedgerCategory.Legales, EarnedDays = 30m, PendingBalance = 30m,
        IsCurrent = true, VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = "2025-2026", CalculatedAt = CapturedAt.UtcDateTime
    };

    private static EmployeePeriod Period(int employeeId) => new()
    {
        EmployeeId = employeeId, PreviousHireDate = new DateOnly(2015, 1, 1),
        TerminationDate = new DateOnly(2019, 12, 31), CompanyID = 2,
        VinculoLaboralId = $"BUK:{employeeId}:2015-01-01", MotivoCese = "Benchmark",
        CreadoEl = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)
    };

    private static VacationFractionationPolicyRecord Policy(int employeeId) => new()
    {
        EmployeeId = employeeId, VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = "2025-2026", Policy = VacationFractionationPolicy.FixedFlexible7815.ToString(),
        PolicyVersion = "test-v1", AdoptedAt = CapturedAt.UtcDateTime, Reason = "Benchmark",
        Origin = VacationFractionationPolicyOrigin.Confirmed, ResponsibleEmployeeId = BossId,
        ResponsibleEmail = "qa@ibr.test", CreatedAt = CapturedAt.UtcDateTime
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

    private sealed record WriteResult(
        bool Succeeded, string? Error, bool Deadlock, bool Timeout, double LatencyMs);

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

    private sealed class TransactionMetricsInterceptor : DbTransactionInterceptor
    {
        private ConcurrentDictionary<DbTransaction, Stopwatch> _pending = new();
        private ConcurrentQueue<double> _durations = new();
        public double[] Snapshot() => _durations.Order().ToArray();
        public void Reset()
        {
            _pending = new();
            _durations = new();
        }
        public override DbTransaction TransactionStarted(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction transaction)
        {
            Begin(eventData);
            return transaction;
        }
        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction transaction,
            CancellationToken cancellationToken = default)
        {
            Begin(eventData);
            return ValueTask.FromResult(transaction);
        }
        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
            End(eventData);
        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            End(eventData);
            return Task.CompletedTask;
        }
        public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) =>
            End(eventData);
        public override Task TransactionRolledBackAsync(
            DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            End(eventData);
            return Task.CompletedTask;
        }
        private void Begin(TransactionEndEventData eventData) =>
            _pending[eventData.Transaction] = Stopwatch.StartNew();
        private void End(TransactionEndEventData eventData)
        {
            if (_pending.TryRemove(eventData.Transaction, out var timer))
                _durations.Enqueue(timer.Elapsed.TotalMilliseconds);
        }
    }

    private sealed class ConnectionMetricsInterceptor : DbConnectionInterceptor
    {
        private int _active;
        private int _peak;
        public int Peak => Volatile.Read(ref _peak);
        public void Reset()
        {
            Volatile.Write(ref _active, 0);
            Volatile.Write(ref _peak, 0);
        }
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Opened();
        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Opened();
            return Task.CompletedTask;
        }
        public override void ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData) => Closed();
        public override Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
        {
            Closed();
            return Task.CompletedTask;
        }
        private void Opened()
        {
            var active = Interlocked.Increment(ref _active);
            int seen;
            while (active > (seen = Volatile.Read(ref _peak))
                   && Interlocked.CompareExchange(ref _peak, active, seen) != seen) { }
        }
        private void Closed() => Interlocked.Decrement(ref _active);
    }

    private sealed class MetricsInterceptor : DbCommandInterceptor
    {
        private int _commandCount;
        private long _durationTicks;
        public int CommandCount => Volatile.Read(ref _commandCount);
        public double SqlDurationMs => TimeSpan.FromTicks(Interlocked.Read(ref _durationTicks)).TotalMilliseconds;
        public void Reset()
        {
            Interlocked.Exchange(ref _commandCount, 0);
            Interlocked.Exchange(ref _durationTicks, 0);
        }
        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Record(eventData.Duration);
            return ValueTask.FromResult(result);
        }
        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Record(eventData.Duration);
            return ValueTask.FromResult(result);
        }
        public override ValueTask<object?> ScalarExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, object? result,
            CancellationToken cancellationToken = default)
        {
            Record(eventData.Duration);
            return ValueTask.FromResult(result);
        }
        private void Record(TimeSpan duration)
        {
            Interlocked.Increment(ref _commandCount);
            Interlocked.Add(ref _durationTicks, duration.Ticks);
        }
    }
}






