namespace Ibr.Application.Vacations.Alerts;

/// <summary>
/// Despacha el outbox <c>Vacaciones_Notificaciones</c>. Separado de la generación de alertas:
/// primero se generan alertas y notificaciones pendientes, luego este proceso decide cuáles enviar.
/// </summary>
public sealed record VacationAlertDispatchRequest(
    bool DryRun = false,
    int MaxNotifications = 100,
    IReadOnlyCollection<int>? NotificationIds = null);

public sealed record VacationAlertDispatchCandidate(
    int NotificationId,
    int AlertId,
    string TipoEvento,
    string Destinatario,
    string Asunto,
    DateTime ProgramadaEl,
    string AprobadorNombre,
    string TipoAlerta,
    DateOnly Periodo);

public sealed record VacationAlertDispatchResult(
    bool DryRun,
    int Eligible,
    int Claimed,
    int Sent,
    int Failed,
    int Skipped,
    IReadOnlyList<VacationAlertDispatchCandidate> Candidates,
    string? Notes);

public interface IVacationAlertNotificationDispatcher
{
    /// <summary>
    /// Con <paramref name="request"/> en dry-run solo devuelve la vista previa. Con dry-run en false
    /// respeta el interruptor <c>VacationAlerts:EnvioHabilitado</c> y nunca reenvía filas ya enviadas.
    /// </summary>
    Task<VacationAlertDispatchResult> DispatchAsync(
        VacationAlertDispatchRequest request,
        CancellationToken cancellationToken = default);
}
