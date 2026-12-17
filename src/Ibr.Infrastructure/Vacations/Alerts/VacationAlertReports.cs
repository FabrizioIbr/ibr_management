using Ibr.Application.Vacations.Alerts;
using Ibr.Application.Vacations.ManagementGoals;

namespace Ibr.Infrastructure.Vacations.Alerts;

internal sealed record VacationAlertReportBuildResult(
    DateOnly Periodo,
    DateOnly FechaInforme,
    DateOnly FechaLimitePlanificacion,
    DateOnly FechaLimiteRegistroBuk,
    IReadOnlyList<VacationAlertApproverReport> Aprobadores,
    IReadOnlyList<VacationAlertUnresolved> SinAprobador,
    IReadOnlyList<VacationAlertBlockedReport> Bloqueados)
{
    public bool InformeCompleto => SinAprobador.Count == 0 && Bloqueados.Count == 0;
}

internal sealed record VacationAlertApproverReport(
    int AprobadorEmployeeId,
    string AprobadorNombre,
    string? AprobadorEmail,
    int? GerenteEmployeeId,
    string? GerenteNombre,
    DateOnly Periodo,
    DateOnly FechaInforme,
    DateOnly FechaLimitePlanificacion,
    DateOnly FechaLimiteRegistroBuk,
    decimal DiasRiesgoTotal,
    decimal DiasPlanificados,
    decimal DiasRegistrados,
    decimal DiasAprobados,
    decimal CoberturaRiesgo,
    IReadOnlyList<VacationAlertEmployeeReport> Colaboradores,
    IReadOnlyList<VacationAlertBlockedReport> Bloqueados,
    string Asunto,
    string CuerpoHtml)
{
    public VacationManagementGoalResult? ObjetivoGestion { get; init; }
    public string? ObjetivoGestionNoDisponible { get; init; }
    public IReadOnlyList<VacationAlertCoverageReport> CoberturaGestionada { get; init; } = [];
    public bool PeriodoAdaptacionActivo { get; init; }
    public DateOnly FechaFinAdaptacion { get; init; }
    public bool NecesidadTrimestralDisponible => Bloqueados.Count == 0 && Colaboradores.Count > 0
        && Colaboradores.All(item => item.NecesidadTrimestral is not null);
    public bool InformeCompleto => Bloqueados.Count == 0 && NecesidadTrimestralDisponible;
    public decimal NecesidadTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Necesidad ?? 0m);
    public decimal VencidoTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Vencido ?? 0m);
    public decimal PorVencerTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.PorVencer ?? 0m);
    public decimal CoberturaOficialTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Cobertura ?? 0m);
    public decimal DiasPlanificadosTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Planificado ?? 0m);
    public decimal DiasSolicitadosBukTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.SolicitadoBuk ?? 0m);
    public decimal CumplimientoOficialTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.Ejecutado ?? 0m);
    public decimal CarryOperativoTrimestral => Colaboradores.Sum(item => item.NecesidadTrimestral?.CarryOperativo ?? 0m);
    public decimal PendientePlanificacionTrimestral => Math.Max(0m, NecesidadTrimestral - CoberturaOficialTrimestral);
}

internal sealed record VacationAlertEmployeeReport(
    int EmployeeId,
    string FullName,
    string Email,
    int? BossEmployeeId,
    string? BossName,
    VacationAlertEmployeeRisk Risk)
{
    public VacationAlertQuarterlyNeed? NecesidadTrimestral { get; init; }
    public IReadOnlyList<VacationAlertActionItem> Acciones { get; init; } = [];
    public string Seccion { get; init; } = "Tu equipo directo";
    public string? ResponsableDirectoNombre { get; init; }
    public bool PuedeAprobar => string.Equals(Seccion, "Tu equipo directo", StringComparison.Ordinal);
}

internal sealed record VacationAlertQuarterlyNeed(
    decimal Necesidad,
    decimal Vencido,
    decimal PorVencer,
    decimal Cobertura,
    decimal Planificado,
    decimal SolicitadoBuk,
    decimal Ejecutado,
    decimal CarryOperativo,
    DateOnly Inicio,
    DateOnly Fin,
    bool EsProvisional);

internal sealed record VacationAlertActionItem(
    string Tipo,
    DateOnly Inicio,
    DateOnly Fin,
    decimal Dias,
    string Estado,
    bool RequiereConciliacion,
    IReadOnlyList<int> PlanIds,
    IReadOnlyList<int> VacationIds)
{
    public bool PendienteFueraFecha { get; init; }
    public bool DescansoCompletado { get; init; }
    public VacationAlertRequestProgress ProgresoSolicitud { get; init; }
    public decimal DiasGoceEfectivo { get; init; }
    public decimal DiasSolicitadosAprobados { get; init; }
}

internal enum VacationAlertRequestProgress
{
    None,
    Future,
    InProgress,
    PartiallyAccounted,
    FullyAccounted,
    AwaitingAccounting
}

internal sealed record VacationAlertCoverageReport(
    int EmployeeId,
    string FullName,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Days);

internal sealed record VacationAlertBlockedReport(
    int EmployeeId,
    string FullName,
    string Motivo);
