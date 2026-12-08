using System.Net;
using System.Net.Http.Json;
using System.Data.Common;
using System.Diagnostics;
using System.Threading.RateLimiting;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ibr.Tests;

public sealed class EmployeesFlowCancellationTests : IAsyncLifetime
{
    private SqliteConnection connection = null!;
    private DbContextOptions<IbrDbContext> options = null!;
    private FixedClock clock = null!;
    private readonly List<ServiceProvider> serviceProviders = [];
    private int employeesEndpointId;
    private int vacationsEndpointId;

    public async Task InitializeAsync()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        connection.CreateFunction("getdate", () => DateTime.UtcNow);
        connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        await using var db = new IbrDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.Companies.Add(new Company { CompanyId = 2, Name = "IBR Perú" });
        var integrationConnection = new IntegrationConnection
        {
            ConnectionName = "Buk de prueba",
            Provider = IntegrationProvider.Buk,
            BaseUrl = "https://buk.test/",
            SecretKey = "Test:Token",
            IsEnabled = true
        };
        integrationConnection.Endpoints.Add(new IntegrationEndpoint
        {
            Code = "employees", Path = "employees", IsEnabled = true, AllowManualRun = true
        });
        integrationConnection.Endpoints.Add(new IntegrationEndpoint
        {
            Code = "vacations", Path = "vacations", IsEnabled = true, AllowManualRun = true
        });
        db.IntegrationConnections.Add(integrationConnection);
        await db.SaveChangesAsync();
        employeesEndpointId = await db.IntegrationEndpoints.Where(x => x.Code == "employees").Select(x => x.EndpointId).SingleAsync();
        vacationsEndpointId = await db.IntegrationEndpoints.Where(x => x.Code == "vacations").Select(x => x.EndpointId).SingleAsync();
        clock = new FixedClock(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
    }

    public async Task DisposeAsync()
    {
        foreach (var provider in serviceProviders) provider.Dispose();
        await connection.DisposeAsync();
    }

    [Theory]
    [InlineData("areas")]
    [InlineData("roles")]
    [InlineData("employees/active")]
    [InlineData("employee-page-2")]
    public async Task Timeout_in_any_initial_Buk_feed_closes_all_flow_records(string blockedStage)
    {
        var sent = new List<string>();
        using var client = CreateHttpClient(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            sent.Add(path);
            if (blockedStage == "employee-page-2" && path == "employees/active" && request.RequestUri.Query.Contains("page=1"))
                return Ok("""{"data":[{"id":501}],"pagination":{"total_pages":2}}""");
            if (Matches(path, blockedStage, request))
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return ResponseFor(path);
        });

        var sync = CreateSync(client);
        var employees = new BukEmployeesJob(sync);
        var vacations = new CountingJob("vacations");
        var summary = await BuildFlowRunner([employees, vacations])
            .RunAsync(await SeedFlowAsync(1), IntegrationTrigger.Manual);

        Assert.Equal(0, vacations.Calls);
        Assert.Equal(IntegrationFlowRunStatus.Aborted, summary.Status);
        Assert.True(summary.Steps[0].Status == IntegrationFlowStepRunStatus.TimedOut,
            $"Step={summary.Steps[0].Status}; Error={summary.Steps[0].ErrorMessage}; Flow={summary.Status}");
        Assert.Equal(IntegrationFlowStepRunStatus.Skipped, summary.Steps[1].Status);
        Assert.Equal(IntegrationRunStatus.Failed, (await ReadSingleAsync(db => db.IntegrationRuns.SingleAsync())) .Status);
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
        Assert.DoesNotContain(sent, path => path.Contains("/vacations", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, await ReadSingleAsync(db => db.IntegrationRuns.CountAsync(x => x.Status == IntegrationRunStatus.Running)));
    }

    [Fact]
    public async Task Cancellation_while_waiting_for_rate_limiter_does_not_send_next_request()
    {
        var sent = 0;
        using var client = CreateHttpClient((request, _) =>
        {
            Interlocked.Increment(ref sent);
            return Task.FromResult(ResponseFor(request.RequestUri!.AbsolutePath.TrimStart('/')));
        }, rateLimit: 1, replenish: TimeSpan.FromSeconds(2));

        var flowId = await SeedFlowAsync(1);
        var runner = BuildFlowRunner([new BukEmployeesJob(CreateSync(client))]);
        var summary = await runner.RunAsync(flowId, IntegrationTrigger.Manual);

        Assert.Equal(1, sent);
        Assert.Equal(IntegrationFlowStepRunStatus.TimedOut, summary.Steps[0].Status);
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
    }

    [Fact]
    public async Task Cancellation_during_http_retry_delay_does_not_start_another_attempt()
    {
        var sent = 0;
        using var client = CreateHttpClient((_, _) =>
        {
            Interlocked.Increment(ref sent);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }, retryDelay: TimeSpan.FromSeconds(2));

        var summary = await BuildFlowRunner([new BukEmployeesJob(CreateSync(client))])
            .RunAsync(await SeedFlowAsync(1), IntegrationTrigger.Manual);

        Assert.Equal(1, sent);
        Assert.Equal(IntegrationFlowStepRunStatus.TimedOut, summary.Steps[0].Status);
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
    }

    [Fact]
    public async Task Cancellation_during_persistence_closes_the_sync_log_and_preserves_no_partial_area_write()
    {
        var intercept = new BlockingAreaInsertInterceptor();
        options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(intercept)
            .Options;
        using var client = CreateHttpClient((request, _) => Task.FromResult(ResponseFor(
            request.RequestUri!.AbsolutePath.TrimStart('/'), includeArea: true)));

        var summary = await BuildFlowRunner([new BukEmployeesJob(CreateSync(client))])
            .RunAsync(await SeedFlowAsync(1), IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowStepRunStatus.TimedOut, summary.Steps[0].Status);
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
        Assert.Equal(0, await ReadSingleAsync(db => db.Areas.CountAsync()));
    }

    [Fact]
    public async Task Cancellation_during_backfill_closes_sync_log_after_saved_upsert()
    {
        var employeeDetailRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = CreateHttpClient(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (path == "employees/501")
            {
                employeeDetailRequested.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return ResponseFor(path, employeeFeed: true);
        });

        var start = Stopwatch.StartNew();
        var summary = await BuildFlowRunner([new BukEmployeesJob(CreateSync(client))])
            .RunAsync(await SeedFlowAsync(1), IntegrationTrigger.Manual);
        start.Stop();

        Assert.True(employeeDetailRequested.Task.IsCompleted);
        Assert.Equal(IntegrationFlowStepRunStatus.TimedOut, summary.Steps[0].Status);
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
        Assert.NotNull((await ReadSingleAsync(db => db.Employees.SingleAsync(x => x.EmployeeId == 501))).LastSyncAt);
        Assert.True(start.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Timeout_waits_for_delayed_sync_log_close_before_releasing_duplicate_guard()
    {
        var closeInterceptor = new BlockingSyncLogCloseInterceptor();
        options = new DbContextOptionsBuilder<IbrDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(closeInterceptor)
            .Options;
        using var client = CreateHttpClient(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Ok("{}");
        });
        var runner = BuildFlowRunner([new BukEmployeesJob(CreateSync(client))]);
        var execution = runner.RunAsync(await SeedFlowAsync(1), IntegrationTrigger.Manual);

        await closeInterceptor.Entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
        var closeWatch = Stopwatch.StartNew();
        await Task.Delay(150);
        Assert.False(execution.IsCompleted);
        Assert.Equal(1, await ReadSingleAsync(db => db.IntegrationRuns.CountAsync(x => x.Status == IntegrationRunStatus.Running)));
        Assert.Equal(1, await ReadSingleAsync(db => db.IntegrationFlowRuns.CountAsync(x => x.Status == IntegrationFlowRunStatus.Running)));

        closeInterceptor.Release.TrySetResult();
        var summary = await execution.WaitAsync(TimeSpan.FromSeconds(3));
        closeWatch.Stop();

        Assert.Equal(IntegrationFlowStepRunStatus.TimedOut, summary.Steps[0].Status);
        Assert.Equal(IntegrationFlowRunStatus.Aborted, summary.Status);
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
        Assert.Equal(IntegrationRunStatus.Failed, (await ReadSingleAsync(db => db.IntegrationRuns.SingleAsync())).Status);
        Assert.InRange(closeWatch.Elapsed, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Successful_employees_sync_keeps_normal_flow_and_starts_vacations()
    {
        using var client = CreateHttpClient((request, _) => Task.FromResult(
            ResponseFor(request.RequestUri!.AbsolutePath.TrimStart('/'))));
        var vacations = new CountingJob("vacations");

        var summary = await BuildFlowRunner(
                [new BukEmployeesJob(CreateSync(client)), vacations])
            .RunAsync(await SeedFlowAsync(5), IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Success, summary.Status);
        Assert.Equal(IntegrationFlowStepRunStatus.Success, summary.Steps[0].Status);
        Assert.Equal(IntegrationFlowStepRunStatus.Success, summary.Steps[1].Status);
        Assert.Equal(1, vacations.Calls);
        Assert.Equal(SyncBukStatus.Completed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
        Assert.Equal(IntegrationRunStatus.Success, (await ReadSingleAsync(db => db.IntegrationRuns
            .SingleAsync(run => run.EndpointId == employeesEndpointId))).Status);
    }

    [Fact]
    public async Task Non_cooperative_http_operation_keeps_duplicate_guard_until_it_finishes()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = CreateHttpClient(async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return Ok("""{"data":[]}""");
        });

        var flowId = await SeedFlowAsync(1);
        var runner = BuildFlowRunner([new BukEmployeesJob(CreateSync(client))]);
        var execution = runner.RunAsync(flowId, IntegrationTrigger.Manual);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(1300);
        Assert.False(execution.IsCompleted);
        Assert.Equal(1, await ReadSingleAsync(db => db.IntegrationRuns.CountAsync(x => x.Status == IntegrationRunStatus.Running)));
        Assert.Equal(1, await ReadSingleAsync(db => db.IntegrationFlowRuns.CountAsync(x => x.Status == IntegrationFlowRunStatus.Running)));

        release.TrySetResult();
        var summary = await execution.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.NotEqual(IntegrationFlowStepRunStatus.Success, summary.Steps[0].Status);
        Assert.Equal(0, await ReadSingleAsync(db => db.IntegrationRuns.CountAsync(x => x.Status == IntegrationRunStatus.Running)));
        Assert.Equal(SyncBukStatus.Failed, (await ReadSingleAsync(db => db.SyncBukLogs.SingleAsync())).Status);
    }

    [Fact]
    public async Task Cancellation_during_client_creation_is_propagated_to_the_factory()
    {
        using var client = CreateHttpClient((_, _) => Task.FromResult(Ok("""{"data":[]}""")));
        var factory = new BlockingClientFactory(client);
        var api = new BukApiClient(factory, Options.Create(new BukOptions()));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.GetAreasAsync(4, cts.Token));
        Assert.True(factory.ReceivedCancelableToken);
        Assert.Equal(1, factory.Calls);
    }

    private BukSyncService CreateSync(HttpClient client) => new(
        new TestDbContextFactory(() => new IbrDbContext(options)),
        new BukApiClient(new StaticClientFactory(client), Options.Create(new BukOptions { CompanyId = 2, EmployeeDetailDelayMilliseconds = 0 })),
        Options.Create(new BukOptions { CompanyId = 2, EmployeeDetailDelayMilliseconds = 0 }),
        NullLogger<BukSyncService>.Instance,
        clock);

    private IntegrationFlowRunner BuildFlowRunner(IReadOnlyCollection<IIntegrationJob> jobs)
    {
        var factory = new TestDbContextFactory(() => new IbrDbContext(options));
        var runner = new IntegrationRunner(factory, jobs, clock, NullLogger<IntegrationRunner>.Instance);
        return new IntegrationFlowRunner(factory, runner, clock, NullLogger<IntegrationFlowRunner>.Instance);
    }

    private async Task<int> SeedFlowAsync(int timeoutSeconds)
    {
        await using var db = new IbrDbContext(options);
        var flow = new IntegrationFlow
        {
            Name = $"Employees timeout {Guid.NewGuid():N}", IsEnabled = true, AllowManualRun = true,
            FailurePolicy = IntegrationFlowFailurePolicy.Stop,
            DefaultContinuationCondition = IntegrationFlowContinuationCondition.SuccessOnly
        };
        db.IntegrationFlows.Add(flow);
        await db.SaveChangesAsync();
        var employeeStep = new IntegrationFlowStep
        {
            FlowId = flow.FlowId, EndpointId = employeesEndpointId, StepOrder = 1,
            TimeoutSeconds = timeoutSeconds,
            ContinuationCondition = IntegrationFlowContinuationCondition.SuccessOnly
        };
        var vacationStep = new IntegrationFlowStep
        {
            FlowId = flow.FlowId, EndpointId = vacationsEndpointId, StepOrder = 2, IsEnabled = true
        };
        db.IntegrationFlowSteps.AddRange(employeeStep, vacationStep);
        await db.SaveChangesAsync();
        vacationStep.DependsOnStepId = employeeStep.FlowStepId;
        vacationStep.DependsOnFlowId = flow.FlowId;
        await db.SaveChangesAsync();
        return flow.FlowId;
    }

    private async Task<T> ReadSingleAsync<T>(Func<IbrDbContext, Task<T>> query)
    {
        await using var db = new IbrDbContext(options);
        return await query(db);
    }

    private HttpClient CreateHttpClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        int rateLimit = 100,
        TimeSpan? replenish = null,
        TimeSpan? retryDelay = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<RateLimiter>(_ => new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = rateLimit,
            TokensPerPeriod = rateLimit,
            ReplenishmentPeriod = replenish ?? TimeSpan.FromMilliseconds(50),
            QueueLimit = 100,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true
        }));
        var httpBuilder = services.AddHttpClient("test", client => client.Timeout = TimeSpan.FromSeconds(5));
        httpBuilder.AddStandardResilienceHandler(resilience =>
        {
            resilience.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
            resilience.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(5);
            resilience.Retry.MaxRetryAttempts = 2;
            resilience.Retry.Delay = retryDelay ?? TimeSpan.FromMilliseconds(20);
            resilience.Retry.UseJitter = false;
            resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(6);
        });
        httpBuilder.AddHttpMessageHandler(provider => new RateLimitedHandler(provider.GetRequiredService<RateLimiter>()));
        httpBuilder.ConfigurePrimaryHttpMessageHandler(() => new RespondingHandler(responder));
        var provider = services.BuildServiceProvider();
        serviceProviders.Add(provider);
        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("test");
        client.BaseAddress = new Uri("https://buk.test/");
        return client;
    }

    private static bool Matches(string path, string stage, HttpRequestMessage request) => stage switch
    {
        "areas" => path == "organization/areas",
        "roles" => path == "roles",
        "employees/active" => path == "employees/active" && request.RequestUri!.Query.Contains("page=1"),
        "employee-page-2" => path == "employees/active" && request.RequestUri!.Query.Contains("page=2"),
        _ => false
    };

    private static HttpResponseMessage ResponseFor(string path, bool includeArea = false, bool employeeFeed = false)
    {
        if (path == "organization/areas")
            return Ok(includeArea
                ? """{"data":[{"id":91,"name":"Área test"}],"pagination":{"total_pages":1}}"""
                : """{"data":[],"pagination":{"total_pages":1}}""");
        if (path == "roles") return Ok("""{"data":[],"pagination":{"total_pages":1}}""");
        if (path == "employees/active" && employeeFeed)
            return Ok("""{"data":[{"id":501,"status":"active","current_job":{"company_id":2}}],"pagination":{"total_pages":1}}""");
        if (path == "employees/active") return Ok("""{"data":[],"pagination":{"total_pages":1}}""");
        if (path.StartsWith("employees/", StringComparison.Ordinal))
            return Ok("""{"data":{"id":501,"status":"active","current_job":{"company_id":2}}}""");
        return Ok("""{"data":[]}""");
    }

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class TestDbContextFactory(Func<IbrDbContext> create) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => create();
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(create());
    }

    private sealed class StaticClientFactory(HttpClient client) : IIntegrationClientFactory
    {
        public Task<HttpClient> CreateAsync(int connectionId, CancellationToken cancellationToken = default) => Task.FromResult(client);
    }

    private sealed class BlockingClientFactory(HttpClient client) : IIntegrationClientFactory
    {
        public int Calls { get; private set; }
        public bool ReceivedCancelableToken { get; private set; }

        public async Task<HttpClient> CreateAsync(int connectionId, CancellationToken cancellationToken = default)
        {
            Calls++;
            ReceivedCancelableToken = cancellationToken.CanBeCanceled;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return client;
        }
    }

    private sealed class RespondingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class CountingJob(string code) : IIntegrationJob
    {
        public string Provider => IntegrationProvider.Buk;
        public string Code => code;
        public int Calls { get; private set; }
        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new IntegrationJobResult(Updated: 1));
        }
    }

    private sealed class BlockingAreaInsertInterceptor : DbCommandInterceptor
    {
        private int blocked;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"Areas\"", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref blocked, 1) == 0)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return result;
        }
    }

    private sealed class BlockingSyncLogCloseInterceptor : DbCommandInterceptor
    {
        private int blocked;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE \"SyncBukLog\"", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref blocked, 1) == 0)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
