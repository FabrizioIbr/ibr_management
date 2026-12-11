namespace Ibr.Application.Vacations.Alerts;

/// <summary>Aprobador disponible para simular el informe del día 15.</summary>
public sealed record VacationAlertSimulationApproverDto(
    int EmployeeId,
    string FullName,
    string? Email)
{
    public string Display => string.IsNullOrWhiteSpace(Email) ? FullName : $"{FullName} — {Email}";
}

/// <summary>Tramo de riesgo mostrado en el simulador.</summary>
public sealed record VacationAlertSimulationPeriodDto(
    string Periodo,
    string Bolsa,
    DateOnly? VenceEl,
    decimal Dias,
    string Clasificacion,
    string ClasificacionLabel);

/// <summary>Colaborador y días pendientes del informe simulado.</summary>
public sealed record VacationAlertSimulationEmployeeDto(
    int EmployeeId,
    string FullName,
    string Email,
    string? BossName,
    string Clasificacion,
    string ClasificacionLabel,
    decimal DiasRiesgo,
    decimal DiasVencidos,
    decimal DiasAcumulados,
    decimal DiasCriticos,
    decimal DiasAltos,
    decimal DiasPlanificadosValidos,
    decimal DiasRegistradosBuk,
    decimal DiasAprobadosBuk,
    decimal CoberturaUnica,
    decimal DiasPendientes,
    string PoliticaVencidos,
    IReadOnlyList<VacationAlertSimulationPeriodDto> Periodos);

public sealed record VacationAlertSimulationBlockedDto(int EmployeeId, string FullName, string Motivo);

/// <summary>
/// Vista previa del correo de prueba. <see cref="DestinatariosOriginales"/> conserva a quién se
/// enviaría la alerta oficial; el envío de prueba solo usa <see cref="DestinatarioPruebaSugerido"/>
/// y elimina CC/BCC.
/// </summary>
public sealed record VacationAlertSimulationPreviewDto(
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    string? GerenteNombre,
    DateOnly Periodo,
    DateOnly FechaInforme,
    DateOnly FechaLimitePlanificacion,
    DateOnly FechaLimiteRegistroBuk,
    bool InformeCompleto,
    decimal DiasRiesgoTotal,
    decimal DiasPlanificados,
    decimal DiasRegistrados,
    decimal DiasAprobados,
    decimal CoberturaRiesgo,
    IReadOnlyList<VacationAlertSimulationEmployeeDto> Colaboradores,
    IReadOnlyList<VacationAlertSimulationBlockedDto> Bloqueados,
    IReadOnlyList<string> DestinatariosOriginales,
    string? CcOriginal,
    string? BccOriginal,
    string DestinatarioPruebaSugerido,
    IReadOnlyList<string> DominiosAutorizados,
    string? Bloqueo,
    string Asunto,
    string CuerpoHtml);

public sealed record VacationAlertSimulationSendRequest(
    int AprobadorEmployeeId,
    string DestinatarioPrueba,
    int? ActorUserId = null);

public sealed record VacationAlertSimulationSendResult(
    bool Succeeded,
    string? Error,
    string? Asunto,
    string? Destinatario);

/// <summary>
/// Simulador del informe inicial. Prepara datos reales y envía una copia de prueba a un único
/// destinatario autorizado. Nunca crea alertas oficiales, no altera fechas, no marca
/// notificaciones como enviadas y no activa el despacho automático.
/// </summary>
public interface IVacationAlertSimulationService
{
    Task<IReadOnlyList<VacationAlertSimulationApproverDto>> GetApproversAsync(
        CancellationToken cancellationToken = default);

    Task<VacationAlertSimulationPreviewDto?> PrepareAsync(
        int aprobadorEmployeeId,
        string? destinatarioPrueba = null,
        CancellationToken cancellationToken = default);

    Task<VacationAlertSimulationSendResult> SendTestAsync(
        VacationAlertSimulationSendRequest request,
        CancellationToken cancellationToken = default);
}
