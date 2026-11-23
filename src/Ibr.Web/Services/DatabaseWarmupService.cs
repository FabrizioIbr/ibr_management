using System.Diagnostics;
using Ibr.Application.Portals;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Web.Services;

/// <summary>
/// Precompila las consultas reales de portales antes de que el host acepte tráfico. El modelo de
/// EF y la conexión inicial ya los deja listos <c>StaleIntegrationRunsCleanup</c>, que arranca antes;
/// aquí se ejecutan las consultas de <see cref="IPortalService"/> con un usuario real y activo con
/// roles para que la primera carga no pague la compilación de planes.
/// </summary>
internal sealed class DatabaseWarmupService(
    IServiceScopeFactory scopeFactory,
    IDbContextFactory<IbrDbContext> dbContextFactory,
    ILogger<DatabaseWarmupService> logger) : IHostedService
{
    // El warm-up es best-effort: si la BD está fría o lenta no debe retrasar el arranque ni
    // registrar un error. Se alinea con el CommandTimeout de EF y se trata como advertencia.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            using var scope = scopeFactory.CreateScope();
            var portals = scope.ServiceProvider.GetRequiredService<IPortalService>();

            await using var db = await dbContextFactory.CreateDbContextAsync(timeout.Token);
            var userId = await db.AppUsers
                .AsNoTracking()
                .Where(user => user.IsActive == true && user.Roles.Any())
                .OrderBy(user => user.UserId)
                .Select(user => (int?)user.UserId)
                .FirstOrDefaultAsync(timeout.Token);

            if (userId is null)
            {
                logger.LogWarning("Warm-up BD: no hay usuarios activos con roles; se omite la precompilación.");
                return;
            }

            await portals.GetPortalsAsync(userId.Value, timeout.Token);
            portals.InvalidateCache(userId.Value);
            logger.LogInformation(
                "Warm-up BD: consultas de portales precompiladas con el usuario {UserId} en {ElapsedMs} ms.",
                userId.Value, total.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Warm-up BD cancelado durante el arranque.");
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Warm-up BD agotó {TimeoutSeconds} s; la UI reintentará al consultar.", Timeout.TotalSeconds);
        }
        catch (SqlException exception) when (IsCancellation(exception))
        {
            // SqlClient no siempre traduce la cancelación del token a OperationCanceledException:
            // el timeout del comando llega como SqlException "Operation cancelled by user".
            logger.LogWarning(
                "Warm-up BD agotó {TimeoutSeconds} s; la UI reintentará al consultar. Detalle: {Message}",
                Timeout.TotalSeconds, exception.Message);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Warm-up BD falló tras {ElapsedMs} ms; la UI reintentará al consultar.", total.ElapsedMilliseconds);
        }
    }

    /// <summary>Timeout/cancelación del comando: no es un fallo de la aplicación.</summary>
    private static bool IsCancellation(SqlException exception) =>
        exception.Number == -2
        || exception.Message.Contains("Operation cancelled", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("cancelada", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("cancelado", StringComparison.OrdinalIgnoreCase);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
