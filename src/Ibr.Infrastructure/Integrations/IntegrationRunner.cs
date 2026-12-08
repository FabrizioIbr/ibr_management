using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Ejecuta un endpoint y deja la bitácora en <c>IntegrationRuns</c>. No sabe de ningún proveedor:
/// resuelve el job por <c>Provider</c> + <c>Code</c>, así sumar Drive o Gmail es registrar su job.
/// </summary>
internal sealed class IntegrationRunner(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IEnumerable<IIntegrationJob> jobs,
    TimeProvider clock,
    ILogger<IntegrationRunner> logger,
    IVacationPlanningGate? vacationPlanningGate = null) : IIntegrationRunner
{
    public async Task<IntegrationRunSummary> RunAsync(
        int endpointId,
        string triggerType,
        int? triggeredByUserId = null,
        IReadOnlyCollection<string>? documentNumbers = null,
        CancellationToken cancellationToken = default,
        Action<int>? onRunCreated = null,
        int? employeeId = null,
        IReadOnlyCollection<int>? employeeIds = null)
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

        // Lock exclusivo para que el endpoint 3 no empiece entre el control y una escritura de plan.
        await using var vacationSyncLease = vacationPlanningGate is null
            ? NoopAsyncDisposable.Instance
            : await vacationPlanningGate.EnterVacationSyncAsync(endpointId, cancellationToken);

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
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            // La fila ya tiene Id: se notifica antes de ejecutar para que el orquestador pueda
            // vincular la corrida incluso si el job termina con excepción.
            onRunCreated?.Invoke(run.RunId);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            // La verificación previa y la inserción no son atómicas: el índice único filtrado
            // UX_IntegrationRuns_Running es la garantía real entre procesos e instancias.
            db.Entry(run).State = EntityState.Detached;
            throw new InvalidOperationException(
                $"El endpoint «{endpoint.Code}» ya tiene una ejecución en curso; espera a que termine.", exception);
        }

        var runWatch = Stopwatch.StartNew();
        logger.LogInformation(
            "Ejecución #{RunId} del endpoint {EndpointId} iniciada ({Trigger}).",
            run.RunId, endpointId, triggerType);

        try
        {
            var job = jobs.FirstOrDefault(candidate =>
                          string.Equals(candidate.Provider, endpoint.Connection.Provider, StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(candidate.Code, endpoint.Code, StringComparison.OrdinalIgnoreCase))
                      ?? throw new InvalidOperationException(
                          $"No hay un job registrado para el proveedor «{endpoint.Connection.Provider}» y el código «{endpoint.Code}».");

            var context = new IntegrationJobContext(
                endpoint.ConnectionId, endpoint.EndpointId, endpoint.Connection.Provider,
                endpoint.Code, endpoint.Path, endpoint.PageSize, endpoint.SettingsJson, documentNumbers,
                run.RunId, employeeId, employeeIds, triggerType);

            var counts = await job.RunAsync(context, cancellationToken);
            // El trabajo ya terminó: la bitácora se cierra aunque el token de apagado se haya disparado.
            var summary = await CloseAsync(db, run, ResolveStatus(counts), counts, error: null, CancellationToken.None);
            runWatch.Stop();
            logger.LogInformation(
                "Ejecución #{RunId} del endpoint {EndpointId} finalizó en {Status} tras {ElapsedMs} ms.",
                run.RunId, endpointId, summary.Status, runWatch.ElapsedMilliseconds);
            return summary;
        }
        catch (Exception exception)
        {
            runWatch.Stop();
            // El mensaje se guarda en la bitácora: los mensajes de integración nombran claves, nunca valores.
            if (IsCancellation(exception, cancellationToken))
            {
                logger.LogDebug(exception, "Ejecución #{RunId} del endpoint {EndpointId} cancelada tras {ElapsedMs} ms.", run.RunId, endpointId, runWatch.ElapsedMilliseconds);
            }
            else
            {
                logger.LogError(exception, "Falló la ejecución #{RunId} del endpoint {EndpointId} tras {ElapsedMs} ms.", run.RunId, endpointId, runWatch.ElapsedMilliseconds);
            }

            // Cierre con token independiente: la corrida nunca debe quedar permanentemente en Running.
            await CloseAsync(db, run, IntegrationRunStatus.Failed, new IntegrationJobResult(), Describe(exception), CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Cancelación esperada: el token ya fue cancelado y la excepción es de cancelación
    /// (OperationCanceledException o la SqlException que emite SqlClient al abortar el comando).
    /// </summary>
    private static bool IsCancellation(Exception exception, CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested) return false;

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException) return true;
            if (current is SqlException && current.Message.Contains("cancel", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
        run.Failed = counts.Failed;
        run.ErrorMessage = error ?? Truncate(counts.Notes);
        await db.SaveChangesAsync(cancellationToken);

        return new IntegrationRunSummary(run.RunId, run.EndpointId, run.Status, run.StartedAt, run.FinishedAt, counts, run.ErrorMessage);
    }

    /// <summary>
    /// Un job sin fallos termina en <c>Success</c>. Si reporta fallos y además aplicó registros,
    /// termina en <c>PartialSuccess</c>; si no aplicó ninguno, en <c>Failed</c>. <c>Missing</c> queda
    /// reservado para registros ausentes en el origen, nunca para errores de procesamiento.
    /// </summary>
    private static string ResolveStatus(IntegrationJobResult counts)
    {
        if (counts.Failed <= 0) return IntegrationRunStatus.Success;

        var applied = counts.Inserted + counts.Updated + counts.Unchanged;
        return applied > 0 ? IntegrationRunStatus.PartialSuccess : IntegrationRunStatus.Failed;
    }

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql &&
                (sql.Number == 2601 || sql.Number == 2627 ||
                 sql.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (current.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>La columna admite 1000 caracteres; se recorta sin perder el inicio del mensaje.</summary>
    private static string? Truncate(string? message) =>
        message is { Length: > 1000 } ? message[..1000] : message;

    private static string Describe(Exception exception) => Truncate(exception.Message)!;
}
