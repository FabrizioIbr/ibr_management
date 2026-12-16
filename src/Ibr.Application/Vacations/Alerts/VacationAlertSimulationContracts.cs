using Ibr.Application.Vacations.ManagementGoals;

namespace Ibr.Application.Vacations.Alerts;

/// <summary>Aprobador disponible para simular el informe del día 15.</summary>
public sealed record VacationAlertSimulationApproverDto(
    int EmployeeId,
    string FullName,
    string? Email)
{
    public string? Area { get; init; }
    public string Display => string.Join(" · ", new[] { FullName, Email, Area }.Where(value => !string.IsNullOrWhiteSpace(value)));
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
    IReadOnlyList<VacationAlertSimulationPeriodDto> Periodos)
{
    public VacationAlertQuarterlyDto? NecesidadTrimestral { get; init; }
    public IReadOnlyList<VacationAlertSimulationActionDto> Acciones { get; init; } = [];
    public string Seccion { get; init; } = "Tu equipo directo";
    public string? ResponsableDirectoNombre { get; init; }
    public bool PuedeAprobar => string.Equals(Seccion, "Tu equipo directo", StringComparison.Ordinal);
}

public sealed record VacationAlertQuarterlyDto(
    decimal Necesidad,
    decimal Vencido,
    decimal PorVencer,
    decimal CoberturaOficial,
    decimal DiasPlanificados,
    decimal DiasSolicitadosBuk,
    decimal Ejecutado,
    decimal CarryOperativo,
    DateOnly Inicio,
    DateOnly Fin,
    bool EsProvisional);

public sealed record VacationAlertSimulationActionDto(
    string Tipo,
    DateOnly Inicio,
    DateOnly Fin,
    decimal Dias,
    string Estado,
    bool RequiereConciliacion)
{
    public IReadOnlyList<int> PlanIds { get; init; } = [];
    public IReadOnlyList<int> VacationIds { get; init; } = [];
}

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
    string CuerpoHtml)
{
    public VacationManagementGoalResult? ObjetivoGestion { get; init; }
    public string? ObjetivoGestionNoDisponible { get; init; }
    public Guid PreviewId { get; init; }
    public string CuerpoHtmlVistaPrevia { get; init; } = string.Empty;
    public string PdfBase64 { get; init; } = string.Empty;
    public string PdfNombreArchivo { get; init; } = "informe-gestion-vacacional.pdf";
    public bool NecesidadTrimestralDisponible => Bloqueados.Count == 0 && Colaboradores.Count > 0
        && Colaboradores.All(item => item.NecesidadTrimestral is not null);
    public decimal NecesidadTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Necesidad ?? 0m);
    public decimal VencidoTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Vencido ?? 0m);
    public decimal PorVencerTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.PorVencer ?? 0m);
    public decimal CoberturaOficialTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.CoberturaOficial ?? 0m);
    public decimal DiasPlanificadosTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.DiasPlanificados ?? 0m);
    public decimal DiasSolicitadosBukTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.DiasSolicitadosBuk ?? 0m);
    public decimal CumplimientoOficialTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Ejecutado ?? 0m);
    public decimal CarryOperativoTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.CarryOperativo ?? 0m);
    public decimal PendientePlanificacionTrimestral => Math.Max(0m, NecesidadTrimestral - CoberturaOficialTrimestral);
}

public sealed record VacationAlertSimulationSendRequest(
    Guid PreviewId,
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
        int actorUserId,
        decimal? testRatePercent = null,
        CancellationToken cancellationToken = default);

    Task<VacationAlertSimulationSendResult> SendTestAsync(
        VacationAlertSimulationSendRequest request,
        CancellationToken cancellationToken = default);
}
