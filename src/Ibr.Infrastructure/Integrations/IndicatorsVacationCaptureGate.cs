using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Application.Vacations;
using Ibr.Domain.Entities;
using Ibr.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ibr.Infrastructure.Integrations;

/// <summary>Serializa Indicadores con Vacaciones y valida la vigencia requerida por cada disparador.</summary>
internal sealed class IndicatorsVacationCaptureGate(
    IDbContextFactory<IbrDbContext> dbContextFactory,
    IVacationPlanningGate vacationPlanningGate,
    TimeProvider clock)
{
    private const string VacationJobCode = "vacations";

    public async Task<IndicatorsVacationCaptureLease> EnsureReadyAsync(
        IntegrationJobContext context,
        CancellationToken cancellationToken)
    {
        var dependencyLease = await vacationPlanningGate.TryEnterIndicatorsDependencyAsync(cancellationToken);
        if (dependencyLease is null)
            return IndicatorsVacationCaptureLease.Blocked(
                "Indicadores pospuesto: Vacaciones está ejecutándose o existe otra captura en curso.");

        try
        {
            var endpoint = await FindVacationEndpointAsync(cancellationToken);
            var status = endpoint is null
                ? new VacationRunStatus(null, null)
                : await ReadVacationStatusAsync(endpoint.EndpointId, cancellationToken);
            if (status.Running is not null)
                return await ReleaseAndBlockAsync(dependencyLease,
                    $"Indicadores pospuesto: Vacaciones está ejecutándose (corrida #{status.Running.RunId}).");

            var manual = string.Equals(context.TriggerType, IntegrationTrigger.Manual, StringComparison.Ordinal);
            if (!manual && !HasSuccessfulRunToday(endpoint, status.Latest))
                return await ReleaseAndBlockAsync(dependencyLease, ExplainAutomaticBlock(endpoint, status.Latest));

            var captureLease = await vacationPlanningGate.TryEnterIndicatorsCaptureAsync(cancellationToken);
            if (captureLease is null)
            {
                var active = endpoint is null
                    ? null
                    : await ReadVacationStatusAsync(endpoint.EndpointId, cancellationToken);
                var reason = active?.Running is { } running
                    ? $"Indicadores pospuesto: Vacaciones está ejecutándose (corrida #{running.RunId})."
                    : "Indicadores pospuesto: no se pudo asegurar el Histórico Final frente a una escritura concurrente.";
                return await ReleaseAndBlockAsync(dependencyLease, reason);
            }

            var keepLeases = false;
            try
            {
                if (endpoint is not null)
                {
                    var latestStatus = await ReadVacationStatusAsync(endpoint.EndpointId, cancellationToken);
                    if (latestStatus.Running is not null)
                    {
                        keepLeases = true;
                        return await ReleaseAndBlockAsync(captureLease, dependencyLease,
                            $"Indicadores pospuesto: Vacaciones está ejecutándose (corrida #{latestStatus.Running.RunId}).");
                    }

                    if (!manual && !HasSuccessfulRunToday(endpoint, latestStatus.Latest))
                    {
                        keepLeases = true;
                        return await ReleaseAndBlockAsync(captureLease, dependencyLease,
                            ExplainAutomaticBlock(endpoint, latestStatus.Latest));
                    }

                    if (manual) status = BuildManualWarning(endpoint, latestStatus.Latest);
                }
                else if (manual) status = BuildManualWarning(null, null);

                keepLeases = true;
                return IndicatorsVacationCaptureLease.Ready(
                    new CompositeLease(captureLease, dependencyLease), status.Warning);
            }
            finally
            {
                if (!keepLeases) await captureLease.DisposeAsync();
            }
        }
        catch
        {
            await dependencyLease.DisposeAsync();
            throw;
        }
    }

    private async Task<IndicatorsVacationCaptureLease> ReleaseAndBlockAsync(
        IAsyncDisposable dependencyLease,
        string reason)
    {
        await dependencyLease.DisposeAsync();
        return IndicatorsVacationCaptureLease.Blocked(reason);
    }

    private async Task<IndicatorsVacationCaptureLease> ReleaseAndBlockAsync(
        IAsyncDisposable captureLease,
        IAsyncDisposable dependencyLease,
        string reason)
    {
        await captureLease.DisposeAsync();
        await dependencyLease.DisposeAsync();
        return IndicatorsVacationCaptureLease.Blocked(reason);
    }

    private bool HasSuccessfulRunToday(IntegrationEndpoint? endpoint, IntegrationRun? latest) =>
        endpoint is { IsEnabled: true } && endpoint.Connection.IsEnabled
        && latest is not null && latest.Status == IntegrationRunStatus.Success
        && latest.Failed == 0 && latest.FinishedAt is { } finished
        && finished.PeruDate() == clock.PeruToday();

    private static string ExplainAutomaticBlock(IntegrationEndpoint? endpoint, IntegrationRun? latest)
    {
        if (endpoint is null || !endpoint.IsEnabled || !endpoint.Connection.IsEnabled)
            return "Indicadores automático bloqueado: Vacaciones no está habilitado.";
        if (latest is null)
            return "Indicadores automático bloqueado: no existe una sincronización de Vacaciones exitosa hoy.";
        return $"Indicadores automático bloqueado: la última corrida de Vacaciones terminó en {latest.Status}; se requiere Success hoy. {latest.ErrorMessage}".Trim();
    }

    private VacationRunStatus BuildManualWarning(IntegrationEndpoint? endpoint, IntegrationRun? latest)
    {
        if (endpoint is null)
            return new VacationRunStatus(null, null,
                "Advertencia: no se encontró el proceso Vacaciones; Indicadores usará el Histórico Final vigente.");
        if (latest is null)
            return new VacationRunStatus(null, null,
                "Advertencia: no hay una corrida de Vacaciones registrada; Indicadores usará el Histórico Final vigente."
                + (!endpoint.IsEnabled || !endpoint.Connection.IsEnabled ? " Vacaciones está deshabilitado." : string.Empty));

        var isCurrentDay = latest.FinishedAt is { } finished && finished.PeruDate() == clock.PeruToday();
        var hasIncidents = latest.Status != IntegrationRunStatus.Success || latest.Failed > 0
            || !string.IsNullOrWhiteSpace(latest.ErrorMessage) || !isCurrentDay
            || !endpoint.IsEnabled || !endpoint.Connection.IsEnabled;
        if (!hasIncidents) return new VacationRunStatus(null, latest);

        var detail = string.IsNullOrWhiteSpace(latest.ErrorMessage) ? string.Empty : $" Detalle: {latest.ErrorMessage}";
        var disabled = !endpoint.IsEnabled || !endpoint.Connection.IsEnabled ? " Vacaciones está deshabilitado." : string.Empty;
        return new VacationRunStatus(null, latest,
            $"Advertencia: la última corrida de Vacaciones (#{latest.RunId}) terminó en {latest.Status} "
            + $"con {latest.Failed} incidencias o no corresponde a hoy; se evaluará el Histórico Final vigente.{disabled}{detail}");
    }

    private async Task<IntegrationEndpoint?> FindVacationEndpointAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await db.IntegrationEndpoints.AsNoTracking()
            .Include(endpoint => endpoint.Connection)
            .Where(endpoint => endpoint.Code == VacationJobCode
                && endpoint.Connection.Provider == IntegrationProvider.Buk)
            .OrderBy(endpoint => endpoint.EndpointId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<VacationRunStatus> ReadVacationStatusAsync(int endpointId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var runs = await db.IntegrationRuns.AsNoTracking()
            .Where(run => run.EndpointId == endpointId)
            .OrderByDescending(run => run.StartedAt)
            .Take(2)
            .ToListAsync(cancellationToken);
        return new VacationRunStatus(
            runs.FirstOrDefault(run => run.Status == IntegrationRunStatus.Running),
            runs.FirstOrDefault());
    }

    private sealed record VacationRunStatus(IntegrationRun? Running, IntegrationRun? Latest, string? Warning = null);

    private sealed class CompositeLease(IAsyncDisposable captureLease, IAsyncDisposable dependencyLease) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await captureLease.DisposeAsync(); }
            finally { await dependencyLease.DisposeAsync(); }
        }
    }
}

internal sealed record IndicatorsVacationCaptureLease(IAsyncDisposable? Lease, string? BlockReason, string? Warning)
    : IAsyncDisposable
{
    public static IndicatorsVacationCaptureLease Ready(IAsyncDisposable lease, string? warning = null) => new(lease, null, warning);
    public static IndicatorsVacationCaptureLease Blocked(string reason) => new(null, reason, null);

    public async ValueTask DisposeAsync()
    {
        if (Lease is not null) await Lease.DisposeAsync();
    }
}
