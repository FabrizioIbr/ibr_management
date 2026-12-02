using Ibr.Application.Integrations;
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

/// <summary>
/// Motor de automatizaciones: recuperación de ocurrencias, pausa, resultados parciales,
/// prevención de duplicados y vista previa de cron en hora de Perú.
/// </summary>
public sealed class AutomationEngineTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;
    private TestDbContextFactory _factory = null!;
    private FixedClock _clock = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _connection.CreateFunction("getdate", () => DateTime.UtcNow);
        _connection.CreateFunction("sysutcdatetime", () => DateTime.UtcNow);
        _connection.CreateFunction("getutcdate", () => DateTime.UtcNow);

        _options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(_connection).Options;
        await using var db = new IbrDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        _factory = new TestDbContextFactory(_options);
        _clock = new FixedClock(Now);
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Recupera_como_maximo_una_ocurrencia_perdida_y_no_la_repite()
    {
        var job = new CountingJob();
        var scheduler = BuildScheduler(job);
        var endpointId = await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        await scheduler.RunDueEndpointsAsync(CancellationToken.None);
        Assert.Equal(1, job.Calls);

        // El segundo ciclo no debe repetir la misma ocurrencia.
        await scheduler.RunDueEndpointsAsync(CancellationToken.None);
        Assert.Equal(1, job.Calls);

        await using var db = _factory.CreateDbContext();
        var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId);
        Assert.NotNull(endpoint.LastFiredAt);
        Assert.True(endpoint.LastFiredAt > new DateTime(2026, 11, 29));
    }

    [Fact]
    public async Task No_ejecuta_si_la_ultima_corrida_fue_exitosa_y_la_siguiente_es_futura()
    {
        var job = new CountingJob();
        var scheduler = BuildScheduler(job);
        await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: Now.UtcDateTime.AddMinutes(-30),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        await scheduler.RunDueEndpointsAsync(CancellationToken.None);

        Assert.Equal(0, job.Calls);
    }

    [Fact]
    public async Task Politica_None_descarta_el_atraso_sin_ejecutar()
    {
        var job = new CountingJob();
        var scheduler = BuildScheduler(job);
        var endpointId = await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.None);

        await scheduler.RunDueEndpointsAsync(CancellationToken.None);

        Assert.Equal(0, job.Calls);
        await using var db = _factory.CreateDbContext();
        var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId);
        Assert.NotNull(endpoint.LastFiredAt);
        Assert.True(endpoint.LastFiredAt > new DateTime(2026, 11, 29));
    }

    [Fact]
    public async Task AutoRun_pausado_no_ejecuta_ni_recupera()
    {
        var job = new CountingJob();
        var scheduler = BuildScheduler(job);
        await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc),
            autoRun: false,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        await scheduler.RunDueEndpointsAsync(CancellationToken.None);

        Assert.Equal(0, job.Calls);
    }

    [Fact]
    public async Task Un_proceso_con_exitos_y_fallos_termina_PartialSuccess()
    {
        var endpointId = await SeedEndpointAsync(cron: null, lastFiredAt: null, autoRun: false, recoveryPolicy: IntegrationRecoveryPolicy.Latest);
        var runner = BuildRunner(new ResultJob(new IntegrationJobResult(Fetched: 5, Updated: 2, Failed: 3)));

        var summary = await runner.RunAsync(endpointId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationRunStatus.PartialSuccess, summary.Status);

        await using var db = _factory.CreateDbContext();
        var run = await db.IntegrationRuns.SingleAsync(item => item.RunId == summary.RunId);
        Assert.Equal(3, run.Failed);
    }

    [Fact]
    public async Task Un_proceso_sin_exitos_y_con_fallos_termina_Failed()
    {
        var endpointId = await SeedEndpointAsync(cron: null, lastFiredAt: null, autoRun: false, recoveryPolicy: IntegrationRecoveryPolicy.Latest);
        var runner = BuildRunner(new ResultJob(new IntegrationJobResult(Fetched: 3, Failed: 3)));

        var summary = await runner.RunAsync(endpointId, IntegrationTrigger.Manual);

        Assert.Equal(IntegrationRunStatus.Failed, summary.Status);
    }

    [Fact]
    public async Task Dos_corridas_Running_del_mismo_endpoint_no_se_duplican()
    {
        var endpointId = await SeedEndpointAsync(cron: null, lastFiredAt: null, autoRun: false, recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        await using (var first = _factory.CreateDbContext())
        {
            first.IntegrationRuns.Add(Running(endpointId));
            await first.SaveChangesAsync();
        }

        await using var second = _factory.CreateDbContext();
        second.IntegrationRuns.Add(Running(endpointId));
        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Pausar_conserva_el_cron_y_reactivar_no_recupera_el_periodo_en_pausa()
    {
        var endpointId = await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        var service = BuildAdminService();

        var paused = await service.SetAutoRunAsync(endpointId, false);
        Assert.True(paused.Succeeded);

        await using (var db = _factory.CreateDbContext())
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId);
            Assert.False(endpoint.AutoRunEnabled);
            Assert.Equal("0 3 * * *", endpoint.CronExpression);
        }

        _clock.Advance(TimeSpan.FromDays(10));
        var resumed = await service.SetAutoRunAsync(endpointId, true);
        Assert.True(resumed.Succeeded);

        await using (var db = _factory.CreateDbContext())
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId);
            Assert.True(endpoint.AutoRunEnabled);
            Assert.Equal("0 3 * * *", endpoint.CronExpression);
            Assert.Equal(Now.AddDays(10).UtcDateTime, endpoint.LastFiredAt);
        }
    }

    [Fact]
    public async Task La_ejecucion_manual_sigue_disponible_con_la_automatizacion_pausada()
    {
        var endpointId = await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc),
            autoRun: false,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);
        var job = new CountingJob();

        var summary = await BuildRunner(job).RunAsync(endpointId, IntegrationTrigger.Manual);

        Assert.Equal(1, job.Calls);
        Assert.Equal(IntegrationRunStatus.Success, summary.Status);
    }

    [Fact]
    public async Task El_estado_global_detenido_se_expone_en_el_resumen()
    {
        await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: Now.UtcDateTime,
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BackgroundServices:IntegrationScheduler:Enabled"] = "false"
            })
            .Build();
        var service = new AutomationAdminService(_factory, configuration, _clock);

        var overview = await service.GetOverviewAsync();

        Assert.False(overview.Scheduler.GloballyEnabled);
        // La advertencia global vive en el banner; las tarjetas conservan su estado configurado.
        Assert.All(overview.Processes, process =>
            Assert.Equal(AutomationEffectiveState.Automatic, process.EffectiveState));
    }

    [Fact]
    public void La_vista_previa_de_cron_se_expresa_en_hora_de_Peru()
    {
        var runs = CronService.NextRuns("0 9 * * *", 1);

        var next = Assert.Single(runs);
        Assert.Equal(9, next.Hour);
        Assert.Equal(0, next.Minute);
    }

    [Fact]
    public void Cron_nulo_vacio_invalido_y_valido_no_rompe_la_vista_previa()
    {
        Assert.Empty(CronService.NextRuns(null));
        Assert.Empty(CronService.NextRuns(string.Empty));
        Assert.Empty(CronService.NextRuns("   "));
        Assert.Empty(CronService.NextRuns("no es un cron"));
        Assert.False(CronService.Validate("99 99 * * *").IsValid);

        var valid = CronService.NextRuns("0 9 * * *", 3);
        Assert.Equal(3, valid.Count);
        Assert.All(valid, run => Assert.Equal(9, run.Hour));
    }

    [Fact]
    public void Los_crons_conocidos_de_los_procesos_existentes_no_rompen_la_vista_previa()
    {
        string?[] crons =
        [
            null, "", "0 3,12,17 * * *", "0 5 * * *", "45 23 * * *",
            "0 6 1 * *", "0 7 * * 1", "0 * * * *", "*/15 * * * *", "0 9 * * 1-5"
        ];

        foreach (var cron in crons)
        {
            _ = CronService.Describe(cron);
            _ = CronService.NextRuns(cron, 3);
        }
    }

    [Fact]
    public async Task Crear_proceso_valida_job_conexion_y_nace_sin_automatizacion()
    {
        var connectionId = await SeedConnectionAsync("Test", "Conexión de prueba");
        var service = BuildAdminService(jobs: [new FlagJob()]);

        var result = await service.CreateAsync(new AutomationCreateRequest(
            connectionId,
            "Test",
            "job",
            "Proceso de prueba",
            "Descripción de negocio",
            IntegrationEndpointCategory.InternalProcess,
            42,
            "0 3 * * *",
            IsEnabled: true,
            AllowManualRun: true,
            PageSize: 100,
            SettingsJson: "{\"x\":1}"));

        Assert.True(result.Succeeded);

        await using var db = _factory.CreateDbContext();
        var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.ConnectionId == connectionId);
        Assert.False(endpoint.AutoRunEnabled);
        Assert.True(endpoint.AllowManualRun);
        Assert.Equal("Proceso de prueba", endpoint.DisplayName);
        Assert.Equal("Descripción de negocio", endpoint.Description);
        Assert.Equal(IntegrationEndpointCategory.InternalProcess, endpoint.Category);
        Assert.Equal(42, endpoint.DisplayOrder);
        Assert.Equal("job", endpoint.Path);
    }

    [Fact]
    public async Task Crear_proceso_rechaza_job_no_registrado_o_conexion_incompatible()
    {
        var connectionId = await SeedConnectionAsync("Test", "Conexión de prueba");
        var service = BuildAdminService(jobs: [new FlagJob()]);

        var unknown = await service.CreateAsync(new AutomationCreateRequest(
            connectionId, "Test", "inexistente", "X", null,
            IntegrationEndpointCategory.InternalProcess, 1, null, true, true, 100, null));
        Assert.False(unknown.Succeeded);

        var incompatible = await service.CreateAsync(new AutomationCreateRequest(
            connectionId, "Otro", "job", "X", null,
            IntegrationEndpointCategory.InternalProcess, 1, null, true, true, 100, null));
        Assert.False(incompatible.Succeeded);
    }

    [Fact]
    public async Task Crear_proceso_duplicado_no_se_permite()
    {
        var endpointId = await SeedEndpointAsync(cron: null, lastFiredAt: null, autoRun: false, recoveryPolicy: IntegrationRecoveryPolicy.Latest);
        int connectionId;
        await using (var db = _factory.CreateDbContext())
        {
            connectionId = (await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId)).ConnectionId;
        }

        var service = BuildAdminService(jobs: [new FlagJob()]);
        var result = await service.CreateAsync(new AutomationCreateRequest(
            connectionId, "Test", "job", "Duplicado", null,
            IntegrationEndpointCategory.ExternalIntegration, 1, null, true, true, 100, null));

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Crear_comunicacion_no_permite_manual_mientras_el_envio_este_bloqueado()
    {
        var connectionId = await SeedConnectionAsync("Test", "Conexión de prueba");
        var service = BuildAdminService(jobs: [new SendingJob()], communicationsEnabled: false);

        var result = await service.CreateAsync(new AutomationCreateRequest(
            connectionId, "Test", "send-job", "Envío", null,
            IntegrationEndpointCategory.AutomaticCommunication, 1, "0 7 * * 1", true, true, 100, null));

        Assert.True(result.Succeeded);

        await using var db = _factory.CreateDbContext();
        var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.ConnectionId == connectionId);
        Assert.False(endpoint.AutoRunEnabled);
        Assert.False(endpoint.AllowManualRun);
        Assert.Equal(IntegrationRecoveryPolicy.None, endpoint.RecoveryPolicy);
    }

    [Fact]
    public async Task Editar_proceso_persiste_clasificacion_y_apaga_auto_sin_cron()
    {
        var endpointId = await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: Now.UtcDateTime.AddDays(-1),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);
        var service = BuildAdminService(jobs: [new FlagJob()]);

        var result = await service.UpdateAsync(endpointId, new AutomationEndpointUpdate(
            CronExpression: null,
            IsEnabled: true,
            AutoRunEnabled: true,
            AllowManualRun: true,
            PageSize: 250,
            SettingsJson: null,
            DisplayName: "Nombre editado",
            Description: "Descripción editada",
            Category: IntegrationEndpointCategory.AutomaticCommunication,
            DisplayOrder: 7));

        Assert.True(result.Succeeded);

        await using var db = _factory.CreateDbContext();
        var endpoint = await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId);
        Assert.False(endpoint.AutoRunEnabled);
        Assert.Null(endpoint.CronExpression);
        Assert.Equal("Nombre editado", endpoint.DisplayName);
        Assert.Equal("Descripción editada", endpoint.Description);
        Assert.Equal(IntegrationEndpointCategory.AutomaticCommunication, endpoint.Category);
        Assert.Equal(7, endpoint.DisplayOrder);
    }

    [Fact]
    public async Task Activar_automatico_sin_cron_falla_y_no_cambia_el_estado()
    {
        var endpointId = await SeedEndpointAsync(cron: null, lastFiredAt: null, autoRun: false, recoveryPolicy: IntegrationRecoveryPolicy.Latest);
        var service = BuildAdminService();

        var result = await service.SetAutoRunAsync(endpointId, true);

        Assert.False(result.Succeeded);
        await using var db = _factory.CreateDbContext();
        Assert.False((await db.IntegrationEndpoints.SingleAsync(item => item.EndpointId == endpointId)).AutoRunEnabled);
    }

    [Fact]
    public async Task El_resumen_usa_categoria_y_orden_persistidos()
    {
        await using (var db = _factory.CreateDbContext())
        {
            var connection = new IntegrationConnection
            {
                ConnectionName = $"Orden {Guid.NewGuid():N}",
                Provider = "Test",
                BaseUrl = "https://test.example",
                SecretKey = "Test:Token",
                IsEnabled = true
            };
            connection.Endpoints.Add(new IntegrationEndpoint
            {
                Code = "segundo", Path = "segundo", IsEnabled = true, AutoRunEnabled = false,
                AllowManualRun = true, Category = IntegrationEndpointCategory.InternalProcess,
                DisplayOrder = 20, DisplayName = "Segundo"
            });
            connection.Endpoints.Add(new IntegrationEndpoint
            {
                Code = "primero", Path = "primero", IsEnabled = true, AutoRunEnabled = false,
                AllowManualRun = true, Category = IntegrationEndpointCategory.AutomaticCommunication,
                DisplayOrder = 10, DisplayName = "Primero"
            });
            db.IntegrationConnections.Add(connection);
            await db.SaveChangesAsync();
        }

        var service = BuildAdminService();
        var overview = await service.GetOverviewAsync();

        Assert.Equal("primero", overview.Processes[0].Code);
        Assert.Equal(IntegrationEndpointCategory.AutomaticCommunication, overview.Processes[0].Category);
        Assert.Equal("Segundo", overview.Processes[1].DisplayName);
    }

    [Fact]
    public async Task La_revalidacion_antes_del_job_respeta_una_pausa_hecha_en_sql()
    {
        var job = new CountingJob();
        var scheduler = BuildScheduler(job);
        await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: new DateTime(2026, 11, 29, 8, 0, 0, DateTimeKind.Utc),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        await scheduler.LoadSnapshotAsync(persistHeartbeat: false, CancellationToken.None);

        await using (var db = _factory.CreateDbContext())
        {
            var endpoint = await db.IntegrationEndpoints.SingleAsync();
            endpoint.AutoRunEnabled = false;
            await db.SaveChangesAsync();
        }

        await scheduler.RunDueEndpointsAsync(CancellationToken.None);

        Assert.Equal(0, job.Calls);
    }

    [Fact]
    public async Task El_heartbeat_no_se_escribe_si_no_hay_jobs_vencidos()
    {
        var job = new CountingJob();
        var scheduler = BuildScheduler(job);
        await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: Now.UtcDateTime.AddMinutes(-30),
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        await scheduler.LoadSnapshotAsync(persistHeartbeat: true, CancellationToken.None);
        DateTime persisted;
        await using (var db = _factory.CreateDbContext())
        {
            persisted = (await db.IntegrationSchedulerHeartbeats.SingleAsync()).LastTickAt;
        }

        // Simula inactividad prolongada: no hay job próximo y no debe haber escrituras SQL.
        _clock.Advance(TimeSpan.FromHours(12));
        await scheduler.RunDueEndpointsAsync(CancellationToken.None);

        Assert.Equal(0, job.Calls);
        await using (var db = _factory.CreateDbContext())
        {
            var heartbeat = await db.IntegrationSchedulerHeartbeats.SingleAsync();
            Assert.Equal(persisted, heartbeat.LastTickAt);
        }
    }

    [Fact]
    public async Task La_invalidacion_administrativa_despierta_al_planificador()
    {
        var runtime = new IntegrationSchedulerRuntime();
        var service = new AutomationAdminService(_factory, Configuration(), _clock, jobs: [new FlagJob()], runtime: runtime);
        var endpointId = await SeedEndpointAsync(
            cron: "0 3 * * *",
            lastFiredAt: Now.UtcDateTime,
            autoRun: true,
            recoveryPolicy: IntegrationRecoveryPolicy.Latest);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var wait = runtime.WaitForSignalAsync(TimeSpan.FromSeconds(4), cts.Token);
        var result = await service.SetAutoRunAsync(endpointId, false);

        Assert.True(result.Succeeded);
        Assert.True(await wait);
    }

    [Fact]
    public async Task La_senal_de_recarga_se_puede_solicitar_manualmente()
    {
        var runtime = new IntegrationSchedulerRuntime();
        var service = new AutomationAdminService(_factory, Configuration(), _clock, runtime: runtime);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var wait = runtime.WaitForSignalAsync(TimeSpan.FromSeconds(4), cts.Token);
        service.RequestSchedulerReload();

        Assert.True(await wait);
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BackgroundServices:IntegrationScheduler:Enabled"] = "true",
                ["VacationAlerts:EnvioHabilitado"] = "false"
            })
            .Build();

    private async Task<int> SeedConnectionAsync(string provider, string name)
    {
        await using var db = _factory.CreateDbContext();
        var connection = new IntegrationConnection
        {
            ConnectionName = name,
            Provider = provider,
            BaseUrl = "https://test.example",
            SecretKey = "Test:Token",
            IsEnabled = true
        };
        db.IntegrationConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection.ConnectionId;
    }

    private IntegrationSchedulerService BuildScheduler(IIntegrationJob job)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_clock);
        services.AddScoped(_ => new IbrDbContext(_options));
        services.AddSingleton<IIntegrationRunner>(_ => BuildRunner(job));
        var provider = services.BuildServiceProvider();
        return new IntegrationSchedulerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _clock,
            NullLogger<IntegrationSchedulerService>.Instance);
    }

    private IntegrationRunner BuildRunner(IIntegrationJob job) =>
        new(_factory, [job], _clock, NullLogger<IntegrationRunner>.Instance);

    private AutomationAdminService BuildAdminService(
        bool communicationsEnabled = false,
        params IIntegrationJob[] jobs)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BackgroundServices:IntegrationScheduler:Enabled"] = "true",
                ["VacationAlerts:EnvioHabilitado"] = communicationsEnabled ? "true" : "false"
            })
            .Build();

        return new AutomationAdminService(_factory, configuration, _clock, jobs);
    }

    private async Task<int> SeedEndpointAsync(
        string? cron,
        DateTime? lastFiredAt,
        bool autoRun,
        string recoveryPolicy)
    {
        await using var db = _factory.CreateDbContext();
        var connection = new IntegrationConnection
        {
            ConnectionName = $"Prueba {Guid.NewGuid():N}",
            Provider = "Test",
            BaseUrl = "https://test.example",
            SecretKey = "Test:Token",
            IsEnabled = true
        };
        connection.Endpoints.Add(new IntegrationEndpoint
        {
            Code = "job",
            Path = "job",
            CronExpression = cron,
            TimeZoneId = "America/Lima",
            IsEnabled = true,
            AutoRunEnabled = autoRun,
            AllowManualRun = true,
            RecoveryPolicy = recoveryPolicy,
            LastFiredAt = lastFiredAt
        });
        db.IntegrationConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection.Endpoints.Single().EndpointId;
    }

    private static IntegrationRun Running(int endpointId) => new()
    {
        EndpointId = endpointId,
        TriggerType = IntegrationTrigger.Cron,
        Status = IntegrationRunStatus.Running,
        StartedAt = Now.UtcDateTime
    };

    private sealed class CountingJob : IIntegrationJob
    {
        public int Calls { get; private set; }
        public string Provider => "Test";
        public string Code => "job";

        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new IntegrationJobResult(Fetched: 1, Updated: 1));
        }
    }

    private sealed class ResultJob(IntegrationJobResult result) : IIntegrationJob
    {
        public string Provider => "Test";
        public string Code => "job";

        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class FlagJob : IIntegrationJob
    {
        public string Provider => "Test";
        public string Code => "job";
        public bool GeneratesAlerts => true;

        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new IntegrationJobResult(Fetched: 1, Updated: 1));
    }

    private sealed class SendingJob : IIntegrationJob
    {
        public string Provider => "Test";
        public string Code => "send-job";
        public bool SendsEmail => true;
        public bool GeneratesAlerts => true;

        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new IntegrationJobResult(Fetched: 1, Updated: 1));
    }
}
