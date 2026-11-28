using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Ejecuta un endpoint y deja la bitácora en <c>IntegrationRuns</c>. No sabe de ningún proveedor:
/// resuelve el job por <c>Provider</c> + <c>Code</c>, así sumar Drive o Gmail es registrar su job.
/// </summary>
internal sealed class IntegrationRunner(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IEnumerable<IIntegrationJob> jobs,
    TimeProvider clock,
    ILogger<IntegrationRunner> logger) : IIntegrationRunner
{
    public async Task<IntegrationRunSummary> RunAsync(
        int endpointId,
        string triggerType,
        int? triggeredByUserId = null,
        IReadOnlyCollection<string>? documentNumbers = null,
        CancellationToken cancellationToken = default)
    {
        // Un contexto por corrida, awaited de principio a fin: la bitácora (run) se crea, se
        // completa y se cierra en la misma instancia sin solaparse con el circuito de la UI.
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (!IntegrationTrigger.All.Contains(triggerType))
        {
            throw new ArgumentException($"TriggerType no válido: «{triggerType}».", nameof(triggerType));
        }

        var endpoint = await db.IntegrationEndpoints
            .Include(candidate => candidate.Connection)
            .AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.EndpointId == endpointId, cancellationToken)
            ?? throw new InvalidOperationException($"No existe el endpoint de integración #{endpointId}.");

        if (!endpoint.IsEnabled) throw new InvalidOperationException($"El endpoint «{endpoint.Code}» está inhabilitado.");
        if (!endpoint.Connection.IsEnabled) throw new InvalidOperationException($"La conexión «{endpoint.Connection.ConnectionName}» está inhabilitada.");
        if (triggerType == IntegrationTrigger.Manual && !endpoint.AllowManualRun)
        {
            throw new InvalidOperationException($"El endpoint «{endpoint.Code}» no permite ejecución manual.");
        }

        var alreadyRunning = await db.IntegrationRuns
            .AsNoTracking()
            .AnyAsync(candidate => candidate.EndpointId == endpointId && candidate.Status == IntegrationRunStatus.Running, cancellationToken);
        if (alreadyRunning)
        {
            throw new InvalidOperationException($"El endpoint «{endpoint.Code}» ya tiene una ejecución en curso; espera a que termine.");
        }

        var run = new IntegrationRun
        {
            EndpointId = endpoint.EndpointId,
            TriggerType = triggerType,
            TriggeredByUserId = triggeredByUserId,
            Status = IntegrationRunStatus.Running,
            StartedAt = clock.UtcStamp()
        };
        db.IntegrationRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            var job = jobs.FirstOrDefault(candidate =>
                          string.Equals(candidate.Provider, endpoint.Connection.Provider, StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(candidate.Code, endpoint.Code, StringComparison.OrdinalIgnoreCase))
                      ?? throw new InvalidOperationException(
                          $"No hay un job registrado para el proveedor «{endpoint.Connection.Provider}» y el código «{endpoint.Code}».");

            var context = new IntegrationJobContext(
                endpoint.ConnectionId, endpoint.EndpointId, endpoint.Connection.Provider,
                endpoint.Code, endpoint.Path, endpoint.PageSize, endpoint.SettingsJson, documentNumbers);

            var counts = await job.RunAsync(context, cancellationToken);
            return await CloseAsync(db, run, IntegrationRunStatus.Success, counts, error: null, cancellationToken);
        }
        catch (Exception exception)
        {
            // El mensaje se guarda en la bitácora: los mensajes de integración nombran claves, nunca valores.
            logger.LogError(exception, "Falló la ejecución #{RunId} del endpoint {EndpointId}.", run.RunId, endpointId);
            await CloseAsync(db, run, IntegrationRunStatus.Failed, new IntegrationJobResult(), Describe(exception), CancellationToken.None);
            throw;
        }
    }

    private async Task<IntegrationRunSummary> CloseAsync(
        IbrDbContext db,
        IntegrationRun run,
        string status,
        IntegrationJobResult counts,
        string? error,
        CancellationToken cancellationToken)
    {
        run.Status = status;
        run.FinishedAt = clock.UtcStamp();
        run.Fetched = counts.Fetched;
        run.Inserted = counts.Inserted;
        run.Updated = counts.Updated;
        run.Unchanged = counts.Unchanged;
        run.Missing = counts.Missing;
        run.ErrorMessage = error ?? Truncate(counts.Notes);
        await db.SaveChangesAsync(cancellationToken);

        return new IntegrationRunSummary(run.RunId, run.EndpointId, run.Status, run.StartedAt, run.FinishedAt, counts, run.ErrorMessage);
    }

    /// <summary>La columna admite 1000 caracteres; se recorta sin perder el inicio del mensaje.</summary>
    private static string? Truncate(string? message) =>
        message is { Length: > 1000 } ? message[..1000] : message;

    private static string Describe(Exception exception) => Truncate(exception.Message)!;
}
