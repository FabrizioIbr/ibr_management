using Cronos;
using Ibr.Application.Auth;
using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Web.Services;

/// <summary>
/// Administración de flujos de orquestación. Reutiliza el guard de escritura y el planificador
/// existentes; valida integridad y conflictos antes de persistir y delega la ejecución al runner.
/// </summary>
internal sealed class FlowAutomationAdminService(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IIntegrationFlowRunner flowRunner,
    TimeProvider clock,
    IImpersonationWriteGuard? writeGuard = null,
    IntegrationSchedulerRuntime? runtime = null) : IFlowAutomationAdminService
{
    public async Task<AutomationFlowOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var flows = await LoadFlowsAsync(db, cancellationToken);
        var items = new List<AutomationFlowDto>(flows.Count);
        foreach (var flow in flows)
        {
            var lastRun = await LoadLastRunAsync(db, flow.FlowId, includeSteps: true, cancellationToken);
            items.Add(ToDto(flow, lastRun));
        }

        return new AutomationFlowOverviewDto(items);
    }

    public async Task<AutomationFlowDto?> GetFlowAsync(int flowId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var flow = await db.IntegrationFlows
            .AsNoTracking()
            .Include(item => item.Steps)
                .ThenInclude(step => step.Endpoint)
                    .ThenInclude(endpoint => endpoint.Connection)
            .FirstOrDefaultAsync(item => item.FlowId == flowId, cancellationToken);
        if (flow is null) return null;

        var lastRun = await LoadLastRunAsync(db, flowId, includeSteps: true, cancellationToken);
        return ToDto(flow, lastRun);
    }

    public async Task<AutomationFlowCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);

        var endpoints = await db.IntegrationEndpoints
            .AsNoTracking()
            .Include(endpoint => endpoint.Connection)
            .OrderBy(endpoint => endpoint.DisplayOrder)
            .ThenBy(endpoint => endpoint.Code)
            .ToListAsync(cancellationToken);

        var activeMembers = await db.IntegrationFlowSteps
            .AsNoTracking()
            .Where(step => step.Flow.IsEnabled
                           && step.Flow.AutoRunEnabled
                           && step.Flow.CronExpression != null)
            .Select(step => new { step.EndpointId, step.Flow.Name })
            .ToListAsync(cancellationToken);
        var activeByEndpoint = activeMembers
            .GroupBy(item => item.EndpointId)
            .ToDictionary(group => group.Key, group => group.First().Name);

        var items = endpoints.Select(endpoint => new AutomationFlowEndpointDto(
            endpoint.EndpointId,
            endpoint.Code,
            endpoint.DisplayName ?? endpoint.Code,
            endpoint.Connection?.Provider ?? string.Empty,
            endpoint.Connection?.ConnectionName ?? string.Empty,
            endpoint.IsEnabled,
            endpoint.AutoRunEnabled,
            endpoint.AllowManualRun,
            activeByEndpoint.ContainsKey(endpoint.EndpointId),
            activeByEndpoint.GetValueOrDefault(endpoint.EndpointId))).ToList();

        return new AutomationFlowCatalogDto(items);
    }

    public async Task<SaveAutomationFlowResult> CreateAsync(
        CreateAutomationFlowRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        if (ValidateFields(request.Name, request.Description, request.CronExpression, request.TimeZoneId,
                request.RecoveryPolicy, request.FailurePolicy, request.DefaultContinuationCondition,
                request.MaxRetries, request.RetryDelaySeconds, request.TimeoutSeconds,
                request.AutoRunEnabled) is { } fieldError)
        {
            return SaveAutomationFlowResult.Fail(fieldError);
        }

        if (ValidateSteps(request.Steps) is { } stepError)
        {
            return SaveAutomationFlowResult.Fail(stepError);
        }

        try
        {
            var flowId = await InTransactionAsync(async db =>
            {
                if (await ValidateEndpointsAndConflictsAsync(
                        db, currentFlowId: null, request.IsEnabled && request.AutoRunEnabled,
                        request.Steps.Select(step => step.EndpointId).Distinct().ToArray(),
                        request.Steps.Where(step => step.IsEnabled).Select(step => step.EndpointId).Distinct().ToArray(),
                        cancellationToken)
                    is { } conflictError)
                {
                    throw new InvalidOperationException(conflictError);
                }

                var now = clock.UtcStamp();
                var flow = new IntegrationFlow
                {
                    Name = request.Name.Trim(),
                    Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                    IsEnabled = request.IsEnabled,
                    AutoRunEnabled = request.AutoRunEnabled,
                    AllowManualRun = request.AllowManualRun,
                    CronExpression = NormalizeCron(request.CronExpression),
                    TimeZoneId = request.TimeZoneId.Trim(),
                    RecoveryPolicy = IntegrationRecoveryPolicy.All.Contains(request.RecoveryPolicy, StringComparer.OrdinalIgnoreCase)
                        ? request.RecoveryPolicy
                        : IntegrationRecoveryPolicy.Latest,
                    FailurePolicy = IntegrationFlowFailurePolicy.Normalize(request.FailurePolicy),
                    DefaultContinuationCondition = IntegrationFlowContinuationCondition.Normalize(request.DefaultContinuationCondition),
                    MaxRetries = request.MaxRetries,
                    RetryDelaySeconds = request.RetryDelaySeconds,
                    TimeoutSeconds = request.TimeoutSeconds,
                    LastFiredAt = request.IsEnabled && request.AutoRunEnabled ? now : null,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                db.IntegrationFlows.Add(flow);
                await db.SaveChangesAsync(cancellationToken);

                var byOrder = new Dictionary<int, IntegrationFlowStep>();
                foreach (var input in request.Steps.OrderBy(step => step.StepOrder))
                {
                    var step = new IntegrationFlowStep
                    {
                        FlowId = flow.FlowId,
                        EndpointId = input.EndpointId,
                        StepOrder = input.StepOrder,
                        IsEnabled = input.IsEnabled,
                        ContinuationCondition = NormalizeCondition(input.ContinuationCondition),
                        MaxRetries = input.MaxRetries,
                        RetryDelaySeconds = input.RetryDelaySeconds,
                        TimeoutSeconds = input.TimeoutSeconds,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    db.IntegrationFlowSteps.Add(step);
                    byOrder[step.StepOrder] = step;
                }

                await db.SaveChangesAsync(cancellationToken);
                await ApplyDependenciesAsync(db, flow.FlowId, byOrder, request.Steps, now, cancellationToken);

                if (flow.IsEnabled && flow.AutoRunEnabled && flow.CronExpression is not null)
                {
                    var enabledEndpointIds = request.Steps
                        .Where(step => step.IsEnabled)
                        .Select(step => step.EndpointId)
                        .Distinct()
                        .ToArray();
                    await SuspendIndividualSchedulingAsync(db, enabledEndpointIds, now, cancellationToken);
                }

                return flow.FlowId;
            }, cancellationToken);

            runtime?.NotifyConfigurationChanged();
            return SaveAutomationFlowResult.Ok(flowId);
        }
        catch (InvalidOperationException exception)
        {
            return SaveAutomationFlowResult.Fail(exception.Message);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return SaveAutomationFlowResult.Fail("Ya existe un flujo con el mismo nombre.");
        }
    }

    public async Task<SaveAutomationFlowResult> UpdateAsync(
        int flowId,
        UpdateAutomationFlowRequest request,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        if (ValidateFields(request.Name, request.Description, request.CronExpression, request.TimeZoneId,
                request.RecoveryPolicy, request.FailurePolicy, request.DefaultContinuationCondition,
                request.MaxRetries, request.RetryDelaySeconds, request.TimeoutSeconds,
                request.AutoRunEnabled) is { } fieldError)
        {
            return SaveAutomationFlowResult.Fail(fieldError);
        }

        if (ValidateSteps(request.Steps) is { } stepError)
        {
            return SaveAutomationFlowResult.Fail(stepError);
        }

        try
        {
            await InTransactionAsync(async db =>
            {
                var flow = await db.IntegrationFlows
                    .Include(item => item.Steps)
                    .FirstOrDefaultAsync(item => item.FlowId == flowId, cancellationToken)
                    ?? throw new InvalidOperationException("El flujo ya no existe. Recarga la lista.");

                if (await HasRunningRunAsync(db, flowId, cancellationToken))
                {
                    throw new InvalidOperationException("El flujo tiene una ejecución en curso; espera a que termine para modificarlo.");
                }

                var inputIds = request.Steps
                    .Where(step => step.FlowStepId is not null)
                    .Select(step => step.FlowStepId!.Value)
                    .ToArray();
                if (inputIds.Distinct().Count() != inputIds.Length)
                {
                    throw new InvalidOperationException("Hay pasos repetidos en la solicitud.");
                }

                if (inputIds.Any(id => flow.Steps.All(step => step.FlowStepId != id)))
                {
                    throw new InvalidOperationException("Uno de los pasos indicados no pertenece al flujo.");
                }

                if (await ValidateEndpointsAndConflictsAsync(
                        db, flowId, request.IsEnabled && request.AutoRunEnabled,
                        request.Steps.Select(step => step.EndpointId).Distinct().ToArray(),
                        request.Steps.Where(step => step.IsEnabled).Select(step => step.EndpointId).Distinct().ToArray(),
                        cancellationToken)
                    is { } conflictError)
                {
                    throw new InvalidOperationException(conflictError);
                }

                var now = clock.UtcStamp();
                var wasActive = flow.IsEnabled && flow.AutoRunEnabled;
                var previousCron = flow.CronExpression;

                flow.Name = request.Name.Trim();
                flow.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
                flow.IsEnabled = request.IsEnabled;
                flow.AutoRunEnabled = request.AutoRunEnabled;
                flow.AllowManualRun = request.AllowManualRun;
                flow.CronExpression = NormalizeCron(request.CronExpression);
                flow.TimeZoneId = request.TimeZoneId.Trim();
                flow.RecoveryPolicy = IntegrationRecoveryPolicy.All.Contains(request.RecoveryPolicy, StringComparer.OrdinalIgnoreCase)
                    ? request.RecoveryPolicy
                    : IntegrationRecoveryPolicy.Latest;
                flow.FailurePolicy = IntegrationFlowFailurePolicy.Normalize(request.FailurePolicy);
                flow.DefaultContinuationCondition = IntegrationFlowContinuationCondition.Normalize(request.DefaultContinuationCondition);
                flow.MaxRetries = request.MaxRetries;
                flow.RetryDelaySeconds = request.RetryDelaySeconds;
                flow.TimeoutSeconds = request.TimeoutSeconds;
                flow.UpdatedAt = now;

                foreach (var step in flow.Steps)
                {
                    step.DependsOnStepId = null;
                    step.DependsOnFlowId = null;
                }

                var keptIds = inputIds.ToHashSet();
                var removedIds = flow.Steps
                    .Where(step => !keptIds.Contains(step.FlowStepId))
                    .Select(step => step.FlowStepId)
                    .ToArray();
                if (removedIds.Length > 0)
                {
                    // El historial conserva la corrida; solo se desvincula del paso eliminado.
                    await db.IntegrationFlowRunSteps
                        .Where(step => step.FlowStepId != null && removedIds.Contains(step.FlowStepId.Value))
                        .ExecuteUpdateAsync(
                            setters => setters.SetProperty(step => step.FlowStepId, (int?)null),
                            cancellationToken);
                }

                db.IntegrationFlowSteps.RemoveRange(flow.Steps.Where(step => !keptIds.Contains(step.FlowStepId)));

                var byOrder = new Dictionary<int, IntegrationFlowStep>();
                foreach (var input in request.Steps.OrderBy(step => step.StepOrder))
                {
                    IntegrationFlowStep step;
                    if (input.FlowStepId is int existingId)
                    {
                        step = flow.Steps.First(item => item.FlowStepId == existingId);
                        step.EndpointId = input.EndpointId;
                        step.StepOrder = input.StepOrder;
                        step.IsEnabled = input.IsEnabled;
                        step.ContinuationCondition = NormalizeCondition(input.ContinuationCondition);
                        step.MaxRetries = input.MaxRetries;
                        step.RetryDelaySeconds = input.RetryDelaySeconds;
                        step.TimeoutSeconds = input.TimeoutSeconds;
                        step.UpdatedAt = now;
                    }
                    else
                    {
                        step = new IntegrationFlowStep
                        {
                            FlowId = flow.FlowId,
                            EndpointId = input.EndpointId,
                            StepOrder = input.StepOrder,
                            IsEnabled = input.IsEnabled,
                            ContinuationCondition = NormalizeCondition(input.ContinuationCondition),
                            MaxRetries = input.MaxRetries,
                            RetryDelaySeconds = input.RetryDelaySeconds,
                            TimeoutSeconds = input.TimeoutSeconds,
                            CreatedAt = now,
                            UpdatedAt = now
                        };
                        db.IntegrationFlowSteps.Add(step);
                    }

                    byOrder[step.StepOrder] = step;
                }

                await db.SaveChangesAsync(cancellationToken);
                await ApplyDependenciesAsync(db, flow.FlowId, byOrder, request.Steps, now, cancellationToken);

                var willBeActive = flow.IsEnabled && flow.AutoRunEnabled;
                var cronChanged = !string.Equals(previousCron, flow.CronExpression, StringComparison.Ordinal);
                if ((willBeActive && !wasActive) || (cronChanged && flow.CronExpression is not null))
                {
                    flow.LastFiredAt = now;
                }

                if (willBeActive)
                {
                    // Cubre también pasos nuevos o pasados de deshabilitado a habilitado.
                    var enabledEndpointIds = request.Steps
                        .Where(step => step.IsEnabled)
                        .Select(step => step.EndpointId)
                        .Distinct()
                        .ToArray();
                    await SuspendIndividualSchedulingAsync(db, enabledEndpointIds, now, cancellationToken);
                }

                await db.SaveChangesAsync(cancellationToken);
                return flowId;
            }, cancellationToken);

            runtime?.NotifyConfigurationChanged();
            return SaveAutomationFlowResult.Ok(flowId);
        }
        catch (InvalidOperationException exception)
        {
            return SaveAutomationFlowResult.Fail(exception.Message);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return SaveAutomationFlowResult.Fail("Ya existe un flujo con el mismo nombre o los pasos entran en conflicto.");
        }
    }

    public async Task<SaveAutomationFlowResult> SetEnabledAsync(
        int flowId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var flow = await db.IntegrationFlows
            .Include(item => item.Steps)
            .FirstOrDefaultAsync(item => item.FlowId == flowId, cancellationToken);
        if (flow is null) return SaveAutomationFlowResult.Fail("El flujo ya no existe. Recarga la lista.");
        if (flow.IsEnabled == enabled) return SaveAutomationFlowResult.Ok(flowId);

        if (await HasRunningRunAsync(db, flowId, cancellationToken))
        {
            return SaveAutomationFlowResult.Fail("El flujo tiene una ejecución en curso; espera a que termine para habilitarlo o deshabilitarlo.");
        }

        if (enabled
            && flow.AutoRunEnabled
            && !string.IsNullOrWhiteSpace(flow.CronExpression)
            && await ValidateEndpointsAndConflictsAsync(
                db, flowId, willBeActive: true,
                flow.Steps.Select(step => step.EndpointId).ToArray(),
                flow.Steps.Where(step => step.IsEnabled).Select(step => step.EndpointId).ToArray(),
                cancellationToken) is { } conflictError)
        {
            return SaveAutomationFlowResult.Fail(conflictError);
        }

        flow.IsEnabled = enabled;
        flow.UpdatedAt = clock.UtcStamp();

        if (enabled && flow.AutoRunEnabled && !string.IsNullOrWhiteSpace(flow.CronExpression))
        {
            var enabledEndpointIds = flow.Steps
                .Where(step => step.IsEnabled)
                .Select(step => step.EndpointId)
                .Distinct()
                .ToArray();
            await SuspendIndividualSchedulingAsync(db, enabledEndpointIds, flow.UpdatedAt.Value, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        runtime?.NotifyConfigurationChanged();
        return SaveAutomationFlowResult.Ok(flowId);
    }

    public async Task<SaveAutomationFlowResult> SetAutoRunAsync(
        int flowId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (writeGuard is not null) await writeGuard.EnsureCanWriteAsync(cancellationToken);

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var flow = await db.IntegrationFlows
            .Include(item => item.Steps)
            .FirstOrDefaultAsync(item => item.FlowId == flowId, cancellationToken);
        if (flow is null) return SaveAutomationFlowResult.Fail("El flujo ya no existe. Recarga la lista.");
        if (flow.AutoRunEnabled == enabled) return SaveAutomationFlowResult.Ok(flowId);

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(flow.CronExpression))
            {
                return SaveAutomationFlowResult.Fail("Configura una programación antes de activar la ejecución automática.");
            }

            if (await ValidateEndpointsAndConflictsAsync(
                    db, flowId, willBeActive: true,
                    flow.Steps.Select(step => step.EndpointId).ToArray(),
                    flow.Steps.Where(step => step.IsEnabled).Select(step => step.EndpointId).ToArray(),
                    cancellationToken) is { } conflictError)
            {
                return SaveAutomationFlowResult.Fail(conflictError);
            }
        }

        if (enabled && !flow.AutoRunEnabled)
        {
            flow.LastFiredAt = clock.UtcStamp();
        }

        flow.AutoRunEnabled = enabled;
        flow.UpdatedAt = clock.UtcStamp();

        if (enabled && flow.IsEnabled && !string.IsNullOrWhiteSpace(flow.CronExpression))
        {
            var enabledEndpointIds = flow.Steps
                .Where(step => step.IsEnabled)
                .Select(step => step.EndpointId)
                .Distinct()
                .ToArray();
            await SuspendIndividualSchedulingAsync(db, enabledEndpointIds, flow.UpdatedAt.Value, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        runtime?.NotifyConfigurationChanged();
        return SaveAutomationFlowResult.Ok(flowId);
    }

    public async Task<SaveAutomationFlowResult> RunManualAsync(
        int flowId,
        int? triggeredByUserId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var flow = await db.IntegrationFlows
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.FlowId == flowId, cancellationToken);
        if (flow is null) return SaveAutomationFlowResult.Fail("El flujo ya no existe. Recarga la lista.");
        if (!flow.IsEnabled) return SaveAutomationFlowResult.Fail("El flujo está deshabilitado.");
        if (!flow.AllowManualRun) return SaveAutomationFlowResult.Fail("El flujo no permite ejecución manual.");

        if (await HasRunningRunAsync(db, flowId, cancellationToken))
        {
            return SaveAutomationFlowResult.Fail("El flujo ya tiene una ejecución en curso; espera a que termine.");
        }

        try
        {
            var summary = await flowRunner.RunAsync(
                flowId, IntegrationTrigger.Manual, triggeredByUserId, cancellationToken);
            return SaveAutomationFlowResult.Ok(summary.FlowRunId);
        }
        catch (InvalidOperationException exception)
        {
            return SaveAutomationFlowResult.Fail(exception.Message);
        }
    }

    public async Task<IReadOnlyList<AutomationFlowRunDto>> GetRunsAsync(
        int flowId,
        int take = 50,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = db.IntegrationFlowRuns
            .AsNoTracking()
            .Where(run => run.FlowId == flowId);
        if (fromUtc is not null) query = query.Where(run => run.StartedAt >= fromUtc);
        if (toUtc is not null) query = query.Where(run => run.StartedAt < toUtc);

        var runs = await query
            .OrderByDescending(run => run.StartedAt)
            .Take(Math.Clamp(take, 1, 2000))
            .ToListAsync(cancellationToken);

        return runs.Select(run => ToRunDto(run, steps: null)).ToList();
    }

    public async Task<AutomationFlowRunDto?> GetRunAsync(int flowRunId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var run = await db.IntegrationFlowRuns
            .AsNoTracking()
            .Include(item => item.Steps)
            .FirstOrDefaultAsync(item => item.FlowRunId == flowRunId, cancellationToken);
        return run is null ? null : ToRunDto(run, run.Steps.OrderBy(step => step.StepOrder).ThenBy(step => step.Attempt).ToList());
    }

    private static async Task<List<IntegrationFlow>> LoadFlowsAsync(
        IbrDbContext db,
        CancellationToken cancellationToken) =>
        await db.IntegrationFlows
            .AsNoTracking()
            .Include(flow => flow.Steps)
                .ThenInclude(step => step.Endpoint)
                    .ThenInclude(endpoint => endpoint.Connection)
            .OrderBy(flow => flow.Name)
            .ToListAsync(cancellationToken);

    private static async Task<AutomationFlowRunDto?> LoadLastRunAsync(
        IbrDbContext db,
        int flowId,
        bool includeSteps,
        CancellationToken cancellationToken)
    {
        var query = db.IntegrationFlowRuns.AsNoTracking().Where(run => run.FlowId == flowId);
        if (includeSteps) query = query.Include(run => run.Steps);

        var run = await query
            .OrderByDescending(item => item.StartedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return run is null
            ? null
            : ToRunDto(run, includeSteps ? run.Steps.OrderBy(step => step.StepOrder).ThenBy(step => step.Attempt).ToList() : null);
    }

    private AutomationFlowDto ToDto(IntegrationFlow flow, AutomationFlowRunDto? lastRun)
    {
        var steps = flow.Steps.OrderBy(step => step.StepOrder).ToList();
        var stepsById = steps.ToDictionary(step => step.FlowStepId);
        var nextRun = flow.IsEnabled && flow.AutoRunEnabled && !string.IsNullOrWhiteSpace(flow.CronExpression)
            ? NextRun(flow.CronExpression, flow.TimeZoneId)
            : null;

        return new AutomationFlowDto(
            flow.FlowId,
            flow.Name,
            flow.Description,
            flow.IsEnabled,
            flow.AutoRunEnabled,
            flow.AllowManualRun,
            flow.CronExpression,
            flow.TimeZoneId,
            flow.RecoveryPolicy,
            flow.FailurePolicy,
            flow.DefaultContinuationCondition,
            flow.MaxRetries,
            flow.RetryDelaySeconds,
            flow.TimeoutSeconds,
            flow.LastFiredAt,
            nextRun,
            EffectiveState(flow, lastRun, steps),
            lastRun,
            steps.Select(step => new AutomationFlowStepDto(
                step.FlowStepId,
                step.EndpointId,
                step.Endpoint?.Code ?? string.Empty,
                step.Endpoint?.DisplayName,
                step.Endpoint?.Connection?.Provider,
                step.Endpoint?.Connection?.ConnectionName,
                step.StepOrder,
                step.DependsOnStepId,
                step.DependsOnStepId is int dependencyId && stepsById.TryGetValue(dependencyId, out var dependency)
                    ? dependency.StepOrder
                    : null,
                step.IsEnabled,
                step.ContinuationCondition,
                step.MaxRetries,
                step.RetryDelaySeconds,
                step.TimeoutSeconds)).ToList());
    }

    private static string EffectiveState(
        IntegrationFlow flow,
        AutomationFlowRunDto? lastRun,
        IReadOnlyList<IntegrationFlowStep> steps)
    {
        if (!flow.IsEnabled) return AutomationEffectiveState.ProcessDisabled;
        if (lastRun?.Status == IntegrationFlowRunStatus.Running) return AutomationEffectiveState.Running;

        var hasDisabledEndpoint = steps
            .Where(step => step.IsEnabled)
            .Any(step => step.Endpoint is { IsEnabled: false }
                         || step.Endpoint.Connection is { IsEnabled: false });
        if (hasDisabledEndpoint) return AutomationEffectiveState.ConnectionDisabled;

        if (string.IsNullOrWhiteSpace(flow.CronExpression)) return AutomationEffectiveState.ManualOnly;
        return flow.AutoRunEnabled ? AutomationEffectiveState.Automatic : AutomationEffectiveState.Paused;
    }

    private static AutomationFlowRunDto ToRunDto(
        IntegrationFlowRun run,
        IReadOnlyCollection<IntegrationFlowRunStep>? steps) =>
        new(
            run.FlowRunId,
            run.FlowId,
            run.FlowName,
            run.TriggerType,
            run.TriggeredByUserId,
            run.Status,
            run.StartedAt,
            run.FinishedAt,
            Duration(run.StartedAt, run.FinishedAt),
            run.TotalSteps,
            run.SucceededSteps,
            run.PartialSuccessSteps,
            run.FailedSteps,
            run.SkippedSteps,
            run.ErrorMessage,
            steps?.Select(step => new AutomationFlowStepRunDto(
                step.FlowRunStepId,
                step.FlowStepId,
                step.EndpointId,
                step.StepOrder,
                step.EndpointCode,
                step.EndpointDisplayName,
                step.Attempt,
                step.Status,
                step.StartedAt,
                step.FinishedAt,
                Duration(step.StartedAt, step.FinishedAt),
                step.IntegrationRunId,
                step.ErrorMessage)).ToList());

    private static long? Duration(DateTime? start, DateTime? end) =>
        start is null || end is null ? null : (long)(end.Value - start.Value).TotalMilliseconds;

    private static async Task ApplyDependenciesAsync(
        IbrDbContext db,
        int flowId,
        IReadOnlyDictionary<int, IntegrationFlowStep> byOrder,
        IReadOnlyCollection<AutomationFlowStepInput> inputs,
        DateTime now,
        CancellationToken cancellationToken)
    {
        foreach (var input in inputs)
        {
            var step = byOrder[input.StepOrder];
            if (input.DependsOnStepOrder is int dependencyOrder)
            {
                step.DependsOnStepId = byOrder[dependencyOrder].FlowStepId;
                step.DependsOnFlowId = flowId;
            }
            else
            {
                step.DependsOnStepId = null;
                step.DependsOnFlowId = null;
            }

            step.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static string? NormalizeCondition(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : IntegrationFlowContinuationCondition.Normalize(value);

    private static string? NormalizeCron(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<bool> HasRunningRunAsync(
        IbrDbContext db,
        int flowId,
        CancellationToken cancellationToken) =>
        await db.IntegrationFlowRuns
            .AsNoTracking()
            .AnyAsync(run => run.FlowId == flowId && run.Status == IntegrationFlowRunStatus.Running,
                cancellationToken);

    private static async Task<string?> ValidateEndpointsAndConflictsAsync(
        IbrDbContext db,
        int? currentFlowId,
        bool willBeActive,
        IReadOnlyCollection<int> endpointIds,
        IReadOnlyCollection<int> enabledEndpointIds,
        CancellationToken cancellationToken)
    {
        if (endpointIds.Count == 0) return "El flujo debe tener al menos un paso.";

        var existing = await db.IntegrationEndpoints
            .AsNoTracking()
            .Where(endpoint => endpointIds.Contains(endpoint.EndpointId))
            .Select(endpoint => new { endpoint.EndpointId, endpoint.Code })
            .ToListAsync(cancellationToken);

        var missing = endpointIds.Except(existing.Select(item => item.EndpointId)).ToArray();
        if (missing.Length > 0)
        {
            return $"Uno o más procesos no existen: {string.Join(", ", missing)}.";
        }

        if (!willBeActive || enabledEndpointIds.Count == 0) return null;

        // Solo los pasos habilitados son orquestados; por eso el conflicto se evalúa sobre ellos.
        var conflictingFlows = await db.IntegrationFlowSteps
            .AsNoTracking()
            .Where(step => enabledEndpointIds.Contains(step.EndpointId)
                           && step.IsEnabled
                           && step.Flow.IsEnabled
                           && step.Flow.AutoRunEnabled
                           && step.Flow.CronExpression != null
                           && (currentFlowId == null || step.FlowId != currentFlowId))
            .Select(step => step.Flow.Name)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (conflictingFlows.Count > 0)
        {
            return "Los procesos ya pertenecen a otro flujo automático: " +
                   $"{string.Join(", ", conflictingFlows)}. Un proceso solo puede estar en un flujo automático activo.";
        }

        return null;
    }

    /// <summary>
    /// Suspende la programación individual de los endpoints orquestados sin eliminar su cron.
    /// No reactiva nada: al pausar o retirar un flujo la habilitación individual queda en manos
    /// del administrador.
    /// </summary>
    private static async Task SuspendIndividualSchedulingAsync(
        IbrDbContext db,
        IReadOnlyCollection<int> enabledEndpointIds,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (enabledEndpointIds.Count == 0) return;

        await db.IntegrationEndpoints
            .Where(endpoint => enabledEndpointIds.Contains(endpoint.EndpointId) && endpoint.AutoRunEnabled)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(endpoint => endpoint.AutoRunEnabled, false)
                    .SetProperty(endpoint => endpoint.UpdatedAt, now),
                cancellationToken);
    }

    private static string? ValidateFields(
        string? name,
        string? description,
        string? cron,
        string? timeZoneId,
        string? recoveryPolicy,
        string? failurePolicy,
        string? continuationCondition,
        int maxRetries,
        int retryDelaySeconds,
        int? timeoutSeconds,
        bool autoRunEnabled)
    {
        if (string.IsNullOrWhiteSpace(name)) return "El nombre del flujo es obligatorio.";
        if (name.Trim().Length > 150) return "El nombre del flujo admite como máximo 150 caracteres.";
        if (description is { Length: > 500 }) return "La descripción admite como máximo 500 caracteres.";
        if (!IntegrationRecoveryPolicy.All.Contains(recoveryPolicy ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            return $"La política de recuperación debe ser una de: {string.Join(", ", IntegrationRecoveryPolicy.All)}.";
        if (!IntegrationFlowFailurePolicy.All.Contains(failurePolicy ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            return $"La política de fallo debe ser una de: {string.Join(", ", IntegrationFlowFailurePolicy.All)}.";
        if (!IntegrationFlowContinuationCondition.All.Contains(continuationCondition ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            return $"La condición de continuación debe ser una de: {string.Join(", ", IntegrationFlowContinuationCondition.All)}.";
        if (maxRetries < 0) return "Los reintentos no pueden ser negativos.";
        if (retryDelaySeconds < 0) return "La espera entre reintentos no puede ser negativa.";
        if (timeoutSeconds is <= 0) return "El timeout debe ser mayor que cero cuando se informa.";

        if (string.IsNullOrWhiteSpace(cron))
        {
            if (autoRunEnabled) return "Configura una programación antes de activar la ejecución automática.";
        }
        else if (!TryValidateCron(cron, out var cronError))
        {
            return cronError!;
        }

        if (!TryValidateZone(timeZoneId, out var zoneError)) return zoneError!;

        return null;
    }

    private static string? ValidateSteps(IReadOnlyCollection<AutomationFlowStepInput> steps)
    {
        if (steps.Count == 0) return "El flujo debe tener al menos un paso.";

        var orders = new HashSet<int>();
        var endpoints = new HashSet<int>();
        foreach (var step in steps)
        {
            if (step.StepOrder <= 0) return "El orden de los pasos debe ser mayor que cero.";
            if (!orders.Add(step.StepOrder)) return $"El orden {step.StepOrder} está repetido.";
            if (!endpoints.Add(step.EndpointId)) return "Un proceso no puede repetirse en el mismo flujo.";
        }

        foreach (var step in steps)
        {
            if (step.DependsOnStepOrder is not int dependencyOrder) continue;
            if (dependencyOrder == step.StepOrder) return "Un paso no puede depender de sí mismo.";
            if (!orders.Contains(dependencyOrder)) return $"La dependencia del paso {step.StepOrder} no existe en el flujo.";
            if (dependencyOrder > step.StepOrder)
                return "Un paso no puede depender de un paso posterior.";
        }

        return null;
    }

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

    private static bool TryValidateZone(string? timeZoneId, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            error = "La zona horaria es obligatoria.";
            return false;
        }

        try
        {
            ResolveZone(timeZoneId);
            return true;
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            error = $"La zona horaria «{timeZoneId}» no es válida.";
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
                return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time");
            }

            throw;
        }
    }

    public void RequestSchedulerReload() => runtime?.NotifyConfigurationChanged();

    private async Task<T> InTransactionAsync<T>(
        Func<IbrDbContext, Task<T>> action,
        CancellationToken cancellationToken)
    {
        await using var strategyDb = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var strategy = strategyDb.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var result = await action(db);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch
                {
                    // La transacción pudo cerrarse durante un fallo de commit; el error original manda.
                }

                throw;
            }
        });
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
