namespace Ibr.Application.Vacations.Alerts;

/// <summary>Filtro de la vista de alertas. Sin período se usa el más reciente con datos.</summary>
public sealed record VacationAlertsQuery(DateOnly? Periodo = null);

public sealed record VacationAlertPeriodDto(int Anio, int Mes);

public sealed record VacationAlertsPageDto(
    DateOnly? Periodo,
    IReadOnlyList<VacationAlertPeriodDto> Periodos,
    IReadOnlyList<VacationAlertListItemDto> Alertas);

public sealed record VacationAlertListItemDto(
    int AlertId,
    string Tipo,
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    string Etapa,
    string Estado,
    decimal DiasRiesgoTotal,
    decimal DiasPlanificados,
    decimal DiasEjecutados,
    decimal DiasDevengoTotal,
    DateOnly? FechaVencePlan,
    DateOnly? FechaVenceEjecucion,
    int TotalColaboradores,
    int TotalNotificaciones,
    DateTime? UltimaNotificacionEl);

public sealed record VacationAlertDetailDto(
    int AlertId,
    DateOnly Periodo,
    string Tipo,
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    string? GerenteNombre,
    string Etapa,
    string Estado,
    decimal DiasRiesgoTotal,
    decimal DiasPlanificados,
    decimal DiasEjecutados,
    decimal DiasDevengoTotal,
    DateOnly FechaInicio,
    DateOnly? FechaVencePlan,
    DateOnly? FechaVenceEjecucion,
    IReadOnlyList<VacationAlertEmployeeDto> Colaboradores,
    IReadOnlyList<VacationAlertNotificationDto> Notificaciones);

public sealed record VacationAlertEmployeeDto(
    int EmployeeId,
    string Nombre,
    string Email,
    string? BossNombre,
    string? Clasificacion,
    decimal DiasRiesgo,
    decimal DiasDevengo,
    decimal DiasPlanificados,
    decimal DiasEjecutados,
    string Estado);

public sealed record VacationAlertNotificationDto(
    int NotificacionId,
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
    DateTime CreatedAt);

/// <summary>
/// Lectura de alertas para la vista. El alcance es el mismo del portal: Admin/RRHH ven todo;
/// un aprobador solo ve las alertas donde él es el responsable.
/// </summary>
public interface IVacationAlertQueryService
{
    Task<VacationAlertsPageDto> GetPageAsync(
        VacationAlertsQuery query,
        int currentEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);

    Task<VacationAlertDetailDto?> GetDetailAsync(
        int alertId,
        int currentEmployeeId,
        bool unrestricted,
        CancellationToken cancellationToken = default);
}
