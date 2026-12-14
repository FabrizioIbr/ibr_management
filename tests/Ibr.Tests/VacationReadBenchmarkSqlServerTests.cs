using System.Data.Common;
using System.Diagnostics;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Ibr.Infrastructure.Vacations.Indicators;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace Ibr.Tests;

[Collection("SqlServerIntegration")]
public sealed class VacationReadBenchmarkSqlServerTests(ITestOutputHelper output)
{
    private const int RootId = 94000;
    private static readonly int[] TeamSizes = [15, 150, 843, 3500];
    private static readonly int[] ConcurrencyLevels = [1, 10, 20, 50];
    private const int OverlapKeyCount = 50;
    private const int Waves = 20;
    private static readonly DateTimeOffset CapturedAt = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    [SqlServerFact]
    public async Task Benchmark_saldos_por_tamano_con_cache_fría_y_caliente()
    {
        var source = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("IBR_SQLSERVER_TEST_CONNECTION"));
        var database = $"ibr_read_benchmark_{Guid.NewGuid():N}";
        var master = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = "master" };
        var target = new SqlConnectionStringBuilder(source.ConnectionString) { InitialCatalog = database };
        await ExecuteAsync(master.ConnectionString, $"CREATE DATABASE [{database}];");
        try
        {
            var counter = new SqlMetricsInterceptor();
            var options = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(target.ConnectionString)
                .AddInterceptors(counter)
                .Options;
            var teamBosses = new Dictionary<int, int>();
            var overlapBosses = new List<int>(OverlapKeyCount);
            var overlapMembers = new Dictionary<int, List<int>>();
            await using (var setup = new IbrDbContext(options))
            {
                await VacationFractionationSqlServerFixture.CreateSchemaAsync(setup);
                setup.Companies.Add(new Company { CompanyId = 2, Name = "IBR benchmark", IsActive = true });
                setup.Employees.Add(Employee(RootId, "Root benchmark", null));
                var nextId = RootId + 1;
                foreach (var teamSize in TeamSizes)
                {
                    var managerId = nextId++;
                    teamBosses.Add(teamSize, managerId);
                    setup.Employees.Add(Employee(managerId, $"Manager {teamSize}", RootId));
                    setup.LedgerFinales.AddRange(Ledgers(managerId));
                    setup.VacationRequests.AddRange(Requests(managerId));
                    for (var index = 1; index < teamSize; index++)
                    {
                        var employeeId = nextId++;
                        setup.Employees.Add(Employee(employeeId, $"Employee {employeeId}", managerId));
                        setup.LedgerFinales.AddRange(Ledgers(employeeId));
                        setup.VacationRequests.AddRange(Requests(employeeId));
                    }
                }
                var parentId = RootId;
                for (var managerIndex = 0; managerIndex < OverlapKeyCount; managerIndex++)
                {
                    var managerId = nextId++;
                    overlapBosses.Add(managerId);
                    overlapMembers[managerId] = [];
                    setup.Employees.Add(Employee(managerId, $"Overlap manager {managerId}", parentId));
                    setup.LedgerFinales.AddRange(Ledgers(managerId));
                    setup.VacationRequests.AddRange(Requests(managerId));
                    for (var member = 0; member < 5; member++)
                    {
                        var employeeId = nextId++;
                        overlapMembers[managerId].Add(employeeId);
                        setup.Employees.Add(Employee(employeeId, $"Overlap employee {employeeId}", managerId));
                        setup.LedgerFinales.AddRange(Ledgers(employeeId));
                        setup.VacationRequests.AddRange(Requests(employeeId));
                    }
                    parentId = managerId;
                }
                await setup.SaveChangesAsync();
            }

            var clock = new FixedClock(CapturedAt);
            var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            var cache = new MemoryCache(new MemoryCacheOptions());
            var team = new VacationTeamService(
                new TestDbContextFactory(options), new TestSettings(), null!, clock, cache, scopes,
                NullLogger<VacationTeamService>.Instance);

            var dashboardBoss = teamBosses[843];
            var dashboardLatencies = new List<double>(Waves);
            counter.Reset();
            var dashboardAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            for (var wave = 0; wave < Waves; wave++)
            {
                team.InvalidateBalances(dashboardBoss, unrestricted: false);
                cache.Remove($"vacations:team:{dashboardBoss.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                var timer = Stopwatch.StartNew();
                var dashboard = await team.GetDashboardAsync(dashboardBoss, unrestricted: false,
                    new VacationDashboardFilterDto());
                timer.Stop();
                Assert.Equal(843, dashboard.TeamSize);
                dashboardLatencies.Add(timer.Elapsed.TotalMilliseconds);
            }
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                scenario = "dashboard-843-cold",
                operations = dashboardLatencies.Count,
                p50Ms = Percentile(dashboardLatencies.ToArray(), .50),
                p95Ms = Percentile(dashboardLatencies.ToArray(), .95),
                p99Ms = (double?)null,
                sqlCommands = counter.CommandCount,
                sqlTimeMs = Math.Round(counter.SqlDurationMs, 2),
                allocatedMB = Math.Round((GC.GetTotalAllocatedBytes(precise: true) - dashboardAllocatedBefore)
                    / 1024d / 1024d, 2)
            }));

            var snapshotMetrics = new SqlMetricsInterceptor();
            var snapshotOptions = new DbContextOptionsBuilder<IbrDbContext>()
                .UseSqlServer(target.ConnectionString).AddInterceptors(snapshotMetrics).Options;
            var snapshotService = new IndicatorSnapshotService(
                new TestDbContextFactory(snapshotOptions), clock, new TestSettings());
            var snapshotEmployee = teamBosses[843];
            snapshotMetrics.Reset();
            var snapshotTimer = Stopwatch.StartNew();
            var snapshotResults = await snapshotService.RecalcularEmpleadoMesesAsync(snapshotEmployee,
                [(2026, 12), (2027, 1), (2027, 2)]);
            snapshotTimer.Stop();
            Assert.Equal([true, true, true], snapshotResults);
            Assert.Equal(1, snapshotMetrics.CountCommandsContaining("Planificacion_Vacaciones"));
            Assert.Equal(1, snapshotMetrics.CountCommandsContaining("Solicitudes_Vacaciones"));
            output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                scenario = "snapshot-three-months-sqlserver",
                results = snapshotResults,
                totalMs = Math.Round(snapshotTimer.Elapsed.TotalMilliseconds, 2),
                sqlCommands = snapshotMetrics.CommandCount,
                planQueries = snapshotMetrics.CountCommandsContaining("Planificacion_Vacaciones"),
                requestQueries = snapshotMetrics.CountCommandsContaining("Solicitudes_Vacaciones"),
                sqlTimeMs = Math.Round(snapshotMetrics.SqlDurationMs, 2)
            }));

            for (var managerIndex = 0; managerIndex < overlapBosses.Count; managerIndex++)
            {
                var bossId = overlapBosses[managerIndex];
                var actual = (await team.GetBalancesAsync(bossId, unrestricted: false))
                    .Select(balance => balance.EmployeeId).ToHashSet();
                var expected = overlapBosses.Skip(managerIndex)
                    .SelectMany(manager => overlapMembers[manager].Append(manager)).ToHashSet();
                Assert.True(expected.SetEquals(actual),
                    $"El universo de caché del jefe {bossId} difiere del subárbol autorizado.");
                team.InvalidateBalances(bossId, unrestricted: false);
                cache.Remove($"vacations:team:{bossId.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }

            foreach (var teamSize in TeamSizes)
            foreach (var concurrency in ConcurrencyLevels)
            {
                var bossId = teamBosses[teamSize];
                foreach (var cacheMode in new[] { "cold", "hot" })
                {
                    if (cacheMode == "hot")
                        await team.GetBalancesAsync(bossId, unrestricted: false);
                    var result = await MeasureAsync(team, cache, bossId, concurrency, cacheMode == "cold", counter);
                    output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                    {
                        teamSize,
                        concurrency,
                        cache = cacheMode,
                        waves = Waves,
                        operations = result.LatenciesMs.Length,
                        p50Ms = Percentile(result.LatenciesMs, .50),
                        p95Ms = result.LatenciesMs.Length >= 20 ? Percentile(result.LatenciesMs, .95) : (double?)null,
                        p99Ms = result.LatenciesMs.Length >= 100 ? Percentile(result.LatenciesMs, .99) : (double?)null,
                        result.SqlCommands,
                        sqlTimeMs = Math.Round(result.SqlDurationMs, 2),
                        totalOperationLatencyMs = Math.Round(result.LatenciesMs.Sum(), 2),
                        nonSqlAndWaitTimeMs = Math.Round(Math.Max(0d, result.LatenciesMs.Sum() - result.SqlDurationMs), 2),
                        totalWallMs = Math.Round(result.WallMs, 2),
                        operationsPerSecond = Math.Round(result.LatenciesMs.Length / (result.WallMs / 1000d), 2),
                        allocatedMB = Math.Round(result.AllocatedBytes / 1024d / 1024d, 2),
                        processCpuMs = Math.Round(result.ProcessCpuMs, 2)
                    }));
                }
            }

            foreach (var keyCount in new[] { 10, 20, 50 })
            foreach (var cacheMode in new[] { "cold", "hot" })
            {
                var keys = overlapBosses.Take(keyCount).ToArray();
                if (cacheMode == "hot")
                    foreach (var bossId in keys) await team.GetBalancesAsync(bossId, unrestricted: false);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var baselineHeap = GC.GetTotalMemory(forceFullCollection: true);
                var baselineWorkingSet = Process.GetCurrentProcess().WorkingSet64;
                var baselineAllocated = GC.GetTotalAllocatedBytes(precise: true);
                var baselineCpu = Process.GetCurrentProcess().TotalProcessorTime;
                counter.Reset();
                var latencies = new List<double>(Waves * keyCount);
                var wall = Stopwatch.StartNew();
                for (var wave = 0; wave < Waves; wave++)
                {
                    if (cacheMode == "cold")
                    foreach (var bossId in keys)
                    {
                        team.InvalidateBalances(bossId, unrestricted: false);
                        cache.Remove($"vacations:team:{bossId.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                    }
                    var tasks = keys.Select(async bossId =>
                    {
                        var timer = Stopwatch.StartNew();
                        await team.GetBalancesAsync(bossId, unrestricted: false);
                        return timer.Elapsed.TotalMilliseconds;
                    });
                    latencies.AddRange(await Task.WhenAll(tasks));
                }
                wall.Stop();
                var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - baselineAllocated;
                var cpuMs = (Process.GetCurrentProcess().TotalProcessorTime - baselineCpu).TotalMilliseconds;
                var heapBeforeCollection = GC.GetTotalMemory(forceFullCollection: false);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var retainedHeap = GC.GetTotalMemory(forceFullCollection: false);
                var currentProcess = Process.GetCurrentProcess();
                currentProcess.Refresh();
                output.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    scenario = "overlap-cache-keys",
                    keyCount,
                    cache = cacheMode,
                    waves = Waves,
                    operations = latencies.Count,
                    p50Ms = Percentile(latencies.ToArray(), .50),
                    p95Ms = Percentile(latencies.ToArray(), .95),
                    p99Ms = Percentile(latencies.ToArray(), .99),
                    sqlCommands = counter.CommandCount,
                    sqlTimeMs = Math.Round(counter.SqlDurationMs, 2),
                    allocatedMB = Math.Round(allocatedBytes / 1024d / 1024d, 2),
                    baselineHeapMB = Math.Round(baselineHeap / 1024d / 1024d, 2),
                    incrementalHeapMB = Math.Round((heapBeforeCollection - baselineHeap) / 1024d / 1024d, 2),
                    retainedHeapMB = Math.Round((retainedHeap - baselineHeap) / 1024d / 1024d, 2),
                    baselineWorkingSetMB = Math.Round(baselineWorkingSet / 1024d / 1024d, 2),
                    workingSetDeltaMB = Math.Round((currentProcess.WorkingSet64 - baselineWorkingSet) / 1024d / 1024d, 2),
                    processCpuMs = Math.Round(cpuMs, 2),
                    totalWallMs = Math.Round(wall.Elapsed.TotalMilliseconds, 2),
                    operationsPerSecond = Math.Round(latencies.Count / wall.Elapsed.TotalSeconds, 2)
                }));
            }
        }
        finally
        {
            await VacationFractionationSqlServerFixture.DropDatabaseAsync(master.ConnectionString, database);
        }
    }

    private static async Task<BenchmarkResult> MeasureAsync(
        VacationTeamService team,
        IMemoryCache cache,
        int bossId,
        int concurrency,
        bool cold,
        SqlMetricsInterceptor metrics)
    {
        var latencies = new List<double>(Waves * concurrency);
        metrics.Reset();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        for (var wave = 0; wave < Waves; wave++)
        {
            if (cold)
            {
                team.InvalidateBalances(bossId, unrestricted: false);
                cache.Remove($"vacations:team:{bossId.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }
            var tasks = Enumerable.Range(0, concurrency).Select(async _ =>
            {
                var timer = Stopwatch.StartNew();
                await team.GetBalancesAsync(bossId, unrestricted: false);
                return timer.Elapsed.TotalMilliseconds;
            });
            latencies.AddRange(await Task.WhenAll(tasks));
        }
        wall.Stop();
        var cpuAfter = Process.GetCurrentProcess().TotalProcessorTime;
        return new BenchmarkResult(latencies.ToArray(), metrics.CommandCount, metrics.SqlDurationMs,
            wall.Elapsed.TotalMilliseconds, GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore,
            (cpuAfter - cpuBefore).TotalMilliseconds);
    }

    private static double Percentile(double[] values, double percentile)
    {
        var ordered = values.Order().ToArray();
        var index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return Math.Round(ordered[Math.Clamp(index, 0, ordered.Length - 1)], 2);
    }

    private static Employee Employee(int id, string name, int? bossId) => new()
    {
        EmployeeId = id, CompanyId = 2, FullName = name, Email = $"employee-{id}@ibr.test",
        DocumentType = "DNI", DocumentNumber = id.ToString(), HireDate = new DateOnly(2020, 1, 1),
        Status = "activo", BossId = bossId
    };

    private static IEnumerable<VacationLedgerFinal> Ledgers(int employeeId) =>
    [
        Ledger(employeeId, "2025-2026", new DateOnly(2025, 12, 5), new DateOnly(2027, 12, 4)),
        Ledger(employeeId, "2024-2025", new DateOnly(2024, 12, 5), new DateOnly(2026, 12, 4))
    ];

    private static VacationLedgerFinal Ledger(int employeeId, string period, DateOnly periodStart, DateOnly expiry) => new()
    {
        EmployeeId = employeeId, Period = period, PeriodStartDate = periodStart,
        PeriodEndDate = periodStart.AddYears(1).AddDays(-1), MaxUseDate = expiry,
        BagType = VacationLedgerCategory.Legales, EarnedDays = 30m, PendingBalance = 24m,
        IsCurrent = true, VinculoLaboralId = $"BUK:{employeeId}:2020-01-01",
        EarningPeriodId = period, CalculatedAt = CapturedAt.UtcDateTime
    };

    private static IEnumerable<VacationRequest> Requests(int employeeId)
    {
        for (var index = 0; index < 4; index++)
        {
            var start = new DateOnly(2025, 1, 1).AddMonths(index * 3);
            yield return new VacationRequest
            {
                VacationId = employeeId * 10 + index, EmployeeId = employeeId, StartDate = start, EndDate = start.AddDays(4),
                CalendarDays = 5m, WorkingDays = 5m, Status = index < 2 ? "approved" : "rejected",
                CreatedAt = CapturedAt.UtcDateTime
            };
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private sealed record BenchmarkResult(
        double[] LatenciesMs, int SqlCommands, double SqlDurationMs, double WallMs,
        long AllocatedBytes, double ProcessCpuMs);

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

    private sealed class SqlMetricsInterceptor : DbCommandInterceptor
    {
        private int _commandCount;
        private long _durationTicks;
        private System.Collections.Concurrent.ConcurrentQueue<string> _commandTexts = new();
        public int CommandCount => Volatile.Read(ref _commandCount);
        public double SqlDurationMs => TimeSpan.FromTicks(Interlocked.Read(ref _durationTicks)).TotalMilliseconds;
        public int CountCommandsContaining(string token) => _commandTexts.Count(text =>
            text.Contains(token, StringComparison.OrdinalIgnoreCase));
        public void Reset()
        {
            Interlocked.Exchange(ref _commandCount, 0);
            Interlocked.Exchange(ref _durationTicks, 0);
            _commandTexts = new();
        }
        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Record(eventData.Duration, command.CommandText);
            return ValueTask.FromResult(result);
        }
        public override DbDataReader ReaderExecuted(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            Record(eventData.Duration, command.CommandText);
            return result;
        }
        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            Record(eventData.Duration, command.CommandText);
            return ValueTask.FromResult(result);
        }
        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Record(eventData.Duration, command.CommandText);
            return result;
        }
        private void Record(TimeSpan duration, string commandText)
        {
            Interlocked.Increment(ref _commandCount);
            Interlocked.Add(ref _durationTicks, duration.Ticks);
            _commandTexts.Enqueue(commandText);
        }
    }
}
