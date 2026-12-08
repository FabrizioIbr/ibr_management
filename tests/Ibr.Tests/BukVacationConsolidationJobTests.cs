using Ibr.Application.Buk;
using Ibr.Application.Integrations;
using Ibr.Application.Auth;
using Ibr.Api.Controllers;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Buk;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authorization;

namespace Ibr.Tests;

public sealed class BukVacationConsolidationJobTests
{
    private static readonly IntegrationJobContext ManualContext = new(
        ConnectionId: 31, EndpointId: 75, Provider: IntegrationProvider.Buk,
        Code: BukVacationConsolidationJob.JobCode, Path: "earned_vacations", PageSize: 100,
        SettingsJson: null, IntegrationRunId: 900, TriggerType: IntegrationTrigger.Manual);

    [Fact]
    public void Endpoint_manual_sigue_protegido_por_IntegrationsAdmin()
    {
        var authorization = Assert.Single(typeof(IntegrationsController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .Cast<AuthorizeAttribute>());
        Assert.Equal(PortalPolicies.IntegrationsAdmin, authorization.Policy);
    }

    [Fact]
    public async Task Job_resuelve_codigo_y_admite_ejecucion_individual_y_lote_deduplicado()
    {
        var orchestrator = new FakeOrchestrator();
        var job = CreateJob(orchestrator, maxBatchSize: 3);

        var single = await job.RunAsync(ManualContext with { EmployeeId = 17414 }, default);
        Assert.Equal([17414], orchestrator.LastEmployeeIds);
        Assert.Equal(4, single.Fetched);
        Assert.Equal(1, single.Inserted);
        Assert.Equal(1, single.Updated);
        Assert.Equal(2, single.Unchanged);
        Assert.Equal(0, single.Failed);

        await job.RunAsync(ManualContext with { EmployeeIds = [17414, 17415, 17414] }, default);
        Assert.Equal([17414, 17415], orchestrator.LastEmployeeIds);
        Assert.Equal(2, orchestrator.Calls);
        Assert.Equal(IntegrationProvider.Buk, job.Provider);
        Assert.Equal("vacation-consolidation", job.Code);
    }

    [Fact]
    public async Task Job_automatico_usa_seleccion_local_y_no_acepta_lista_manual_vacia()
    {
        var orchestrator = new FakeOrchestrator();
        var job = CreateJob(orchestrator);

        await job.RunAsync(ManualContext with
        {
            EmployeeId = null,
            TriggerType = IntegrationTrigger.Cron,
        }, default);
        Assert.Null(orchestrator.LastEmployeeIds);

        await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunAsync(ManualContext with
        {
            EmployeeId = null,
            EmployeeIds = [],
        }, default));
        Assert.Equal(1, orchestrator.Calls);
    }

    [Fact]
    public async Task Fallo_sin_procesamiento_no_se_cuenta_como_registro_sin_cambios()
    {
        var orchestrator = new FakeOrchestrator
        {
            Result = new VacationConsolidationRunResult(1, 1, 0, 0, 1),
        };
        var result = await CreateJob(orchestrator).RunAsync(
            ManualContext with { EmployeeId = 17414 }, default);

        Assert.Equal(1, result.Failed);
        Assert.Equal(0, result.Unchanged);
    }

    [Theory]
    [InlineData(null, null, "EmployeeID o una lista")]
    [InlineData(17414, new[] { 17415 }, "no ambos")]
    [InlineData(-2, null, "mayores que cero")]
    [InlineData(null, new[] { 17414, 17415, 17416 }, "máximo configurado")]
    public async Task Job_rechaza_parametros_manuales_invalidos(
        int? employeeId, int[]? employeeIds, string expectedMessage)
    {
        var orchestrator = new FakeOrchestrator();
        var job = CreateJob(orchestrator, maxBatchSize: 2);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => job.RunAsync(
            ManualContext with { EmployeeId = employeeId, EmployeeIds = employeeIds }, default));
        Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, orchestrator.Calls);
    }

    [Fact]
    public async Task IntegrationRunner_registra_conteos_y_respeta_AllowManualRun()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 7, 17, 0, 0, TimeSpan.Zero));
        connection.CreateFunction("getdate", () => clock.GetUtcNow().UtcDateTime);
        connection.CreateFunction("sysutcdatetime", () => clock.GetUtcNow().UtcDateTime);
        var options = new DbContextOptionsBuilder<IbrDbContext>().UseSqlite(connection).Options;
        var factory = new TestFactory(options);
        int enabledEndpointId;
        int disabledEndpointId;
        await using (var db = new IbrDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            var integration = new IntegrationConnection
            {
                ConnectionName = "Buk test", Provider = IntegrationProvider.Buk,
                BaseUrl = "https://invalid.example.test", SecretKey = "Test:NeverRead", IsEnabled = true,
            };
            integration.Endpoints.Add(CreateEndpoint(allowManual: true));
            db.IntegrationConnections.Add(integration);
            var manualDisabledIntegration = new IntegrationConnection
            {
                ConnectionName = "Buk manual disabled test", Provider = IntegrationProvider.Buk,
                BaseUrl = "https://invalid.example.test", SecretKey = "Test:NeverRead", IsEnabled = true,
            };
            manualDisabledIntegration.Endpoints.Add(CreateEndpoint(allowManual: false));
            db.IntegrationConnections.Add(manualDisabledIntegration);
            await db.SaveChangesAsync();
            var endpoints = await db.IntegrationEndpoints.OrderBy(row => row.EndpointId).ToListAsync();
            enabledEndpointId = endpoints[0].EndpointId;
            disabledEndpointId = endpoints[1].EndpointId;
        }

        var orchestrator = new FakeOrchestrator();
        var job = CreateJob(orchestrator);
        var runner = new IntegrationRunner(factory, [job], clock, NullLogger<IntegrationRunner>.Instance);
        var summary = await runner.RunAsync(enabledEndpointId, IntegrationTrigger.Manual, employeeId: 17414);
        Assert.Equal(IntegrationRunStatus.Success, summary.Status);
        Assert.Equal(4, summary.Counts.Fetched);
        await using (var db = new IbrDbContext(options))
        {
            var run = await db.IntegrationRuns.SingleAsync(row => row.RunId == summary.RunId);
            Assert.Equal(1, run.Inserted);
            Assert.Equal(1, run.Updated);
            Assert.Equal(2, run.Unchanged);
            Assert.Equal(IntegrationRunStatus.Success, run.Status);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(
            disabledEndpointId, IntegrationTrigger.Manual, employeeId: 17414));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(
            enabledEndpointId, IntegrationTrigger.Manual, employeeIds: []));
        Assert.Equal(1, orchestrator.Calls);
        await using (var db = new IbrDbContext(options))
        {
            Assert.Equal(IntegrationRunStatus.Failed,
                (await db.IntegrationRuns.OrderByDescending(row => row.RunId).FirstAsync()).Status);
        }
    }

    private static IntegrationEndpoint CreateEndpoint(bool allowManual) => new()
    {
        Code = BukVacationConsolidationJob.JobCode,
        Path = "earned_vacations",
        IsEnabled = true,
        AutoRunEnabled = false,
        AllowManualRun = allowManual,
        TimeZoneId = "America/Lima",
        PageSize = 100,
    };

    private static BukVacationConsolidationJob CreateJob(FakeOrchestrator orchestrator, int maxBatchSize = 100) =>
        new(orchestrator, Options.Create(new VacationConsolidationOptions { MaxBatchSize = maxBatchSize }));

    private sealed class FakeOrchestrator : IVacationConsolidationOrchestrator
    {
        public IReadOnlyCollection<int>? LastEmployeeIds { get; private set; }
        public int Calls { get; private set; }
        public VacationConsolidationRunResult Result { get; init; } = new(4, 4, 1, 1, 0);

        public Task<VacationConsolidationRunResult> RunAsync(
            int connectionId,
            int? integrationRunId = null,
            CancellationToken cancellationToken = default,
            IReadOnlyCollection<int>? employeeIds = null)
        {
            Calls++;
            LastEmployeeIds = employeeIds;
            return Task.FromResult(Result);
        }
    }

    private sealed class TestFactory(DbContextOptions<IbrDbContext> options) : IDbContextFactory<IbrDbContext>
    {
        public IbrDbContext CreateDbContext() => new(options);
        public Task<IbrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
