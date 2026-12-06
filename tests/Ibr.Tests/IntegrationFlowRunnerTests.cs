using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ibr.Tests;

public sealed class IntegrationFlowRunnerTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private int _employeesEndpointId;
    private int _vacationsEndpointId;
    private FixedClock _clock = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();

        var connection = new IntegrationConnection
        {
            ConnectionName = "Prueba",
            Provider = "Test",
            BaseUrl = "https://test.example",
            SecretKey = "Test:Token",
            IsEnabled = true
        };
        connection.Endpoints.Add(new IntegrationEndpoint
        {
            Code = "employees",
            Path = "employees",
            IsEnabled = true,
            AllowManualRun = true
        });
        connection.Endpoints.Add(new IntegrationEndpoint
        {
            Code = "vacations",
            Path = "vacations",
            IsEnabled = true,
            AllowManualRun = true
        });
        db.IntegrationConnections.Add(connection);
        db.Positions.Add(new Position { PositionId = 1, PositionName = "Prueba" });
        db.Users.Add(new User
        {
            UserId = 7,
            FirstName = "Usuario",
            LastName = "Prueba",
            Email = "prueba@example.test",
            PositionId = 1,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        _employeesEndpointId = await db.IntegrationEndpoints
            .Where(item => item.Code == "employees")
            .Select(item => item.EndpointId)
            .SingleAsync();
        _vacationsEndpointId = await db.IntegrationEndpoints
            .Where(item => item.Code == "vacations")
            .Select(item => item.EndpointId)
            .SingleAsync();

        _clock = new FixedClock(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task RunAsync_executes_steps_in_order_and_links_individual_runs()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 2));
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true);

        var summary = await BuildRunner([employees, vacations]).RunAsync(
            flow.FlowId, IntegrationTrigger.Manual, triggeredByUserId: 7);

        Assert.Equal(IntegrationFlowRunStatus.Success, summary.Status);
        Assert.Equal(2, summary.SucceededSteps);
        Assert.Equal(1, employees.Calls);
        Assert.Equal(1, vacations.Calls);

        await using var db = new IbrDbContext(_options);
        var steps = await db.IntegrationFlowRunSteps
            .Where(step => step.FlowRunId == summary.FlowRunId)
            .OrderBy(step => step.StepOrder)
            .ToListAsync();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, step => Assert.NotNull(step.IntegrationRunId));
        Assert.All(steps, step => Assert.Equal(IntegrationFlowStepRunStatus.Success, step.Status));

        var runs = await db.IntegrationRuns
            .Where(run => run.TriggerType == IntegrationTrigger.Flow)
            .ToListAsync();
        Assert.Equal(2, runs.Count);
        Assert.All(runs, run => Assert.Equal(7, run.TriggeredByUserId));
    }

    [Fact]
    public async Task RunAsync_skips_vacations_when_employees_ends_partial_success_and_condition_is_success_only()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 1, failed: 1));
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true);

        var summary = await BuildRunner([employees, vacations]).RunAsync(flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.PartialSuccess, summary.Status);
        Assert.Equal(1, summary.PartialSuccessSteps);
        Assert.Equal(1, summary.SkippedSteps);
        Assert.Equal(0, vacations.Calls);

        await using var db = new IbrDbContext(_options);
        var vacationsStep = await db.IntegrationFlowRunSteps
            .SingleAsync(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 2);
        Assert.Equal(IntegrationFlowStepRunStatus.Skipped, vacationsStep.Status);
        Assert.Contains("SuccessOnly", vacationsStep.ErrorMessage);

        var employeesStep = await db.IntegrationFlowRunSteps
            .SingleAsync(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 1);
        Assert.NotNull(employeesStep.IntegrationRunId);
    }

    [Fact]
    public async Task RunAsync_keeps_success_when_all_omissions_are_intentional()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 3));
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true,
            vacationsEnabled: false);

        var summary = await BuildRunner([employees, vacations]).RunAsync(
            flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Success, summary.Status);
        Assert.Equal(1, summary.SucceededSteps);
        Assert.Equal(1, summary.SkippedSteps);
        Assert.Equal(0, vacations.Calls);

        await using var db = new IbrDbContext(_options);
        var vacationsStep = await db.IntegrationFlowRunSteps
            .SingleAsync(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 2);
        Assert.Equal(IntegrationFlowStepRunStatus.Skipped, vacationsStep.Status);
        Assert.Equal("Paso deshabilitado.", vacationsStep.ErrorMessage);
        Assert.Null(vacationsStep.IntegrationRunId);
    }

    [Fact]
    public async Task RunAsync_links_the_run_when_the_job_fails_after_creating_it()
    {
        var employees = new ScriptedJob("employees", (_, _) =>
            throw new InvalidOperationException("Fallo simulado del job."));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true,
            failurePolicy: IntegrationFlowFailurePolicy.Continue,
            vacationsEnabled: false);

        var summary = await BuildRunner([employees]).RunAsync(
            flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Failed, summary.Status);

        await using var db = new IbrDbContext(_options);
        var employeesStep = await db.IntegrationFlowRunSteps
            .SingleAsync(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 1);
        Assert.Equal(IntegrationFlowStepRunStatus.Failed, employeesStep.Status);
        Assert.NotNull(employeesStep.IntegrationRunId);

        var run = await db.IntegrationRuns.SingleAsync(item => item.RunId == employeesStep.IntegrationRunId!.Value);
        Assert.Equal(IntegrationRunStatus.Failed, run.Status);
        Assert.Equal(IntegrationTrigger.Flow, run.TriggerType);
    }

    [Fact]
    public async Task RunAsync_does_not_link_when_no_individual_run_is_created()
    {
        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _employeesEndpointId);
            endpoint.IsEnabled = false;
            await db.SaveChangesAsync();
        }

        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 1));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true,
            failurePolicy: IntegrationFlowFailurePolicy.Continue,
            vacationsEnabled: false);

        var summary = await BuildRunner([employees]).RunAsync(
            flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Failed, summary.Status);
        Assert.Equal(0, employees.Calls);

        await using var verify = new IbrDbContext(_options);
        var employeesStep = await verify.IntegrationFlowRunSteps
            .SingleAsync(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 1);
        Assert.Equal(IntegrationFlowStepRunStatus.Failed, employeesStep.Status);
        Assert.Null(employeesStep.IntegrationRunId);
        Assert.Equal(0, await verify.IntegrationRuns.CountAsync());
    }

    [Fact]
    public async Task RunAsync_continues_when_condition_allows_partial_success()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 1, failed: 1));
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOrPartialSuccess,
            vacationsDependsOnEmployees: true);

        var summary = await BuildRunner([employees, vacations]).RunAsync(flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.PartialSuccess, summary.Status);
        Assert.Equal(1, vacations.Calls);
        Assert.Equal(1, summary.PartialSuccessSteps);
        Assert.Equal(1, summary.SucceededSteps);
    }

    [Fact]
    public async Task RunAsync_aborts_remaining_steps_when_failure_policy_is_stop()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(failed: 1));
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true,
            failurePolicy: IntegrationFlowFailurePolicy.Stop);

        var summary = await BuildRunner([employees, vacations]).RunAsync(flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Aborted, summary.Status);
        Assert.Equal(0, vacations.Calls);
        Assert.Equal(1, summary.FailedSteps);
        Assert.Equal(1, summary.SkippedSteps);

        await using var db = new IbrDbContext(_options);
        var failedStep = await db.IntegrationFlowRunSteps
            .SingleAsync(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 1);
        Assert.NotNull(failedStep.IntegrationRunId);
    }

    [Fact]
    public async Task RunAsync_retries_a_failed_step_until_success()
    {
        var employees = new ScriptedJob("employees", (call, _) =>
            call == 1 ? Result(failed: 1) : Result(updated: 2));
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true,
            employeesMaxRetries: 1);

        var summary = await BuildRunner([employees, vacations]).RunAsync(flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Success, summary.Status);
        Assert.Equal(2, employees.Calls);
        Assert.Equal(1, vacations.Calls);

        await using var db = new IbrDbContext(_options);
        var attempts = await db.IntegrationFlowRunSteps
            .Where(step => step.FlowRunId == summary.FlowRunId && step.StepOrder == 1)
            .OrderBy(step => step.Attempt)
            .ToListAsync();
        Assert.Equal(2, attempts.Count);
        Assert.Equal(IntegrationFlowStepRunStatus.Failed, attempts[0].Status);
        Assert.Equal(IntegrationFlowStepRunStatus.Success, attempts[1].Status);
        Assert.All(attempts, step => Assert.NotNull(step.IntegrationRunId));
    }

    [Fact]
    public async Task RunAsync_marks_timeout_and_cancels_the_step()
    {
        var employees = new ScriptedJob("employees", async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return await Result(updated: 1);
        });
        var vacations = new ScriptedJob("vacations", (_, _) => Result(updated: 5));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true,
            employeesTimeoutSeconds: 1);

        var summary = await BuildRunner([employees, vacations]).RunAsync(flow.FlowId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationFlowRunStatus.Aborted, summary.Status);
        Assert.Equal(0, vacations.Calls);
        Assert.Equal(1, summary.FailedSteps);

        await using var db = new IbrDbContext(_options);
        var step = await db.IntegrationFlowRunSteps
            .SingleAsync(item => item.FlowRunId == summary.FlowRunId && item.StepOrder == 1);
        Assert.Equal(IntegrationFlowStepRunStatus.TimedOut, step.Status);
        Assert.Contains("Timeout", step.ErrorMessage);
        Assert.NotNull(step.IntegrationRunId);
    }

    [Fact]
    public async Task RunAsync_rejects_a_second_running_execution_of_the_same_flow()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 1));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: false);

        await using (var db = new IbrDbContext(_options))
        {
            db.IntegrationFlowRuns.Add(new IntegrationFlowRun
            {
                FlowId = flow.FlowId,
                FlowName = flow.Name,
                TriggerType = IntegrationTrigger.Manual,
                Status = IntegrationFlowRunStatus.Running,
                StartedAt = _clock.UtcStamp(),
                TotalSteps = 1
            });
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => BuildRunner([employees]).RunAsync(flow.FlowId, IntegrationTrigger.Manual));
    }

    [Fact]
    public async Task RunAsync_rejects_a_forward_dependency()
    {
        var employees = new ScriptedJob("employees", (_, _) => Result(updated: 1));
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: false);

        await using (var db = new IbrDbContext(_options))
        {
            var steps = await db.IntegrationFlowSteps
                .Where(step => step.FlowId == flow.FlowId)
                .OrderBy(step => step.StepOrder)
                .ToListAsync();
            var employeesStep = steps.Single(step => step.StepOrder == 1);
            var vacationsStep = steps.Single(step => step.StepOrder == 2);
            employeesStep.DependsOnStepId = vacationsStep.FlowStepId;
            employeesStep.DependsOnFlowId = flow.FlowId;
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => BuildRunner([employees]).RunAsync(flow.FlowId, IntegrationTrigger.Manual));
    }

    [Fact]
    public async Task Startup_cleanup_closes_abandoned_flow_runs()
    {
        var flow = await SeedFlowAsync(
            employeesCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            vacationsDependsOnEmployees: true);

        int flowRunId;
        await using (var db = new IbrDbContext(_options))
        {
            var steps = await db.IntegrationFlowSteps
                .Where(step => step.FlowId == flow.FlowId)
                .OrderBy(step => step.StepOrder)
                .ToListAsync();
            var run = new IntegrationFlowRun
            {
                FlowId = flow.FlowId,
                FlowName = flow.Name,
                TriggerType = IntegrationTrigger.Cron,
                Status = IntegrationFlowRunStatus.Running,
                StartedAt = _clock.UtcStamp(),
                TotalSteps = steps.Count
            };
            db.IntegrationFlowRuns.Add(run);
            await db.SaveChangesAsync();
            flowRunId = run.FlowRunId;

            db.IntegrationFlowRunSteps.AddRange(
                new IntegrationFlowRunStep
                {
                    FlowRunId = run.FlowRunId,
                    FlowStepId = steps[0].FlowStepId,
                    EndpointId = _employeesEndpointId,
                    StepOrder = 1,
                    EndpointCode = "employees",
                    Attempt = 1,
                    Status = IntegrationFlowStepRunStatus.Running,
                    StartedAt = _clock.UtcStamp()
                },
                new IntegrationFlowRunStep
                {
                    FlowRunId = run.FlowRunId,
                    FlowStepId = steps[1].FlowStepId,
                    EndpointId = _vacationsEndpointId,
                    StepOrder = 2,
                    EndpointCode = "vacations",
                    Attempt = 1,
                    Status = IntegrationFlowStepRunStatus.Pending
                });
            db.IntegrationRuns.Add(new IntegrationRun
            {
                EndpointId = _employeesEndpointId,
                TriggerType = IntegrationTrigger.Flow,
                Status = IntegrationRunStatus.Running,
                StartedAt = _clock.UtcStamp()
            });
            await db.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddScoped(_ => new IbrDbContext(_options));
        using var provider = services.BuildServiceProvider();
        var cleanup = new StaleIntegrationRunsCleanup(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _clock,
            NullLogger<StaleIntegrationRunsCleanup>.Instance);

        await cleanup.StartAsync(default);

        await using var verify = new IbrDbContext(_options);
        var flowRun = await verify.IntegrationFlowRuns.SingleAsync(run => run.FlowRunId == flowRunId);
        Assert.Equal(IntegrationFlowRunStatus.Aborted, flowRun.Status);
        Assert.NotNull(flowRun.FinishedAt);

        var stepRuns = await verify.IntegrationFlowRunSteps
            .Where(step => step.FlowRunId == flowRunId)
            .OrderBy(step => step.StepOrder)
            .ToListAsync();
        Assert.Equal(IntegrationFlowStepRunStatus.Failed, stepRuns[0].Status);
        Assert.Equal(IntegrationFlowStepRunStatus.Skipped, stepRuns[1].Status);

        Assert.Equal(
            IntegrationRunStatus.Failed,
            (await verify.IntegrationRuns.SingleAsync()).Status);
    }

    private IntegrationFlowRunner BuildRunner(IEnumerable<IIntegrationJob> jobs)
    {
        var factory = new TestDbContextFactory(_options);
        var runner = new IntegrationRunner(
            factory,
            jobs.ToList(),
            _clock,
            NullLogger<IntegrationRunner>.Instance);
        return new IntegrationFlowRunner(
            factory,
            runner,
            _clock,
            NullLogger<IntegrationFlowRunner>.Instance);
    }

    private async Task<IntegrationFlow> SeedFlowAsync(
        string employeesCondition,
        bool vacationsDependsOnEmployees,
        string failurePolicy = IntegrationFlowFailurePolicy.Stop,
        int employeesMaxRetries = 0,
        int? employeesTimeoutSeconds = null,
        bool vacationsEnabled = true)
    {
        await using var db = new IbrDbContext(_options);
        var flow = new IntegrationFlow
        {
            Name = $"Flujo {Guid.NewGuid():N}",
            IsEnabled = true,
            AllowManualRun = true,
            AutoRunEnabled = false,
            FailurePolicy = failurePolicy,
            DefaultContinuationCondition = IntegrationFlowContinuationCondition.SuccessOnly
        };
        db.IntegrationFlows.Add(flow);
        await db.SaveChangesAsync();

        var employeesStep = new IntegrationFlowStep
        {
            FlowId = flow.FlowId,
            EndpointId = _employeesEndpointId,
            StepOrder = 1,
            ContinuationCondition = employeesCondition,
            MaxRetries = employeesMaxRetries,
            TimeoutSeconds = employeesTimeoutSeconds
        };
        var vacationsStep = new IntegrationFlowStep
        {
            FlowId = flow.FlowId,
            EndpointId = _vacationsEndpointId,
            StepOrder = 2,
            IsEnabled = vacationsEnabled
        };
        db.IntegrationFlowSteps.AddRange(employeesStep, vacationsStep);
        await db.SaveChangesAsync();

        if (vacationsDependsOnEmployees)
        {
            vacationsStep.DependsOnStepId = employeesStep.FlowStepId;
            vacationsStep.DependsOnFlowId = flow.FlowId;
            await db.SaveChangesAsync();
        }

        return flow;
    }

    private static Task<IntegrationJobResult> Result(int updated = 0, int failed = 0) =>
        Task.FromResult(new IntegrationJobResult(Fetched: 10, Updated: updated, Failed: failed));

    private sealed class ScriptedJob(
        string code,
        Func<int, CancellationToken, Task<IntegrationJobResult>> handler) : IIntegrationJob
    {
        public string Provider => "Test";
        public string Code => code;
        public int Calls { get; private set; }

        public Task<IntegrationJobResult> RunAsync(
            IntegrationJobContext context,
            CancellationToken cancellationToken)
        {
            Calls++;
            return handler(Calls, cancellationToken);
        }
    }

    private sealed class TestDbContextFactory(DbContextOptions<IbrDbContext> options)
        : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);

        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
