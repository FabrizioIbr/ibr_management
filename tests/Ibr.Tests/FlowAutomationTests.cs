using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ibr.Tests;

public sealed class FlowAutomationTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestDbContextFactory _factory = null!;
    private FixedClock _clock = null!;
    private int _employeesEndpointId;
    private int _vacationsEndpointId;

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
            AllowManualRun = true,
            AutoRunEnabled = false
        });
        connection.Endpoints.Add(new IntegrationEndpoint
        {
            Code = "vacations",
            Path = "vacations",
            IsEnabled = true,
            AllowManualRun = true,
            AutoRunEnabled = false
        });
        db.IntegrationConnections.Add(connection);
        await db.SaveChangesAsync();

        _employeesEndpointId = await db.IntegrationEndpoints
            .Where(item => item.Code == "employees").Select(item => item.EndpointId).SingleAsync();
        _vacationsEndpointId = await db.IntegrationEndpoints
            .Where(item => item.Code == "vacations").Select(item => item.EndpointId).SingleAsync();

        _factory = new TestDbContextFactory(_options);
        _clock = new FixedClock(Now);
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task CreateAsync_rejects_duplicate_endpoint_in_the_same_flow()
    {
        var admin = BuildAdmin();

        var result = await admin.CreateAsync(Request(
            "Duplicado",
            Step(_employeesEndpointId, 1),
            Step(_employeesEndpointId, 2)));

        Assert.False(result.Succeeded);
        Assert.Contains("no puede repetirse", result.Error);
    }

    [Fact]
    public async Task CreateAsync_rejects_a_dependency_towards_a_later_step()
    {
        var admin = BuildAdmin();

        var result = await admin.CreateAsync(Request(
            "Dependencia posterior",
            Step(_employeesEndpointId, 1, dependsOnStepOrder: 2),
            Step(_vacationsEndpointId, 2)));

        Assert.False(result.Succeeded);
        Assert.Contains("paso posterior", result.Error);
    }

    [Fact]
    public async Task Effective_schedule_reports_the_flow_owner_and_does_not_reactivate_on_disable()
    {
        var admin = BuildAdmin();
        var created = await admin.CreateAsync(Request(
            "Propietario",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        Assert.True(created.Succeeded);
        var flowId = created.FlowId!.Value;

        var overview = await BuildAutomationAdmin().GetOverviewAsync();
        var process = overview.Processes.Single(item => item.EndpointId == _employeesEndpointId);
        Assert.True(process.InActiveFlow);
        Assert.Equal(flowId, process.FlowOwnerId);
        Assert.Equal("Propietario", process.ActiveFlowName);
        Assert.Equal(AutomationScheduleSource.Flow, process.EffectiveScheduleSource);
        Assert.Equal(AutomationEffectiveState.Orchestrated, process.EffectiveState);
        Assert.NotNull(process.EffectiveNextRunAt);
        Assert.Null(process.NextRunAt);

        var disabled = await admin.SetEnabledAsync(flowId, false);
        Assert.True(disabled.Succeeded);

        var after = await BuildAutomationAdmin().GetOverviewAsync();
        var released = after.Processes.Single(item => item.EndpointId == _employeesEndpointId);
        Assert.False(released.InActiveFlow);
        Assert.Null(released.FlowOwnerId);
        Assert.False(released.AutoRunEnabled);
        Assert.Equal(AutomationScheduleSource.Manual, released.EffectiveScheduleSource);
        Assert.Null(released.EffectiveNextRunAt);
    }

    [Fact]
    public async Task CreateAsync_suspends_individual_autorum_of_enabled_steps_and_prevents_flow_conflicts()
    {
        var admin = BuildAdmin();

        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _employeesEndpointId);
            endpoint.AutoRunEnabled = true;
            endpoint.CronExpression = "0 3 * * *";
            endpoint.LastFiredAt = Now.UtcDateTime.AddDays(-1);
            await db.SaveChangesAsync();
        }

        // Ya no se exige pausar a mano: el flujo suspende la programación individual al activarse.
        var first = await admin.CreateAsync(Request(
            "Flujo A",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        Assert.True(first.Succeeded);

        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _employeesEndpointId);
            Assert.False(endpoint.AutoRunEnabled);
            Assert.Equal("0 3 * * *", endpoint.CronExpression);
        }

        // Un endpoint ya no puede pertenecer a otro flujo automático activo.
        var second = await admin.CreateAsync(Request(
            "Flujo B",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        Assert.False(second.Succeeded);
        Assert.Contains("otro flujo automático", second.Error);

        // La ejecución automática individual queda bloqueada mientras el flujo sea el dueño.
        var individual = await BuildAutomationAdmin().SetAutoRunAsync(_employeesEndpointId, true);
        Assert.False(individual.Succeeded);
        Assert.Contains("flujo automático", individual.Error);

        // Pausar o deshabilitar el flujo no reactiva la programación individual ni borra el cron.
        var flowId = first.FlowId!.Value;
        var paused = await admin.SetAutoRunAsync(flowId, false);
        Assert.True(paused.Succeeded);
        var disabled = await admin.SetEnabledAsync(flowId, false);
        Assert.True(disabled.Succeeded);

        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _employeesEndpointId);
            Assert.False(endpoint.AutoRunEnabled);
            Assert.Equal("0 3 * * *", endpoint.CronExpression);
        }
    }

    [Fact]
    public async Task UpdateAsync_suspends_a_newly_added_enabled_step_in_an_active_flow()
    {
        var admin = BuildAdmin();

        await using (var db = new IbrDbContext(_options))
        {
            var vacations = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _vacationsEndpointId);
            vacations.AutoRunEnabled = true;
            vacations.CronExpression = "0 4 * * *";
            await db.SaveChangesAsync();
        }

        var created = await admin.CreateAsync(Request(
            "Activo",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        Assert.True(created.Succeeded);
        var flowId = created.FlowId!.Value;

        int employeesStepId;
        await using (var db = new IbrDbContext(_options))
        {
            employeesStepId = await db.IntegrationFlowSteps
                .Where(step => step.FlowId == flowId && step.StepOrder == 1)
                .Select(step => step.FlowStepId)
                .SingleAsync();
        }

        var updated = await admin.UpdateAsync(flowId, Update(
            "Activo",
            autoRun: true,
            Step(_employeesEndpointId, 1, flowStepId: employeesStepId),
            Step(_vacationsEndpointId, 2, dependsOnStepOrder: 1)));
        Assert.True(updated.Succeeded);

        await using (var verify = new IbrDbContext(_options))
        {
            var vacations = await verify.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _vacationsEndpointId);
            Assert.False(vacations.AutoRunEnabled);
            Assert.Equal("0 4 * * *", vacations.CronExpression);
        }
    }

    [Fact]
    public async Task Scheduler_excludes_an_endpoint_owned_by_an_active_flow_even_if_autorum_is_rearmed()
    {
        var job = new ScriptedJob("employees", _ => Result(updated: 1));
        var (admin, flowRunner) = BuildAdminWithRunner(job);
        var created = await admin.CreateAsync(Request(
            "Orquesta",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        Assert.True(created.Succeeded);

        // Simula una carrera: alguien vuelve a habilitar el cron individual después de activar el flujo.
        await using (var db = new IbrDbContext(_options))
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == _employeesEndpointId);
            endpoint.AutoRunEnabled = true;
            endpoint.CronExpression = "0 3 * * *";
            endpoint.LastFiredAt = Now.UtcDateTime.AddDays(-2);
            var flow = await db.IntegrationFlows.SingleAsync(item => item.FlowId == created.FlowId!.Value);
            flow.LastFiredAt = Now.UtcDateTime; // el flujo no está vencido en esta prueba
            await db.SaveChangesAsync();
        }

        var scheduler = BuildScheduler(flowRunner);
        await scheduler.RunDueEndpointsAsync(default);

        Assert.Equal(0, job.Calls);
        await using var verify = new IbrDbContext(_options);
        Assert.Equal(0, await verify.IntegrationRuns.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_validates_cron_zone_retries_and_timeout()
    {
        var admin = BuildAdmin();

        var invalidCron = await admin.CreateAsync(Request(
            "Cron inválido", Step(_employeesEndpointId, 1), cron: "no-es-cron"));
        Assert.False(invalidCron.Succeeded);
        Assert.Contains("cron", invalidCron.Error);

        var invalidZone = await admin.CreateAsync(Request(
            "Zona inválida", Step(_employeesEndpointId, 1), timeZone: "Mars/Olympus"));
        Assert.False(invalidZone.Succeeded);
        Assert.Contains("zona horaria", invalidZone.Error);

        var invalidRetries = await admin.CreateAsync(Request(
            "Reintentos inválidos", Step(_employeesEndpointId, 1), maxRetries: -1));
        Assert.False(invalidRetries.Succeeded);
        Assert.Contains("reintentos", invalidRetries.Error);

        var invalidTimeout = await admin.CreateAsync(Request(
            "Timeout inválido", Step(_employeesEndpointId, 1), timeoutSeconds: 0));
        Assert.False(invalidTimeout.Succeeded);
        Assert.Contains("timeout", invalidTimeout.Error);
    }

    [Fact]
    public async Task UpdateAsync_rejects_changes_while_a_run_is_active_and_preserves_history()
    {
        var admin = BuildAdmin();
        var created = await admin.CreateAsync(Request(
            "Historial",
            Step(_employeesEndpointId, 1),
            Step(_vacationsEndpointId, 2, dependsOnStepOrder: 1)));
        Assert.True(created.Succeeded);
        var flowId = created.FlowId!.Value;

        int vacationsStepId;
        await using (var db = new IbrDbContext(_options))
        {
            vacationsStepId = await db.IntegrationFlowSteps
                .Where(step => step.FlowId == flowId && step.StepOrder == 2)
                .Select(step => step.FlowStepId)
                .SingleAsync();

            var run = new IntegrationFlowRun
            {
                FlowId = flowId,
                FlowName = "Historial",
                TriggerType = IntegrationTrigger.Manual,
                Status = IntegrationFlowRunStatus.Running,
                StartedAt = _clock.UtcStamp(),
                TotalSteps = 2
            };
            db.IntegrationFlowRuns.Add(run);
            await db.SaveChangesAsync();

            db.IntegrationFlowRunSteps.Add(new IntegrationFlowRunStep
            {
                FlowRunId = run.FlowRunId,
                FlowStepId = vacationsStepId,
                EndpointId = _vacationsEndpointId,
                StepOrder = 2,
                EndpointCode = "vacations",
                Attempt = 1,
                Status = IntegrationFlowStepRunStatus.Success
            });
            await db.SaveChangesAsync();
        }

        var blocked = await admin.UpdateAsync(flowId, Update(
            "Historial",
            Step(_employeesEndpointId, 1)));
        Assert.False(blocked.Succeeded);
        Assert.Contains("ejecución en curso", blocked.Error);

        await using (var db = new IbrDbContext(_options))
        {
            var run = await db.IntegrationFlowRuns.SingleAsync(item => item.FlowId == flowId);
            run.Status = IntegrationFlowRunStatus.Success;
            run.FinishedAt = _clock.UtcStamp();
            await db.SaveChangesAsync();
        }

        var updated = await admin.UpdateAsync(flowId, Update(
            "Historial",
            Step(_employeesEndpointId, 1)));
        Assert.True(updated.Succeeded);

        await using (var db = new IbrDbContext(_options))
        {
            Assert.Equal(1, await db.IntegrationFlowSteps.CountAsync(step => step.FlowId == flowId));
            var historyStep = await db.IntegrationFlowRunSteps.SingleAsync(step => step.FlowRunStepId > 0);
            Assert.Null(historyStep.FlowStepId);
            Assert.Equal(1, await db.IntegrationFlowRuns.CountAsync());
        }
    }

    [Fact]
    public async Task Scheduler_runs_a_due_flow_once_and_advances_last_fired()
    {
        var job = new ScriptedJob("employees", _ => Result(updated: 1));
        var (admin, runner) = BuildAdminWithRunner(job);
        var created = await admin.CreateAsync(Request(
            "Programado",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        Assert.True(created.Succeeded);
        var flowId = created.FlowId!.Value;

        var previous = Now.UtcDateTime.AddDays(-1);
        await using (var db = new IbrDbContext(_options))
        {
            var flow = await db.IntegrationFlows.SingleAsync(item => item.FlowId == flowId);
            flow.LastFiredAt = previous;
            await db.SaveChangesAsync();
        }

        var scheduler = BuildScheduler(runner);
        await scheduler.RunDueEndpointsAsync(default);

        Assert.Equal(1, job.Calls);
        await using (var verify = new IbrDbContext(_options))
        {
            Assert.Equal(1, await verify.IntegrationFlowRuns.CountAsync(run => run.FlowId == flowId));
            var flow = await verify.IntegrationFlows.SingleAsync(item => item.FlowId == flowId);
            Assert.NotNull(flow.LastFiredAt);
            Assert.True(flow.LastFiredAt > previous);
        }

        await scheduler.RunDueEndpointsAsync(default);
        Assert.Equal(1, job.Calls);
    }

    [Fact]
    public async Task Scheduler_omits_an_occurrence_when_the_flow_is_already_running()
    {
        var job = new ScriptedJob("employees", _ => Result(updated: 1));
        var (admin, runner) = BuildAdminWithRunner(job);
        var created = await admin.CreateAsync(Request(
            "Solapado",
            Step(_employeesEndpointId, 1),
            autoRun: true));
        var flowId = created.FlowId!.Value;

        var previous = Now.UtcDateTime.AddDays(-1);
        await using (var db = new IbrDbContext(_options))
        {
            var flow = await db.IntegrationFlows.SingleAsync(item => item.FlowId == flowId);
            flow.LastFiredAt = previous;
            db.IntegrationFlowRuns.Add(new IntegrationFlowRun
            {
                FlowId = flowId,
                FlowName = flow.Name,
                TriggerType = IntegrationTrigger.Cron,
                Status = IntegrationFlowRunStatus.Running,
                StartedAt = _clock.UtcStamp(),
                TotalSteps = 1
            });
            await db.SaveChangesAsync();
        }

        var scheduler = BuildScheduler(runner);
        await scheduler.RunDueEndpointsAsync(default);

        Assert.Equal(0, job.Calls);
        await using (var verify = new IbrDbContext(_options))
        {
            Assert.Equal(1, await verify.IntegrationFlowRuns.CountAsync(run => run.FlowId == flowId));
            var flow = await verify.IntegrationFlows.SingleAsync(item => item.FlowId == flowId);
            Assert.NotNull(flow.LastFiredAt);
            Assert.True(flow.LastFiredAt > previous);
        }
    }

    [Fact]
    public async Task Scheduler_discards_a_missed_occurrence_when_recovery_policy_is_none()
    {
        var job = new ScriptedJob("employees", _ => Result(updated: 1));
        var (admin, runner) = BuildAdminWithRunner(job);
        var created = await admin.CreateAsync(Request(
            "Sin recuperación",
            Step(_employeesEndpointId, 1),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.None));
        var flowId = created.FlowId!.Value;

        var previous = Now.UtcDateTime.AddDays(-1);
        await using (var db = new IbrDbContext(_options))
        {
            var flow = await db.IntegrationFlows.SingleAsync(item => item.FlowId == flowId);
            flow.LastFiredAt = previous;
            await db.SaveChangesAsync();
        }

        var scheduler = BuildScheduler(runner);
        await scheduler.RunDueEndpointsAsync(default);

        Assert.Equal(0, job.Calls);
        await using var verify = new IbrDbContext(_options);
        var updatedFlow = await verify.IntegrationFlows.SingleAsync(item => item.FlowId == flowId);
        Assert.NotNull(updatedFlow.LastFiredAt);
        Assert.True(updatedFlow.LastFiredAt > previous);
    }

    private FlowAutomationAdminService BuildAdmin()
    {
        var (admin, _) = BuildAdminWithRunner(new ScriptedJob("employees", _ => Result()));
        return admin;
    }

    private (FlowAutomationAdminService Admin, IntegrationFlowRunner Runner) BuildAdminWithRunner(IIntegrationJob job)
    {
        var runner = new IntegrationRunner(
            _factory, [job], _clock, NullLogger<IntegrationRunner>.Instance);
        var flowRunner = new IntegrationFlowRunner(
            _factory, runner, _clock, NullLogger<IntegrationFlowRunner>.Instance);
        var admin = new FlowAutomationAdminService(_factory, flowRunner, _clock);
        return (admin, flowRunner);
    }

    private AutomationAdminService BuildAutomationAdmin()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BackgroundServices:IntegrationScheduler:Enabled"] = "true",
                ["VacationAlerts:EnvioHabilitado"] = "false"
            })
            .Build();
        return new AutomationAdminService(_factory, configuration, _clock);
    }

    private IntegrationSchedulerService BuildScheduler(IntegrationFlowRunner flowRunner)
    {
        var runner = new IntegrationRunner(
            _factory, [new ScriptedJob("unused", _ => Result())], _clock, NullLogger<IntegrationRunner>.Instance);
        var services = new ServiceCollection();
        services.AddScoped(_ => new IbrDbContext(_options));
        services.AddScoped<IIntegrationRunner>(_ => runner);
        services.AddScoped<IIntegrationFlowRunner>(_ => flowRunner);
        var provider = services.BuildServiceProvider();
        return new IntegrationSchedulerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _clock,
            NullLogger<IntegrationSchedulerService>.Instance);
    }

    private static CreateAutomationFlowRequest Request(
        string name,
        params AutomationFlowStepInput[] steps) =>
        Request(name, steps, autoRun: false, cron: "0 3 * * *", timeZone: "America/Lima",
            recoveryPolicy: IntegrationRecoveryPolicy.Latest, maxRetries: 0, timeoutSeconds: null);

    private static CreateAutomationFlowRequest Request(
        string name,
        AutomationFlowStepInput step,
        bool autoRun = false,
        string? cron = "0 3 * * *",
        string timeZone = "America/Lima",
        string recoveryPolicy = IntegrationRecoveryPolicy.Latest,
        int maxRetries = 0,
        int? timeoutSeconds = null) =>
        Request(name, [step], autoRun, cron, timeZone, recoveryPolicy, maxRetries, timeoutSeconds);

    private static CreateAutomationFlowRequest Request(
        string name,
        AutomationFlowStepInput[] steps,
        bool autoRun,
        string? cron,
        string timeZone,
        string recoveryPolicy,
        int maxRetries,
        int? timeoutSeconds) =>
        new(
            name,
            null,
            IsEnabled: true,
            AutoRunEnabled: autoRun,
            AllowManualRun: true,
            CronExpression: cron,
            TimeZoneId: timeZone,
            RecoveryPolicy: recoveryPolicy,
            FailurePolicy: IntegrationFlowFailurePolicy.Stop,
            DefaultContinuationCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            MaxRetries: maxRetries,
            RetryDelaySeconds: 0,
            TimeoutSeconds: timeoutSeconds,
            Steps: steps);

    private static UpdateAutomationFlowRequest Update(
        string name,
        params AutomationFlowStepInput[] steps) =>
        Update(name, autoRun: false, steps);

    private static UpdateAutomationFlowRequest Update(
        string name,
        bool autoRun,
        params AutomationFlowStepInput[] steps) =>
        new(
            name,
            null,
            IsEnabled: true,
            AutoRunEnabled: autoRun,
            AllowManualRun: true,
            CronExpression: "0 3 * * *",
            TimeZoneId: "America/Lima",
            RecoveryPolicy: IntegrationRecoveryPolicy.Latest,
            FailurePolicy: IntegrationFlowFailurePolicy.Stop,
            DefaultContinuationCondition: IntegrationFlowContinuationCondition.SuccessOnly,
            MaxRetries: 0,
            RetryDelaySeconds: 0,
            TimeoutSeconds: null,
            Steps: steps);

    private static AutomationFlowStepInput Step(
        int endpointId,
        int order,
        int? dependsOnStepOrder = null,
        int? flowStepId = null) =>
        new(
            flowStepId,
            endpointId,
            order,
            dependsOnStepOrder,
            IsEnabled: true,
            ContinuationCondition: null,
            MaxRetries: null,
            RetryDelaySeconds: null,
            TimeoutSeconds: null);

    private static Task<IntegrationJobResult> Result(int updated = 0, int failed = 0) =>
        Task.FromResult(new IntegrationJobResult(Fetched: 10, Updated: updated, Failed: failed));

    private sealed class ScriptedJob(
        string code,
        Func<CancellationToken, Task<IntegrationJobResult>> handler) : IIntegrationJob
    {
        public string Provider => "Test";
        public string Code => code;
        public int Calls { get; private set; }

        public Task<IntegrationJobResult> RunAsync(
            IntegrationJobContext context,
            CancellationToken cancellationToken)
        {
            Calls++;
            return handler(cancellationToken);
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
