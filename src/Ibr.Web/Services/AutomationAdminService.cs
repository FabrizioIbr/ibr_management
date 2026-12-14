using Cronos;
using Ibr.Application.Auth;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Web.Services;

/// <summary>
/// Administra los procesos del motor de conexiones para el centro de automatizaciones.
/// Reutiliza el planificador existente: no programa nada por su cuenta, solo administra la fila
/// de <c>IntegrationEndpoints</c> y calcula el estado efectivo para la UI.
/// </summary>
internal sealed class AutomationAdminService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IConfiguration configuration,
    TimeProvider clock,
    IEnumerable<IIntegrationJob>? jobs = null,
    IImpersonationWriteGuard? writeGuard = null,
    IntegrationSchedulerRuntime? runtime = null) : IAutomationAdminService
{
    private readonly IReadOnlyList<IIntegrationJob> _jobs = jobs?.ToList() ?? [];

    public async Task<AutomationOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var globalEnabled = IsGloballyEnabled();
        var heartbeat = await db.IntegrationSchedulerHeartbeats
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == 1, cancellationToken);

        var endpoints = await db.IntegrationEndpoints
            .AsNoTracking()
            .Include(endpoint => endpoint.Connection)
            .OrderBy(endpoint => endpoint.DisplayOrder)
            .ThenBy(endpoint => endpoint.Category)
            .ThenBy(endpoint => endpoint.Code)
            .ToListAsync(cancellationToken);

        var processes = new List<AutomationProcessDto>(endpoints.Count);
        var activeFlows = await db.IntegrationFlowSteps
            .AsNoTracking()
            .Where(step => step.IsEnabled
                           && step.Flow.IsEnabled
                           && step.Flow.AutoRunEnabled
                           && step.Flow.CronExpression != null)
            .Select(step => new
            {
                step.EndpointId,
                step.Flow.FlowId,
                step.Flow.Name,
                step.Flow.CronExpression,
                step.Flow.TimeZoneId
            })
            .ToListAsync(cancellationToken);
        var ownerByEndpoint = activeFlows
            .GroupBy(item => item.EndpointId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var flow = group.First();
                    return new FlowOwner(flow.FlowId, flow.Name, NextRun(flow.CronExpression, flow.TimeZoneId));
                });

        foreach (var endpoint in endpoints)
        {
            var lastRun = await LoadLastRunAsync(db, endpoint.EndpointId, cancellationToken);
            var dto = ToDto(endpoint, lastRun, ownerByEndpoint.GetValueOrDefault(endpoint.EndpointId));
            if (IsIndicatorsJob(endpoint.Code))
                dto = dto with { IndicatorSchedule = await BuildIndicatorScheduleAsync(db, cancellationToken) };
            processes.Add(dto);
        }

        var live = runtime?.GetSnapshot();
        // La liveness se verifica contra el estado en memoria de ESTE proceso. El heartbeat
        // persistido es "última actividad", no prueba de que el planificador esté operativo ahora.
        var alive = globalEnabled && live is { IsRunning: true, Loaded: true };

        return new AutomationOverviewDto(
            new SchedulerStatusDto(
                globalEnabled,
                alive,
                live?.LastCheckAt,
                live?.StartedAt,
                live?.InstanceId,
                heartbeat?.LastTickAt,
                heartbeat?.InstanceId,
                live?.NextDueAt,
                live?.LastJobAt,
                live?.ScheduledCount ?? 0,
                live?.LastError),
            processes);
    }

    public async Task<AutomationCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var jobItems = _jobs
            .GroupBy(job => $"{job.Provider}\u001f{job.Code}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Select(job => new AutomationJobDto(job.Provider, job.Code, job.SendsEmail, job.GeneratesAlerts))
            .OrderBy(job => job.Provider)
            .ThenBy(job => job.Code)
            .ToList();

        var connections = await db.IntegrationConnections
            .AsNoTracking()
            .OrderBy(connection => connection.ConnectionName)
            .Select(connection => new AutomationConnectionDto(
                connection.ConnectionId,
                connection.ConnectionName,
                connection.Provider,
                connection.IsEnabled))
            .ToListAsync(cancellationToken);

        var endpoints = await db.IntegrationEndpoints
            .AsNoTracking()
            .Select(endpoint => new AutomationEndpointKeyDto(endpoint.ConnectionId, endpoint.Code))
            .ToListAsync(cancellationToken);

        return new AutomationCatalogDto(jobItems, connections, endpoints);
    }

    public async Task<SaveAutomationResult> CreateAsync(
        AutomationCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var job = FindJob(request.Provider, request.Code);
        if (job is null)
        {
            return SaveAutomationResult.Fail(
                $"No existe un job registrado para el proveedor «{request.Provider}» y el código «{request.Code}».");
        }

        var cron = NormalizeCron(request.CronExpression);
        if (IsCacheRefreshCode(request.Code) && cron is not null)
        {
            return SaveAutomationResult.Fail("Actualizar caché general solo permite ejecución manual.");
        }
        if (cron is not null && !TryValidateCron(cron, out var cronError))
        {
            return SaveAutomationResult.Fail(cronError!);
        }

        if (!TryValidateMetadata(request.DisplayName, request.Description, request.Category, out var metadataError))
        {
            return SaveAutomationResult.Fail(metadataError!);
        }

        if (!TryValidateJson(request.SettingsJson, out var jsonError))
        {
            return SaveAutomationResult.Fail(jsonError!);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.IntegrationConnections
            .FirstOrDefaultAsync(item => item.ConnectionId == request.ConnectionId, cancellationToken);
        if (connection is null)
        {
            return SaveAutomationResult.Fail("La conexión seleccionada ya no existe.");
        }

        if (!string.Equals(connection.Provider, request.Provider, StringComparison.OrdinalIgnoreCase))
        {
            return SaveAutomationResult.Fail(
                $"La conexión «{connection.ConnectionName}» es de «{connection.Provider}» y no es compatible con «{request.Provider}».");
        }

        var duplicate = await db.IntegrationEndpoints
            .AsNoTracking()
            .AnyAsync(item => item.ConnectionId == request.ConnectionId
                              && item.Code == request.Code, cancellationToken);
        if (duplicate)
        {
            return SaveAutomationResult.Fail(
                $"Ya existe un proceso «{request.Code}» en la conexión «{connection.ConnectionName}».");
        }

        var communicationBlocked = job.SendsEmail && !CommunicationsEnabled;
        var now = clock.UtcStamp();
        var endpoint = new IntegrationEndpoint
        {
            ConnectionId = request.ConnectionId,
            Code = job.Code,
            Path = job.Code,
            CronExpression = cron,
            TimeZoneId = "America/Lima",
            IsEnabled = request.IsEnabled,
            // Un proceso nuevo nunca nace con automatización activa.
            AutoRunEnabled = false,
            AllowManualRun = !communicationBlocked && request.AllowManualRun,
            RecoveryPolicy = job.SendsEmail ? IntegrationRecoveryPolicy.None : IntegrationRecoveryPolicy.Latest,
            PageSize = Math.Clamp(request.PageSize, 1, 1000),
            Category = IntegrationEndpointCategory.Normalize(request.Category),
            DisplayOrder = Math.Clamp(request.DisplayOrder, 0, 100000),
            DisplayName = request.DisplayName.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            SettingsJson = string.IsNullOrWhiteSpace(request.SettingsJson) ? null : request.SettingsJson.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };

        db.IntegrationEndpoints.Add(endpoint);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return SaveAutomationResult.Fail("Ya existe un proceso con el mismo código en esa conexión.");
        }

        runtime?.NotifyConfigurationChanged();
        return SaveAutomationResult.Ok();
    }

    public async Task<AutomationProcessDto?> GetProcessAsync(int endpointId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var endpoint = await db.IntegrationEndpoints
            .AsNoTracking()
            .Include(item => item.Connection)
            .FirstOrDefaultAsync(item => item.EndpointId == endpointId, cancellationToken);
        if (endpoint is null) return null;

        var lastRun = await LoadLastRunAsync(db, endpointId, cancellationToken);
        var activeFlow = await db.IntegrationFlowSteps
            .AsNoTracking()
            .Where(step => step.EndpointId == endpointId
                           && step.IsEnabled
                           && step.Flow.IsEnabled
                           && step.Flow.AutoRunEnabled
                           && step.Flow.CronExpression != null)
            .Select(step => new
            {
                step.Flow.FlowId,
                step.Flow.Name,
                step.Flow.CronExpression,
                step.Flow.TimeZoneId
            })
            .FirstOrDefaultAsync(cancellationToken);
        var owner = activeFlow is null
            ? null
            : new FlowOwner(activeFlow.FlowId, activeFlow.Name, NextRun(activeFlow.CronExpression, activeFlow.TimeZoneId));
        var process = ToDto(endpoint, lastRun, owner);
        return IsIndicatorsJob(endpoint.Code)
            ? process with { IndicatorSchedule = await BuildIndicatorScheduleAsync(db, cancellationToken) }
            : process;
    }

    private static bool IsIndicatorsJob(string code) =>
        string.Equals(code, "indicators-snapshot", StringComparison.OrdinalIgnoreCase);

    /// <summary>Calendario gerencial: ciclo en curso y próxima apertura/cierre oficial.</summary>
    private async Task<AutomationIndicatorScheduleDto> BuildIndicatorScheduleAsync(
        IbrDbContext db,
        CancellationToken cancellationToken)
    {
        var today = clock.PeruToday();
        var manifests = await db.IndicatorCaptureManifests.AsNoTracking()
            .Where(x => x.VersionCalculo == 2)
            .Select(x => new
            {
                x.Anio,
                x.Mes,
                x.CicloHito,
                x.Finalizada,
                x.FechaReferencia,
                x.FechaCapturaUtc,
                x.FilasCapturadas,
                x.UniversoEsperado,
                x.Estado
            })
            .ToListAsync(cancellationToken);

        var aperturas = manifests
            .Where(x => x.CicloHito == "apertura" && x.Finalizada)
            .Select(x => ((int)x.Anio, (int)x.Mes))
            .ToHashSet();
        var cierres = manifests
            .Where(x => x.CicloHito == "cierre" && x.Finalizada)
            .Select(x => ((int)x.Anio, (int)x.Mes))
            .ToHashSet();

        var active = manifests
            .Where(x => x.CicloHito == "apertura" && x.Finalizada && !cierres.Contains((x.Anio, x.Mes)))
            .OrderByDescending(x => x.Anio)
            .ThenByDescending(x => x.Mes)
            .FirstOrDefault();

        string? activeCycle = null;
        string? activeHorizon = null;
        if (active is not null)
        {
            var start = new DateOnly(active.Anio, active.Mes, 1);
            activeCycle = IndicatorCycleCalendar.Etiqueta(start);
            activeHorizon = $"{start:dd/MM/yyyy} – {IndicatorCycleCalendar.FinHorizonte(start):dd/MM/yyyy}";
        }

        DateOnly? nextDate = null;
        string? nextLabel = null;
        string? nextCycle = null;
        string? nextHorizon = null;
        var nextIsClose = false;

        var firstCycle = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        for (var offset = 0; offset <= 4; offset++)
        {
            var start = firstCycle.AddMonths(offset);
            var key = (start.Year, start.Month);

            var apertura = IndicatorCycleCalendar.FechaApertura(start);
            if (apertura >= today && !aperturas.Contains(key)
                && (nextDate is null || apertura < nextDate))
            {
                nextDate = apertura;
                nextLabel = "Apertura de ciclo";
                nextCycle = IndicatorCycleCalendar.Etiqueta(start);
                nextHorizon = $"{start:dd/MM/yyyy} – {IndicatorCycleCalendar.FinHorizonte(start):dd/MM/yyyy}";
                nextIsClose = false;
            }

            var cierre = IndicatorCycleCalendar.FechaCierre(start);
            if (cierre >= today && aperturas.Contains(key) && !cierres.Contains(key)
                && (nextDate is null || cierre < nextDate))
            {
                nextDate = cierre;
                nextLabel = "Cierre de ciclo";
                nextCycle = IndicatorCycleCalendar.Etiqueta(start);
                nextHorizon = $"{start:dd/MM/yyyy} – {IndicatorCycleCalendar.FinHorizonte(start):dd/MM/yyyy}";
                nextIsClose = true;
            }
        }

        var last = manifests
            .Where(x => x.Finalizada)
            .OrderByDescending(x => x.FechaCapturaUtc)
            .FirstOrDefault();
        string? lastLabel = null, lastResult = null, lastState = null;
        if (last is not null)
        {
            var start = new DateOnly(last.Anio, last.Mes, 1);
            lastLabel = $"{last.CicloHito} · {IndicatorCycleCalendar.Etiqueta(start)}";
            lastResult = $"{last.FilasCapturadas}/{last.UniversoEsperado} colaboradores";
            lastState = last.Estado;
        }

        return new AutomationIndicatorScheduleDto(
            activeCycle,
            activeHorizon,
            nextDate,
            nextLabel,
            nextCycle,
            nextHorizon,
            nextIsClose,
            lastLabel,
            lastResult,
            lastState);
    }

    public async Task<IReadOnlyList<AutomationRunDto>> GetRunsAsync(
        int endpointId,
        int take = 100,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.IntegrationRuns
            .AsNoTracking()
            .Where(run => run.EndpointId == endpointId);
        if (fromUtc is not null) query = query.Where(run => run.StartedAt >= fromUtc);
        if (toUtc is not null) query = query.Where(run => run.StartedAt < toUtc);

        return await query
            .OrderByDescending(run => run.StartedAt)
            .Take(Math.Clamp(take, 1, 2000))
            .Select(run => new AutomationRunDto(
                run.RunId,
                run.EndpointId,
                run.TriggerType,
                run.TriggeredByUserId,
                run.Status,
                run.StartedAt,
                run.FinishedAt,
                run.Fetched,
                run.Inserted,
                run.Updated,
                run.Unchanged,
                run.Missing,
                run.Failed,
                run.ErrorMessage))
            .ToListAsync(cancellationToken);
    }

    public async Task<SaveAutomationResult> UpdateAsync(
        int endpointId,
        AutomationEndpointUpdate update,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        var cron = NormalizeCron(update.CronExpression);
        if (cron is not null && !TryValidateCron(cron, out var cronError))
        {
            return SaveAutomationResult.Fail(cronError!);
        }

        if (!TryValidateMetadata(update.DisplayName, update.Description, update.Category, out var metadataError))
        {
            return SaveAutomationResult.Fail(metadataError!);
        }

        if (!TryValidateJson(update.SettingsJson, out var jsonError))
        {
            return SaveAutomationResult.Fail(jsonError!);
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var endpoint = await db.IntegrationEndpoints
            .Include(item => item.Connection)
            .FirstOrDefaultAsync(item => item.EndpointId == endpointId, cancellationToken);
        if (endpoint is null) return SaveAutomationResult.Fail("El proceso ya no existe. Recarga la lista.");

        if (IsCacheRefreshCode(endpoint.Code) && (NormalizeCron(update.CronExpression) is not null || update.AutoRunEnabled))
        {
            return SaveAutomationResult.Fail("Actualizar caché general solo permite ejecución manual.");
        }

        var job = FindJob(endpoint.Connection.Provider, endpoint.Code);
        var communicationBlocked = job?.SendsEmail == true && !CommunicationsEnabled;
        var autoRun = update.AutoRunEnabled && cron is not null && !communicationBlocked;
        if (autoRun && await EndpointInActiveFlowAsync(db, endpointId, cancellationToken) is { } flowName)
        {
            return SaveAutomationResult.Fail(
                $"El proceso pertenece al flujo automático «{flowName}». " +
                "Desactiva la automatización del flujo antes de programarlo individualmente.");
        }
        var allowManual = update.AllowManualRun && !communicationBlocked;

        var wasActive = endpoint.IsEnabled && endpoint.AutoRunEnabled;
        var wasCron = endpoint.CronExpression;

        endpoint.CronExpression = cron;
        endpoint.IsEnabled = update.IsEnabled;
        endpoint.AutoRunEnabled = autoRun;
        endpoint.AllowManualRun = allowManual;
        endpoint.PageSize = Math.Clamp(update.PageSize, 1, 1000);
        endpoint.Category = IntegrationEndpointCategory.Normalize(update.Category);
        endpoint.DisplayOrder = Math.Clamp(update.DisplayOrder, 0, 100000);
        endpoint.DisplayName = update.DisplayName.Trim();
        endpoint.Description = string.IsNullOrWhiteSpace(update.Description) ? null : update.Description.Trim();
        endpoint.SettingsJson = string.IsNullOrWhiteSpace(update.SettingsJson) ? null : update.SettingsJson.Trim();
        endpoint.UpdatedAt = clock.UtcStamp();

        // Reactivación intencional (proceso o automatización): la referencia de ocurrencias se

        // mueve a ahora para no recuperar las ejecuciones del periodo en pausa.
        var willBeActive = endpoint.IsEnabled && endpoint.AutoRunEnabled;
        var cronChanged = !string.Equals(wasCron, cron, StringComparison.Ordinal);
        if ((willBeActive && !wasActive) || (cronChanged && cron is not null))
        {
            endpoint.LastFiredAt = clock.UtcStamp();
        }

        await db.SaveChangesAsync(cancellationToken);
        runtime?.NotifyConfigurationChanged();
        return SaveAutomationResult.Ok();
    }

    public async Task<SaveAutomationResult> SetAutoRunAsync(
        int endpointId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var endpoint = await db.IntegrationEndpoints
            .Include(item => item.Connection)
            .FirstOrDefaultAsync(item => item.EndpointId == endpointId, cancellationToken);
        if (endpoint is null) return SaveAutomationResult.Fail("El proceso ya no existe. Recarga la lista.");

        if (IsCacheRefreshCode(endpoint.Code) && enabled)
        {
            return SaveAutomationResult.Fail("Actualizar caché general solo permite ejecución manual.");
        }

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(endpoint.CronExpression))
            {
                return SaveAutomationResult.Fail(
                    "Configura una programación antes de activar la ejecución automática.");
            }

            if (await EndpointInActiveFlowAsync(db, endpointId, cancellationToken) is { } flowName)
            {
                return SaveAutomationResult.Fail(
                    $"El proceso pertenece al flujo automático «{flowName}». " +
                    "Desactiva la automatización del flujo antes de programarlo individualmente.");
            }

            var job = FindJob(endpoint.Connection.Provider, endpoint.Code);
            if (job?.SendsEmail == true && !CommunicationsEnabled)
            {
                return SaveAutomationResult.Fail(
                    "Las comunicaciones automáticas están bloqueadas por configuración. " +
                    "Un administrador debe habilitar el envío antes de activar este proceso.");
            }

            // Solo una reactivación real mueve la referencia: un doble clic con el flag ya
            // encendido no debe saltarse la próxima ocurrencia.
            if (!endpoint.AutoRunEnabled)
            {
                endpoint.LastFiredAt = clock.UtcStamp();
            }
        }

        endpoint.AutoRunEnabled = enabled;
        endpoint.UpdatedAt = clock.UtcStamp();
        await db.SaveChangesAsync(cancellationToken);
        runtime?.NotifyConfigurationChanged();
        return SaveAutomationResult.Ok();
    }

    public void RequestSchedulerReload() => runtime?.NotifyConfigurationChanged();

    /// <summary>
    /// Un proceso no puede tener automatización individual si pertenece a un flujo automático activo:
    /// evita la doble programación entre el endpoint y la orquestación.
    /// </summary>
    private static async Task<string?> EndpointInActiveFlowAsync(
        IbrDbContext db,
        int endpointId,
        CancellationToken cancellationToken) =>
        await db.IntegrationFlowSteps
            .AsNoTracking()
            .Where(step => step.EndpointId == endpointId
                           && step.IsEnabled
                           && step.Flow.IsEnabled
                           && step.Flow.AutoRunEnabled
                           && step.Flow.CronExpression != null)
            .Select(step => step.Flow.Name)
            .FirstOrDefaultAsync(cancellationToken);

    private bool IsGloballyEnabled() =>
        configuration.GetValue("BackgroundServices:IntegrationScheduler:Enabled", true);

    private bool CommunicationsEnabled =>
        configuration.GetValue("VacationAlerts:EnvioHabilitado", false);

    private IIntegrationJob? FindJob(string provider, string code) =>
        _jobs.FirstOrDefault(job =>
            string.Equals(job.Provider, provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(job.Code, code, StringComparison.OrdinalIgnoreCase));

    private AutomationProcessDto ToDto(
        IntegrationEndpoint endpoint,
        AutomationRunDto? lastRun,
        FlowOwner? owner = null)
    {
        var job = FindJob(endpoint.Connection?.Provider ?? string.Empty, endpoint.Code);
        var individualNextRun = endpoint.AutoRunEnabled
            ? NextRun(endpoint.CronExpression, endpoint.TimeZoneId)
            : null;
        var scheduleSource = owner is not null
            ? AutomationScheduleSource.Flow
            : endpoint.AutoRunEnabled && !string.IsNullOrWhiteSpace(endpoint.CronExpression)
                ? AutomationScheduleSource.Individual
                : AutomationScheduleSource.Manual;
        var effectiveNextRun = owner?.NextRunAt ?? individualNextRun;
        var duration = lastRun?.StartedAt is { } started && lastRun.FinishedAt is { } finished
            ? (long?)(finished - started).TotalMilliseconds
            : null;

        return new AutomationProcessDto(
            endpoint.EndpointId,
            endpoint.Code,
            endpoint.Connection?.ConnectionName ?? string.Empty,
            endpoint.Connection?.Provider ?? string.Empty,
            endpoint.Path,
            endpoint.IsEnabled,
            endpoint.AutoRunEnabled,
            endpoint.AllowManualRun,
            endpoint.CronExpression,
            endpoint.TimeZoneId,
            endpoint.RecoveryPolicy,
            endpoint.LastFiredAt,
            individualNextRun,
            EffectiveState(endpoint, lastRun, owner),
            lastRun,
            endpoint.SettingsJson,
            endpoint.PageSize,
            IntegrationEndpointCategory.Normalize(endpoint.Category),
            endpoint.DisplayOrder,
            endpoint.DisplayName,
            endpoint.Description,
            job?.SendsEmail ?? false,
            job?.GeneratesAlerts ?? false,
            duration,
            InActiveFlow: owner is not null,
            ActiveFlowName: owner?.Name,
            EffectiveScheduleSource: scheduleSource,
            FlowOwnerId: owner?.FlowId,
            EffectiveNextRunAt: effectiveNextRun);
    }

    private static string EffectiveState(
        IntegrationEndpoint endpoint,
        AutomationRunDto? lastRun,
        FlowOwner? owner)
    {
        if (!endpoint.IsEnabled) return AutomationEffectiveState.ProcessDisabled;
        if (endpoint.Connection is { IsEnabled: false }) return AutomationEffectiveState.ConnectionDisabled;
        if (lastRun?.Status == IntegrationRunStatus.Running) return AutomationEffectiveState.Running;
        if (owner is not null) return AutomationEffectiveState.Orchestrated;
        if (string.IsNullOrWhiteSpace(endpoint.CronExpression)) return AutomationEffectiveState.ManualOnly;
        return endpoint.AutoRunEnabled ? AutomationEffectiveState.Automatic : AutomationEffectiveState.Paused;
    }

    /// <summary>Flujo automático activo que controla la programación de un endpoint.</summary>
    private sealed record FlowOwner(int FlowId, string Name, DateTime? NextRunAt);

    private DateTime? NextRun(string? cron, string timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(cron)) return null;

        try
        {
            var expression = ParseCron(cron);
            var zone = ResolveZone(timeZoneId);
            return expression.GetNextOccurrence(clock.GetUtcNow(), zone, inclusive: false)?.UtcDateTime;
        }
        catch (Exception exception) when (exception is CronFormatException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    private static async Task<AutomationRunDto?> LoadLastRunAsync(
        IbrDbContext db,
        int endpointId,
        CancellationToken cancellationToken) =>
        await db.IntegrationRuns
            .AsNoTracking()
            .Where(run => run.EndpointId == endpointId)
            .OrderByDescending(run => run.StartedAt)
            .Select(run => new AutomationRunDto(
                run.RunId,
                run.EndpointId,
                run.TriggerType,
                run.TriggeredByUserId,
                run.Status,
                run.StartedAt,
                run.FinishedAt,
                run.Fetched,
                run.Inserted,
                run.Updated,
                run.Unchanged,
                run.Missing,
                run.Failed,
                run.ErrorMessage))
            .FirstOrDefaultAsync(cancellationToken);

    private static string? NormalizeCron(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsCacheRefreshCode(string code) =>
        string.Equals(code, "cache-refresh", StringComparison.OrdinalIgnoreCase);

    private static bool TryValidateMetadata(
        string? displayName,
        string? description,
        string? category,
        out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(displayName))
        {
            error = "El nombre visible es obligatorio.";
            return false;
        }

        if (displayName.Trim().Length > 150)
        {
            error = "El nombre visible admite como máximo 150 caracteres.";
            return false;
        }

        if (description is { Length: > 500 })
        {
            error = "La descripción admite como máximo 500 caracteres.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(category)
            && !IntegrationEndpointCategory.All.Contains(category.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            error = $"La categoría debe ser una de: {string.Join(", ", IntegrationEndpointCategory.All)}.";
            return false;
        }

        return true;
    }

    private static bool TryValidateJson(string? value, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(value)) return true;

        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(value);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            error = "«Opciones avanzadas (JSON)» no es un JSON válido.";
            return false;
        }
    }

    private static bool TryValidateCron(string cron, out string? error)
    {
        error = null;
        try
        {
            ParseCron(cron);
            return true;
        }
        catch (CronFormatException exception)
        {
            error = $"El cron no es válido: {exception.Message}.";
            return false;
        }
    }

    private static CronExpression ParseCron(string cron) =>
        CronExpression.Parse(cron.Trim(),
            cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5
                ? CronFormat.IncludeSeconds
                : CronFormat.Standard);

    private static TimeZoneInfo ResolveZone(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            if (string.Equals(timeZoneId, "America/Lima", StringComparison.OrdinalIgnoreCase))
            {
                return PeruTime.Zone;
            }

            throw;
        }
    }

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

}
