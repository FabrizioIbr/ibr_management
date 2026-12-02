using Ibr.Application.Integrations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Integrations;
using Ibr.Infrastructure.Persistence;
using Ibr.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ibr.Tests;

/// <summary>
/// Cancelaciones durante el apagado: no deben registrarse como error crítico ni dejar una
/// ejecución permanentemente en estado Running. Un error SQL real durante el funcionamiento
/// normal no debe confundirse con una cancelación de apagado.
/// </summary>
public sealed class IntegrationCancellationTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<IbrDbContext> _options = null!;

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
            Code = "cancelable",
            Path = "cancelable",
            IsEnabled = true,
            AllowManualRun = true
        });
        db.IntegrationConnections.Add(connection);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Cancelacion_durante_el_apagado_cierra_la_corrida_sin_dejarla_en_running()
    {
        int endpointId;
        await using (var db = new IbrDbContext(_options))
        {
            endpointId = await db.IntegrationEndpoints.Select(item => item.EndpointId).SingleAsync();
        }

        using var cts = new CancellationTokenSource();
        var job = new CancelingJob(cts);
        var runner = new IntegrationRunner(
            new TestDbContextFactory(_options),
            [job],
            new FixedClock(new DateTimeOffset(2026, 11, 30, 17, 0, 0, TimeSpan.Zero)),
            NullLogger<IntegrationRunner>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => runner.RunAsync(endpointId, IntegrationTrigger.Cron, cancellationToken: cts.Token));

        await using var verify = new IbrDbContext(_options);
        var run = await verify.IntegrationRuns.SingleAsync(item => item.EndpointId == endpointId);
        Assert.Equal(IntegrationRunStatus.Failed, run.Status);
        Assert.NotNull(run.FinishedAt);
        Assert.Equal(0, await verify.IntegrationRuns.CountAsync(
            item => item.Status == IntegrationRunStatus.Running));
    }

    [Fact]
    public void Cancelacion_de_apagado_se_reconoce_solo_con_el_token_cancelado()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        using var active = new CancellationTokenSource();

        Assert.True(IntegrationSchedulerService.IsShutdownCancellation(
            new OperationCanceledException(), cancelled.Token));
        Assert.False(IntegrationSchedulerService.IsShutdownCancellation(
            new OperationCanceledException(), active.Token));

        // Un error SQL real con el token activo (funcionamiento normal) NO es una cancelación esperada.
        Assert.False(IntegrationSchedulerService.IsShutdownCancellation(
            new InvalidOperationException("Deadlock victim"), active.Token));
        Assert.False(IntegrationSchedulerService.IsShutdownCancellation(
            new InvalidOperationException("Timeout expired"), cancelled.Token));
    }

    private sealed class CancelingJob(CancellationTokenSource cts) : IIntegrationJob
    {
        public string Provider => "Test";
        public string Code => "cancelable";

        public Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
        {
            cts.Cancel();
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
