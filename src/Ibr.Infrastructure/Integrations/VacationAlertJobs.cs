using Ibr.Application.Integrations;
using Ibr.Application.Time;
using Ibr.Application.Vacations.Alerts;
using Ibr.Domain.Entities;

namespace Ibr.Infrastructure.Integrations;

/// <summary>
/// Genera las alertas vacacionales del período actual y deja el outbox en pendiente.
/// No envía correos: el envío es un endpoint separado.
/// </summary>
internal sealed class VacationAlertsGenerateJob(
    IVacationAlertGenerationService alerts,
    TimeProvider clock) : IIntegrationJob
{
    public const string JobCode = "vacation-alerts-generate";

    public string Provider => IntegrationProvider.Internal;

    public string Code => JobCode;

    public bool GeneratesAlerts => true;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var today = clock.PeruToday();
        var period = new DateOnly(today.Year, today.Month, 1);
        var result = await alerts.GenerateAsync(new VacationAlertGenerationRequest(period, DryRun: false), cancellationToken);

        var notes = new List<string>();
        if (result.SinAprobador.Count > 0)
            notes.Add($"Colaboradores sin aprobador válido: {result.SinAprobador.Count}.");
        if (result.Bloqueados.Count > 0)
            notes.Add($"Colaboradores con ledger bloqueado (informe no definitivo): {result.Bloqueados.Count}.");

        return new IntegrationJobResult(
            Fetched: result.TotalAlertas,
            Inserted: result.AlertasCreadas,
            Updated: result.AlertasExistentes,
            Notes: notes.Count == 0 ? null : string.Join(" ", notes));
    }
}

/// <summary>
/// Despacha el outbox de notificaciones de vacaciones. Reutiliza el despachador, que respeta
/// el interruptor de envío, la idempotencia y las reglas de vigencia.
/// </summary>
internal sealed class VacationAlertsSendJob(
    IVacationAlertNotificationDispatcher dispatcher) : IIntegrationJob
{
    public const string JobCode = "vacation-alerts-send";

    public string Provider => IntegrationProvider.Internal;

    public string Code => JobCode;

    public bool SendsEmail => true;

    public bool GeneratesAlerts => true;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await dispatcher.DispatchAsync(
            new VacationAlertDispatchRequest(DryRun: false, MaxNotifications: 100),
            cancellationToken);

        return new IntegrationJobResult(
            Fetched: result.Eligible,
            Updated: result.Sent,
            Failed: result.Failed,
            Notes: result.Notes);
    }
}

/// <summary>Conecta la sincronización de expedientes de cese al motor existente.</summary>
internal sealed class CesesAutoSyncJob(
    Ibr.Application.Ceses.ICesesAutoSyncService sync) : IIntegrationJob
{
    public const string JobCode = "ceses-autosync";

    public string Provider => IntegrationProvider.Internal;

    public string Code => JobCode;

    public async Task<IntegrationJobResult> RunAsync(IntegrationJobContext context, CancellationToken cancellationToken)
    {
        var result = await sync.RunAsync(cancellationToken);

        return new IntegrationJobResult(
            Fetched: result.Elegibles,
            Updated: result.Exitosos,
            Failed: result.Fallidos,
            Notes: result.Detalle);
    }
}
