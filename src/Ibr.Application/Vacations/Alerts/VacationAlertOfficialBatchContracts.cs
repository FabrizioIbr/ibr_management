namespace Ibr.Application.Vacations.Alerts;

public static class VacationAlertOfficialState
{
    public const string Ready = "Ready";
    public const string Pending = "Pendiente";
    public const string Processing = "Procesando";
    public const string Sent = "Enviado";
    public const string Error = "Error";
    public const string Review = "Requiere revisión";
}

public sealed record VacationAlertOfficialRecipientDto(
    int ApproverEmployeeId,
    string Name,
    string Email,
    string? Area,
    string? Position,
    DateOnly Period,
    string CommunicationType,
    string State,
    string StateLabel,
    int? NotificationId,
    bool CanSelect,
    bool AlreadySent,
    string? ReviewReason,
    bool IncludedInBatch = false);

public sealed record VacationAlertOfficialRecipientsDto(
    DateOnly Period,
    IReadOnlyList<VacationAlertOfficialRecipientDto> Recipients,
    int AlreadySent,
    int RequiresReview,
    bool CanDispatch = false,
    string? DispatchBlockedReason = null);

public sealed record VacationAlertOfficialBatchPreviewDto(
    string ConfirmationToken,
    DateOnly Period,
    string CommunicationType,
    IReadOnlyList<VacationAlertOfficialRecipientDto> Recipients,
    int Selected,
    int AlreadySent,
    int Excluded,
    int RequiresReview,
    string FormatLabel);

public sealed record VacationAlertOfficialRecipientPreviewDto(
    int ApproverEmployeeId,
    string RecipientName,
    string RecipientEmail,
    string Subject,
    string Html,
    string PdfBase64);

public sealed record VacationAlertOfficialBatchResult(
    string BatchId,
    DateOnly Period,
    int Selected,
    int Generated,
    int Sent,
    int Failed,
    int RequiresReview,
    int Skipped,
    string Message);

public sealed record VacationAlertOfficialBatchProgress(int Completed, int Total, int Sent, int Failed, int Skipped);

public interface IVacationAlertOfficialBatchService
{
    Task<VacationAlertOfficialRecipientsDto> GetRecipientsAsync(
        DateOnly period,
        CancellationToken cancellationToken = default);

    Task<VacationAlertOfficialBatchPreviewDto> PrepareAsync(
        DateOnly period,
        IReadOnlyCollection<int> selectedApproverEmployeeIds,
        IReadOnlyCollection<int> excludedApproverEmployeeIds,
        int actorUserId,
        CancellationToken cancellationToken = default);

    Task<VacationAlertOfficialRecipientPreviewDto?> GetRecipientPreviewAsync(
        string confirmationToken,
        int approverEmployeeId,
        int actorUserId,
        CancellationToken cancellationToken = default);

    Task<VacationAlertOfficialBatchResult> ConfirmAndSendAsync(
        string confirmationToken,
        int actorUserId,
        IProgress<VacationAlertOfficialBatchProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<VacationAlertOfficialBatchResult> RetryConfirmedFailuresAsync(
        IReadOnlyCollection<int> notificationIds,
        int actorUserId,
        CancellationToken cancellationToken = default);
}
