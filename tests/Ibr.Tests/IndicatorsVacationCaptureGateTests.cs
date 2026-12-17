using Ibr.Application.Auth;
using Ibr.Application;
using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure;
using Ibr.Infrastructure.Persistence;
using Ibr.Infrastructure.Vacations;
using Ibr.Web.Components.Ibri.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ibr.Tests;

public sealed class IndicatorsVacationCaptureGateTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private FixedClock _clock = null!;
    private const int VacationEndpointId = 3;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        _clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));

        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        var connection = new IntegrationConnection
        {
            ConnectionName = "Buk",
            Provider = IntegrationProvider.Buk,
            BaseUrl = "https://buk.example.test",
            SecretKey = "Buk:Token",
            IsEnabled = true,
        };
        connection.Endpoints.Add(new IntegrationEndpoint
        {
            EndpointId = VacationEndpointId,
            Code = "vacations",
            Path = "vacations",
            IsEnabled = true,
            AutoRunEnabled = true,
            AllowManualRun = true,
        });
        db.IntegrationConnections.Add(connection);
        db.AppUsers.Add(new AppUser
        {
            UserId = 17,
            EmailCorporativo = "captura@example.test",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task EnsureReadyAsync_reuses_successful_vacation_run_from_current_peru_day()
    {
        await SeedRunAsync(IntegrationRunStatus.Success, _clock.UtcStamp().AddMinutes(-10));
        var planningGate = new VacationPlanningGate(new TestDbContextFactory(_options), _clock);
        var gate = CreateGate(planningGate);

        var result = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Manual, userId: 17), CancellationToken.None);

        Assert.True(result.BlockReason is null, result.BlockReason);
        Assert.NotNull(result.Lease);
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => planningGate.EnterVacationSyncAsync(VacationEndpointId, cancellation.Token));
        await result.DisposeAsync();
        await using var syncLease = await planningGate.EnterVacationSyncAsync(VacationEndpointId);
    }

    [Fact]
    public async Task EnsureReadyAsync_allows_manual_capture_without_running_vacations()
    {
        var gate = CreateGate();

        var result = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Manual, userId: 17), CancellationToken.None);

        Assert.True(result.BlockReason is null, result.BlockReason);
        Assert.NotNull(result.Lease);
        Assert.Contains("no hay una corrida", result.Warning, StringComparison.OrdinalIgnoreCase);
        await result.DisposeAsync();
    }

    [Fact]
    public async Task EnsureReadyAsync_blocks_automatic_capture_without_successful_run_today()
    {
        var result = await CreateGate()
            .EnsureReadyAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Contains("exitosa hoy", result.BlockReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureReadyAsync_keeps_automatic_capture_after_successful_run_today()
    {
        await SeedRunAsync(IntegrationRunStatus.Success, _clock.UtcStamp().AddMinutes(-5));
        var result = await CreateGate()
            .EnsureReadyAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Null(result.BlockReason);
        Assert.NotNull(result.Lease);
        await result.DisposeAsync();
    }

    [Fact]
    public async Task EnsureReadyAsync_serializes_dependency_resolution_and_does_not_start_duplicate_runs()
    {
        var gate = CreateGate();
        var first = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Manual), CancellationToken.None);

        var second = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Manual), CancellationToken.None);

        Assert.Null(first.BlockReason);
        Assert.NotNull(first.Lease);
        Assert.Null(second.Lease);
        Assert.Contains("captura", second.BlockReason, StringComparison.OrdinalIgnoreCase);
        await first.DisposeAsync();
    }

    [Fact]
    public async Task EnsureReadyAsync_postpones_while_vacations_is_running_without_starting_another_run()
    {
        await SeedRunAsync(IntegrationRunStatus.Running, finishedAt: null);
        var gate = CreateGate();

        var result = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Contains("pospuesto", result.BlockReason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(IntegrationRunStatus.Failed)]
    [InlineData(IntegrationRunStatus.PartialSuccess)]
    public async Task EnsureReadyAsync_blocks_official_capture_after_incompatible_run_today(string status)
    {
        await SeedRunAsync(status, _clock.UtcStamp().AddMinutes(-5), "falla de prueba");
        var gate = CreateGate();

        var result = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Contains(status, result.BlockReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureReadyAsync_allows_manual_partial_and_returns_warning_without_filtering_ids()
    {
        await SeedRunAsync(IntegrationRunStatus.PartialSuccess, _clock.UtcStamp().AddMinutes(-5), "Incidencias individuales preservadas.", failed: 3);
        var gate = CreateGate();

        var result = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Manual), CancellationToken.None);

        Assert.Null(result.BlockReason);
        Assert.NotNull(result.Lease);
        Assert.Contains("PartialSuccess", result.Warning, StringComparison.Ordinal);
        Assert.Contains("3 incidencias", result.Warning, StringComparison.Ordinal);
        await result.DisposeAsync();
    }

    [Fact]
    public async Task EnsureReadyAsync_blocks_partial_when_issue_ids_or_failure_counts_do_not_match()
    {
        const string notes = "Ledger V2 bloqueado por evidencia/identidad/confianza: 2. IDs: 803. "
            + "Saldos Buk: 890 procesados, 890 actualizados, 0 omitidos, 0 fallidos.";
        await SeedRunAsync(IntegrationRunStatus.PartialSuccess, _clock.UtcStamp().AddMinutes(-5), notes, failed: 2);
        var gate = CreateGate();

        var result = await gate.EnsureReadyAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Contains("PartialSuccess", result.BlockReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnsureReadyAsync_allows_manual_capture_when_vacations_endpoint_is_disabled()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == VacationEndpointId);
            endpoint.IsEnabled = false;
            await db.SaveChangesAsync();
        }

        var result = await CreateGate()
            .EnsureReadyAsync(Context(IntegrationTrigger.Manual, userId: 17), CancellationToken.None);

        Assert.NotNull(result.Lease);
        Assert.Contains("deshabilitado", result.Warning, StringComparison.OrdinalIgnoreCase);
        await result.DisposeAsync();
    }

    [Fact]
    public async Task EnsureReadyAsync_does_not_run_dependency_when_automation_is_disabled()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == VacationEndpointId);
            endpoint.AutoRunEnabled = false;
            await db.SaveChangesAsync();
        }

        var result = await CreateGate()
            .EnsureReadyAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Contains("exitosa hoy", result.BlockReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Indicator_jobs_do_not_capture_after_vacations_failed(bool opening)
    {
        await SeedRunAsync(IntegrationRunStatus.Failed, _clock.UtcStamp().AddMinutes(-5), "fallo Buk");
        var gate = CreateGate();
        var snapshots = new CountingSnapshotService();
        IIntegrationJob job = opening
            ? new IndicatorsOpeningJob(snapshots, vacationGate: gate)
            : new IndicatorsSnapshotJob(snapshots, vacationGate: gate);

        var result = await job.RunAsync(Context(IntegrationTrigger.Cron), CancellationToken.None);

        Assert.Equal(1, result.Failed);
        Assert.Contains("fallo Buk", result.Notes, StringComparison.Ordinal);
        Assert.Equal(0, snapshots.CaptureCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Indicator_jobs_allow_manual_partial_and_include_its_warning(bool opening)
    {
        await SeedRunAsync(IntegrationRunStatus.PartialSuccess, _clock.UtcStamp().AddMinutes(-5),
            "Incidencias individuales", failed: 2);
        var gate = CreateGate();
        var snapshots = new CountingSnapshotService();
        IIntegrationJob job = opening
            ? new IndicatorsOpeningJob(snapshots, vacationGate: gate)
            : new IndicatorsSnapshotJob(snapshots, vacationGate: gate);

        var result = await job.RunAsync(Context(IntegrationTrigger.Manual), CancellationToken.None);

        Assert.Equal(0, result.Failed);
        Assert.Contains("Advertencia:", result.Notes, StringComparison.Ordinal);
        Assert.Contains("PartialSuccess", result.Notes, StringComparison.Ordinal);
        Assert.Equal(1, snapshots.CaptureCalls);
    }

    [Fact]
    public async Task Application_DI_validates_and_resolves_and_executes_both_indicator_jobs_without_cycles()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Server=localhost;Database=IbrIndicatorDiTests;User Id=test;Password=test;TrustServerCertificate=True",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplication();
        services.AddIbri(includeDemoModule: true);
        services.AddInfrastructure(configuration, AppContext.BaseDirectory);
        services.RemoveAll<IDbContextFactory<IbrDbContext>>();
        services.RemoveAll<DbContextOptions<IbrDbContext>>();
        services.RemoveAll<IDbContextOptionsConfiguration<IbrDbContext>>();
        services.AddSingleton(_options);
        services.AddScoped<IbrDbContext>(provider => new IbrDbContext(
            provider.GetRequiredService<DbContextOptions<IbrDbContext>>()));
        services.AddSingleton<IDbContextFactory<IbrDbContext>>(new TestDbContextFactory(_options));
        services.AddScoped<IImpersonationWriteGuard, AllowAllWriteGuard>();
        services.AddScoped<IRemuneracionesHistoricalWriteGuard, TestHistoricalWriteGuard>();
        services.RemoveAll<IVacationSyncService>();
        var vacationSync = new CountingVacationSyncService();
        services.AddSingleton<IVacationSyncService>(vacationSync);
        services.RemoveAll<IIndicatorSnapshotService>();
        var snapshots = new CountingSnapshotService();
        services.AddSingleton<IIndicatorSnapshotService>(snapshots);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });

        await using (var db = new IbrDbContext(_options))
        {
            var indicators = new IntegrationConnection
            {
                ConnectionName = "Indicadores prueba DI",
                Provider = IntegrationProvider.Internal,
                BaseUrl = "https://internal.example.test",
                SecretKey = string.Empty,
                IsEnabled = true,
                Endpoints =
                {
                    new IntegrationEndpoint { Code = IndicatorsSnapshotJob.JobCode, Path = string.Empty, IsEnabled = true, AllowManualRun = true },
                    new IntegrationEndpoint { Code = IndicatorsOpeningJob.JobCode, Path = string.Empty, IsEnabled = true, AllowManualRun = true },
                }
            };
            db.IntegrationConnections.Add(indicators);
            await db.SaveChangesAsync();
        }

        int snapshotEndpointId;
        int openingEndpointId;
        int indicatorsConnectionId;
        await using (var db = new IbrDbContext(_options))
        {
            snapshotEndpointId = await db.IntegrationEndpoints
                .Where(item => item.Code == IndicatorsSnapshotJob.JobCode)
                .Select(item => item.EndpointId).SingleAsync();
            openingEndpointId = await db.IntegrationEndpoints
                .Where(item => item.Code == IndicatorsOpeningJob.JobCode)
                .Select(item => item.EndpointId).SingleAsync();
            indicatorsConnectionId = await db.IntegrationEndpoints
                .Where(item => item.EndpointId == snapshotEndpointId)
                .Select(item => item.ConnectionId).SingleAsync();
        }

        using var scope = provider.CreateScope();
        var jobs = scope.ServiceProvider.GetRequiredService<IEnumerable<IIntegrationJob>>();
        var snapshotJob = Assert.Single(jobs, job => job.Code == IndicatorsSnapshotJob.JobCode);
        var openingJob = Assert.Single(jobs, job => job.Code == IndicatorsOpeningJob.JobCode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var snapshotResult = await snapshotJob.RunAsync(
            JobContext(indicatorsConnectionId, snapshotEndpointId, IndicatorsSnapshotJob.JobCode), timeout.Token);
        var openingResult = await openingJob.RunAsync(
            JobContext(indicatorsConnectionId, openingEndpointId, IndicatorsOpeningJob.JobCode), timeout.Token);

        Assert.Equal(0, snapshotResult.Failed);
        Assert.Equal(0, openingResult.Failed);
        Assert.Equal(0, vacationSync.Calls);
        Assert.Equal(1, snapshots.FollowCalls);
        Assert.Equal(1, snapshots.OpeningCalls);
        await using var verify = new IbrDbContext(_options);
        Assert.Equal(0, await verify.IntegrationRuns.CountAsync(
            run => run.EndpointId == VacationEndpointId && run.Status == IntegrationRunStatus.Success));
    }

    private IndicatorsVacationCaptureGate CreateGate(VacationPlanningGate? planningGate = null) =>
        new(new TestDbContextFactory(_options),
            planningGate ?? new VacationPlanningGate(new TestDbContextFactory(_options), _clock), _clock);

    private static IntegrationJobContext Context(string trigger, int? userId = null) => new(
        ConnectionId: 1,
        EndpointId: 90,
        Provider: IntegrationProvider.Internal,
        Code: IndicatorsSnapshotJob.JobCode,
        Path: string.Empty,
        PageSize: 100,
        SettingsJson: null,
        TriggerType: trigger,
        TriggeredByUserId: userId);

    private static IntegrationJobContext JobContext(int connectionId, int endpointId, string code) => new(
        ConnectionId: connectionId,
        EndpointId: endpointId,
        Provider: IntegrationProvider.Internal,
        Code: code,
        Path: string.Empty,
        PageSize: 100,
        SettingsJson: null,
        TriggerType: IntegrationTrigger.Manual);

    private async Task<int> SeedRunAsync(string status, DateTime? finishedAt, string? detail = null, int failed = 0)
    {
        await using var db = new IbrDbContext(_options);
        var startedAt = finishedAt?.AddMinutes(-1) ?? _clock.UtcStamp().AddMinutes(-1);
        var run = new IntegrationRun
        {
            EndpointId = VacationEndpointId,
            TriggerType = IntegrationTrigger.Cron,
            Status = status,
            StartedAt = startedAt,
            FinishedAt = finishedAt,
            ErrorMessage = detail,
            Failed = failed,
        };
        db.IntegrationRuns.Add(run);
        await db.SaveChangesAsync();
        return run.RunId;
    }

    private async Task SeedIndicatorEmployeesAsync(params int[] ids)
    {
        await using var db = new IbrDbContext(_options);
        db.Companies.Add(new Ibr.Domain.Entities.Company { CompanyId = 2, Name = "IBR", IsActive = true });
        db.Employees.AddRange(ids.Select(id => new Ibr.Domain.Entities.Employee
        {
            EmployeeId = id, CompanyId = 2, FullName = $"Colaborador {id}", Status = "activo",
            Email = $"employee-{id}@example.test",
            HireDate = id <= 802 ? new DateOnly(2026, 12, 16) : new DateOnly(2020, 1, 1)
        }));
        await db.SaveChangesAsync();
    }

    private async Task SeedTruncaEvidenceAsync(int runId, params int[] ids)
    {
        await using var db = new IbrDbContext(_options);
        foreach (var id in ids)
        {
            db.PeriodosApiBuk.Add(new VacationApiBuk
            {
                EmployeeId = id, PeriodStartDate = new DateOnly(2026, 12, 1),
                EarnedDays = 1.25m, IsProportional = true, SyncedAt = _clock.UtcStamp()
            });
            db.VacationConsolidationEvidences.Add(new VacationConsolidationEvidence
            {
                EmployeeId = id, VinculoLaboralId = $"BUK:{id}:2020-01-01", EarningPeriodId = "2026-2027",
                IntegrationRunId = runId, QueriedAt = _clock.UtcStamp(),
                QueryResult = VacationConsolidationEvidenceResult.CompleteValid, IsComplete = true,
                NormalizedEvidenceJson = "[{\"proportional\":true}]", Fingerprint = new string('A', 64),
                Evaluation = VacationConsolidationEvidenceEvaluation.Accepted
            });
        }
        await db.SaveChangesAsync();
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class TestScopeFactory(IIntegrationRunner runner) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new TestScope(runner);
    }

    private sealed class TestScope(IIntegrationRunner runner) : IServiceScope, IServiceProvider
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IIntegrationRunner) ? runner : null;

        public void Dispose() { }
    }

    private sealed class TestHistoricalWriteGuard : IRemuneracionesHistoricalWriteGuard
    {
        public Task EnsureCanWriteAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingIntegrationRunner(
        DbContextOptions<IbrDbContext> options,
        FixedClock clock) : IIntegrationRunner
    {
        public int Calls { get; private set; }
        public string? LastTrigger { get; private set; }
        public int? LastTriggeredByUserId { get; private set; }

        public async Task<IntegrationRunSummary> RunAsync(
            int endpointId,
            string triggerType,
            int? triggeredByUserId = null,
            IReadOnlyCollection<string>? documentNumbers = null,
            CancellationToken cancellationToken = default,
            Func<int, CancellationToken, Task>? onRunCreated = null,
            int? employeeId = null,
            IReadOnlyCollection<int>? employeeIds = null,
            int? flowRunId = null,
            IReadOnlyCollection<int>? notificationIds = null)
        {
            Calls++;
            LastTrigger = triggerType;
            LastTriggeredByUserId = triggeredByUserId;
            var startedAt = clock.UtcStamp().AddSeconds(-1);
            var finishedAt = clock.UtcStamp();
            await using var db = new IbrDbContext(options);
            var run = new IntegrationRun
            {
                EndpointId = endpointId,
                TriggerType = triggerType,
                TriggeredByUserId = triggeredByUserId,
                Status = IntegrationRunStatus.Success,
                StartedAt = startedAt,
                FinishedAt = finishedAt,
            };
            db.IntegrationRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
            return new IntegrationRunSummary(run.RunId, endpointId, run.Status,
                startedAt, finishedAt, new IntegrationJobResult(), null);
        }
    }

    private sealed class CountingSnapshotService : IIndicatorSnapshotService
    {
        public int CaptureCalls => FollowCalls + OpeningCalls;
        public int FollowCalls { get; private set; }
        public int OpeningCalls { get; private set; }

        public Task<SnapshotResult> CaptureAsync(
            int anio, int mes, SnapshotMode mode, CancellationToken cancellationToken = default,
            DateOnly? captureDate = null, bool allowOffSchedule = false,
            DateOnly? photoDate = null, DateOnly? scheduledDate = null, short? captureVersion = null) =>
            throw new NotSupportedException();

        public Task<bool> RecalcularEmpleadoAsync(
            int employeeId, int anio, int mes, CancellationToken cancellationToken = default,
            bool overwriteClosed = false) => throw new NotSupportedException();

        public Task<int> ResolveEmployeeExceptionsAsync(int employeeId, string resolvedBy,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<bool>> RecalcularEmpleadoMesesAsync(
            int employeeId, IReadOnlyList<(int Anio, int Mes)> meses,
            CancellationToken cancellationToken = default, bool overwriteClosed = false) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SnapshotResult>> CapturePendingAsync(
            CancellationToken cancellationToken = default, bool manual = false)
        {
            FollowCalls++;
            return Task.FromResult<IReadOnlyList<SnapshotResult>>([]);
        }

        public Task<IReadOnlyList<SnapshotResult>> CaptureOpeningPendingAsync(
            CancellationToken cancellationToken = default, bool manual = false)
        {
            OpeningCalls++;
            return Task.FromResult<IReadOnlyList<SnapshotResult>>([]);
        }

        public Task<VacationIndicatorsDto> GetAsync(IndicatorQuery query, int bossEmployeeId,
            bool unrestricted, CancellationToken cancellationToken = default, bool summaryOnly = false) =>
            throw new NotSupportedException();

        public Task<IndicatorProjectionDto> GetProjectionAsync(IndicatorRangeQuery query,
            int bossEmployeeId, bool unrestricted, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CountingVacationSyncService : IVacationSyncService
    {
        public int Calls { get; private set; }

        public Task<VacationSyncResult> SyncAsync(int connectionId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new VacationSyncResult(0, 0));
        }

        public Task<VacationSyncResult> SyncWithRunAsync(int connectionId, int? integrationRunId,
            CancellationToken cancellationToken = default) => SyncAsync(connectionId, cancellationToken);

        public Task<VacationSyncResult> SyncEmployeeAsync(int connectionId, int employeeId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<int> SyncDefinitionsAsync(int connectionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
