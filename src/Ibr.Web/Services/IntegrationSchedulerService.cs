using Cronos;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Ibr.Web.Services;

/// <summary>
/// Planificador de integraciones. Mantiene en memoria el snapshot de endpoints programados y
/// duerme hasta la próxima ocurrencia; ya no consulta SQL cada minuto. La configuración se recarga
/// al arrancar, cuando la administración notifica un cambio y, opcionalmente, por una revalidación
/// de baja frecuencia configurable.
/// <para>
/// SQL sigue siendo la fuente de verdad: antes de ejecutar un job se revalida la fila persistida y
/// el claim atómico (`LastFiredAt`) sigue evitando duplicados entre instancias. El heartbeat se
/// escribe solo en momentos relevantes (arranque y ejecución de jobs), no cada minuto.
/// </para>
/// </summary>
internal sealed class IntegrationSchedulerService(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<IntegrationSchedulerService> logger,
    IConfiguration? configuration = null,
    IntegrationSchedulerRuntime? runtime = null) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MissedTolerance = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ErrorRetryDelay = TimeSpan.FromSeconds(30);

    // SemaphoreSlim.WaitAsync no admite esperas mayores a ~24 días. El tope también evita
    // depender de una sola espera muy larga; al vencer se recalcula en memoria sin tocar SQL.
    private static readonly TimeSpan MaxWait = TimeSpan.FromDays(1);

    private readonly IntegrationSchedulerRuntime _runtime = runtime ?? new IntegrationSchedulerRuntime();
    private readonly Dictionary<int, ScheduleEntry> _schedule = [];
    private readonly Dictionary<int, FlowScheduleEntry> _flowSchedule = [];
    private readonly string _instanceId = $"{Environment.MachineName}:{Environment.ProcessId}";
    private readonly int _revalidationMinutes = configuration?.GetValue("BackgroundServices:IntegrationScheduler:RevalidationMinutes", 0) ?? 0;
    private bool _loaded;
    private DateTime _lastConfigLoadAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _runtime.MarkStarted(_instanceId, clock.UtcStamp());

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!_loaded)
                    {
                        await LoadSnapshotAsync(persistHeartbeat: true, stoppingToken);
                    }

                    var now = clock.GetUtcNow();
                    var delay = NextWait(now);

                    var signaled = await _runtime.WaitForSignalAsync(delay, stoppingToken);
                    if (signaled)
                    {
                        await LoadSnapshotAsync(persistHeartbeat: false, stoppingToken);
                        continue;
                    }

                    var current = clock.GetUtcNow();
                    if (HasDue(current))
                    {
                        await ProcessDueAsync(current, stoppingToken);
                    }
                    else if (_revalidationMinutes > 0
                             && current.UtcDateTime - _lastConfigLoadAt >= TimeSpan.FromMinutes(_revalidationMinutes))
                    {
                        // Revalidación periódica opcional para detectar cambios externos.
                        await LoadSnapshotAsync(persistHeartbeat: false, stoppingToken);
                    }
                    // Si solo venció el tope de espera, se recalcula en memoria sin consultar SQL.
                }
                catch (Exception exception) when (IsShutdownCancellation(exception, stoppingToken))
                {
                    logger.LogDebug(exception, "Planificador de integraciones detenido por el apagado de la aplicación.");
                    return;
                }
                catch (Exception exception)
                {
                    _runtime.MarkError(exception.Message, clock.UtcStamp());
                    logger.LogError(exception, "Error en el ciclo del planificador de integraciones. Se reintentará en {Seconds} s.",
                        (int)ErrorRetryDelay.TotalSeconds);

                    try
                    {
                        await Task.Delay(ErrorRetryDelay, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
        finally
        {
            _runtime.MarkStopped();
        }
    }

    /// <summary>
    /// Carga el snapshot desde SQL. La primera carga siembra `LastFiredAt` de endpoints nuevos y
    /// persiste el heartbeat. Las recargas por cambio administrativo no escriben heartbeat.
    /// </summary>
    internal async Task LoadSnapshotAsync(bool persistHeartbeat, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IbrDbContext>();

        var rows = await db.IntegrationEndpoints
            .AsNoTracking()
            .Include(endpoint => endpoint.Connection)
            .Where(endpoint => endpoint.IsEnabled
                               && endpoint.AutoRunEnabled
                               && endpoint.CronExpression != null
                               && endpoint.Connection.IsEnabled)
            .Select(endpoint => new SnapshotRow(
                endpoint.EndpointId,
                endpoint.Code,
                endpoint.CronExpression!,
                endpoint.TimeZoneId,
                endpoint.RecoveryPolicy,
                endpoint.LastFiredAt))
            .ToListAsync(cancellationToken);

        // Un endpoint con paso habilitado en un flujo automático activo no se programa de forma
        // individual: el flujo controla su ejecución. La suspensión administrativa de AutoRunEnabled
        // es la primera barrera; esta exclusión cubre recargas y condiciones de carrera.
        if (rows.Count > 0)
        {
            var orchestrated = await LoadOrchestratedEndpointIdsAsync(
                db, rows.Select(row => row.EndpointId).ToArray(), cancellationToken);
            if (orchestrated.Count > 0)
            {
                rows = rows.Where(row => !orchestrated.Contains(row.EndpointId)).ToList();
            }
        }

        var now = clock.GetUtcNow();
        var nullIds = rows.Where(row => row.LastFiredAt is null).Select(row => row.EndpointId).ToArray();
        if (nullIds.Length > 0)
        {
            // Primer contacto: se ancla "ahora" para no disparar el histórico completo.
            await db.IntegrationEndpoints
                .Where(endpoint => nullIds.Contains(endpoint.EndpointId) && endpoint.LastFiredAt == null)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(endpoint => endpoint.LastFiredAt, now.UtcDateTime),
                    cancellationToken);
        }

        var next = new Dictionary<int, ScheduleEntry>(rows.Count);
        foreach (var row in rows)
        {
            var lastFired = row.LastFiredAt ?? now.UtcDateTime;
            if (!TryBuild(row.Cron, row.TimeZoneId, lastFired, now, out var expression, out var zone, out var nextDue, out var missed))
            {
                logger.LogWarning(
                    "El endpoint {Code} ({EndpointId}) tiene cron «{Cron}» o zona «{Zone}» inválidos: se omite del planificador.",
                    row.Code, row.EndpointId, row.Cron, row.TimeZoneId);
                continue;
            }

            next[row.EndpointId] = new ScheduleEntry(
                row.EndpointId,
                row.Code,
                row.Cron,
                row.TimeZoneId,
                row.RecoveryPolicy,
                lastFired,
                expression,
                zone,
                nextDue,
                missed);
        }

        _schedule.Clear();
        foreach (var item in next)
        {
            _schedule[item.Key] = item.Value;
        }

        // Flujos de orquestación programados. Reutilizan el mismo claim, recuperación y heartbeat.
        var flowRows = await db.IntegrationFlows
            .AsNoTracking()
            .Where(flow => flow.IsEnabled
                           && flow.AutoRunEnabled
                           && flow.CronExpression != null)
            .Select(flow => new FlowSnapshotRow(
                flow.FlowId,
                flow.Name,
                flow.CronExpression!,
                flow.TimeZoneId,
                flow.RecoveryPolicy,
                flow.LastFiredAt))
            .ToListAsync(cancellationToken);

        var nullFlowIds = flowRows.Where(row => row.LastFiredAt is null).Select(row => row.FlowId).ToArray();
        if (nullFlowIds.Length > 0)
        {
            await db.IntegrationFlows
                .Where(flow => nullFlowIds.Contains(flow.FlowId) && flow.LastFiredAt == null)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(flow => flow.LastFiredAt, now.UtcDateTime),
                    cancellationToken);
        }

        var nextFlows = new Dictionary<int, FlowScheduleEntry>(flowRows.Count);
        foreach (var row in flowRows)
        {
            var lastFired = row.LastFiredAt ?? now.UtcDateTime;
            if (!TryBuild(row.Cron, row.TimeZoneId, lastFired, now, out var expression, out var zone, out var nextDue, out var missed))
            {
                logger.LogWarning(
                    "El flujo {Name} ({FlowId}) tiene cron «{Cron}» o zona «{Zone}» inválidos: se omite del planificador.",
                    row.Name, row.FlowId, row.Cron, row.TimeZoneId);
                continue;
            }

            nextFlows[row.FlowId] = new FlowScheduleEntry(
                row.FlowId,
                row.Name,
                row.Cron,
                row.TimeZoneId,
                row.RecoveryPolicy,
                lastFired,
                expression,
                zone,
                nextDue,
                missed);
        }

        _flowSchedule.Clear();
        foreach (var item in nextFlows)
        {
            _flowSchedule[item.Key] = item.Value;
        }

        _loaded = true;
        _lastConfigLoadAt = now.UtcDateTime;
        var nextDueAt = MinNextDue();
        var scheduledTotal = _schedule.Count + _flowSchedule.Count;
        _runtime.MarkLoaded(scheduledTotal, nextDueAt, now.UtcDateTime);

        if (persistHeartbeat)
        {
            await PersistHeartbeatAsync(db, now, cancellationToken);
        }

        logger.LogInformation(
            "Planificador: {Processes} proceso(s) y {Flows} flujo(s) programado(s). Próxima ocurrencia: {Next:O}.",
            _schedule.Count, _flowSchedule.Count, nextDueAt);
    }

    /// <summary>
    /// Ejecuta los endpoints vencidos usando el snapshot actual. Revalida cada fila contra SQL y
    /// aplica el claim atómico antes de correr el job.
    /// </summary>
    internal async Task RunDueEndpointsAsync(CancellationToken cancellationToken)
    {
        if (!_loaded)
        {
            await LoadSnapshotAsync(persistHeartbeat: false, cancellationToken);
        }

        await ProcessDueAsync(clock.GetUtcNow(), cancellationToken);
    }

    private async Task ProcessDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = _schedule.Values
            .Where(entry => entry.NextDueUtc is { } next && next <= now.UtcDateTime)
            // Los seguimientos y cierres deben ejecutarse antes de abrir el ciclo nuevo del mes.
            .OrderBy(entry => entry.Code == "indicators-opening" ? 1 : 0)
            .ToList();
        var dueFlows = _flowSchedule.Values
            .Where(entry => entry.NextDueUtc is { } next && next <= now.UtcDateTime)
            .ToList();
        if (due.Count == 0 && dueFlows.Count == 0)
        {
            _runtime.MarkCheck(_schedule.Count + _flowSchedule.Count, MinNextDue(), now.UtcDateTime);
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IbrDbContext>();

        var dueIds = due.Select(entry => entry.EndpointId).ToArray();
        var orchestrated = await LoadOrchestratedEndpointIdsAsync(db, dueIds, cancellationToken);
        var rows = await db.IntegrationEndpoints
            .AsNoTracking()
            .Include(endpoint => endpoint.Connection)
            .Where(endpoint => dueIds.Contains(endpoint.EndpointId))
            .ToListAsync(cancellationToken);
        var rowsById = rows.ToDictionary(row => row.EndpointId);

        var ran = false;
        foreach (var entry in due)
        {
            if (orchestrated.Contains(entry.EndpointId))
            {
                _schedule.Remove(entry.EndpointId);
                continue;
            }

            if (!rowsById.TryGetValue(entry.EndpointId, out var row))
            {
                _schedule.Remove(entry.EndpointId);
                continue;
            }

            // Revalidación de la configuración persistida antes de ejecutar.
            if (!row.IsEnabled || !row.AutoRunEnabled || row.CronExpression is null || !row.Connection.IsEnabled)
            {
                _schedule.Remove(entry.EndpointId);
                continue;
            }

            var lastFired = row.LastFiredAt ?? now.UtcDateTime;
            if (!TryBuild(row.CronExpression, row.TimeZoneId, lastFired, now, out var expression, out var zone, out var nextDue, out var missed))
            {
                _schedule.Remove(entry.EndpointId);
                continue;
            }

            if (nextDue is null || nextDue > now.UtcDateTime)
            {
                // Otra instancia avanzó LastFiredAt o el cron cambió a futuro.
                Apply(entry, row, expression, zone, lastFired, nextDue, missed);
                continue;
            }

            if (missed && string.Equals(row.RecoveryPolicy, IntegrationRecoveryPolicy.None, StringComparison.OrdinalIgnoreCase))
            {
                var advanced = await ClaimAsync(db, entry.EndpointId, row.LastFiredAt, now, cancellationToken);
                if (advanced > 0)
                {
                    logger.LogWarning(
                        "El endpoint {Code} ({EndpointId}) perdió una ocurrencia y su política es None; se omite la recuperación.",
                        entry.Code, entry.EndpointId);
                    entry.LastFiredAt = now.UtcDateTime;
                    RescheduleAfter(entry, expression, zone, now);
                }
                continue;
            }

            var claimed = await ClaimAsync(db, entry.EndpointId, row.LastFiredAt, now, cancellationToken);
            if (claimed == 0)
            {
                // Otra instancia reclamó la ocurrencia o la configuración cambió entre la lectura
                // y el claim; se recalcula con el estado leído.
                Apply(entry, row, expression, zone, lastFired, nextDue, missed);
                continue;
            }

            entry.LastFiredAt = now.UtcDateTime;
            try
            {
                using var runScope = scopeFactory.CreateScope();
                var runner = runScope.ServiceProvider.GetRequiredService<IIntegrationRunner>();
                var summary = await runner.RunAsync(entry.EndpointId, IntegrationTrigger.Cron, cancellationToken: cancellationToken);
                logger.LogInformation(
                    "Integración {Code} (endpoint {EndpointId}) terminó en {Status}: {Fetched} leídos, {Inserted} nuevos, {Updated} actualizados, {Failed} fallidos.",
                    entry.Code, entry.EndpointId, summary.Status, summary.Counts.Fetched, summary.Counts.Inserted, summary.Counts.Updated, summary.Counts.Failed);
                ran = true;
                _runtime.MarkJob(clock.UtcStamp());
            }
            catch (Exception exception) when (IsShutdownCancellation(exception, cancellationToken))
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "La integración {Code} (endpoint {EndpointId}) falló.", entry.Code, entry.EndpointId);
                ran = true;
                _runtime.MarkJob(clock.UtcStamp());
            }

            RescheduleAfter(entry, expression, zone, clock.GetUtcNow());
        }

        foreach (var entry in dueFlows)
        {
            var row = await db.IntegrationFlows
                .AsNoTracking()
                .FirstOrDefaultAsync(flow => flow.FlowId == entry.FlowId, cancellationToken);
            if (row is null)
            {
                _flowSchedule.Remove(entry.FlowId);
                continue;
            }

            if (!row.IsEnabled || !row.AutoRunEnabled || row.CronExpression is null)
            {
                _flowSchedule.Remove(entry.FlowId);
                continue;
            }

            var lastFired = row.LastFiredAt ?? now.UtcDateTime;
            if (!TryBuild(row.CronExpression, row.TimeZoneId, lastFired, now, out var expression, out var zone, out var nextDue, out var missed))
            {
                _flowSchedule.Remove(entry.FlowId);
                continue;
            }

            if (nextDue is null || nextDue > now.UtcDateTime)
            {
                ApplyFlow(entry, row, expression, zone, lastFired, nextDue, missed);
                continue;
            }

            if (missed && string.Equals(row.RecoveryPolicy, IntegrationRecoveryPolicy.None, StringComparison.OrdinalIgnoreCase))
            {
                var advanced = await ClaimFlowAsync(db, entry.FlowId, row.LastFiredAt, now, cancellationToken);
                if (advanced > 0)
                {
                    logger.LogWarning(
                        "El flujo {Name} ({FlowId}) perdió una ocurrencia y su política es None; se omite la recuperación.",
                        entry.Name, entry.FlowId);
                    entry.LastFiredAt = now.UtcDateTime;
                    RescheduleFlowAfter(entry, expression, zone, now);
                }
                continue;
            }

            var claimedFlow = await ClaimFlowAsync(db, entry.FlowId, row.LastFiredAt, now, cancellationToken);
            if (claimedFlow == 0)
            {
                ApplyFlow(entry, row, expression, zone, lastFired, nextDue, missed);
                continue;
            }

            entry.LastFiredAt = now.UtcDateTime;

            // Ocurrencia omitida por solapamiento: el flujo ya tiene una ejecución Running.
            var alreadyRunning = await db.IntegrationFlowRuns
                .AsNoTracking()
                .AnyAsync(run => run.FlowId == entry.FlowId && run.Status == IntegrationFlowRunStatus.Running,
                    cancellationToken);
            if (alreadyRunning)
            {
                logger.LogWarning(
                    "El flujo {Name} ({FlowId}) omitió su ocurrencia programada porque ya tiene una ejecución en curso.",
                    entry.Name, entry.FlowId);
                RescheduleFlowAfter(entry, expression, zone, now);
                continue;
            }

            try
            {
                using var runScope = scopeFactory.CreateScope();
                var flowRunner = runScope.ServiceProvider.GetRequiredService<IIntegrationFlowRunner>();
                var summary = await flowRunner.RunAsync(
                    entry.FlowId, IntegrationTrigger.Cron, cancellationToken: cancellationToken);
                logger.LogInformation(
                    "Flujo {Name} ({FlowId}) terminó en {Status}: {Succeeded} correctos, {Partial} parciales, {Failed} fallidos, {Skipped} omitidos.",
                    entry.Name, entry.FlowId, summary.Status, summary.SucceededSteps,
                    summary.PartialSuccessSteps, summary.FailedSteps, summary.SkippedSteps);
                ran = true;
                _runtime.MarkJob(clock.UtcStamp());
            }
            catch (Exception exception) when (IsShutdownCancellation(exception, cancellationToken))
            {
                throw;
            }
            catch (InvalidOperationException exception)
                when (exception.Message.Contains("ejecución en curso", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning(
                    "El flujo {Name} ({FlowId}) omitió su ocurrencia programada por solapamiento: {Message}",
                    entry.Name, entry.FlowId, exception.Message);
                RescheduleFlowAfter(entry, expression, zone, now);
                continue;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "El flujo {Name} ({FlowId}) falló.", entry.Name, entry.FlowId);
                ran = true;
                _runtime.MarkJob(clock.UtcStamp());
            }

            RescheduleFlowAfter(entry, expression, zone, clock.GetUtcNow());
        }

        if (ran)
        {
            await PersistHeartbeatAsync(db, clock.GetUtcNow(), cancellationToken);
        }

        _runtime.MarkCheck(_schedule.Count + _flowSchedule.Count, MinNextDue(), clock.UtcStamp());
    }

    private static void Apply(
        ScheduleEntry entry,
        IntegrationEndpoint row,
        CronExpression expression,
        TimeZoneInfo zone,
        DateTime lastFired,
        DateTime? nextDue,
        bool missed)
    {
        entry.Cron = row.CronExpression ?? entry.Cron;
        entry.TimeZoneId = row.TimeZoneId;
        entry.RecoveryPolicy = row.RecoveryPolicy;
        entry.LastFiredAt = lastFired;
        entry.Expression = expression;
        entry.Zone = zone;
        entry.NextDueUtc = nextDue;
        entry.Missed = missed;
    }

    private static void RescheduleAfter(ScheduleEntry entry, CronExpression expression, TimeZoneInfo zone, DateTimeOffset now)
    {
        var next = expression.GetNextOccurrence(now, zone, inclusive: false);
        entry.Expression = expression;
        entry.Zone = zone;
        entry.NextDueUtc = next?.UtcDateTime;
        entry.Missed = false;
    }

    private static void ApplyFlow(
        FlowScheduleEntry entry,
        IntegrationFlow row,
        CronExpression expression,
        TimeZoneInfo zone,
        DateTime lastFired,
        DateTime? nextDue,
        bool missed)
    {
        entry.Cron = row.CronExpression ?? entry.Cron;
        entry.TimeZoneId = row.TimeZoneId;
        entry.RecoveryPolicy = row.RecoveryPolicy;
        entry.LastFiredAt = lastFired;
        entry.Expression = expression;
        entry.Zone = zone;
        entry.NextDueUtc = nextDue;
        entry.Missed = missed;
    }

    private static void RescheduleFlowAfter(FlowScheduleEntry entry, CronExpression expression, TimeZoneInfo zone, DateTimeOffset now)
    {
        var next = expression.GetNextOccurrence(now, zone, inclusive: false);
        entry.Expression = expression;
        entry.Zone = zone;
        entry.NextDueUtc = next?.UtcDateTime;
        entry.Missed = false;
    }

    private static bool TryBuild(
        string cron,
        string timeZoneId,
        DateTime lastFired,
        DateTimeOffset now,
        out CronExpression expression,
        out TimeZoneInfo zone,
        out DateTime? nextDue,
        out bool missed)
    {
        expression = null!;
        zone = null!;
        nextDue = null;
        missed = false;

        try
        {
            expression = CronExpression.Parse(cron.Trim(), cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5
                ? CronFormat.IncludeSeconds
                : CronFormat.Standard);
            zone = ResolveZone(timeZoneId);
        }
        catch (Exception exception) when (exception is CronFormatException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }

        var reference = new DateTimeOffset(DateTime.SpecifyKind(lastFired, DateTimeKind.Utc));
        var next = expression.GetNextOccurrence(reference, zone, inclusive: false);
        if (next is null)
        {
            return true;
        }

        if (next <= now)
        {
            missed = now - next.Value > MissedTolerance;
            nextDue = next.Value.UtcDateTime;
        }
        else
        {
            nextDue = next.Value.UtcDateTime;
        }

        return true;
    }

    private TimeSpan? NextWait(DateTimeOffset now)
    {
        var next = MinNextDue();
        TimeSpan? delay = next is null
            ? null
            : next.Value <= now.UtcDateTime
                ? TimeSpan.Zero
                : next.Value - now.UtcDateTime;

        if (_revalidationMinutes > 0)
        {
            var cap = TimeSpan.FromMinutes(_revalidationMinutes);
            delay = delay is null || delay > cap ? cap : delay;
        }

        return delay is null || delay > MaxWait ? MaxWait : delay;
    }

    private bool HasDue(DateTimeOffset now) =>
        _schedule.Values.Any(entry => entry.NextDueUtc is { } next && next <= now.UtcDateTime)
        || _flowSchedule.Values.Any(entry => entry.NextDueUtc is { } next && next <= now.UtcDateTime);

    private DateTime? MinNextDue()
    {
        var processNext = _schedule.Values
            .Where(entry => entry.NextDueUtc is not null)
            .Select(entry => entry.NextDueUtc);
        var flowNext = _flowSchedule.Values
            .Where(entry => entry.NextDueUtc is not null)
            .Select(entry => entry.NextDueUtc);

        var all = processNext.Concat(flowNext).ToList();
        return all.Count == 0 ? null : all.Min();
    }

    private static Task<int> ClaimAsync(
        IbrDbContext db,
        int endpointId,
        DateTime? expected,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var query = db.IntegrationEndpoints.Where(endpoint =>
            endpoint.EndpointId == endpointId
            && endpoint.IsEnabled
            && endpoint.AutoRunEnabled
            && endpoint.CronExpression != null
            // Revalidación atómica del claim: si el endpoint ya pasó a un flujo automático activo,
            // no se reclama ni se dispara la ocurrencia individual.
            && !db.IntegrationFlowSteps.Any(step =>
                step.EndpointId == endpoint.EndpointId
                && step.IsEnabled
                && step.Flow.IsEnabled
                && step.Flow.AutoRunEnabled
                && step.Flow.CronExpression != null));

        query = expected is null
            ? query.Where(endpoint => endpoint.LastFiredAt == null)
            : query.Where(endpoint => endpoint.LastFiredAt != null && endpoint.LastFiredAt <= expected);

        return query.ExecuteUpdateAsync(
            setters => setters.SetProperty(endpoint => endpoint.LastFiredAt, now.UtcDateTime),
            cancellationToken);
    }

    /// <summary>
    /// Endpoints con algún paso habilitado en un flujo automático activo. Su programación efectiva
    /// pertenece al flujo, no a su cron individual.
    /// </summary>
    private static async Task<HashSet<int>> LoadOrchestratedEndpointIdsAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> endpointIds,
        CancellationToken cancellationToken)
    {
        if (endpointIds.Count == 0) return [];

        var idsArray = endpointIds.ToArray();
        var ids = await db.IntegrationFlowSteps
            .AsNoTracking()
            .Where(step => idsArray.Contains(step.EndpointId)
                           && step.IsEnabled
                           && step.Flow.IsEnabled
                           && step.Flow.AutoRunEnabled
                           && step.Flow.CronExpression != null)
            .Select(step => step.EndpointId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }

    private static Task<int> ClaimFlowAsync(
        IbrDbContext db,
        int flowId,
        DateTime? expected,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var query = db.IntegrationFlows.Where(flow =>
            flow.FlowId == flowId
            && flow.IsEnabled
            && flow.AutoRunEnabled
            && flow.CronExpression != null);

        query = expected is null
            ? query.Where(flow => flow.LastFiredAt == null)
            : query.Where(flow => flow.LastFiredAt != null && flow.LastFiredAt <= expected);

        return query.ExecuteUpdateAsync(
            setters => setters.SetProperty(flow => flow.LastFiredAt, now.UtcDateTime),
            cancellationToken);
    }

    private async Task PersistHeartbeatAsync(IbrDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await db.IntegrationSchedulerHeartbeats
                .Where(heartbeat => heartbeat.Id == 1)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(heartbeat => heartbeat.LastTickAt, now.UtcDateTime)
                    .SetProperty(heartbeat => heartbeat.InstanceId, _instanceId)
                    .SetProperty(heartbeat => heartbeat.UpdatedAt, now.UtcDateTime),
                    cancellationToken);

            if (rows > 0) return;

            db.IntegrationSchedulerHeartbeats.Add(new IntegrationSchedulerHeartbeat
            {
                Id = 1,
                InstanceId = _instanceId,
                StartedAt = _runtime.GetSnapshot().StartedAt == default
                    ? now.UtcDateTime
                    : _runtime.GetSnapshot().StartedAt,
                LastTickAt = now.UtcDateTime,
                UpdatedAt = now.UtcDateTime
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Otra instancia insertó la fila al mismo tiempo.
            db.ChangeTracker.Clear();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // El heartbeat nunca debe tumbar el planificador.
            logger.LogWarning(exception, "No se pudo persistir el heartbeat del planificador.");
        }
    }

    private static TimeZoneInfo ResolveZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException) when (timeZoneId == "America/Lima")
        {
            // Windows sin ICU no conoce los ids IANA.
            return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time");
        }
    }

    /// <summary>
    /// Una cancelación es esperada solo si el apagado ya fue solicitado y la excepción proviene de
    /// la cancelación (OperationCanceledException o la SqlException de SqlClient al abortar el
    /// comando). Un error SQL real durante el funcionamiento normal nunca cumple esta condición.
    /// </summary>
    internal static bool IsShutdownCancellation(Exception exception, CancellationToken stoppingToken)
    {
        if (!stoppingToken.IsCancellationRequested) return false;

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

    private sealed record SnapshotRow(
        int EndpointId,
        string Code,
        string Cron,
        string TimeZoneId,
        string RecoveryPolicy,
        DateTime? LastFiredAt);

    private sealed record FlowSnapshotRow(
        int FlowId,
        string Name,
        string Cron,
        string TimeZoneId,
        string RecoveryPolicy,
        DateTime? LastFiredAt);

    private sealed class ScheduleEntry(
        int endpointId,
        string code,
        string cron,
        string timeZoneId,
        string recoveryPolicy,
        DateTime lastFiredAt,
        CronExpression expression,
        TimeZoneInfo zone,
        DateTime? nextDueUtc,
        bool missed)
    {
        public int EndpointId { get; } = endpointId;
        public string Code { get; } = code;
        public string Cron { get; set; } = cron;
        public string TimeZoneId { get; set; } = timeZoneId;
        public string RecoveryPolicy { get; set; } = recoveryPolicy;
        public DateTime LastFiredAt { get; set; } = lastFiredAt;
        public CronExpression Expression { get; set; } = expression;
        public TimeZoneInfo Zone { get; set; } = zone;
        public DateTime? NextDueUtc { get; set; } = nextDueUtc;
        public bool Missed { get; set; } = missed;
    }

    private sealed class FlowScheduleEntry(
        int flowId,
        string name,
        string cron,
        string timeZoneId,
        string recoveryPolicy,
        DateTime lastFiredAt,
        CronExpression expression,
        TimeZoneInfo zone,
        DateTime? nextDueUtc,
        bool missed)
    {
        public int FlowId { get; } = flowId;
        public string Name { get; } = name;
        public string Cron { get; set; } = cron;
        public string TimeZoneId { get; set; } = timeZoneId;
        public string RecoveryPolicy { get; set; } = recoveryPolicy;
        public DateTime LastFiredAt { get; set; } = lastFiredAt;
        public CronExpression Expression { get; set; } = expression;
        public TimeZoneInfo Zone { get; set; } = zone;
        public DateTime? NextDueUtc { get; set; } = nextDueUtc;
        public bool Missed { get; set; } = missed;
    }
}
