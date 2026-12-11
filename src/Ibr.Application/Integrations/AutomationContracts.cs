namespace Ibr.Application.Integrations;

/// <summary>Estados efectivos que la UI muestra en el centro de automatizaciones.</summary>
public static class AutomationEffectiveState
{
    public const string ConnectionDisabled = "ConnectionDisabled";
    public const string ProcessDisabled = "ProcessDisabled";
    public const string ManualOnly = "ManualOnly";
    public const string Paused = "Paused";
    public const string Running = "Running";
    public const string Automatic = "Automatic";

    /// <summary>La programación efectiva la controla un flujo automático activo.</summary>
    public const string Orchestrated = "Orchestrated";
}

/// <summary>Origen de la próxima ejecución efectiva de un proceso.</summary>
public static class AutomationScheduleSource
{
    /// <summary>Lo programa un flujo automático activo (no su cron individual).</summary>
    public const string Flow = "Flow";

    /// <summary>Lo programa su propio cron individual.</summary>
    public const string Individual = "Individual";

    /// <summary>Sin programación automática; solo ejecución manual.</summary>
    public const string Manual = "Manual";
}

public sealed record AutomationRunDto(
    int RunId,
    int EndpointId,
    string TriggerType,
    int? TriggeredByUserId,
    string Status,
    DateTime StartedAt,
    DateTime? FinishedAt,
    int Fetched,
    int Inserted,
    int Updated,
    int Unchanged,
    int Missing,
    int Failed,
    string? ErrorMessage);

public sealed record AutomationProcessDto(
    int EndpointId,
    string Code,
    string ConnectionName,
    string Provider,
    string Path,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    string? CronExpression,
    string TimeZoneId,
    string RecoveryPolicy,
    DateTime? LastFiredAt,
    DateTime? NextRunAt,
    string EffectiveState,
    AutomationRunDto? LastRun,
    string? SettingsJson,
    int PageSize,
    string Category,
    int DisplayOrder,
    string? DisplayName,
    string? Description,
    bool SendsEmail,
    bool GeneratesAlerts,
    long? LastRunDurationMs = null,
    bool InActiveFlow = false,
    string? ActiveFlowName = null,
    string EffectiveScheduleSource = AutomationScheduleSource.Manual,
    int? FlowOwnerId = null,
    DateTime? EffectiveNextRunAt = null,
    AutomationIndicatorScheduleDto? IndicatorSchedule = null);

/// <summary>Calendario del proceso interno de Indicadores V2 para la card administrativa.</summary>
public sealed record AutomationIndicatorScheduleDto(
    string? ActiveCycleLabel,
    string? ActiveHorizonLabel,
    DateOnly? NextOfficialDate,
    string? NextOfficialLabel,
    string? NextCycleLabel,
    string? NextHorizonLabel,
    bool NextIsClose,
    string? LastCaptureLabel,
    string? LastCaptureResult,
    string? LastCaptureState);

public sealed record AutomationJobDto(
    string Provider,
    string Code,
    bool SendsEmail,
    bool GeneratesAlerts);

public sealed record AutomationConnectionDto(
    int ConnectionId,
    string ConnectionName,
    string Provider,
    bool IsEnabled);

/// <summary>Combinación conexión + código ya registrada; la UI la usa para no ofrecer duplicados.</summary>
public sealed record AutomationEndpointKeyDto(
    int ConnectionId,
    string Code);

public sealed record AutomationCatalogDto(
    IReadOnlyList<AutomationJobDto> Jobs,
    IReadOnlyList<AutomationConnectionDto> Connections,
    IReadOnlyList<AutomationEndpointKeyDto> Endpoints);

public sealed record AutomationCreateRequest(
    int ConnectionId,
    string Provider,
    string Code,
    string DisplayName,
    string? Description,
    string Category,
    int DisplayOrder,
    string? CronExpression,
    bool IsEnabled,
    bool AllowManualRun,
    int PageSize,
    string? SettingsJson);

public sealed record SchedulerStatusDto(
    bool GloballyEnabled,
    bool Alive,
    DateTime? LastTickAt,
    DateTime? StartedAt,
    string? InstanceId,
    DateTime? LastPersistedAt,
    string? PersistedInstanceId,
    DateTime? NextDueAt,
    DateTime? LastJobAt,
    int ScheduledCount,
    string? LastError);

public sealed record AutomationOverviewDto(
    SchedulerStatusDto Scheduler,
    IReadOnlyList<AutomationProcessDto> Processes);

public sealed record AutomationEndpointUpdate(
    string? CronExpression,
    bool IsEnabled,
    bool AutoRunEnabled,
    bool AllowManualRun,
    int PageSize,
    string? SettingsJson,
    string DisplayName,
    string? Description,
    string Category,
    int DisplayOrder);

public sealed record SaveAutomationResult(bool Succeeded, string? Error = null)
{
    public static SaveAutomationResult Ok() => new(true);
    public static SaveAutomationResult Fail(string error) => new(false, error);
}

/// <summary>
/// Administración de procesos y automatizaciones. No ejecuta reglas de negocio: solo administra
/// la fila de <c>IntegrationEndpoints</c> y expone el estado efectivo para la UI.
/// </summary>
public interface IAutomationAdminService
{
    Task<AutomationOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>Jobs realmente registrados y conexiones compatibles para crear un endpoint válido.</summary>
    Task<AutomationCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default);

    Task<SaveAutomationResult> CreateAsync(
        AutomationCreateRequest request,
        CancellationToken cancellationToken = default);

    Task<AutomationProcessDto?> GetProcessAsync(int endpointId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AutomationRunDto>> GetRunsAsync(
        int endpointId,
        int take = 100,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        CancellationToken cancellationToken = default);

    Task<SaveAutomationResult> UpdateAsync(
        int endpointId,
        AutomationEndpointUpdate update,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Activa o pausa la ejecución automática sin borrar el cron. Al reactivar, la referencia de
    /// ocurrencias se mueve a "ahora" para no recuperar el periodo en pausa.
    /// </summary>
    Task<SaveAutomationResult> SetAutoRunAsync(
        int endpointId,
        bool enabled,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Despierta al planificador para recargar la configuración desde SQL. Útil cuando se editó
    /// la base fuera del proceso web; no se usa como sondeo periódico.
    /// </summary>
    void RequestSchedulerReload();
}
