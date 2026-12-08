using System.Diagnostics;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Ejecuta un flujo configurado sobre el motor de integraciones existente. No conoce proveedores ni
/// lógica de negocio: resuelve cada paso con <see cref="IIntegrationRunner"/> y registra el resultado
/// del flujo y de cada intento por paso.
/// </summary>
internal sealed class IntegrationFlowRunner(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IIntegrationRunner runner,
    TimeProvider clock,
    ILogger<IntegrationFlowRunner> logger) : IIntegrationFlowRunner
{
    private static readonly TimeSpan AuditCloseBudget = TimeSpan.FromSeconds(10);

    public async Task<IntegrationFlowRunSummary> RunAsync(
        int flowId,
        string triggerType,
        int? triggeredByUserId = null,
        CancellationToken cancellationToken = default)
    {
        if (!IntegrationTrigger.All.Contains(triggerType))
        {
            throw new ArgumentException($"TriggerType no válido: «{triggerType}».", nameof(triggerType));
        }

        if (string.Equals(triggerType, IntegrationTrigger.Flow, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "El runner de flujos acepta Cron o Manual; «Flow» se reserva para los pasos internos.",
                nameof(triggerType));
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var flow = await db.IntegrationFlows
            .AsNoTracking()
            .Include(item => item.Steps)
                .ThenInclude(step => step.Endpoint)
            .FirstOrDefaultAsync(item => item.FlowId == flowId, cancellationToken)
            ?? throw new InvalidOperationException($"No existe el flujo de orquestación #{flowId}.");

        ValidateFlow(flow, triggerType);

        var steps = flow.Steps.OrderBy(step => step.StepOrder).ToList();
        if (steps.Count == 0)
        {
            throw new InvalidOperationException($"El flujo «{flow.Name}» no tiene pasos configurados.");
        }

        ValidateDependencies(steps);

        var run = new IntegrationFlowRun
        {
            FlowId = flow.FlowId,
            FlowName = flow.Name,
            TriggerType = triggerType,
            TriggeredByUserId = triggeredByUserId,
            Status = IntegrationFlowRunStatus.Running,
            StartedAt = clock.UtcStamp(),
            TotalSteps = steps.Count
        };

        db.IntegrationFlowRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            db.Entry(run).State = EntityState.Detached;
            throw new InvalidOperationException(
                $"El flujo «{flow.Name}» ya tiene una ejecución en curso; espera a que termine.", exception);
        }

        using var flowLogScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["FlowRunId"] = run.FlowRunId,
            ["FlowId"] = flowId
        });
        var watch = Stopwatch.StartNew();
        logger.LogInformation(
            "Ejecución de flujo #{FlowRunId} «{FlowName}» iniciada ({Trigger}).",
            run.FlowRunId, flow.Name, triggerType);

        var current = new Dictionary<int, IntegrationFlowRunStep>();
        var outcomes = new Dictionary<int, string>(steps.Count);
        var intentionalSkips = new HashSet<int>();

        try
        {
            // Un registro por paso e intento 1. Los reintentos crean filas adicionales.
            foreach (var step in steps)
            {
                var row = CreateAttemptRow(run.FlowRunId, step, attempt: 1);
                db.IntegrationFlowRunSteps.Add(row);
                current[step.FlowStepId] = row;
            }

            await db.SaveChangesAsync(cancellationToken);

            var aborted = false;
            foreach (var step in steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = current[step.FlowStepId];

                if (aborted)
                {
                    await SkipAsync(db, row, "Flujo detenido por la política de fallo.", cancellationToken);
                    outcomes[step.FlowStepId] = row.Status;
                    continue;
                }

                if (!step.IsEnabled)
                {
                    intentionalSkips.Add(step.FlowStepId);
                    await SkipAsync(db, row, "Paso deshabilitado.", cancellationToken);
                    outcomes[step.FlowStepId] = row.Status;
                    continue;
                }

                if (step.DependsOnStepId is int dependencyId)
                {
                    if (!outcomes.TryGetValue(dependencyId, out var dependencyStatus))
                    {
                        await SkipAsync(db, row, "La dependencia no se ejecutó.", cancellationToken);
                        outcomes[step.FlowStepId] = row.Status;
                        continue;
                    }

                    var dependency = steps.First(item => item.FlowStepId == dependencyId);
                    var condition = ResolveCondition(dependency, flow);
                    if (!CanContinue(dependencyStatus, condition))
                    {
                        await SkipAsync(
                            db, row,
                            $"La dependencia (paso {dependency.StepOrder}) terminó en {dependencyStatus} " +
                            $"y la condición es {condition}.",
                            cancellationToken);
                        outcomes[step.FlowStepId] = row.Status;
                        continue;
                    }
                }

                var status = await ExecuteStepAsync(db, step, flow, current, triggeredByUserId, cancellationToken);
                outcomes[step.FlowStepId] = status;

                if (status is IntegrationFlowStepRunStatus.Failed or IntegrationFlowStepRunStatus.TimedOut
                    && string.Equals(flow.FailurePolicy, IntegrationFlowFailurePolicy.Stop, StringComparison.Ordinal))
                {
                    aborted = true;
                }
            }

            await CloseAsync(db, run, current, aborted, intentionalSkips, error: null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await CloseInterruptedAsync(db, run, current, IntegrationFlowRunStatus.Aborted,
                "Cancelada por el apagado de la aplicación.");
            watch.Stop();
            logger.LogWarning(
                "Ejecución de flujo #{FlowRunId} «{FlowName}» cancelada tras {ElapsedMs} ms.",
                run.FlowRunId, flow.Name, watch.ElapsedMilliseconds);
            throw;
        }
        catch (Exception exception)
        {
            await CloseInterruptedAsync(db, run, current, IntegrationFlowRunStatus.Failed,
                Truncate(exception.Message) ?? "Error inesperado durante la ejecución del flujo.");
            watch.Stop();
            logger.LogError(
                exception,
                "Ejecución de flujo #{FlowRunId} «{FlowName}» falló tras {ElapsedMs} ms.",
                run.FlowRunId, flow.Name, watch.ElapsedMilliseconds);
            throw;
        }

        watch.Stop();
        logger.LogInformation(
            "Ejecución de flujo #{FlowRunId} «{FlowName}» finalizó en {Status} tras {ElapsedMs} ms.",
            run.FlowRunId, flow.Name, run.Status, watch.ElapsedMilliseconds);

        return BuildSummary(run, current);
    }

    private static void ValidateFlow(IntegrationFlow flow, string triggerType)
    {
        if (!flow.IsEnabled)
        {
            throw new InvalidOperationException($"El flujo «{flow.Name}» está deshabilitado.");
        }

        if (string.Equals(triggerType, IntegrationTrigger.Manual, StringComparison.Ordinal) && !flow.AllowManualRun)
        {
            throw new InvalidOperationException($"El flujo «{flow.Name}» no permite ejecución manual.");
        }

        if (string.Equals(triggerType, IntegrationTrigger.Cron, StringComparison.Ordinal)
            && (!flow.AutoRunEnabled || string.IsNullOrWhiteSpace(flow.CronExpression)))
        {
            throw new InvalidOperationException(
                $"El flujo «{flow.Name}» no tiene ejecución automática habilitada o carece de programación.");
        }
    }

    /// <summary>
    /// Valida dependencias del mismo flujo y anteriores en el orden. Al exigir orden estrictamente
    /// creciente no pueden formarse ciclos.
    /// </summary>
    private static void ValidateDependencies(IReadOnlyList<IntegrationFlowStep> steps)
    {
        var byId = steps.ToDictionary(step => step.FlowStepId);
        foreach (var step in steps)
        {
            if (step.DependsOnStepId is not int dependencyId) continue;

            if (dependencyId == step.FlowStepId)
            {
                throw new InvalidOperationException(
                    $"El paso {step.StepOrder} no puede depender de sí mismo.");
            }

            if (!byId.TryGetValue(dependencyId, out var dependency))
            {
                throw new InvalidOperationException(
                    $"La dependencia del paso {step.StepOrder} no pertenece al mismo flujo.");
            }

            if (dependency.StepOrder >= step.StepOrder)
            {
                throw new InvalidOperationException(
                    $"La dependencia del paso {step.StepOrder} debe tener un orden anterior.");
            }
        }
    }

    private async Task<string> ExecuteStepAsync(
        IbrDbContext db,
        IntegrationFlowStep step,
        IntegrationFlow flow,
        Dictionary<int, IntegrationFlowRunStep> current,
        int? triggeredByUserId,
        CancellationToken cancellationToken)
    {
        var row = current[step.FlowStepId];
        var maxAttempts = Math.Max(0, step.MaxRetries ?? flow.MaxRetries) + 1;
        var delaySeconds = Math.Max(0, step.RetryDelaySeconds ?? flow.RetryDelaySeconds);
        var timeoutSeconds = step.TimeoutSeconds ?? flow.TimeoutSeconds;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (attempt > 1)
            {
                if (await HasActiveRunAsync(db, step.EndpointId, cancellationToken))
                {
                    row.Status = IntegrationFlowStepRunStatus.Failed;
                    row.FinishedAt = clock.UtcStamp();
                    row.ErrorMessage = "El proceso aún tiene una ejecución activa; no se reintenta.";
                    await db.SaveChangesAsync(cancellationToken);
                    return row.Status;
                }

                row = CreateAttemptRow(row.FlowRunId, step, attempt);
                db.IntegrationFlowRunSteps.Add(row);
                current[step.FlowStepId] = row;
            }

            row.Status = IntegrationFlowStepRunStatus.Running;
            row.StartedAt = clock.UtcStamp();
            row.ErrorMessage = null;
            await db.SaveChangesAsync(cancellationToken);

            int? integrationRunId = null;
            // El vínculo se persiste apenas la corrida individual queda creada; así sobrevive a
            // timeouts, fallos del job o cierres posteriores del paso.
            async Task LinkRun(int runId, CancellationToken token)
            {
                integrationRunId = runId;
                row.IntegrationRunId = runId;
                try
                {
                    await db.SaveChangesAsync(token);
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(
                        exception,
                        "No se pudo persistir de inmediato el vínculo del paso {StepOrder} con la corrida #{RunId}; se reintentará al cerrar el intento.",
                        step.StepOrder, runId);
                    // La relación queda rastreada para que el cierre del intento la persista.
                }
            }

            try
            {
                IntegrationRunSummary summary;
                if (timeoutSeconds is > 0)
                {
                    using var timeoutCts = new CancellationTokenSource();
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds.Value));
                    using var executionCts = CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken, timeoutCts.Token);
                    logger.LogInformation(
                        "Timeout de paso aplicado: FlowRunID={FlowRunId}, IntegrationRunID={IntegrationRunId}, StepOrder={StepOrder}, Attempt={Attempt}, TimeoutSeconds={TimeoutSeconds}.",
                        row.FlowRunId, integrationRunId, step.StepOrder, attempt, timeoutSeconds.Value);
                    using var timeoutRegistration = timeoutCts.Token.Register(() => logger.LogWarning(
                        "Cancelación solicitada por timeout: FlowRunID={FlowRunId}, IntegrationRunID={IntegrationRunId}, StepOrder={StepOrder}, Attempt={Attempt}, TimeoutSeconds={TimeoutSeconds}.",
                        row.FlowRunId, integrationRunId, step.StepOrder, attempt, timeoutSeconds.Value));
                    summary = await runner.RunAsync(
                        step.EndpointId, IntegrationTrigger.Flow, triggeredByUserId, null,
                        executionCts.Token, LinkRun, flowRunId: row.FlowRunId);
                }
                else
                {
                    summary = await runner.RunAsync(
                        step.EndpointId, IntegrationTrigger.Flow, triggeredByUserId, null,
                        cancellationToken, LinkRun, flowRunId: row.FlowRunId);
                }

                // El summary es la fuente autoritativa del id: el callback puede no haberse
                // ejecutado y aun así la corrida existe.
                row.IntegrationRunId = integrationRunId ?? summary.RunId;
                row.Status = MapStatus(summary.Status);
                row.FinishedAt = clock.UtcStamp();
                await db.SaveChangesAsync(cancellationToken);

                if (row.Status is IntegrationFlowStepRunStatus.Success or IntegrationFlowStepRunStatus.PartialSuccess)
                {
                    return row.Status;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                row.IntegrationRunId = integrationRunId;
                row.Status = IntegrationFlowStepRunStatus.Failed;
                row.FinishedAt = clock.UtcStamp();
                row.ErrorMessage = "Cancelada por el apagado de la aplicación.";
                await SaveAuditClosureAsync(db, "IntegrationFlowRunStep", row.FlowRunStepId);
                throw;
            }
            catch (OperationCanceledException)
            {
                row.IntegrationRunId = integrationRunId;
                row.Status = IntegrationFlowStepRunStatus.TimedOut;
                row.FinishedAt = clock.UtcStamp();
                row.ErrorMessage = timeoutSeconds is > 0
                    ? $"Timeout de {timeoutSeconds} s."
                    : "Operación cancelada.";
                await SaveAuditClosureAsync(db, "IntegrationFlowRunStep", row.FlowRunStepId);
            }
            catch (Exception exception)
            {
                row.IntegrationRunId = integrationRunId;
                row.Status = IntegrationFlowStepRunStatus.Failed;
                row.FinishedAt = clock.UtcStamp();
                row.ErrorMessage = Truncate(exception.Message);
                await SaveAuditClosureAsync(db, "IntegrationFlowRunStep", row.FlowRunStepId);
            }

            if (attempt < maxAttempts && delaySeconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            }
        }

        return row.Status;
    }

    private async Task<bool> HasActiveRunAsync(IbrDbContext db, int endpointId, CancellationToken cancellationToken) =>
        await db.IntegrationRuns
            .AsNoTracking()
            .AnyAsync(run => run.EndpointId == endpointId && run.Status == IntegrationRunStatus.Running,
                cancellationToken);

    private async Task SaveAuditClosureAsync(IbrDbContext db, string recordType, int recordId)
    {
        var watch = Stopwatch.StartNew();
        logger.LogInformation("Cierre de {RecordType} #{RecordId} iniciado.", recordType, recordId);
        using var timeout = new CancellationTokenSource(AuditCloseBudget);
        try
        {
            await db.SaveChangesAsync(timeout.Token);
            watch.Stop();
            logger.LogInformation(
                "Cierre de {RecordType} #{RecordId} completado en {ElapsedMs} ms.",
                recordType, recordId, watch.ElapsedMilliseconds);
        }
        catch (Exception exception)
        {
            watch.Stop();
            logger.LogError(
                exception,
                "Falló el cierre de {RecordType} #{RecordId} tras {ElapsedMs} ms.",
                recordType, recordId, watch.ElapsedMilliseconds);
            throw;
        }
    }

    private async Task SkipAsync(
        IbrDbContext db,
        IntegrationFlowRunStep row,
        string reason,
        CancellationToken cancellationToken)
    {
        row.Status = IntegrationFlowStepRunStatus.Skipped;
        row.FinishedAt = clock.UtcStamp();
        row.ErrorMessage = reason;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static IntegrationFlowRunStep CreateAttemptRow(
        int flowRunId,
        IntegrationFlowStep step,
        int attempt) => new()
    {
        FlowRunId = flowRunId,
        FlowStepId = step.FlowStepId,
        EndpointId = step.EndpointId,
        StepOrder = step.StepOrder,
        EndpointCode = step.Endpoint.Code,
        EndpointDisplayName = step.Endpoint.DisplayName ?? step.Endpoint.Code,
        Attempt = attempt,
        Status = IntegrationFlowStepRunStatus.Pending
    };

    private static string ResolveCondition(IntegrationFlowStep step, IntegrationFlow flow) =>
        IntegrationFlowContinuationCondition.Normalize(
            step.ContinuationCondition ?? flow.DefaultContinuationCondition);

    private static bool CanContinue(string dependencyStatus, string condition) => condition switch
    {
        IntegrationFlowContinuationCondition.SuccessOrPartialSuccess =>
            dependencyStatus is IntegrationFlowStepRunStatus.Success or IntegrationFlowStepRunStatus.PartialSuccess,
        IntegrationFlowContinuationCondition.Always =>
            dependencyStatus is not (IntegrationFlowStepRunStatus.Pending or IntegrationFlowStepRunStatus.Running),
        _ => dependencyStatus == IntegrationFlowStepRunStatus.Success
    };

    private static string MapStatus(string runStatus) => runStatus switch
    {
        IntegrationRunStatus.Success => IntegrationFlowStepRunStatus.Success,
        IntegrationRunStatus.PartialSuccess => IntegrationFlowStepRunStatus.PartialSuccess,
        _ => IntegrationFlowStepRunStatus.Failed
    };

    private async Task CloseAsync(
        IbrDbContext db,
        IntegrationFlowRun run,
        IReadOnlyDictionary<int, IntegrationFlowRunStep> current,
        bool aborted,
        IReadOnlySet<int> intentionalSkipStepIds,
        string? error,
        CancellationToken cancellationToken)
    {
        var succeeded = current.Values.Count(row => row.Status == IntegrationFlowStepRunStatus.Success);
        var partial = current.Values.Count(row => row.Status == IntegrationFlowStepRunStatus.PartialSuccess);
        var failed = current.Values.Count(row =>
            row.Status is IntegrationFlowStepRunStatus.Failed or IntegrationFlowStepRunStatus.TimedOut);
        var skipped = current.Values.Count(row => row.Status == IntegrationFlowStepRunStatus.Skipped);
        var skippedIntentional = current.Values.Count(row =>
            row.Status == IntegrationFlowStepRunStatus.Skipped
            && row.FlowStepId is int flowStepId
            && intentionalSkipStepIds.Contains(flowStepId));
        var skippedInvoluntary = skipped - skippedIntentional;

        run.TotalSteps = current.Count;
        run.SucceededSteps = succeeded;
        run.PartialSuccessSteps = partial;
        run.FailedSteps = failed;
        run.SkippedSteps = skipped;
        run.FinishedAt = clock.UtcStamp();

        if (aborted)
        {
            run.Status = IntegrationFlowRunStatus.Aborted;
            run.ErrorMessage = error ?? "Flujo detenido por la política de fallo.";
        }
        else if (failed > 0)
        {
            run.Status = succeeded + partial > 0
                ? IntegrationFlowRunStatus.PartialSuccess
                : IntegrationFlowRunStatus.Failed;
            run.ErrorMessage = error ?? FirstError(current) ?? "Uno o más pasos fallaron.";
        }
        else if (partial > 0)
        {
            run.Status = IntegrationFlowRunStatus.PartialSuccess;
            run.ErrorMessage = error;
        }
        else if (succeeded == 0)
        {
            // Sin pasos ejecutados correctamente no puede declararse Success, aunque las
            // omisiones sean todas intencionales.
            run.Status = IntegrationFlowRunStatus.Failed;
            run.ErrorMessage = error ?? (skipped > 0
                ? "Ningún paso se ejecutó correctamente."
                : "Ningún paso se ejecutó.");
        }
        else if (skippedInvoluntary > 0)
        {
            // Hubo pasos correctos, pero otros quedaron omitidos por dependencia, condición
            // o detención: el resultado no es un éxito pleno.
            run.Status = IntegrationFlowRunStatus.PartialSuccess;
            run.ErrorMessage = error ?? "Uno o más pasos quedaron omitidos por dependencia o condición.";
        }
        else
        {
            // Omisiones exclusivamente intencionales (pasos deshabilitados) con ejecuciones correctas.
            run.Status = IntegrationFlowRunStatus.Success;
            run.ErrorMessage = error;
        }

        await SaveAuditClosureAsync(db, "IntegrationFlowRun", run.FlowRunId);
    }

    private async Task CloseInterruptedAsync(
        IbrDbContext db,
        IntegrationFlowRun run,
        IReadOnlyDictionary<int, IntegrationFlowRunStep> current,
        string status,
        string message)
    {
        foreach (var row in current.Values)
        {
            if (row.Status is IntegrationFlowStepRunStatus.Pending
                or IntegrationFlowStepRunStatus.Running
                or IntegrationFlowStepRunStatus.Retrying)
            {
                row.Status = IntegrationFlowStepRunStatus.Skipped;
                row.FinishedAt = clock.UtcStamp();
                row.ErrorMessage = message;
            }
        }

        run.Status = status;
        run.FinishedAt = clock.UtcStamp();
        run.ErrorMessage = Truncate(message);
        run.TotalSteps = current.Count;
        run.SucceededSteps = current.Values.Count(row => row.Status == IntegrationFlowStepRunStatus.Success);
        run.PartialSuccessSteps = current.Values.Count(row => row.Status == IntegrationFlowStepRunStatus.PartialSuccess);
        run.FailedSteps = current.Values.Count(row =>
            row.Status is IntegrationFlowStepRunStatus.Failed or IntegrationFlowStepRunStatus.TimedOut);
        run.SkippedSteps = current.Values.Count(row => row.Status == IntegrationFlowStepRunStatus.Skipped);

        // Token independiente: el cierre de la bitácora no debe perderse por la cancelación.
        await SaveAuditClosureAsync(db, "IntegrationFlowRun", run.FlowRunId);
    }

    private static string? FirstError(IReadOnlyDictionary<int, IntegrationFlowRunStep> current) =>
        current.Values
            .Where(row => !string.IsNullOrWhiteSpace(row.ErrorMessage))
            .OrderBy(row => row.StepOrder)
            .Select(row => row.ErrorMessage)
            .FirstOrDefault();

    private static IntegrationFlowRunSummary BuildSummary(
        IntegrationFlowRun run,
        IReadOnlyDictionary<int, IntegrationFlowRunStep> current) =>
        new(
            run.FlowRunId,
            run.FlowId,
            run.FlowName,
            run.TriggerType,
            run.Status,
            run.StartedAt,
            run.FinishedAt,
            run.TotalSteps,
            run.SucceededSteps,
            run.PartialSuccessSteps,
            run.FailedSteps,
            run.SkippedSteps,
            run.ErrorMessage,
            current.Values
                .OrderBy(row => row.StepOrder)
                .ThenBy(row => row.Attempt)
                .Select(row => new IntegrationFlowStepRunSummary(
                    row.FlowRunStepId,
                    row.FlowStepId,
                    row.EndpointId,
                    row.StepOrder,
                    row.EndpointCode,
                    row.Attempt,
                    row.Status,
                    row.StartedAt,
                    row.FinishedAt,
                    row.IntegrationRunId,
                    row.ErrorMessage))
                .ToList());

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql
                && (sql.Number == 2601 || sql.Number == 2627
                    || sql.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)))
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

    private static string? Truncate(string? message) =>
        message is { Length: > 1000 } ? message[..1000] : message;
}
