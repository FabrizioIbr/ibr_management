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

            var now = clock.UtcStamp();
            if (stale.Count > 0)
            {
                foreach (var run in stale)
                {
                    run.Status = IntegrationRunStatus.Failed;
                    run.FinishedAt = now;
                    run.ErrorMessage = "Interrumpida: la aplicación se reinició antes de terminar.";
                }

                await db.SaveChangesAsync(cancellationToken);
                logger.LogWarning("Se cerraron {Count} ejecuciones de integración que quedaron en Running tras el reinicio.", stale.Count);
            }

            // Flujos de orquestación que quedaron Running por un reinicio o caída. Se cierran en
            // estado Aborted y sus pasos no terminales se marcan para que no bloqueen futuras corridas.
            var staleFlows = await db.IntegrationFlowRuns
                .Include(run => run.Steps)
                .Where(run => run.Status == IntegrationFlowRunStatus.Running)
                .ToListAsync(cancellationToken);

            if (staleFlows.Count > 0)
            {
                foreach (var flowRun in staleFlows)
                {
                    flowRun.Status = IntegrationFlowRunStatus.Aborted;
                    flowRun.FinishedAt = now;
                    flowRun.ErrorMessage = "Interrumpida: la aplicación se reinició antes de terminar.";

                    foreach (var step in flowRun.Steps)
                    {
                        if (step.Status is IntegrationFlowStepRunStatus.Running
                            or IntegrationFlowStepRunStatus.Retrying)
                        {
                            step.Status = IntegrationFlowStepRunStatus.Failed;
                            step.FinishedAt ??= now;
                            step.ErrorMessage = "Interrumpido: la aplicación se reinició antes de terminar.";
                        }
                        else if (step.Status == IntegrationFlowStepRunStatus.Pending)
                        {
                            step.Status = IntegrationFlowStepRunStatus.Skipped;
                            step.FinishedAt ??= now;
                            step.ErrorMessage = "Omitido: la aplicación se reinició antes de ejecutar el paso.";
                        }
                    }
                }

                await db.SaveChangesAsync(cancellationToken);
                logger.LogWarning(
                    "Se cerraron {Count} ejecuciones de flujo que quedaron en Running tras el reinicio.",
                    staleFlows.Count);
            }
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
