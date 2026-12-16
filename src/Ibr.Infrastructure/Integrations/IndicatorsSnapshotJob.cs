using Ibr.Application.Integrations;
using Ibr.Application.Vacations;
using Ibr.Application.Vacations.Indicators;
using Ibr.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Job interno del barrido de snapshots de indicadores. No depende de ningún proveedor externo:
/// se registra como una conexión "Internal" y corre con el mismo planificador que Buk.
/// </summary>
internal sealed class IndicatorsSnapshotJob(
    IIndicatorSnapshotService snapshots,
    ILogger<IndicatorsSnapshotJob>? logger = null,
    IndicatorsVacationCaptureGate? vacationGate = null) : IIntegrationJob
{
    public const string JobCode = "indicators-snapshot";

    public string Provider => IntegrationProvider.Internal;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        await using var captureLease = await EnterCaptureAsync(vacationGate, context, cancellationToken);
        if (captureLease.BlockReason is { } reason)
        {
            logger?.LogWarning("Indicadores seguimiento bloqueado por dependencia de Vacaciones: {Reason}", reason);
            return new IntegrationJobResult(Failed: 1, Notes: reason);
        }

        var manual = string.Equals(context.TriggerType, IntegrationTrigger.Manual, StringComparison.Ordinal);
        logger?.LogInformation("Job Indicadores seguimiento iniciado: endpoint={EndpointId}, run={RunId}, trigger={Trigger}, modoCaptura={Mode}.",
            context.EndpointId, context.IntegrationRunId, context.TriggerType, manual ? "RefrescoManualSinApertura" : "SeguimientoYCierreProgramado");
        var results = await snapshots.CapturePendingAsync(cancellationToken, manual);
        if (captureLease.Warning is { } warning)
        {
            logger?.LogWarning("{Warning}", warning);
        }
        var employees = results.Sum(result => result.Empleados);
        var inserted = results.Sum(result => result.Insertados);
        var updated = results.Sum(result => result.Actualizados);
        var blockedReasons = new HashSet<string>(StringComparer.Ordinal)
        {
            "ledger_bloquea_necesidad_critica", "obligacion_en_horizonte_indeterminable",
            "linea_base_incompleta", "detalle_linea_base_inconsistente", "empleados_fuera_de_linea_base"
        };
        var blocked = results.Where(result => result.MotivoOmission is { } reason && blockedReasons.Contains(reason))
            .Sum(result => result.Omitidos);
        var captureNotes = string.Join("; ", results.Select(result =>
            $"ciclo={result.Anio:D4}-{result.Mes:D2},capturados={result.Empleados},omitidos={result.Omitidos},cerrado={result.Cerrado},motivo={result.MotivoOmission ?? "ninguno"}"));
        var notes = string.IsNullOrWhiteSpace(captureLease.Warning)
            ? captureNotes
            : $"{captureLease.Warning} {captureNotes}";
        logger?.LogInformation("Job Indicadores finalizado: trigger={Trigger}, capturas={Captures}, empleadosPersistidos={Employees}, omitidos={Omitted}, bloqueados={Blocked}, detalle={Details}.",
            context.TriggerType, results.Count, employees, results.Sum(result => result.Omitidos), blocked, notes);

        return new IntegrationJobResult(
            Fetched: results.Count,
            Inserted: inserted,
            Updated: updated,
            Failed: blocked,
            Notes: notes);
    }

    internal static Task<IndicatorsVacationCaptureLease> EnterCaptureAsync(
        IndicatorsVacationCaptureGate? gate,
        IntegrationJobContext context,
        CancellationToken cancellationToken) => gate is null
        ? Task.FromResult(IndicatorsVacationCaptureLease.Ready(NoopAsyncDisposable.Instance))
        : gate.EnsureReadyAsync(context, cancellationToken);
}

/// <summary>Job interno independiente para abrir el ciclo mensual y congelar su necesidad.</summary>
internal sealed class IndicatorsOpeningJob(
    IIndicatorSnapshotService snapshots,
    ILogger<IndicatorsOpeningJob>? logger = null,
    IndicatorsVacationCaptureGate? vacationGate = null) : IIntegrationJob
{
    public const string JobCode = "indicators-opening";
    public string Provider => IntegrationProvider.Internal;
    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        await using var captureLease = await IndicatorsSnapshotJob.EnterCaptureAsync(vacationGate, context, cancellationToken);
        if (captureLease.BlockReason is { } reason)
        {
            logger?.LogWarning("Indicadores apertura bloqueado por dependencia de Vacaciones: {Reason}", reason);
            return new IntegrationJobResult(Failed: 1, Notes: reason);
        }

        var manual = string.Equals(context.TriggerType, IntegrationTrigger.Manual, StringComparison.Ordinal);
        logger?.LogInformation("Job Indicadores apertura iniciado: endpoint={EndpointId}, run={RunId}, trigger={Trigger}, modoCaptura={Mode}.",
            context.EndpointId, context.IntegrationRunId, context.TriggerType, manual ? "AperturaManual" : "AperturaProgramadaYRecuperacion");
        var results = await snapshots.CaptureOpeningPendingAsync(cancellationToken, manual);
        if (captureLease.Warning is { } warning)
            logger?.LogWarning("{Warning}", warning);
        var blocked = results.Where(result => result.MotivoOmission is "ledger_bloquea_necesidad_critica"
            or "obligacion_en_horizonte_indeterminable" or "linea_base_incompleta")
            .Sum(result => result.Omitidos);
        var captureNotes = string.Join("; ", results.Select(result =>
            $"ciclo={result.Anio:D4}-{result.Mes:D2},capturados={result.Empleados},omitidos={result.Omitidos},motivo={result.MotivoOmission ?? "ninguno"}"));
        var notes = string.IsNullOrWhiteSpace(captureLease.Warning)
            ? captureNotes
            : $"{captureLease.Warning} {captureNotes}";
        logger?.LogInformation("Job Indicadores apertura finalizado: trigger={Trigger}, capturas={Captures}, empleadosPersistidos={Employees}, bloqueados={Blocked}, detalle={Details}.",
            context.TriggerType, results.Count, results.Sum(result => result.Empleados), blocked, notes);
        return new IntegrationJobResult(results.Count, results.Sum(result => result.Insertados), results.Sum(result => result.Actualizados), Failed: blocked, Notes: notes);
    }
}
