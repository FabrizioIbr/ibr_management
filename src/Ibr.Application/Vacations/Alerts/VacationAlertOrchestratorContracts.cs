namespace Ibr.Application.Vacations.Alerts;

/// <summary>Filtro del seguimiento. Sin período se usa el más reciente con alertas de riesgo.</summary>
public sealed record VacationAlertFollowUpQuery(DateOnly? Periodo = null);

public sealed record VacationAlertNotificationsQuery(
    DateOnly? Periodo = null,
    string? TipoEvento = null,
    string? Estado = null);

public sealed record VacationAlertPeriodOptionDto(int Anio, int Mes, string Label);

public sealed record VacationAlertApproverOptionDto(
    int AlertId,
    int EmployeeId,
    string FullName,
    string? Email);

public sealed record VacationAlertMilestoneDto(
    string Code,
    string Label,
    DateOnly Date,
    string State,
    string StateLabel);

public sealed record VacationAlertObservationDto(
    string Code,
    string Message,
    string Severity,
    int? EmployeeId = null,
    string? EmployeeName = null);

public sealed record VacationAlertPeriodFollowUpDto(
    string Periodo,
    string Bolsa,
    DateOnly? VenceEl,
    decimal Dias,
    string Clasificacion,
    string ClasificacionLabel);

public sealed record VacationAlertEmployeeFollowUpDto(
    int EmployeeId,
    string FullName,
    string Email,
    string? BossName,
    string Clasificacion,
    string ClasificacionLabel,
    decimal Necesidad,
    decimal Planificado,
    decimal Registrado,
    decimal Aprobado,
    decimal Cobertura,
    decimal Pendiente,
    decimal CumplimientoPorcentaje,
    bool Bloqueado,
    string PoliticaVencidos,
    IReadOnlyList<VacationAlertObservationDto> Observaciones,
    IReadOnlyList<VacationAlertPeriodFollowUpDto> Periodos);

public sealed record VacationAlertApproverFollowUpDto(
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    int? GerenteEmployeeId,
    string? GerenteNombre,
    decimal Necesidad,
    decimal Planificado,
    decimal Registrado,
    decimal Aprobado,
    decimal Cobertura,
    decimal Pendiente,
    decimal CumplimientoPorcentaje,
    int Colaboradores,
    bool InformeCompleto,
    IReadOnlyList<VacationAlertEmployeeFollowUpDto> ColaboradoresDetalle,
    IReadOnlyList<VacationAlertObservationDto> Observaciones);

public sealed record VacationAlertFollowUpPageDto(
    DateOnly? Periodo,
    IReadOnlyList<VacationAlertPeriodOptionDto> Periodos,
    IReadOnlyList<VacationAlertMilestoneDto> Hitos,
    decimal NecesidadTotal,
    decimal PlanificadoTotal,
    decimal RegistradoTotal,
    decimal AprobadoTotal,
    decimal CoberturaTotal,
    decimal PendienteTotal,
    decimal CumplimientoPorcentaje,
    decimal CumplimientoRegistroPorcentaje,
    decimal CumplimientoAprobadoPorcentaje,
    int Aprobadores,
    int Colaboradores,
    int Criticos,
    int Altos,
    int Regularizacion,
    bool InformeCompleto,
    IReadOnlyList<VacationAlertApproverFollowUpDto> AprobadoresDetalle,
    IReadOnlyList<VacationAlertObservationDto> Observaciones);

public sealed record VacationAlertNotificationHistoryDto(
    int NotificacionId,
    int AlertId,
    DateOnly Periodo,
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    string TipoEvento,
    string Destinatario,
    string? CC,
    string Asunto,
    string CuerpoHtml,
    string Estado,
    DateTime ProgramadaEl,
    DateTime? EnviadaEl,
    int Intentos,
    string? Error,
    DateTime? ProximoIntentoEl = null);

public sealed record VacationAlertNotificationsPageDto(
    DateOnly? Periodo,
    IReadOnlyList<VacationAlertPeriodOptionDto> Periodos,
    IReadOnlyList<VacationAlertApproverOptionDto> Aprobadores,
    IReadOnlyList<VacationAlertNotificationHistoryDto> Notificaciones);

public sealed record VacationAlertReminderPreviewDto(
    int AlertId,
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? Destinatario,
    string Asunto,
    string CuerpoHtml,
    string ClaveIdempotencia,
    bool YaExiste,
    int? NotificacionId);

public sealed record VacationAlertNotificationTestResult(
    bool Succeeded,
    string? Error,
    string? Asunto,
    string? Destinatario);

public sealed record VacationAlertCalendarRuleDto(
    string Code,
    string Label,
    int RegularDay,
    int FebruaryDay,
    string Description);

public sealed record VacationAlertEndpointStateDto(
    string Code,
    string DisplayName,
    string? CronExpression,
    string TimeZoneId,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    string RecoveryPolicy,
    DateTime? LastFiredAt);

public sealed record VacationAlertConfigurationDto(
    IReadOnlyList<VacationAlertCalendarRuleDto> Calendario,
    string TimeZoneId,
    bool EnvioHabilitado,
    bool PermitirEnvioPrueba,
    int MaxIntentos,
    int MaxAgeDias,
    int MaxPorCorrida,
    IReadOnlyList<string> DominiosAutorizados,
    IReadOnlyList<VacationAlertEndpointStateDto> Endpoints);

/// <summary>
/// Lecturas y acciones del orquestador de alertas. Reutiliza el motor de riesgo de la Fase 1,
/// el outbox existente y el envío de correo; no crea un segundo motor ni un segundo outbox.
/// </summary>
public interface IVacationAlertOrchestratorService
{
    Task<VacationAlertFollowUpPageDto> GetFollowUpAsync(
        VacationAlertFollowUpQuery query,
        CancellationToken cancellationToken = default);

    Task<VacationAlertNotificationsPageDto> GetNotificationsAsync(
        VacationAlertNotificationsQuery query,
        CancellationToken cancellationToken = default);

    Task<VacationAlertReminderPreviewDto?> PrepareReminderAsync(
        int alertId,
        CancellationToken cancellationToken = default);

    Task<VacationAlertReminderPreviewDto?> QueueReminderAsync(
        int alertId,
        int? actorUserId,
        CancellationToken cancellationToken = default);

    Task<VacationAlertNotificationTestResult> SendNotificationTestAsync(
        int notificationId,
        string testRecipient,
        int? actorUserId,
        CancellationToken cancellationToken = default);

    Task<VacationAlertNotificationTestResult> SendReminderTestAsync(
        int alertId,
        string testRecipient,
        int? actorUserId,
        CancellationToken cancellationToken = default);

    Task<VacationAlertConfigurationDto> GetConfigurationAsync(
        CancellationToken cancellationToken = default);
}
