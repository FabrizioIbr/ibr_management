using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Web.Services;

internal sealed class StaleIntegrationRunsCleanup(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<StaleIntegrationRunsCleanup> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IbrDbContext>();
            var stale = await db.IntegrationRuns
                .Where(run => run.Status == IntegrationRunStatus.Running)
                .ToListAsync(cancellationToken);

            if (stale.Count == 0) return;

            foreach (var run in stale)
            {
                run.Status = IntegrationRunStatus.Failed;
                run.FinishedAt = clock.UtcStamp();
                run.ErrorMessage = "Interrumpida: la aplicación se reinició antes de terminar.";
            }

            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Se cerraron {Count} ejecuciones de integración que quedaron en Running tras el reinicio.", stale.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "No se pudieron cerrar las ejecuciones de integración huérfanas.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
