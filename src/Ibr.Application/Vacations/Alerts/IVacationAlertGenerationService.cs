namespace Ibr.Application.Vacations.Alerts;

/// <summary>Solicitud de generación del barrido mensual. En dry-run no se escribe nada.</summary>
public sealed record VacationAlertGenerationRequest(
    DateOnly Periodo,
    bool DryRun = true,
    IReadOnlyCollection<int>? AprobadorEmployeeIds = null);

/// <summary>
/// Resultado de una generación: en dry-run describe exactamente lo que se habría creado y no
/// modifica la base. Con <see cref="VacationAlertGenerationRequest.DryRun"/> en false deja la
/// alerta, su detalle y la notificación inicial en estado pendiente (el envío es otro paso).
/// </summary>
public sealed record VacationAlertGenerationResult(
    DateOnly Periodo,
    bool DryRun,
    int AlertasCreadas,
    int AlertasExistentes,
    int DetallesCreados,
    int NotificacionesPendientes,
    IReadOnlyList<VacationAlertPreview> Alertas,
    IReadOnlyList<VacationAlertUnresolved> SinAprobador)
{
    public int TotalAlertas => AlertasCreadas + AlertasExistentes;

    /// <summary>Colaboradores con ledger bloqueado: el informe no es definitivo.</summary>
    public IReadOnlyList<VacationAlertBlockedPreview> Bloqueados { get; init; } = [];

    public bool InformeCompleto => Bloqueados.Count == 0 && SinAprobador.Count == 0;
}

public sealed record VacationAlertPreview(
    string Tipo,
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    int? GerenteEmployeeId,
    decimal DiasRiesgoTotal,
    decimal DiasPlanificados,
    decimal DiasEjecutados,
    decimal DiasDevengoTotal,
    DateOnly FechaInicio,
    DateOnly? FechaVencePlan,
    DateOnly? FechaVenceEjecucion,
    string Asunto,
    IReadOnlyList<VacationAlertDetailPreview> Detalles)
{
    public int? NotificationId { get; init; }
    public string CuerpoHtml { get; init; } = string.Empty;
    public decimal DiasRegistrados { get; init; }
    public decimal DiasAprobados { get; init; }
    public decimal CoberturaRiesgo { get; init; }
    public DateOnly FechaInforme { get; init; }
    public IReadOnlyList<VacationAlertBlockedPreview> Bloqueados { get; init; } = [];
    public bool InformeCompleto => Bloqueados.Count == 0;
}

public sealed record VacationAlertBlockedPreview(
    int EmployeeId,
    string EmployeeNombre,
    string Motivo);

public sealed record VacationAlertDetailPreview(
    int EmployeeId,
    string EmployeeNombre,
    int? BossEmployeeIdActual,
    string? Clasificacion,
    decimal DiasRiesgo,
    decimal DiasDevengo,
    decimal DiasPlanificados,
    decimal DiasEjecutados,
    string Estado);

public sealed record VacationAlertUnresolved(
    int EmployeeId,
    string EmployeeNombre,
    decimal DiasRiesgo,
    decimal DiasDevengo,
    string Motivo);

/// <summary>
/// Genera las alertas de un período. Es idempotente por (período, tipo, aprobador): si la alerta
/// ya existe no se duplica. Los aprobadores se resuelven contra la jerarquía y el acceso al portal
/// en el momento de la ejecución, nunca contra una lista fija de nombres.
/// </summary>
public interface IVacationAlertGenerationService
{
    Task<VacationAlertGenerationResult> GenerateAsync(
        VacationAlertGenerationRequest request,
        CancellationToken cancellationToken = default);
}
